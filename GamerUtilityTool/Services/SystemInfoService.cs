using System.ComponentModel;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Windows;
using GamerUtilityTool.Native;
using Microsoft.Win32;

namespace GamerUtilityTool.Services;

/// <summary>
/// One-stop source for the dashboard's "System" card and drive list. The cheap facts
/// (OS, CPU, RAM) load synchronously in the constructor; the EXPENSIVE GPU lookup
/// (a WMI Win32_VideoController query that can stall 1-3 s) is pushed onto a worker
/// thread so opening the dashboard never blocks on it — <see cref="GpuName"/> raises
/// <see cref="PropertyChanged"/> when it resolves.
///
/// Standalone by design: it never touches <see cref="HardwareTelemetryService"/> or
/// the optimization services, so it can't disturb the FPS/OSD path.
/// </summary>
public sealed class SystemInfoService : INotifyPropertyChanged
{
    public string OsName { get; private set; } = "Windows";
    public string OsBuild { get; private set; } = "";
    public string CpuName { get; private set; } = "Unknown CPU";
    public double TotalRamGb { get; private set; }

    private string _gpuName = "Detecting GPU...";
    public string GpuName
    {
        get => _gpuName;
        private set
        {
            if (_gpuName == value) return;
            _gpuName = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(GpuName)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public SystemInfoService()
    {
        LoadFast();
        _ = Task.Run(LoadGpuAsync); // never block the caller on WMI
    }

    private void LoadFast()
    {
        try
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string product = k?.GetValue("ProductName") as string ?? "Windows";
            string display = k?.GetValue("DisplayVersion") as string ?? "";
            string build = k?.GetValue("CurrentBuild") as string ?? "";

            // ProductName still says "Windows 10" on 11 — fix it up via the build number.
            if (int.TryParse(build, out int b) && b >= 22000)
                product = product.Replace("Windows 10", "Windows 11");

            OsName = product.Trim();
            OsBuild = $"Build {build}" + (display.Length > 0 ? $" - {display}" : "");
        }
        catch { /* registry locked down — keep defaults */ }

        try
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey(
                @"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            CpuName = (k?.GetValue("ProcessorNameString") as string)?.Trim() ?? CpuName;
        }
        catch { /* ignore */ }

        var mem = MEMORYSTATUSEX.Create();
        if (NativeMethods.GlobalMemoryStatusEx(ref mem))
            TotalRamGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
    }

    private void LoadGpuAsync()
    {
        string name = "Unknown GPU";
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            foreach (ManagementBaseObject mo in searcher.Get())
            {
                if (mo["Name"] is string n && !string.IsNullOrWhiteSpace(n))
                {
                    name = n.Trim();
                    break; // first active adapter is good enough for the card
                }
            }
        }
        catch { /* WMI unavailable — leave "Unknown GPU" */ }

        // Marshal the property change back to the UI thread for safe binding updates.
        Application.Current?.Dispatcher.Invoke(() => GpuName = name);
    }

    /// <summary>Time since the last boot.</summary>
    public TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    public string UptimeText
    {
        get
        {
            TimeSpan u = Uptime;
            return u.TotalDays >= 1
                ? $"{(int)u.TotalDays}d {u.Hours}h"
                : $"{u.Hours}h {u.Minutes}m";
        }
    }

    private static readonly Guid HighPerf = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    /// <summary>Friendly name of the active Windows power scheme.</summary>
    public string GetActivePowerPlan()
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out ptr) != 0 || ptr == IntPtr.Zero)
                return "Unknown";

            Guid g = Marshal.PtrToStructure<Guid>(ptr);
            if (g == HighPerf) return "High performance";
            if (g == Balanced) return "Balanced";
            if (g == PowerSaver) return "Power saver";
            if (g == Ultimate) return "Ultimate performance";
            return "Custom";
        }
        catch { return "Unknown"; }
        finally
        {
            if (ptr != IntPtr.Zero) NativeMethods.LocalFree(ptr);
        }
    }

    /// <summary>Usage snapshot for every ready, fixed volume.</summary>
    public IReadOnlyList<DriveUsage> GetDrives()
    {
        var list = new List<DriveUsage>();
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                double total = d.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double free = d.TotalFreeSpace / (1024.0 * 1024.0 * 1024.0);
                double used = total - free;
                list.Add(new DriveUsage
                {
                    Letter = d.Name.TrimEnd('\\'),
                    Format = string.IsNullOrWhiteSpace(d.DriveFormat) ? "-" : d.DriveFormat,
                    UsedGb = used,
                    TotalGb = total,
                    Percent = total > 0 ? used / total * 100.0 : 0,
                });
            }
            catch { /* skip a volume that vanished mid-enumeration */ }
        }
        return list;
    }
}

/// <summary>Immutable per-drive usage row for the dashboard's "Drives" card.</summary>
public sealed class DriveUsage
{
    public string Letter { get; init; } = "";
    public string Format { get; init; } = "";
    public double UsedGb { get; init; }
    public double TotalGb { get; init; }
    public double Percent { get; init; }

    public string UsageText => $"{UsedGb:0.0} GB / {TotalGb:0.0} GB ({Percent:0}%)";
}
