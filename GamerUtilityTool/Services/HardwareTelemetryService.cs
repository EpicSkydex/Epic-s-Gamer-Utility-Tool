using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using GamerUtilityTool.Native;
using LibreHardwareMonitor.Hardware;

namespace GamerUtilityTool.Services;

/// <summary>
/// CPU/GPU/RAM telemetry via LibreHardwareMonitorLib (0.9.6+), polled on a
/// <see cref="DispatcherTimer"/>. FPS comes from <see cref="FramerateTelemetryMonitor"/>.
///
/// Driver note: WinRing0 is blocked by HVCI / Riot Vanguard, so we standardise on
/// the <b>PawnIO</b> driver (user-installed) which LHM 0.9.6 loads automatically.
/// <c>computer.Open()</c> is wrapped strictly: an <see cref="UnauthorizedAccessException"/>
/// (or a silent "opened but no sensors") is surfaced to the UI instead of showing 0.
///
/// Lifecycle: <c>Open()</c> runs ONCE; an <see cref="IVisitor"/> calls <c>Update()</c>
/// recursively on every hardware node + sub-hardware EVERY tick before reading.
/// </summary>
public sealed class HardwareTelemetryService : INotifyPropertyChanged, IDisposable
{
    private readonly Computer _computer;
    private readonly UpdateVisitor _visitor = new();
    private readonly FramerateTelemetryMonitor _fps = new();
    private DispatcherTimer? _timer;
    private volatile bool _opened;   // set on the worker thread once the driver is up
    private volatile bool _opening;  // an Open() is already in flight
    private string _lastOpenError = "";

    // True once we know the CPU node itself reports a temperature (almost every Intel /
    // AMD CPU). Then the motherboard / Super-I/O chip is never polled again: those reads
    // are slow port-I/O through the kernel driver (a known source of DPC-latency spikes
    // = micro-stutter in games on some boards) and we only ever needed them as a fallback.
    private volatile bool _cpuOnlyTemps;

    public bool IsAvailable { get; private set; }

    /// <summary>Informational only — FPS now filters by the foreground window.</summary>
    public int? TargetPid { get; set; }

