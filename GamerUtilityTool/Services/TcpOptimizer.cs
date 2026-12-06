using System.Diagnostics;
using Microsoft.Win32;

namespace GamerUtilityTool.Services;

/// <summary>
/// Pro feature — kills Nagle's algorithm + delayed ACKs for the lowest ping by
/// setting <c>TcpAckFrequency=1</c> and <c>TCPNoDelay=1</c> on every TCP/IP
/// interface under HKLM\…\Tcpip\Parameters\Interfaces. The ORIGINAL value of each
/// (including "did not exist") is captured so revert restores standard behaviour
/// exactly — deleting values we created and restoring values we changed.
/// Needs admin; every registry op is try/caught.
/// </summary>
public sealed class TcpOptimizer
{
    private const string InterfacesPath =
        @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";

    // interfaceSubKey → original (TcpAckFrequency, TCPNoDelay); null = value absent.
    private readonly Dictionary<string, (object? ack, object? noDelay)> _originals = new();
    private bool _applied;

    public void Apply()
    {
        _originals.Clear();
        try
        {
            using RegistryKey? root = Registry.LocalMachine.OpenSubKey(InterfacesPath, writable: true);
            if (root is null) return;

            foreach (string sub in root.GetSubKeyNames())
            {
                try
                {
                    using RegistryKey? key = root.OpenSubKey(sub, writable: true);
                    if (key is null) continue;

                    _originals[sub] = (key.GetValue("TcpAckFrequency"), key.GetValue("TCPNoDelay"));
                    key.SetValue("TcpAckFrequency", 1, RegistryValueKind.DWord);
                    key.SetValue("TCPNoDelay", 1, RegistryValueKind.DWord);
                }
                catch (Exception ex) { Debug.WriteLine($"[Tcp] apply {sub} failed: {ex.Message}"); }
            }
            _applied = true;
        }
        catch (Exception ex) { Debug.WriteLine($"[Tcp] apply failed (admin?): {ex.Message}"); }
    }

    public void Revert()
    {
        if (!_applied) return;
        try
        {
            using RegistryKey? root = Registry.LocalMachine.OpenSubKey(InterfacesPath, writable: true);
            if (root is null) return;

            foreach (KeyValuePair<string, (object? ack, object? noDelay)> entry in _originals)
            {
                try
                {
                    using RegistryKey? key = root.OpenSubKey(entry.Key, writable: true);
                    if (key is null) continue;
                    RestoreValue(key, "TcpAckFrequency", entry.Value.ack);
                    RestoreValue(key, "TCPNoDelay", entry.Value.noDelay);
                }
                catch (Exception ex) { Debug.WriteLine($"[Tcp] revert {entry.Key} failed: {ex.Message}"); }
            }
        }
        catch (Exception ex) { Debug.WriteLine($"[Tcp] revert failed: {ex.Message}"); }
        finally { _originals.Clear(); _applied = false; }
    }

    private static void RestoreValue(RegistryKey key, string name, object? original)
    {
        if (original is null)
        {
            try { key.DeleteValue(name, throwOnMissingValue: false); } catch { /* ignore */ }
        }
        else
        {
            key.SetValue(name, original, RegistryValueKind.DWord);
        }
    }
}
