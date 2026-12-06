using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using GamerUtilityTool.Models;

namespace GamerUtilityTool.Services;

/// <summary>How much a finding matters. Sort order: Critical first.</summary>
public enum AdvisorSeverity { Ok = 0, Info = 1, Warning = 2, Critical = 3 }

/// <summary>One result row of the bottleneck scan.</summary>
public sealed record AdvisorFinding(AdvisorSeverity Severity, string Category, string Title, string Detail);

/// <summary>
/// The Performance Advisor — an HONEST bottleneck scanner. Registry tweaks harvest
/// single-digit percent; the checks here find the misconfigurations that cost users
/// 10-30% real performance and that no tweak can compensate: a 144 Hz panel running
/// at 60 Hz, RAM without XMP, single-channel memory, an HDD system disk, a stale GPU
/// driver. Everything is detection + advice only — nothing here changes the system.
/// Every check is individually try/caught so one broken WMI class never kills the scan.
/// </summary>
public static class PerformanceAdvisorService
{
    public static Task<IReadOnlyList<AdvisorFinding>> ScanAsync() => Task.Run<IReadOnlyList<AdvisorFinding>>(() =>
    {
        var findings = new List<AdvisorFinding>();
        Run(findings, CheckDisplayRefreshRate);
        Run(findings, CheckMemoryChannels);
        Run(findings, CheckMemorySpeed);
        Run(findings, CheckMemorySize);
        Run(findings, CheckDisks);
        Run(findings, CheckSystemDriveSpace);
        Run(findings, CheckGpuDriverAge);
        Run(findings, CheckHardwareGpuScheduling);
        Run(findings, CheckGameMode);
        Run(findings, CheckMemoryIntegrity);
        Run(findings, CheckUptime);
        return findings.OrderByDescending(f => (int)f.Severity).ToList();
    });

