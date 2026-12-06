using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GamerUtilityTool.Models;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>
/// The Mouse page — an in-app rebuild of Raw Accel's curve editor, themed with the
/// dashboard accent. It owns the advanced acceleration parameters (persisted to config),
/// drives the signed Raw Accel kernel driver (install / apply / reset), and renders the
/// live Sensitivity / Velocity / Gain charts. The plain "Set raw mouse input" (disable
/// Enhance Pointer Precision) toggle is surfaced via <see cref="M"/> (the shared
/// MainViewModel) so its existing in-game logic is reused unchanged.
/// </summary>
public sealed class MouseViewModel : ViewModelBase
{
    private readonly ConfigService _config;
    private readonly RawAccelDriverService _driver = new();
    private AppConfig Cfg => _config.Config;

    /// <summary>Shared main VM — exposes the moved "raw mouse input" (EPP) toggle.</summary>
    public MainViewModel M { get; }

    public MouseViewModel(MainViewModel main, ConfigService config)
    {
        M = main;
        _config = config;

        InstallDriverCommand = new RelayCommand(() => _ = InstallAsync(), () => !IsBusy);
        UninstallDriverCommand = new RelayCommand(() => _ = UninstallAsync(), () => !IsBusy);
        ApplyCommand = new RelayCommand(ApplyToDriver, () => !IsBusy);
        ResetCommand = new RelayCommand(ResetCurve, () => !IsBusy);

        RefreshDriverStatus();
        RecomputeCharts();
    }

    // ============================================================ master + modes

    public bool AccelEnabled
    {
        get => Cfg.MouseAccelEnabled;
        set { if (Cfg.MouseAccelEnabled == value) return; Cfg.MouseAccelEnabled = value; OnPropertyChanged(); Save(); AutoApply(); }
    }

    public IReadOnlyList<string> Modes { get; } = new[] { "Off", "Linear", "Classic" };

