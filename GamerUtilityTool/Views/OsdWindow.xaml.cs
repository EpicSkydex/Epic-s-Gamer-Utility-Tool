using System.Windows;
using System.Windows.Interop;
using GamerUtilityTool.Models;
using GamerUtilityTool.Native;
using GamerUtilityTool.ViewModels;

namespace GamerUtilityTool.Views;

/// <summary>
/// Feature #6 (overlay window). A borderless, transparent, always-on-top window
/// that is made fully click-through (WS_EX_TRANSPARENT) and non-activating
/// (WS_EX_NOACTIVATE) so mouse and keyboard always pass straight to the game.
/// It positions itself in the configured corner of whichever monitor the game is
/// on, with correct per-monitor DPI handling.
///
/// Rendered in SOFTWARE: it repaints about once a second, and a GPU-rendered layered window
/// needs a GPU→CPU readback for every repaint — work that lands on the GPU right next to the
/// game's frames. A small software surface at 1 Hz costs next to nothing and never touches
/// the GPU (with the dashboard closed, WPF then doesn't even keep a D3D device alive).
/// </summary>
public partial class OsdWindow : Window
{
    private readonly AppConfig _config;
    private IntPtr _monitor; // chosen when the overlay is shown; reused when its size changes

    /// <summary>The running game (0 = none). Decides the monitor the overlay goes on.</summary>
    public int GamePid { get; set; }

    public OsdWindow(OsdViewModel vm, AppConfig config)
    {
        InitializeComponent();
        DataContext = vm;
        _config = config;

        // The window sizes to its content, and that content changes width as the numbers
        // change ("9" → "144" FPS). Re-anchor on every size change, otherwise a right- or
        // centre-aligned overlay crept sideways / past the screen edge.
        SizeChanged += (_, _) => { if (IsVisible) PositionToConfig(); };
    }

    /// <summary>Apply the click-through / no-activate extended styles once the HWND exists.</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        OverlayWindow.MakeClickThrough(hwnd); // layered + click-through + no-activate + no Alt-Tab

        // Software rendering — see class remarks. Must be set before the first frame.
        if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            target.RenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

        // Cloak the overlay from every screen-capture pipeline so anti-cheat
        // screenshot/stream heuristics only ever see a clean game frame. The OSD
        // stays fully visible on the physical monitor. (Win10 2004+; older builds
        // simply ignore the call and the overlay captures normally.)
        NativeMethods.SetWindowDisplayAffinity(hwnd, Win32Constants.WDA_EXCLUDEFROMCAPTURE);
    }

    /// <summary>Shows the overlay and snaps it to the configured position.</summary>
    public void ShowOverlay()
    {
        (DataContext as OsdViewModel)?.Refresh(_config); // pull latest appearance
        bool wasVisible = IsVisible;
        Show();
        UpdateLayout();          // ensure ActualWidth/Height are valid before placing
        if (!wasVisible) _monitor = PickMonitor();
        PositionToConfig();
    }

    /// <summary>
    /// Re-applies appearance + position live (called when the user drags a
    /// customization slider or changes the OSD position while it is visible).
    /// </summary>
    public void ApplyAppearance()
    {
        (DataContext as OsdViewModel)?.Refresh(_config);
        if (IsVisible)
        {
            UpdateLayout();
            _monitor = PickMonitor();
            PositionToConfig();
        }
    }

    /// <summary>
    /// While a game runs: the game window's monitor, or the primary monitor while the game
    /// has no window yet (at launch the foreground is usually the LAUNCHER, often on another
    /// screen — the overlay used to land there and stay). Without a game: the monitor of the
    /// foreground window.
    /// </summary>
    private IntPtr PickMonitor()
    {
        IntPtr reference = GamePid > 0 ? OverlayWindow.FindMainWindow(GamePid) : NativeMethods.GetForegroundWindow();
        return reference != IntPtr.Zero
            ? NativeMethods.MonitorFromWindow(reference, Win32Constants.MONITOR_DEFAULTTONEAREST)
            : NativeMethods.MonitorFromWindow(IntPtr.Zero, Win32Constants.MONITOR_DEFAULTTOPRIMARY);
    }

    /// <summary>Places the overlay at the configured 3×2 anchor on the game's monitor.</summary>
    private void PositionToConfig()
    {
        // The monitor picked when the overlay was shown (see PickMonitor).
        if (_monitor == IntPtr.Zero) _monitor = PickMonitor();
        IntPtr mon = _monitor;
        var mi = MONITORINFO.Create();
        if (!NativeMethods.GetMonitorInfo(mon, ref mi)) return;

        // Convert the monitor's physical-pixel rect to WPF DIPs.
        var src = PresentationSource.FromVisual(this);
        double scaleX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        double scaleY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

        RECT r = mi.rcMonitor;
        double monLeft = r.Left / scaleX;
        double monTop = r.Top / scaleY;
        double monW = r.Width / scaleX;
        double monH = r.Height / scaleY;

        const double margin = 16;
        double w = ActualWidth;
        double h = ActualHeight;

        double cx = monLeft + (monW - w) / 2;          // horizontal centre
        double rightX = monLeft + monW - w - margin;   // right-aligned
        double bottomY = monTop + monH - h - margin;   // bottom-aligned

        (double left, double top) = _config.OsdPosition switch
        {
            OsdPosition.TopLeft      => (monLeft + margin, monTop + margin),
            OsdPosition.TopCenter    => (cx,               monTop + margin),
            OsdPosition.TopRight     => (rightX,           monTop + margin),
            OsdPosition.BottomLeft   => (monLeft + margin, bottomY),
            OsdPosition.BottomCenter => (cx,               bottomY),
            OsdPosition.BottomRight  => (rightX,           bottomY),
            _                        => (rightX,           monTop + margin),
        };

        // Skip no-op moves (SizeChanged fires on every content change).
        if (Math.Abs(Left - left) > 0.5) Left = left;
        if (Math.Abs(Top - top) > 0.5) Top = top;
    }
}
