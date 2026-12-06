using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GamerUtilityTool.Services;

/// <summary>
/// Pro feature — disables the Windows accessibility hotkeys (Sticky Keys, Toggle
/// Keys, Filter Keys) while a game runs so the Shift×5 / Num-Lock-hold prompts can
/// never interrupt or minimise gameplay. The EXACT original flags are captured
/// before modifying and restored verbatim on revert. fWinIni = 0 applies the change
/// at runtime only (no persistent profile write), so revert is clean.
/// </summary>
public sealed class AccessibilityKeysManager
{
    [StructLayout(LayoutKind.Sequential)]
    private struct STICKYKEYS { public uint cbSize; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOGGLEKEYS { public uint cbSize; public uint dwFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILTERKEYS
    {
        public uint cbSize; public uint dwFlags; public uint iWaitMSec;
        public uint iDelayMSec; public uint iRepeatMSec; public uint iBounceMSec;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref STICKYKEYS pvParam, uint fWinIni);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref TOGGLEKEYS pvParam, uint fWinIni);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref FILTERKEYS pvParam, uint fWinIni);

    private const uint SPI_GETSTICKYKEYS = 0x003A, SPI_SETSTICKYKEYS = 0x003B;
    private const uint SPI_GETTOGGLEKEYS = 0x0034, SPI_SETTOGGLEKEYS = 0x0035;
    private const uint SPI_GETFILTERKEYS = 0x0032, SPI_SETFILTERKEYS = 0x0033;

    // *_ON (0x1) | *_HOTKEYACTIVE (0x4) | *_CONFIRMHOTKEY (0x8) — clearing these
    // turns the feature off AND suppresses the activation hotkey/prompt.
    private const uint ClearMask = 0x00000001 | 0x00000004 | 0x00000008;

    private STICKYKEYS _origSticky;
    private TOGGLEKEYS _origToggle;
    private FILTERKEYS _origFilter;
    private bool _wasAltered;

    public void Disable()
    {
        try
        {
            _origSticky = new STICKYKEYS { cbSize = (uint)Marshal.SizeOf<STICKYKEYS>() };
            _origToggle = new TOGGLEKEYS { cbSize = (uint)Marshal.SizeOf<TOGGLEKEYS>() };
            _origFilter = new FILTERKEYS { cbSize = (uint)Marshal.SizeOf<FILTERKEYS>() };

            // Capture the exact current state first.
            SystemParametersInfo(SPI_GETSTICKYKEYS, _origSticky.cbSize, ref _origSticky, 0);
            SystemParametersInfo(SPI_GETTOGGLEKEYS, _origToggle.cbSize, ref _origToggle, 0);
            SystemParametersInfo(SPI_GETFILTERKEYS, _origFilter.cbSize, ref _origFilter, 0);

            STICKYKEYS sticky = _origSticky; sticky.dwFlags &= ~ClearMask;
            TOGGLEKEYS toggle = _origToggle; toggle.dwFlags &= ~ClearMask;
            FILTERKEYS filter = _origFilter; filter.dwFlags &= ~ClearMask;

            SystemParametersInfo(SPI_SETSTICKYKEYS, sticky.cbSize, ref sticky, 0);
            SystemParametersInfo(SPI_SETTOGGLEKEYS, toggle.cbSize, ref toggle, 0);
            SystemParametersInfo(SPI_SETFILTERKEYS, filter.cbSize, ref filter, 0);

            _wasAltered = true;
        }
        catch (Exception ex) { Debug.WriteLine($"[A11yKeys] Disable failed: {ex.Message}"); }
    }

    public void Revert()
    {
        if (!_wasAltered) return;
        try
        {
            STICKYKEYS s = _origSticky;
            TOGGLEKEYS t = _origToggle;
            FILTERKEYS f = _origFilter;
            SystemParametersInfo(SPI_SETSTICKYKEYS, s.cbSize, ref s, 0);
            SystemParametersInfo(SPI_SETTOGGLEKEYS, t.cbSize, ref t, 0);
            SystemParametersInfo(SPI_SETFILTERKEYS, f.cbSize, ref f, 0);
            _wasAltered = false;
        }
        catch (Exception ex) { Debug.WriteLine($"[A11yKeys] Revert failed: {ex.Message}"); }
    }
}