    public string Mode
    {
        get => Cfg.MouseAccelMode;
        set
        {
            if (Cfg.MouseAccelMode == value || value is null) return;
            Cfg.MouseAccelMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsClassic));
            SaveAndPreview();
        }
    }

    /// <summary>True in Classic mode, which exposes the exponent field (Linear locks it to 2).</summary>
    public bool IsClassic => string.Equals(Cfg.MouseAccelMode, "Classic", StringComparison.OrdinalIgnoreCase);

    // ============================================================ parameters

    public double SensMultiplier { get => Cfg.MouseSensMultiplier; set { Cfg.MouseSensMultiplier = value; OnPropertyChanged(); SaveAndPreview(); } }
    public double YxRatio { get => Cfg.MouseYxRatio; set { Cfg.MouseYxRatio = value; OnPropertyChanged(); SaveAndPreview(); } }
    public double Rotation { get => Cfg.MouseRotation; set { Cfg.MouseRotation = value; OnPropertyChanged(); SaveAndPreview(); } }
    public bool Gain { get => Cfg.MouseGain; set { Cfg.MouseGain = value; OnPropertyChanged(); SaveAndPreview(); } }
    public double Acceleration { get => Cfg.MouseAcceleration; set { Cfg.MouseAcceleration = value; OnPropertyChanged(); SaveAndPreview(); } }
    public double Exponent { get => Cfg.MouseExponent; set { Cfg.MouseExponent = value; OnPropertyChanged(); SaveAndPreview(); } }
    public double CapOutput { get => Cfg.MouseCapOutput; set { Cfg.MouseCapOutput = value; OnPropertyChanged(); SaveAndPreview(); } }
    public double InputOffset { get => Cfg.MouseInputOffset; set { Cfg.MouseInputOffset = value; OnPropertyChanged(); SaveAndPreview(); } }

    public double DomainX { get => Cfg.MouseDomainX; set { Cfg.MouseDomainX = value; OnPropertyChanged(); SaveAndPreview(); } }
    public double DomainY { get => Cfg.MouseDomainY; set { Cfg.MouseDomainY = value; OnPropertyChanged(); SaveAndPreview(); } }
    public double RangeX { get => Cfg.MouseRangeX; set { Cfg.MouseRangeX = value; OnPropertyChanged(); SaveAndPreview(); } }
    public double RangeY { get => Cfg.MouseRangeY; set { Cfg.MouseRangeY = value; OnPropertyChanged(); SaveAndPreview(); } }
    public double LpNorm { get => Cfg.MouseLpNorm; set { Cfg.MouseLpNorm = value; OnPropertyChanged(); SaveAndPreview(); } }
    public bool Whole { get => Cfg.MouseWhole; set { Cfg.MouseWhole = value; OnPropertyChanged(); SaveAndPreview(); } }

    // ============================================================ driver

    private string _driverStatusText = "Checking...";
    public string DriverStatusText { get => _driverStatusText; private set => SetProperty(ref _driverStatusText, value); }

    private Brush _driverStatusBrush = Brushes.Gray;
    public Brush DriverStatusBrush { get => _driverStatusBrush; private set => SetProperty(ref _driverStatusBrush, value); }

    private bool _driverActive;
    public bool DriverActive { get => _driverActive; private set { if (SetProperty(ref _driverActive, value)) OnPropertyChanged(nameof(DriverInstalled)); } }

    private bool _driverInstalled;
    public bool DriverInstalled
    {
        get => _driverInstalled;
        private set { if (SetProperty(ref _driverInstalled, value)) OnPropertyChanged(nameof(DriverNotInstalled)); }
    }

    /// <summary>Convenience inverse for the "Install driver" button visibility.</summary>
    public bool DriverNotInstalled => !_driverInstalled;

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }

    private void RefreshDriverStatus()
    {
        DriverStatus s = _driver.GetStatus();
        DriverInstalled = s != DriverStatus.NotInstalled;
        DriverActive = s == DriverStatus.Active;
        (DriverStatusText, DriverStatusBrush) = s switch
        {
            DriverStatus.Active => ("Driver active — curves apply live", Frozen(0x22, 0xC5, 0x5E)),
            DriverStatus.InstalledPendingReboot => ("Installed — restart your PC to activate", Frozen(0xF5, 0x9E, 0x0B)),
            _ => ("Driver not installed", Frozen(0xA1, 0xA1, 0xAA)),
        };
    }

    private async Task InstallAsync()
    {
        IsBusy = true;
        try
        {
            string? err = await Task.Run(() => _driver.Install());
            if (err is not null)
                MessageBox.Show($"Driver install failed:\n\n{err}", "Mouse", MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshDriverStatus();
        }
        finally { IsBusy = false; }
    }

    private async Task UninstallAsync()
    {
        IsBusy = true;
        try
        {
            string? err = await Task.Run(() => _driver.Uninstall());
            if (err is not null)
                MessageBox.Show($"Driver removal failed:\n\n{err}", "Mouse", MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshDriverStatus();
        }
        finally { IsBusy = false; }
    }

    // The driver deliberately sleeps ~1 s inside every write (its WriteDelay), so ALL
    // driver writes run off the UI thread and are never fired on each keystroke — only
    // on the explicit Apply button / the master toggle, exactly like Raw Accel itself.
    private async void ApplyToDriver()
    {
        IsBusy = true;
        try
        {
            string? err = await Task.Run(() => AccelEnabled ? RawAccelInterop.Apply(Cfg) : RawAccelInterop.Reset());
            if (err is not null)
                MessageBox.Show($"Couldn't apply the curve:\n\n{err}", "Mouse", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally { IsBusy = false; }
    }

    private async void ResetCurve()
    {
        IsBusy = true;
        try { await Task.Run(() => RawAccelInterop.Reset()); }
        finally { IsBusy = false; }
    }

    /// <summary>Applies once when the master switch flips (off-thread; only if the driver is live).</summary>
    private void AutoApply()
    {
        if (!DriverActive) return;
        bool enable = AccelEnabled;
        _ = Task.Run(() => { if (enable) RawAccelInterop.Apply(Cfg); else RawAccelInterop.Reset(); });
    }

    // ============================================================ charts

    private PointCollection _sensPoints = new(), _velPoints = new(), _gainPoints = new();
    public PointCollection SensPoints { get => _sensPoints; private set => SetProperty(ref _sensPoints, value); }
    public PointCollection VelPoints { get => _velPoints; private set => SetProperty(ref _velPoints, value); }
    public PointCollection GainPoints { get => _gainPoints; private set => SetProperty(ref _gainPoints, value); }

    private string _sensRange = "", _velRange = "", _gainRange = "";
    public string SensRange { get => _sensRange; private set => SetProperty(ref _sensRange, value); }
    public string VelRange { get => _velRange; private set => SetProperty(ref _velRange, value); }
    public string GainRange { get => _gainRange; private set => SetProperty(ref _gainRange, value); }

    // Logical chart canvas size (drawn inside a Viewbox, so it scales to the panel).
    public const double ChartW = 300, ChartH = 140;
    private const double MaxInput = 30;

    private void RecomputeCharts()
    {
        var (sens, vel, gain) = MouseAccelMath.SampleCharts(Cfg, MaxInput);
        SensPoints = MapChart(sens, out double sMin, out double sMax); SensRange = $"{sMin:0.00} – {sMax:0.00}";
        VelPoints = MapChart(vel, out double vMin, out double vMax); VelRange = $"{vMin:0} – {vMax:0}";
        GainPoints = MapChart(gain, out double gMin, out double gMax); GainRange = $"{gMin:0.00} – {gMax:0.00}";
    }

    private static PointCollection MapChart(List<MouseAccelMath.Sample> data, out double yMin, out double yMax)
    {
        yMin = double.MaxValue; yMax = double.MinValue;
        foreach (var s in data) { if (s.Y < yMin) yMin = s.Y; if (s.Y > yMax) yMax = s.Y; }
        if (yMax - yMin < 1e-6) { yMax = yMin + 1; }        // avoid a flat divide-by-zero
        double pad = (yMax - yMin) * 0.08;
        double lo = yMin - pad, hi = yMax + pad;

        var pts = new PointCollection(data.Count);
        foreach (var s in data)
        {
            double px = s.X / MaxInput * ChartW;
            double py = ChartH - (s.Y - lo) / (hi - lo) * ChartH;
            pts.Add(new Point(px, py));
        }
        pts.Freeze();
        return pts;
    }

    // ============================================================ commands + plumbing

    public ICommand InstallDriverCommand { get; }
    public ICommand UninstallDriverCommand { get; }
    public ICommand ApplyCommand { get; }
    public ICommand ResetCommand { get; }

    private void Save() => _config.RequestSave();

    private void SaveAndPreview()
    {
        _config.RequestSave();
        RecomputeCharts(); // live chart update as sliders/fields change
        AutoApply();       // and live driver update if it's loaded
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}
