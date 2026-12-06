using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GamerUtilityTool.Models;
using GamerUtilityTool.Native;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.Views;

/// <summary>
/// Circular RAM-clean overlay. Window 260 / Border 200 / Ellipse 170 leaves a 30px
/// margin so the 8px stroke and the glow are never clipped. It reads the user's
/// dashboard settings (OSD position, popup opacity, popup duration) before showing,
/// floats up on spawn, bobs continuously while visible (separate transforms so the
/// two animations never overwrite each other), fills a themed ring, then floats away.
///
/// It is a true overlay (click-through, never activated, not in Alt-Tab) so it can appear
/// over a game that is just starting without stealing its focus or its mouse clicks, and it
/// is placed in PHYSICAL pixels on the game's monitor.
///
/// SMOOTHNESS at game start (where it used to stutter / jump):
///   • rendered in SOFTWARE: a GPU-rendered layered window has to be read back from the GPU
///     every frame, and while a game is loading shaders/textures that readback queues behind
///     the game's work — the animation dropped to a few FPS. A 260 px software surface costs
///     a fraction of a millisecond per frame and never touches the GPU;
///   • no per-frame Effect (static gradient glow instead of a DropShadowEffect);
///   • our process runs at AboveNormal while the popup is on screen, so a game loading on
///     every core can't starve the animation (the game's own High boost waits until the
///     popup is gone — see OptimizationCoordinator);
///   • it re-anchors itself if the game switches the display mode while it is visible.
/// </summary>
public partial class RamCleanerOverlay : Window
{
    private const double EdgePadding = 20;
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_DPICHANGED = 0x02E0;

    private static RamCleanerOverlay? _current;
    private static bool _priorityRaised; // our process is at AboveNormal for a visible popup

    // 0→1 ring fill; callback rebuilds the StrokeDashArray.
    public static readonly DependencyProperty ProgressProperty =
        DependencyProperty.Register(nameof(Progress), typeof(double), typeof(RamCleanerOverlay),
            new PropertyMetadata(0.0, OnProgressChanged));

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    // 0→freed; callback writes the centre counter text.
    public static readonly DependencyProperty CounterValueProperty =
        DependencyProperty.Register(nameof(CounterValue), typeof(double), typeof(RamCleanerOverlay),
            new PropertyMetadata(0.0, OnCounterChanged));

    public double CounterValue
    {
        get => (double)GetValue(CounterValueProperty);
        set => SetValue(CounterValueProperty, value);
    }

    private AppConfig _config = null!;
    private int _gamePid;      // the game being launched (0 = manual clean) → picks the monitor
    private double _target;
    private bool _useGb;
    private double _perimeter; // StrokeDashArray units for a full closed circle
    private bool _closed;      // set once Close() has run — guards the async continuation

    private RamCleanerOverlay()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        OverlayWindow.MakeClickThrough(hwnd);

