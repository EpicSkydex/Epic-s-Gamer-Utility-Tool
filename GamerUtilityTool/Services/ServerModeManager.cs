using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.Json;
using GamerUtilityTool.Models;
using GamerUtilityTool.Native;
using Microsoft.Win32;

namespace GamerUtilityTool.Services;

/// <summary>
/// Owns the safe entry/exit of Dedicated Server Mode. The #1 rule is that EVERYTHING
/// reverts: before any change we capture the original state into a backup file ON DISK
/// (so it survives the app restart that enter/exit performs), and revert restores from
/// that file exactly. Individual tweaks are toggled live from the server dashboard;
/// <see cref="DisableServerMode"/> reverts them all regardless of current toggle state.
/// Reuses <see cref="WindowsServiceManager"/>, <see cref="NetworkOptimizer"/> and
/// <see cref="RegistryHelper"/> — no duplicated logic.
/// </summary>
public sealed class ServerModeManager
{
    private const string NetThrottleKey =
        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    private const string TcpInterfacesKey =
        @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
    private static readonly Guid HighPerfScheme = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    // Services that are pointless on a headless game host and safe to disable.
    private static readonly string[] DebloatServices =
    {
        "Audiosrv", "AudioEndpointBuilder",                              // Windows Audio
        "Spooler",                                                       // Print Spooler
        "WSearch",                                                       // Windows Search
        "XblAuthManager", "XblGameSave", "XboxGipSvc", "XboxNetApiSvc"   // Xbox
    };

    private readonly ConfigService _config;
    private readonly WindowsServiceManager _services;
    private readonly NetworkOptimizer _network;
    private readonly Action _restartApp;
    private readonly string _backupPath;

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public ServerModeManager(ConfigService config, WindowsServiceManager services,
        NetworkOptimizer network, Action restartApp)
    {
        _config = config;
        _services = services;
        _network = network;
        _restartApp = restartApp;

        string dir = Path.GetDirectoryName(_config.ConfigFilePath) ?? AppContext.BaseDirectory;
        _backupPath = Path.Combine(dir, "server-backup.json");
    }

    // ============================================================ enter / exit

    /// <summary>Flips the flag and restarts; the tweaks are applied post-restart by
    /// <see cref="ApplyFromConfig"/> so the captured "originals" are the true originals.</summary>
    public void EnableServerMode()
    {
        _config.Config.ServerModeEnabled = true;
        _config.SaveNow();
        _restartApp();
    }

    /// <summary>Restores EVERY change from the on-disk backup, flips the flag, restarts.</summary>
    public void DisableServerMode()
    {
        ServerStateBackup? backup = LoadBackup();
        if (backup is not null)
        {
            RestoreServices(backup);
            if (backup.TcpApplied) ApplyTcp(false);
            if (backup.PowerApplied && Guid.TryParse(backup.OriginalPowerSchemeGuid, out Guid g))
                SetActiveScheme(g);
            if (backup.NetworkThrottlingApplied) RestoreNetworkThrottle(backup);
            DeleteBackup();
        }
        else
        {
            _network.RevertToDefault(); // no backup — fall back to the known default
        }

        _config.Config.ServerModeEnabled = false;
        _config.Config.ServerDebloatEnabled = false;
        _config.SaveNow();
        _restartApp();
    }

    /// <summary>Applies the currently-enabled tweaks on server-mode boot (idempotent).</summary>
    public void ApplyFromConfig()
    {
        if (_config.Config.ServerNetworkThrottleOff) SetNetworkThrottle(true);
        if (_config.Config.ServerTcpNoDelay) SetTcpNoDelay(true);
        if (_config.Config.ServerHighPerfPower) SetHighPerfPower(true);
        if (_config.Config.ServerDebloatEnabled) ApplyDebloat();
    }

    // ============================================================ live toggles

    public void SetNetworkThrottle(bool off)
    {
        ServerStateBackup backup = LoadBackup() ?? new ServerStateBackup();
        if (off)
        {
            if (!backup.NetworkThrottlingApplied)
            {
                backup.OriginalNetworkThrottlingIndex = RegistryHelper.GetDword(RegHive.HKLM, NetThrottleKey, "NetworkThrottlingIndex");
                backup.NetworkThrottlingApplied = true;
                SaveBackup(backup);
            }
            _network.DisableThrottling();
        }
        else
        {
            RestoreNetworkThrottle(backup);
            backup.NetworkThrottlingApplied = false;
            backup.OriginalNetworkThrottlingIndex = null;
            SaveBackup(backup);
        }
        _config.Config.ServerNetworkThrottleOff = off;
        _config.RequestSave();
    }

    public void SetTcpNoDelay(bool on)
    {
        ServerStateBackup backup = LoadBackup() ?? new ServerStateBackup();
        ApplyTcp(on);
        backup.TcpApplied = on;
        SaveBackup(backup);
        _config.Config.ServerTcpNoDelay = on;
        _config.RequestSave();
    }

