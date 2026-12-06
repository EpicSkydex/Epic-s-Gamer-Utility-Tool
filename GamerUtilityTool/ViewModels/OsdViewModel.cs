using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GamerUtilityTool.Models;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>
/// View-model for the premium OSD overlay. Exposes the live sensor service, the
/// per-metric visibility flags, appearance (scale / opacity / accent / text colour),
/// a rolling frametime graph (<see cref="FrametimePoints"/>), and an in-game
/// playtime clock. Call <see cref="Refresh"/> after the user changes a setting.
/// </summary>
public sealed class OsdViewModel : ViewModelBase
{
    private const int MaxSamples = 40;
    private const double GraphWidth = 132;
    private const double GraphHeight = 34;
    private const double WorstFrametimeMs = 33.3; // ~30 FPS baseline for graph scaling

    private readonly Queue<double> _frametimes = new();
    private readonly DispatcherTimer _playClock;
    private DateTime? _playStart;

    public HardwareTelemetryService Monitor { get; }

    public OsdViewModel(HardwareTelemetryService monitor, AppConfig config)
    {
        Monitor = monitor;
        Monitor.PropertyChanged += OnMonitorChanged;

        _playClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _playClock.Tick += (_, _) => UpdatePlaytime();

        Refresh(config);
    }

    /// <summary>Re-reads every OSD setting and rebuilds the brushes.</summary>
    public void Refresh(AppConfig c)
    {
        var mode = c.OsdLayoutMode;
        bool isCortex = mode == OsdLayoutMode.Cortex;
        bool isBlock = mode is OsdLayoutMode.Block or OsdLayoutMode.MinimalBlock;

        // List & Block keep the background card; the Minimal variants and Cortex drop it.
        ShowOsdBackground = mode is OsdLayoutMode.List or OsdLayoutMode.Block;
        IsCortex = isCortex;
        ShowStandardLayout = !isCortex; // Cortex swaps the whole panel for its own strip

        // Every metric follows the user's toggles in ALL modes — including Cortex, so
        // they choose which stats appear in the Razer-style strip. (The frametime graph
        // is the one exception: it isn't part of that horizontal strip.)
        ShowFps = c.ShowFps;
        ShowFrametimeGraph = c.ShowFrametimeGraph && !isCortex;
        ShowCpuTemp = c.ShowCpuTemp;
        ShowGpuTemp = c.ShowGpuTemp;
        ShowRamUsage = c.ShowRamUsage;
        ShowPlaytime = c.ShowPlaytime;

        Scale = Math.Clamp(c.OsdScale, 0.5, 2.5);
        Opacity = Math.Clamp(c.OsdOpacity, 0.1, 1.0);

        AccentBrush = MakeBrush(c.OsdAccentColorHex, Color.FromRgb(0x3B, 0x82, 0xF6));
        TextBrush = MakeBrush(c.OsdTextColorHex, Color.FromRgb(0xFA, 0xFA, 0xFA));

        MetricsOrientation = isBlock ? Orientation.Horizontal : Orientation.Vertical;
        ShowOsdRings = c.ShowOsdRings;
        ShowOsdText = !c.ShowOsdRings;
    }

    // ----------------------------------------------------- layout / mode
    private Orientation _metricsOrientation = Orientation.Horizontal;
    /// <summary>List → Vertical, Block → Horizontal arrangement of the metrics.</summary>
    public Orientation MetricsOrientation { get => _metricsOrientation; private set => SetProperty(ref _metricsOrientation, value); }

    private bool _showOsdRings = true;
    public bool ShowOsdRings { get => _showOsdRings; private set => SetProperty(ref _showOsdRings, value); }

    private bool _showOsdText;
    /// <summary>Inverse of <see cref="ShowOsdRings"/> — clean text stats mode.</summary>
    public bool ShowOsdText { get => _showOsdText; private set => SetProperty(ref _showOsdText, value); }

    private bool _showOsdBackground = true;
    /// <summary>True for List/Block (solid card); false for the Minimal variants and Cortex.</summary>
    public bool ShowOsdBackground { get => _showOsdBackground; private set => SetProperty(ref _showOsdBackground, value); }

