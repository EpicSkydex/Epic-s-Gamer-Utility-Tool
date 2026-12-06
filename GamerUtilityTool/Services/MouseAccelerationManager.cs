using System.Runtime.InteropServices;
using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>
/// Pro feature — disables "Enhance Pointer Precision" (mouse acceleration) while a
/// game runs, then restores the user's original mouse parameters on exit. Uses
/// SPI_GETMOUSE (0x0003) / SPI_SETMOUSE (0x0004) with SPIF_UPDATEINIFILE.
///
/// LAG FIX: the change used to be applied with SPIF_SENDCHANGE, which makes
/// SystemParametersInfo BROADCAST WM_SETTINGCHANGE synchronously to every top-level window
/// and wait for each one. At game start the game's own window is often busy loading (not
/// pumping messages), and frozen apps never answer — so the call blocked for seconds, and
/// it ran on the UI thread: the RAM-clean popup and the OSD froze mid-animation. The mouse
/// setting itself takes effect immediately without the broadcast; apps are now notified
/// with a fire-and-forget SendNotifyMessage that never waits for anyone.
/// </summary>
public sealed class MouseAccelerationManager
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

    private const uint SPI_GETMOUSE = 0x0003;
    private const uint SPI_SETMOUSE = 0x0004;
    private const uint SPIF_UPDATEINIFILE = 0x01;

    private int[] _originalMouseParams = new int[3];
    private bool _wasAltered = false;

    public void DisableAcceleration()
    {
        try
        {
            SystemParametersInfo(SPI_GETMOUSE, 0, _originalMouseParams, 0);
            if (_originalMouseParams[2] != 0)
            {
                int[] newParams = { _originalMouseParams[0], _originalMouseParams[1], 0 };
                SystemParametersInfo(SPI_SETMOUSE, 0, newParams, SPIF_UPDATEINIFILE);
                _wasAltered = true;
                NotifyAsync();
            }
        }
        catch { }
    }

    public void RevertAcceleration()
    {
        if (!_wasAltered) return;
        try
        {
            SystemParametersInfo(SPI_SETMOUSE, 0, _originalMouseParams, SPIF_UPDATEINIFILE);
            _wasAltered = false;
            NotifyAsync();
        }
        catch { }
    }

    /// <summary>Tells open apps (e.g. the Mouse control panel) the setting changed — without waiting.</summary>
    private static void NotifyAsync()
    {
        try
        {
            NativeMethods.SendNotifyMessage(Win32Constants.HWND_BROADCAST, Win32Constants.WM_SETTINGCHANGE,
                (IntPtr)SPI_SETMOUSE, IntPtr.Zero);
        }
        catch { /* cosmetic */ }
    }
}
