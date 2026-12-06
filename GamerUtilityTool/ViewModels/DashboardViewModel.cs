using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>
/// The live Dashboard page — CPU/Memory/Disk rings, a System info card, quick actions
/// and a per-drive usage list. Reads the existing <see cref="HardwareTelemetryService"/>
/// (same source as the OSD) plus <see cref="SystemInfoService"/>.
///
/// Performance contract: the constructor is cheap. The 1 s timer and the (possibly
/// slow) first hardware poll only run between <see cref="Activate"/> and
/// <see cref="Deactivate"/>, which the shell calls on window show/hide — so a CLOSED
/// dashboard costs the system nothing.
/// </summary>
public sealed class DashboardViewModel : ViewModelBase, IDisposable
{
    private readonly HardwareTelemetryService _hw;
    private readonly SystemInfoService _sys;
    private readonly MainViewModel _main;
    private readonly Action<PageKind> _navigate;
    private readonly Func<bool> _isOsdActive;
    private readonly DispatcherTimer _timer;
    private bool _active;
    private int _tick;

    public DashboardViewModel(
        HardwareTelemetryService hardware,
        SystemInfoService sysInfo,
        MainViewModel main,
        Action onCleanRam,
        Action<PageKind> navigate,
        Func<bool> isOsdActive)
    {
        _hw = hardware;
        _sys = sysInfo;
        _main = main;
        _navigate = navigate;
        _isOsdActive = isOsdActive;

        // Mirror the live game-optimization state for the dashboard banner.
        _main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsOptimizing)) OnPropertyChanged(nameof(IsOptimizing));
            else if (e.PropertyName == nameof(MainViewModel.StatusText)) OnPropertyChanged(nameof(OptimizeStatus));
        };

        CleanRamCommand = new RelayCommand(onCleanRam);
        FpsTweaksCommand = new RelayCommand(() => _navigate(PageKind.Fps));
        LatencyCommand = new RelayCommand(() => _navigate(PageKind.Latency));
        BenchmarkCommand = new RelayCommand(() => _navigate(PageKind.Benchmark));

        OsName = _sys.OsName;
        OsBuild = _sys.OsBuild;
        CpuName = _sys.CpuName;
        _gpuName = _sys.GpuName;
        _sys.PropertyChanged += OnSysInfoChanged; // GPU name resolves asynchronously

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Pull();
    }

    // ----------------------------------------------------- activation
    /// <summary>Starts live polling. Heavy work is deferred so the window paints first.</summary>
    public void Activate()
    {
        if (_active) return;
        _active = true;

        RefreshDrives();  // cheap (DriveInfo)
        _hw.Start(1000);  // non-blocking — opens the LHM driver off the UI thread
        Pull();           // immediate first read; live values fill in once the driver is up
        _timer.Start();
    }

    /// <summary>Stops all polling. Releases telemetry unless the OSD still needs it.</summary>
    public void Deactivate()
    {
        if (!_active) return;
        _active = false;

        _timer.Stop();
        if (!_isOsdActive()) _hw.Stop(); // a closed dashboard must not keep the PC busy
    }

    private void OnSysInfoChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemInfoService.GpuName)) GpuName = _sys.GpuName;
    }

    // ----------------------------------------------------- game optimization banner
    /// <summary>True while a game is detected and being optimized.</summary>
    public bool IsOptimizing => _main.IsOptimizing;
    /// <summary>e.g. "OPTIMIZING · cs2" — shown big on the dashboard while gaming.</summary>
    public string OptimizeStatus => _main.StatusText;

    // ----------------------------------------------------- live rings
    private float _cpuLoad, _cpuTemp, _memLoad, _gpuLoad, _gpuTemp, _diskLoad;
    public float CpuLoad { get => _cpuLoad; private set => SetProperty(ref _cpuLoad, value); }
    public float CpuTemp { get => _cpuTemp; private set => SetProperty(ref _cpuTemp, value); }
    public float MemLoad { get => _memLoad; private set => SetProperty(ref _memLoad, value); }
    public float GpuLoad { get => _gpuLoad; private set => SetProperty(ref _gpuLoad, value); }
    public float GpuTemp { get => _gpuTemp; private set => SetProperty(ref _gpuTemp, value); }
    public float DiskLoad { get => _diskLoad; private set => SetProperty(ref _diskLoad, value); }

    private string _memText = "-";
    public string MemText { get => _memText; private set => SetProperty(ref _memText, value); }

    private string _cpuTempText = "-";
    public string CpuTempText { get => _cpuTempText; private set => SetProperty(ref _cpuTempText, value); }

    private string _uptimeText = "-";
    public string UptimeText { get => _uptimeText; private set => SetProperty(ref _uptimeText, value); }

    private string _powerPlan = "-";
    public string PowerPlan { get => _powerPlan; private set => SetProperty(ref _powerPlan, value); }

    private string _diskLabel = "C:";
    public string DiskLabel { get => _diskLabel; private set => SetProperty(ref _diskLabel, value); }

    // ----------------------------------------------------- system card
    public string OsName { get; }
    public string OsBuild { get; }
    public string CpuName { get; }

    private string _gpuName;
    public string GpuName { get => _gpuName; private set => SetProperty(ref _gpuName, value); }

    public string RamTotalText => $"{_sys.TotalRamGb:0.0} GB";

    // ----------------------------------------------------- drives
    public ObservableCollection<DriveUsage> Drives { get; } = new();

    // ----------------------------------------------------- quick actions
    public ICommand CleanRamCommand { get; }
    public ICommand FpsTweaksCommand { get; }
    public ICommand LatencyCommand { get; }
    public ICommand BenchmarkCommand { get; }

    private void Pull()
    {
        CpuLoad = _hw.CpuLoad;
        CpuTemp = _hw.CpuTemp;
        MemLoad = _hw.RamLoad;
        GpuLoad = _hw.GpuLoad;
        GpuTemp = _hw.GpuTemp;

        MemText = $"{_hw.RamUsedGb:0.0} / {_sys.TotalRamGb:0.0} GB";
        CpuTempText = _hw.CpuTemp > 0 ? $"{_hw.CpuTemp:0}°C" : "-";
        UptimeText = _sys.UptimeText;

        if (_tick % 5 == 0) PowerPlan = _sys.GetActivePowerPlan(); // changes rarely
        if (_tick % 10 == 0) RefreshDrives();                      // disk usage drifts slowly
        _tick++;
    }

    private void RefreshDrives()
    {
        IReadOnlyList<DriveUsage> drives = _sys.GetDrives();
        Drives.Clear();
        foreach (DriveUsage d in drives) Drives.Add(d);

        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";
        DriveUsage? system = drives.FirstOrDefault(d =>
            string.Equals(d.Letter, sysRoot, StringComparison.OrdinalIgnoreCase)) ?? drives.FirstOrDefault();
        if (system is not null)
        {
            DiskLoad = (float)system.Percent;
            DiskLabel = system.Letter;
        }
    }

    public void Dispose()
    {
        _sys.PropertyChanged -= OnSysInfoChanged;
        Deactivate();
    }
}