        if (HwndSource.FromHwnd(hwnd) is { } source)
        {
            // Software rendering — see class remarks. Must be set before the first frame.
            if (source.CompositionTarget is { } target) target.RenderMode = RenderMode.SoftwareOnly;
            source.AddHook(WndProc);
        }
    }

    // A game switching to exclusive fullscreen can change the resolution (or the DPI) of
    // the monitor while we are visible — re-anchor so we never end up off-screen.
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if ((msg == WM_DISPLAYCHANGE || msg == WM_DPICHANGED) && !_closed && IsLoaded)
            Dispatcher.BeginInvoke(new Action(() => { if (!_closed) PositionFromConfig(); }),
                System.Windows.Threading.DispatcherPriority.Render);
        return IntPtr.Zero;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        if (ReferenceEquals(_current, this)) _current = null;
        if (_current is null) SetOwnPriority(raise: false);
        base.OnClosed(e);
    }

    /// <summary>Factory + entry point. Must be called on the UI thread.</summary>
    /// <param name="gamePid">The game being launched, or 0 for a manual clean.</param>
    public static void ShowResult(MemoryCleanResult result, AppConfig config, int gamePid = 0)
    {
        try { _current?.Close(); } catch { /* already gone */ }

        var overlay = new RamCleanerOverlay
        {
            _config = config,
            _gamePid = gamePid,
            _useGb = result.FreedBytes >= 1024L * 1024 * 1024
        };
        overlay._target = overlay._useGb ? result.FreedGigabytes : result.FreedMegabytes;
        _current = overlay;
        SetOwnPriority(raise: true);
        overlay.Show();
    }

    /// <summary>AboveNormal while a popup animates, Normal again afterwards.</summary>
    private static void SetOwnPriority(bool raise)
    {
        if (raise == _priorityRaised) return;
        _priorityRaised = raise;
        try
        {
            NativeMethods.SetPriorityClass(NativeMethods.GetCurrentProcess(),
                raise ? Win32Constants.ABOVE_NORMAL_PRIORITY_CLASS : Win32Constants.NORMAL_PRIORITY_CLASS);
        }
        catch { /* cosmetic */ }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // ---- TASK 2: sync everything with the user's actual settings ----
        // Placed here (window shown, Root still fully transparent) so the move is invisible.
        PositionFromConfig();   // RAM-popup position (dashboard) + 20px padding, active monitor
        ApplyOpacity();         // popup opacity → Border background alpha
        ApplyAccentGlow();
        int durationMs = RamPopupTiming.FillMs(_config); // duration setting

        // Precise perimeter so the ring closes exactly at 100%.
        _perimeter = Math.PI * (ProgressRing.Width / ProgressRing.StrokeThickness);

        // ---- TASK 3: spawn (once) + hover (continuous) on SEPARATE transforms ----
        // Continuous "cloud hover" — starts immediately and runs forever.
        HoverTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation
        {
            From = 0,
            To = -10,
            Duration = TimeSpan.FromSeconds(1.4),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });

        // One-shot spawn float-up + fade-in.
        SpawnTransform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(50, 0, TimeSpan.FromMilliseconds(RamPopupTiming.SpawnMs))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        Root.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(RamPopupTiming.SpawnMs))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        // ---- Ring fill + live counter over the user's duration (EaseInOut) ----
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseInOut };
        BeginAnimation(ProgressProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease });
        BeginAnimation(CounterValueProperty, new DoubleAnimation(0, _target, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease });

        // ---- Hold, then float away (SpawnTransform) + fade out, then close ----
        await Task.Delay(durationMs + RamPopupTiming.HoldMs);

        // A newer popup may have replaced (and closed) us during the delay — never
        // touch a closed window (that throws "Show/Visibility after window closed").
        if (_closed) return;

        SpawnTransform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(-50, TimeSpan.FromMilliseconds(RamPopupTiming.FadeMs))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });

        var fadeOut = new DoubleAnimation(0, TimeSpan.FromMilliseconds(RamPopupTiming.FadeMs))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        fadeOut.Completed += (_, _) =>
        {
            if (ReferenceEquals(_current, this)) _current = null;
            Close();
        };
        Root.BeginAnimation(OpacityProperty, fadeOut);
    }

    // ---- Positioning from the dashboard's "RAM CLEAN POPUP > Position" control ----
    // PopupPosition: 0 = Top-Left, 1 = Top-Right, 2 = Bottom-Left, 3 = Bottom-Right,
    // 4 = Bottom-Center. 20px (DPI-scaled) padding from the screen edges.
    //
    // BUG FIX: this used SystemParameters.WorkArea — always the PRIMARY monitor, in
    // system-DPI units, and cached. On multi-monitor / mixed-scaling setups, or after a game
    // switched the display mode, those DIPs were interpreted at the popup's own monitor DPI
    // and it landed in the wrong place (e.g. mid-screen). Now everything is physical pixels
    // on the monitor the user is actually looking at.
    private void PositionFromConfig()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        RECT area = OverlayWindow.GetActiveMonitorArea(_gamePid);
        const uint flags = Win32Constants.SWP_NOSIZE | Win32Constants.SWP_NOZORDER | Win32Constants.SWP_NOACTIVATE;

        // Step 1: hop onto the target monitor first. If its DPI differs, Windows sends
        // WM_DPICHANGED during this call and WPF rescales the window — so the size read
        // below is already the final physical size for that monitor.
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, area.Left, area.Top, 0, 0, flags);
        if (!NativeMethods.GetWindowRect(hwnd, out RECT wr)) return;

        int w = wr.Width;
        int h = wr.Height;
        double dpiScale = Width > 0 ? w / Width : 1.0; // physical px per DIP on that monitor
        int pad = (int)Math.Round(EdgePadding * dpiScale);
        int cx = area.Left + (area.Width - w) / 2;

        (int left, int top) = _config.PopupPosition switch
        {
            0 => (area.Left + pad,      area.Top + pad),        // Top-Left
            1 => (area.Right - w - pad, area.Top + pad),        // Top-Right
            2 => (area.Left + pad,      area.Bottom - h - pad), // Bottom-Left
            3 => (area.Right - w - pad, area.Bottom - h - pad), // Bottom-Right
            _ => (cx,                   area.Bottom - h - pad), // Bottom-Center (4)
        };

        // Step 2: final placement (same monitor → no further DPI change).
        NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, left, top, 0, 0, flags);
    }

    // ---- TASK 2: popup opacity → the Border BACKGROUND alpha (keeps ring/text crisp) ----
    private void ApplyOpacity()
    {
        Color bg = Application.Current.Resources["AppBackgroundColor"] is Color c
            ? c
            : Color.FromRgb(0x09, 0x09, 0x0B);
        byte alpha = (byte)(Math.Clamp(_config.PopupBackgroundOpacity, 0.1, 1.0) * 255);
        FrostBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, bg.R, bg.G, bg.B));
    }

    private void ApplyAccentGlow()
    {
        Color c = Application.Current.Resources["AccentColor"] is Color accent
            ? accent
            : Color.FromRgb(0x3B, 0x82, 0xF6);

        // Same look as the old DropShadowEffect (BlurRadius 28, opacity 0.85): solid under the
        // circle, a soft falloff ~28 px past its edge (circle r=100 of the 128 px glow radius).
        Color At(double alpha) => Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B);
        var glow = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(At(0.85), 0.0),
                new GradientStop(At(0.85), 0.70),
                new GradientStop(At(0.45), 0.78),
                new GradientStop(At(0.14), 0.88),
                new GradientStop(At(0.0), 1.0),
            }
        };
        glow.Freeze();
        GlowDisc.Fill = glow;
    }

    // ---- ring fill: StrokeDashArray is in multiples of StrokeThickness ----
    private static void OnProgressChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((RamCleanerOverlay)d).UpdateRing((double)e.NewValue);

    private void UpdateRing(double progress)
    {
        double on = Math.Clamp(progress, 0, 1) * _perimeter;
        ProgressRing.StrokeDashArray = new DoubleCollection { on, _perimeter };
    }

    // ---- live counter ----
    private static void OnCounterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var o = (RamCleanerOverlay)d;
        double v = (double)e.NewValue;
        o.ValueText.Text = o._useGb ? $"{v:0.00} GB" : $"{v:0} MB";
    }
}
