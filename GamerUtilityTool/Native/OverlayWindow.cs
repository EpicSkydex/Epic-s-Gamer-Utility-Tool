namespace GamerUtilityTool.Native;

/// <summary>
/// Shared Win32 plumbing for our on-top overlays (OSD, RAM-clean popup).
/// </summary>
internal static class OverlayWindow
{
    /// <summary>
    /// Makes a window a true overlay: click-through (mouse falls through to the game),
    /// never activated (can't steal keyboard focus from the game) and hidden from Alt-Tab.
    /// WPF's IsHitTestVisible/Focusable only affect WPF itself — the HWND still took clicks
    /// and could activate without these styles. Call once the HWND exists.
    /// </summary>
    public static void MakeClickThrough(IntPtr hwnd)
    {
        IntPtr exStyle = NativeMethods.GetWindowLongPtr(hwnd, Win32Constants.GWL_EXSTYLE);

        long updated = exStyle.ToInt64()
                       | Win32Constants.WS_EX_LAYERED
                       | Win32Constants.WS_EX_TRANSPARENT  // mouse falls through
                       | Win32Constants.WS_EX_TOOLWINDOW   // hide from Alt-Tab
                       | Win32Constants.WS_EX_NOACTIVATE;  // never steal focus

        NativeMethods.SetWindowLongPtr(hwnd, Win32Constants.GWL_EXSTYLE, new IntPtr(updated));
    }

    /// <summary>
    /// The monitor an overlay belongs on, in PHYSICAL pixels:
    ///   • a game is given (<paramref name="gamePid"/> &gt; 0) and already has a window → that
    ///     window's monitor;
    ///   • a game is given but its window isn't up yet (the RAM popup appears ~1 s into the
    ///     launch) → the PRIMARY monitor, where games open — NOT the foreground window, which
    ///     at that moment is usually the launcher, possibly on a second screen;
    ///   • no game (manual clean) → the monitor holding the foreground window.
    /// Returns the full monitor rect when the reference window is fullscreen (no taskbar
    /// visible), otherwise the work area.
    /// </summary>
    public static RECT GetActiveMonitorArea(int gamePid = 0)
    {
        IntPtr reference = gamePid > 0 ? FindMainWindow(gamePid) : NativeMethods.GetForegroundWindow();
        IntPtr mon = reference != IntPtr.Zero
            ? NativeMethods.MonitorFromWindow(reference, Win32Constants.MONITOR_DEFAULTTONEAREST)
            : NativeMethods.MonitorFromWindow(IntPtr.Zero, Win32Constants.MONITOR_DEFAULTTOPRIMARY);

        var mi = MONITORINFO.Create();
        if (!NativeMethods.GetMonitorInfo(mon, ref mi))
        {
            mon = NativeMethods.MonitorFromWindow(IntPtr.Zero, Win32Constants.MONITOR_DEFAULTTOPRIMARY);
            mi = MONITORINFO.Create();
            NativeMethods.GetMonitorInfo(mon, ref mi);
        }

        bool fullscreen = reference != IntPtr.Zero
            && NativeMethods.GetWindowRect(reference, out RECT wr)
            && wr.Left <= mi.rcMonitor.Left + 1 && wr.Top <= mi.rcMonitor.Top + 1
            && wr.Right >= mi.rcMonitor.Right - 1 && wr.Bottom >= mi.rcMonitor.Bottom - 1;

        return fullscreen ? mi.rcMonitor : mi.rcWork;
    }

    /// <summary>The largest visible, unowned top-level window of <paramref name="pid"/> (or zero).</summary>
    public static IntPtr FindMainWindow(int pid)
    {
        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        try
        {
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(hwnd, out uint owner);
                if ((int)owner != pid || !NativeMethods.IsWindowVisible(hwnd)) return true;
                if (NativeMethods.GetWindow(hwnd, Win32Constants.GW_OWNER) != IntPtr.Zero) return true;
                if (!NativeMethods.GetWindowRect(hwnd, out RECT r)) return true;
                long area = (long)r.Width * r.Height;
                if (area > bestArea) { bestArea = area; best = hwnd; }
                return true;
            }, IntPtr.Zero);
        }
        catch { /* fall back to the primary monitor */ }
        return best;
    }
}