    private bool _isCortex;
    /// <summary>Cortex mode — the Razer-style horizontal stat strip (no card).</summary>
    public bool IsCortex { get => _isCortex; private set => SetProperty(ref _isCortex, value); }

    private bool _showStandardLayout = true;
    /// <summary>True for List/Block/Minimal (the stacked layout); false in Cortex.</summary>
    public bool ShowStandardLayout { get => _showStandardLayout; private set => SetProperty(ref _showStandardLayout, value); }

    // ----------------------------------------------------- visibility flags
    private bool _showFps, _showFrametimeGraph, _showCpuTemp, _showGpuTemp, _showRamUsage, _showPlaytime;
    public bool ShowFps { get => _showFps; private set => SetProperty(ref _showFps, value); }
    public bool ShowFrametimeGraph { get => _showFrametimeGraph; private set => SetProperty(ref _showFrametimeGraph, value); }
    public bool ShowCpuTemp { get => _showCpuTemp; private set => SetProperty(ref _showCpuTemp, value); }
    public bool ShowGpuTemp { get => _showGpuTemp; private set => SetProperty(ref _showGpuTemp, value); }
    public bool ShowRamUsage { get => _showRamUsage; private set => SetProperty(ref _showRamUsage, value); }
    public bool ShowPlaytime { get => _showPlaytime; private set => SetProperty(ref _showPlaytime, value); }

    // ----------------------------------------------------- appearance
    private double _scale = 1.0;
    public double Scale { get => _scale; private set => SetProperty(ref _scale, value); }

    private double _opacity = 0.92;
    public double Opacity { get => _opacity; private set => SetProperty(ref _opacity, value); }

    private Brush _accentBrush = Brushes.DodgerBlue;
    public Brush AccentBrush { get => _accentBrush; private set => SetProperty(ref _accentBrush, value); }

    private Brush _textBrush = Brushes.White;
    public Brush TextBrush { get => _textBrush; private set => SetProperty(ref _textBrush, value); }

    // ----------------------------------------------------- derived telemetry
    private string _frametimeText = "-- ms";
    public string FrametimeText { get => _frametimeText; private set => SetProperty(ref _frametimeText, value); }

    private PointCollection _frametimePoints = new();
    public PointCollection FrametimePoints { get => _frametimePoints; private set => SetProperty(ref _frametimePoints, value); }

    private string _playtimeText = "00:00:00";
    public string PlaytimeText { get => _playtimeText; private set => SetProperty(ref _playtimeText, value); }

    // ----------------------------------------------------- playtime clock
    public void StartPlaytime()
    {
        _playStart = DateTime.Now;
        UpdatePlaytime();
        _playClock.Start();
    }

    public void StopPlaytime() => _playClock.Stop();

    private void UpdatePlaytime()
    {
        if (_playStart is { } start)
            PlaytimeText = (DateTime.Now - start).ToString(@"hh\:mm\:ss");
    }

    // ----------------------------------------------------- frametime graph
    private void OnMonitorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HardwareTelemetryService.Fps))
            PushFrametimeSample(Monitor.Fps);
    }

    private void PushFrametimeSample(int fps)
    {
        double ft = fps > 0 ? 1000.0 / fps : 0;
        FrametimeText = fps > 0 ? $"{ft:0.0} ms" : "-- ms";

        _frametimes.Enqueue(ft);
        while (_frametimes.Count > MaxSamples) _frametimes.Dequeue();

        var points = new PointCollection();
        if (_frametimes.Count >= 2)
        {
            double dx = GraphWidth / (MaxSamples - 1);
            int i = 0;
            foreach (double sample in _frametimes)
            {
                double norm = Math.Clamp(sample / WorstFrametimeMs, 0, 1);
                points.Add(new Point(i * dx, GraphHeight - norm * GraphHeight));
                i++;
            }
        }
        points.Freeze();
        FrametimePoints = points;
    }

    private static Brush MakeBrush(string hex, Color fallback)
    {
        try
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
        catch
        {
            var brush = new SolidColorBrush(fallback);
            brush.Freeze();
            return brush;
        }
    }
}