    public HardwareTelemetryService()
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,        // REQUIRED for CPU temps
            IsGpuEnabled = true,
            // RAM comes from GlobalMemoryStatusEx (see ReadPhysicalMemory) — polling LHM's
            // memory node every tick was pure overhead.
            IsMemoryEnabled = false,
            IsMotherboardEnabled = true // fallback CPU temp only; skipped once not needed
        };
    }

    /// <summary>
    /// Opens the driver (OFF the UI thread — it can take seconds on first run) and then
    /// starts the per-second polling timer. Must be called on the UI thread so the
    /// continuation can create the <see cref="DispatcherTimer"/>.
    /// </summary>
    public void Start(int intervalMs)
    {
        _fps.Start(); // light — safe to (re)start immediately

        if (_opened) { StartTimer(intervalMs); return; }
        if (_opening) return; // an open is already in flight; its continuation starts the timer
        _opening = true;

        // Loading LHM mounts the kernel driver and scans every sensor — doing it on the
        // UI thread froze the dashboard ("not responding"). Open on a worker thread, then
        // start the timer back on the UI thread.
        var ui = TaskScheduler.FromCurrentSynchronizationContext();
        Task.Run(OpenComputer)
            .ContinueWith(_ => StartTimer(intervalMs), CancellationToken.None,
                TaskContinuationOptions.None, ui);
    }

    private void OpenComputer()
    {
        try
        {
            _computer.Open();
            UpdateAll();   // warm-up (first read is often still 0)
            UpdateAll();
            _cpuOnlyTemps = CpuNodeHasTemperature();
            _opened = true;
            IsAvailable = true;
            _lastOpenError = "";
        }
        catch (UnauthorizedAccessException uae)
        {
            IsAvailable = false;
            _lastOpenError = $"LHM access denied — run elevated / install PawnIO. ({uae.Message})";
            System.Diagnostics.Trace.WriteLine($"[HWTelemetry] Open UnauthorizedAccess: {uae.Message}");
        }
        catch (Exception ex)
        {
            IsAvailable = false;
            _lastOpenError = "LHM Driver Blocked by OS/AC";
            System.Diagnostics.Trace.WriteLine($"[HWTelemetry] Open failed: {ex.Message}");
        }
        finally { _opening = false; }
    }

    private void StartTimer(int intervalMs)
    {
        // Status is a notify property — set it here on the UI thread, never on the worker.
        HardwareStatus = !_opened
            ? (string.IsNullOrEmpty(_lastOpenError) ? "LHM Driver Blocked by OS/AC" : _lastOpenError)
            : AnyCpuTemperaturePresent() ? "" : "LHM Driver Blocked by OS/AC (install PawnIO / disable Core Isolation)";

        // Poll even if the driver failed to open: RAM comes from GlobalMemoryStatusEx
        // (driver-independent), so the dashboard stays useful either way.
        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background);
            _timer.Tick += (_, _) => Poll();
        }
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(250, intervalMs));
        _timer.Start();
        Poll();
    }

    public void Stop()
    {
        _timer?.Stop();
        _fps.Stop();
    }

    private volatile bool _pollBusy;

    /// <summary>
    /// Timer tick. The LibreHardwareMonitor <c>Update()</c> can take tens of milliseconds
    /// (SMBus / Super-I/O sensor reads), and doing it on the UI thread janked the OSD and the
    /// RAM-clean popup every second and could add perceptible input lag. So the heavy read now
    /// runs on a worker thread and only the resulting values are marshalled back to the UI. A
    /// guard skips this tick if the previous read hasn't finished yet.
    /// </summary>
    private void Poll()
    {
        if (_pollBusy) return;
        _pollBusy = true;

        Task.Run(() =>
        {
            try
            {
                UpdateAll(); // recursive Update() on every node — the expensive part

                float cpuLoad = ReadSensor(HardwareType.Cpu, SensorType.Load, "CPU Total");
                float cpuTemp = ReadCpuTemperature();
                float gpuLoad = ReadGpuSensor(SensorType.Load, "GPU Core");
                float gpuTemp = ReadGpuSensor(SensorType.Temperature, "GPU Core");
                (float ramUsedGb, float ramLoad) = ReadPhysicalMemory();

                int fps = _fps.CurrentFps;
                string fpsText = fps > 0 ? fps.ToString() : "--";
                string fpsErr = string.IsNullOrEmpty(_fps.LastError) ? "" : $"FPS unavailable: {_fps.LastError}";

                void Apply()
                {
                    CpuLoad = cpuLoad; CpuTemp = cpuTemp;
                    GpuLoad = gpuLoad; GpuTemp = gpuTemp;
                    RamUsedGb = ramUsedGb; RamLoad = ramLoad;
                    Fps = fps; FpsText = fpsText; FpsErrorMessage = fpsErr;
                }

                var ui = System.Windows.Application.Current?.Dispatcher;
                if (ui is null || ui.CheckAccess()) Apply();
                else ui.BeginInvoke(Apply);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[HWTelemetry] Poll error: {ex.Message}");
            }
            finally { _pollBusy = false; }
        });
    }

    private void UpdateAll()
    {
        foreach (IHardware hw in _computer.Hardware)
        {
            if (_cpuOnlyTemps && hw.HardwareType == HardwareType.Motherboard) continue;
            hw.Accept(_visitor); // visitor recurses sub-hardware + calls Update()
        }
    }

    private bool CpuNodeHasTemperature()
    {
        foreach (IHardware hw in FlattenHardware(_computer.Hardware))
        {
            if (hw.HardwareType != HardwareType.Cpu) continue;
            foreach (ISensor s in hw.Sensors)
                if (s.SensorType == SensorType.Temperature && s.Value is > 0) return true;
        }
        return false;
    }

    // ------------------------------------------------- physical RAM

    // Physical RAM via GlobalMemoryStatusEx — driver-independent and always
    // consistent with Task Manager. We deliberately DON'T use LHM's Memory node
    // here: its "Memory Used" Data sensor is name-matched by Contains(), which also
    // matches "Virtual Memory Used" (the commit charge). That can exceed installed
    // RAM (e.g. 34.8 GB on a 32 GB box) and never lines up with the physical load %.
    private static (float usedGb, float load) ReadPhysicalMemory()
    {
        var mem = MEMORYSTATUSEX.Create();
        if (!NativeMethods.GlobalMemoryStatusEx(ref mem)) return (0, 0);

        ulong usedBytes = mem.ullTotalPhys - mem.ullAvailPhys;
        return ((float)(usedBytes / (1024.0 * 1024.0 * 1024.0)), mem.dwMemoryLoad); // physical only — matches Windows
    }

    // ------------------------------------------------- CPU temperature

    // "CPU Package" first — that's the Intel package sensor (and many AMD boards) —
    // then the AMD Ryzen die sensors, then generic catch-alls.
    private static readonly string[] CpuTempTokens =
    {
        "CPU Package", "Core (Tctl/Tdie)", "Core (Tdie)", "Tctl", "Tdie",
        "CCDs Average", "Core Max", "Core Average", "CCD1 (Tdie)", "CCD2 (Tdie)",
        "Package", "CPU Socket", "CPU", "Core"
    };

    private float ReadCpuTemperature()
    {
        // When the board isn't polled any more its sensor values are stale — read the CPU only.
        var flat = FlattenHardware(_computer.Hardware)
            .Where(hw => !_cpuOnlyTemps || hw.HardwareType == HardwareType.Cpu)
            .ToList();

        foreach (string token in CpuTempTokens)
        {
            foreach (IHardware hw in flat)
            {
                if (hw.HardwareType is not (HardwareType.Cpu or HardwareType.Motherboard or HardwareType.SuperIO))
                    continue;
                foreach (ISensor s in hw.Sensors)
                {
                    if (s.SensorType == SensorType.Temperature &&
                        s.Value is { } v && v > 0 &&
                        s.Name.Contains(token, StringComparison.OrdinalIgnoreCase))
                        return v;
                }
            }
        }

        // Fallback: hottest temperature on the CPU / Super-I/O / Motherboard nodes
        // (covers boards whose only CPU reading is an unnamed socket sensor).
        float max = 0;
        foreach (IHardware hw in flat)
        {
            if (hw.HardwareType is not (HardwareType.Cpu or HardwareType.SuperIO or HardwareType.Motherboard)) continue;
            foreach (ISensor s in hw.Sensors)
                if (s.SensorType == SensorType.Temperature && s.Value is { } v && v > max) max = v;
        }
        return max;
    }

    private bool AnyCpuTemperaturePresent()
    {
        foreach (IHardware hw in FlattenHardware(_computer.Hardware))
        {
            if (hw.HardwareType is not (HardwareType.Cpu or HardwareType.Motherboard or HardwareType.SuperIO))
                continue;
            foreach (ISensor s in hw.Sensors)
                if (s.SensorType == SensorType.Temperature && s.Value is > 0) return true;
        }
        return false;
    }

    /// <summary>Recursively flattens Computer → Hardware → SubHardware → …</summary>
    private static IEnumerable<IHardware> FlattenHardware(IEnumerable<IHardware> hardware)
    {
        foreach (IHardware hw in hardware)
        {
            yield return hw;
            foreach (IHardware sub in FlattenHardware(hw.SubHardware))
                yield return sub;
        }
    }

    // ------------------------------------------------- GPU / RAM / generic

    private float ReadGpuSensor(SensorType type, string name)
    {
        foreach (var gpuType in new[] { HardwareType.GpuNvidia, HardwareType.GpuAmd, HardwareType.GpuIntel })
        {
            float v = ReadSensor(gpuType, type, name);
            if (v > 0) return v;
        }
        return 0;
    }

    private float ReadSensor(HardwareType hwType, SensorType sensorType, string nameContains)
    {
        foreach (IHardware hw in _computer.Hardware)
        {
            if (hw.HardwareType != hwType) continue;
            float? hit = FindSensor(hw, sensorType, nameContains);
            if (hit is { } v) return v;
        }
        return 0;
    }

    private static float? FindSensor(IHardware hw, SensorType sensorType, string nameContains)
    {
        foreach (ISensor s in hw.Sensors)
        {
            if (s.SensorType == sensorType &&
                s.Name.Contains(nameContains, StringComparison.OrdinalIgnoreCase) &&
                s.Value.HasValue)
                return s.Value.Value;
        }
        foreach (IHardware sub in hw.SubHardware)
        {
            float? v = FindSensor(sub, sensorType, nameContains);
            if (v is not null) return v;
        }
        return null;
    }

    // --------------------------------------------------- bound properties

    private float _cpuTemp, _cpuLoad, _gpuTemp, _gpuLoad, _ramLoad, _ramUsedGb;
    private int _fpsValue;
    private string _fpsText = "--";
    private string _hardwareStatus = "";
    private string _fpsErrorMessage = "";

    public float CpuTemp { get => _cpuTemp; private set => Set(ref _cpuTemp, value); }
    public float CpuLoad { get => _cpuLoad; private set => Set(ref _cpuLoad, value); }
    public float GpuTemp { get => _gpuTemp; private set => Set(ref _gpuTemp, value); }
    public float GpuLoad { get => _gpuLoad; private set => Set(ref _gpuLoad, value); }
    public float RamLoad { get => _ramLoad; private set => Set(ref _ramLoad, value); }
    public float RamUsedGb { get => _ramUsedGb; private set => Set(ref _ramUsedGb, value); }
    public int Fps { get => _fpsValue; private set => Set(ref _fpsValue, value); }
    public string FpsText { get => _fpsText; private set => Set(ref _fpsText, value); }

    /// <summary>Sensor status surfaced to the UI (empty when healthy).</summary>
    public string HardwareStatus { get => _hardwareStatus; private set => Set(ref _hardwareStatus, value); }

    /// <summary>Exact reason FPS is unavailable (empty when healthy).</summary>
    public string FpsErrorMessage { get => _fpsErrorMessage; private set => Set(ref _fpsErrorMessage, value); }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }

    public void Dispose()
    {
        _timer?.Stop();
        _fps.Dispose();
        if (_opened) { try { _computer.Close(); } catch { /* best-effort */ } }
    }

    /// <summary>IVisitor that calls Update() on each hardware node and its sub-hardware.</summary>
    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer computer) => computer.Traverse(this);
        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (IHardware sub in hardware.SubHardware) sub.Accept(this);
        }
        public void VisitSensor(ISensor sensor) { }
        public void VisitParameter(IParameter parameter) { }
    }
}
