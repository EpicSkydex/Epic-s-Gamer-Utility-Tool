using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using GamerUtilityTool.Native;

namespace GamerUtilityTool.Views;

/// <summary>
/// Always-on-top desktop widget for monitoring a server over RDP. Borderless +
/// transparent + TOOLWINDOW/NOACTIVATE so it never steals focus or shows in Alt-Tab,
/// but it is NOT click-through any more — the user can grab it and drag it anywhere.
/// </summary>
public partial class ServerOsdWindow : Window
{
    private const double EdgeMargin = 16;

    public ServerOsdWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => PositionBottomRight();
    }

    /// <summary>Drag the widget around the desktop.</summary>
    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        IntPtr exStyle = NativeMethods.GetWindowLongPtr(hwnd, Win32Constants.GWL_EXSTYLE);
        long updated = exStyle.ToInt64()
                       | Win32Constants.WS_EX_LAYERED
                       | Win32Constants.WS_EX_TOOLWINDOW    // hide from Alt-Tab
                       | Win32Constants.WS_EX_NOACTIVATE;   // never steal focus (still draggable)
        NativeMethods.SetWindowLongPtr(hwnd, Win32Constants.GWL_EXSTYLE, new IntPtr(updated));
    }

    private void PositionBottomRight()
    {
        Rect wa = SystemParameters.WorkArea;
        UpdateLayout();
        Left = wa.Right - ActualWidth - EdgeMargin;
        Top = wa.Bottom - ActualHeight - EdgeMargin;
    }
}