    public void SetHighPerfPower(bool on)
    {
        ServerStateBackup backup = LoadBackup() ?? new ServerStateBackup();
        if (on)
        {
            if (!backup.PowerApplied)
            {
                backup.OriginalPowerSchemeGuid = GetActiveSchemeGuid()?.ToString();
                backup.PowerApplied = true;
                SaveBackup(backup);
            }
            SetActiveScheme(HighPerfScheme);
        }
        else
        {
            if (backup.PowerApplied && Guid.TryParse(backup.OriginalPowerSchemeGuid, out Guid g))
                SetActiveScheme(g);
            backup.PowerApplied = false;
            backup.OriginalPowerSchemeGuid = null;
            SaveBackup(backup);
        }
        _config.Config.ServerHighPerfPower = on;
        _config.RequestSave();
    }

    public void ApplyDebloat()
    {
        ServerStateBackup backup = LoadBackup() ?? new ServerStateBackup();
        foreach (string name in DebloatServices)
        {
            ServiceStartMode? mode = _services.GetStartMode(name);
            if (mode is null) continue; // not present on this machine
            if (!backup.Services.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                backup.Services.Add(new ServiceBackup
                {
                    Name = name,
                    StartMode = mode.Value.ToString(),
                    WasRunning = _services.IsRunning(name)
                });
            }
        }
        SaveBackup(backup);

        foreach (ServiceBackup s in backup.Services)
        {
            _services.Stop(s.Name);
            _services.SetStartMode(s.Name, ServiceStartMode.Disabled);
        }
        _config.Config.ServerDebloatEnabled = true;
        _config.RequestSave();
    }

    public void RevertDebloat()
    {
        ServerStateBackup? backup = LoadBackup();
        if (backup is not null)
        {
            RestoreServices(backup);
            backup.Services.Clear();
            SaveBackup(backup);
        }
        _config.Config.ServerDebloatEnabled = false;
        _config.RequestSave();
    }

    // ============================================================ helpers

    private void RestoreServices(ServerStateBackup backup)
    {
        foreach (ServiceBackup s in backup.Services)
        {
            if (Enum.TryParse(s.StartMode, out ServiceStartMode mode))
                _services.SetStartMode(s.Name, mode);
            if (s.WasRunning) _services.Start(s.Name);
        }
    }

    private void RestoreNetworkThrottle(ServerStateBackup backup)
    {
        if (backup.OriginalNetworkThrottlingIndex is int v)
            RegistryHelper.SetDword(RegHive.HKLM, NetThrottleKey, "NetworkThrottlingIndex", v);
        else
            RegistryHelper.DeleteValue(RegHive.HKLM, NetThrottleKey, "NetworkThrottlingIndex");
    }

    // TCP No-Delay on every NIC. Revert deletes the values (restores Windows default),
    // which is stateless and therefore safe across the restart.
    private static void ApplyTcp(bool enable)
    {
        try
        {
            using RegistryKey? root = Registry.LocalMachine.OpenSubKey(TcpInterfacesKey, writable: true);
            if (root is null) return;
            foreach (string sub in root.GetSubKeyNames())
            {
                try
                {
                    using RegistryKey? key = root.OpenSubKey(sub, writable: true);
                    if (key is null) continue;
                    if (enable)
                    {
                        key.SetValue("TcpAckFrequency", 1, RegistryValueKind.DWord);
                        key.SetValue("TCPNoDelay", 1, RegistryValueKind.DWord);
                    }
                    else
                    {
                        key.DeleteValue("TcpAckFrequency", throwOnMissingValue: false);
                        key.DeleteValue("TCPNoDelay", throwOnMissingValue: false);
                    }
                }
                catch { /* per-interface failure is non-fatal */ }
            }
        }
        catch { /* needs admin — non-fatal */ }
    }

    private static Guid? GetActiveSchemeGuid()
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out ptr) != 0 || ptr == IntPtr.Zero)
                return null;
            return Marshal.PtrToStructure<Guid>(ptr);
        }
        catch { return null; }
        finally { if (ptr != IntPtr.Zero) NativeMethods.LocalFree(ptr); }
    }

    private static void SetActiveScheme(Guid scheme)
    {
        try { Guid g = scheme; NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref g); }
        catch { /* non-fatal */ }
    }

    // ============================================================ persistence

    private void SaveBackup(ServerStateBackup backup)
    {
        try { File.WriteAllText(_backupPath, JsonSerializer.Serialize(backup, JsonOpts)); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[ServerMode] save backup: {ex.Message}"); }
    }

    private ServerStateBackup? LoadBackup()
    {
        try
        {
            if (!File.Exists(_backupPath)) return null;
            return JsonSerializer.Deserialize<ServerStateBackup>(File.ReadAllText(_backupPath));
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[ServerMode] load backup: {ex.Message}"); return null; }
    }

    private void DeleteBackup()
    {
        try { if (File.Exists(_backupPath)) File.Delete(_backupPath); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[ServerMode] delete backup: {ex.Message}"); }
    }
}