    private static void Run(List<AdvisorFinding> findings, Action<List<AdvisorFinding>> check)
    {
        try { check(findings); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[Advisor] check failed: {ex.Message}"); }
    }

    // ================================================================ display

    // The single most common free win: a high-refresh panel still running at 60 Hz.
    private static void CheckDisplayRefreshRate(List<AdvisorFinding> res)
    {
        var current = NewDevMode();
        if (!EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref current) || current.dmDisplayFrequency == 0)
            return;

        uint maxHz = current.dmDisplayFrequency;
        var probe = NewDevMode();
        for (int i = 0; EnumDisplaySettings(null, i, ref probe); i++)
        {
            if (probe.dmPelsWidth == current.dmPelsWidth &&
                probe.dmPelsHeight == current.dmPelsHeight &&
                probe.dmDisplayFrequency > maxHz)
                maxHz = probe.dmDisplayFrequency;
        }

        if (maxHz > current.dmDisplayFrequency + 1)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Critical, "Display",
                $"Monitor runs at {current.dmDisplayFrequency} Hz — it supports {maxHz} Hz",
                $"Your primary display is capable of {maxHz} Hz at its current resolution but Windows is set to " +
                $"{current.dmDisplayFrequency} Hz. That caps everything you see, no matter the FPS. " +
                "Fix: Settings → System → Display → Advanced display → choose the highest refresh rate."));
        }
        else
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Ok, "Display",
                $"Display running at its maximum {current.dmDisplayFrequency} Hz",
                "The primary monitor already uses the highest refresh rate it reports for this resolution."));
        }
    }

    // ================================================================ memory

    private static void CheckMemoryChannels(List<AdvisorFinding> res)
    {
        int sticks = 0;
        using (var s = new ManagementObjectSearcher("SELECT DeviceLocator FROM Win32_PhysicalMemory"))
            foreach (ManagementBaseObject _ in s.Get()) sticks++;

        if (sticks == 1)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Critical, "RAM",
                "Single-channel RAM — one memory stick installed",
                "One stick halves the memory bandwidth. A second identical stick (dual channel) gains " +
                "10-25% FPS in CPU-bound games — the biggest hardware win per euro. " +
                "No software tweak can compensate for this."));
        }
        else if (sticks >= 2)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Ok, "RAM",
                $"{sticks} memory sticks installed (multi-channel capable)",
                "Memory bandwidth is not artificially halved by a single-stick setup."));
        }
    }

    private static void CheckMemorySpeed(List<AdvisorFinding> res)
    {
        uint rated = 0, configured = 0;
        using (var s = new ManagementObjectSearcher("SELECT Speed, ConfiguredClockSpeed FROM Win32_PhysicalMemory"))
        {
            foreach (ManagementBaseObject mo in s.Get())
            {
                if (mo["Speed"] is uint sp && sp > rated) rated = sp;
                if (mo["ConfiguredClockSpeed"] is uint cc && cc > configured) configured = cc;
            }
        }
        if (rated == 0 || configured == 0) return; // WMI didn't report — no claim

        if (configured + 50 < rated) // small slack for rounding (e.g. 2933 vs 3000)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Warning, "RAM",
                $"RAM runs at {configured} MT/s but is rated for {rated} MT/s — XMP/EXPO is off",
                "Without the XMP (Intel) / EXPO (AMD) profile the memory falls back to its slow JEDEC default. " +
                "Enabling the profile in the BIOS/UEFI (usually one setting) is worth 5-15% in CPU-bound games. " +
                "Free performance you already paid for."));
        }
        else
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Ok, "RAM",
                $"RAM running at its rated {configured} MT/s",
                "The XMP/EXPO profile appears to be active."));
        }
    }

    private static void CheckMemorySize(List<AdvisorFinding> res)
    {
        var mem = Native.MEMORYSTATUSEX.Create();
        if (!Native.NativeMethods.GlobalMemoryStatusEx(ref mem)) return;
        double gb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);

        if (gb < 15.5)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Warning, "RAM",
                $"Only {gb:0} GB RAM installed",
                "16 GB is the healthy minimum for current titles; below that Windows swaps to disk mid-game " +
                "(hitches). The RAM cleaner softens the symptoms but cannot replace capacity."));
        }
    }

    // ================================================================ storage

    private static void CheckDisks(List<AdvisorFinding> res)
    {
        int ssd = 0, hdd = 0;
        var scope = new ManagementScope(@"\\.\root\microsoft\windows\storage");
        scope.Connect();
        using (var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT MediaType FROM MSFT_PhysicalDisk")))
        {
            foreach (ManagementBaseObject mo in s.Get())
            {
                switch (Convert.ToInt32(mo["MediaType"] ?? 0))
                {
                    case 3: hdd++; break;           // HDD
                    case 4: case 5: ssd++; break;   // SSD / SCM
                }
            }
        }

        if (ssd == 0 && hdd > 0)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Critical, "Storage",
                "No SSD detected — system runs from a hard disk",
                "An HDD is the single worst bottleneck a gaming PC can have today: minute-long loads, streaming " +
                "stutter, sluggish Windows. Any SATA/NVMe SSD transforms the machine."));
        }
        else if (ssd > 0 && hdd > 0)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Info, "Storage",
                "SSD + HDD mix detected",
                "Make sure Windows AND your games are installed on the SSD. A game on the HDD loads several " +
                "times slower and can stutter while streaming assets."));
        }
        else if (ssd > 0)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Ok, "Storage",
                "All fixed drives are SSDs",
                "No mechanical disk is holding loads or asset streaming back."));
        }
    }

    private static void CheckSystemDriveSpace(List<AdvisorFinding> res)
    {
        string root = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var d = new DriveInfo(root);
        if (!d.IsReady || d.TotalSize <= 0) return;
        double freePct = (double)d.TotalFreeSpace / d.TotalSize * 100.0;

        if (freePct < 15)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Warning, "Storage",
                $"System drive only {freePct:0}% free",
                "Below ~15% free space SSDs slow down and Windows lacks room for the pagefile and shader caches — " +
                "that shows up as stutter. Free up space or use the Cleanup tools."));
        }
    }

    // ================================================================ GPU

    private static void CheckGpuDriverAge(List<AdvisorFinding> res)
    {
        string name = ""; DateTime driverDate = DateTime.MinValue;
        using (var s = new ManagementObjectSearcher("SELECT Name, DriverDate, AdapterRAM FROM Win32_VideoController"))
        {
            long bestRam = -1;
            foreach (ManagementBaseObject mo in s.Get())
            {
                string n = mo["Name"] as string ?? "";
                if (n.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase)) continue;
                long ram = mo["AdapterRAM"] is uint r ? r : 0;
                if (ram < bestRam) continue; // prefer the adapter with the most VRAM (the real GPU)
                bestRam = ram;
                name = n;
                if (mo["DriverDate"] is string dd && dd.Length >= 8)
                {
                    try { driverDate = ManagementDateTimeConverter.ToDateTime(dd); } catch { }
                }
            }
        }
        if (name.Length == 0 || driverDate == DateTime.MinValue) return;

        double months = (DateTime.Now - driverDate).TotalDays / 30.4;
        if (months >= 6)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Warning, "GPU",
                $"GPU driver is ~{months:0} months old ({driverDate:yyyy-MM-dd})",
                $"Driver for \"{name}\" dates from {driverDate:MMMM yyyy}. New drivers regularly bring " +
                "double-digit gains in new titles plus DLSS/FSR fixes. Update via GeForce Experience / " +
                "AMD Adrenalin / Intel Arc Control."));
        }
        else
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Ok, "GPU",
                $"GPU driver is recent ({driverDate:yyyy-MM-dd})",
                $"\"{name}\" runs a driver younger than 6 months."));
        }
    }

    // ================================================================ Windows settings

    private static void CheckHardwareGpuScheduling(List<AdvisorFinding> res)
    {
        int? mode = RegistryHelper.GetDword(RegHive.HKLM,
            @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode");
        if (mode == 2)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Ok, "Windows",
                "Hardware-accelerated GPU scheduling is on",
                "The GPU manages its own scheduling — required for e.g. DLSS 3 Frame Generation."));
        }
        else
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Info, "Windows",
                "Hardware-accelerated GPU scheduling (HAGS) is off",
                "Can reduce latency on modern GPUs and is required for DLSS 3 Frame Generation. " +
                "Enable it in the Gaming tab (needs a reboot)."));
        }
    }

    private static void CheckGameMode(List<AdvisorFinding> res)
    {
        int? v = RegistryHelper.GetDword(RegHive.HKCU, @"SOFTWARE\Microsoft\GameBar", "AutoGameModeEnabled");
        if (v is 0)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Info, "Windows",
                "Windows Game Mode is disabled",
                "Game Mode stops Windows Update installs and background interruptions while you play. " +
                "Switch it on in the Gaming tab."));
        }
    }

    private static void CheckMemoryIntegrity(List<AdvisorFinding> res)
    {
        int? enabled = RegistryHelper.GetDword(RegHive.HKLM,
            @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled");
        if (enabled == 1)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Info, "Windows",
                "Memory Integrity (Core Isolation) is on — costs a few % in some games",
                "HVCI virtualises kernel checks and can cost roughly 3-8% in CPU-bound titles. BUT it is a real " +
                "security layer against driver exploits. This is YOUR trade-off to make in Windows Security → " +
                "Device security → Core isolation — this tool deliberately never changes security features."));
        }
    }

    private static void CheckUptime(List<AdvisorFinding> res)
    {
        double days = TimeSpan.FromMilliseconds(Environment.TickCount64).TotalDays;
        if (days >= 7)
        {
            res.Add(new AdvisorFinding(AdvisorSeverity.Info, "Windows",
                $"No reboot for {days:0} days",
                "Long sessions accumulate leaked handles, fragmented RAM and half-applied updates. " +
                "A real restart (not Fast Startup shutdown) resets all of it."));
        }
    }

    // ================================================================ interop

    private const int ENUM_CURRENT_SETTINGS = -1;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    private static DEVMODE NewDevMode() => new() { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2;
        public uint dmPanningWidth, dmPanningHeight;
    }
}
