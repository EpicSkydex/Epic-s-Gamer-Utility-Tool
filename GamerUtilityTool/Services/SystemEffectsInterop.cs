using System.Runtime.InteropServices;

namespace GamerUtilityTool.Services;

/// <summary>
/// Small Win32 helpers so visual tweaks take effect IMMEDIATELY instead of after the
/// next sign-in: SPI_SETUIEFFECTS toggles all UI effects (animations, fades, shadows)
/// live, and a WM_SETTINGCHANGE broadcast tells DWM/Explorer to re-read theme values
/// such as transparency. A bare registry write alone changes neither until re-logon.
/// </summary>
internal static class SystemEffectsInterop
{
    private const uint SPI_SETUIEFFECTS = 0x103F;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;

    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    /// <summary>Enables/disables all Windows UI effects (SPI_SETUIEFFECTS), persisted + broadcast.</summary>
    public static void SetUiEffects(bool enabled)
    {
        try
        {
            SystemParametersInfo(SPI_SETUIEFFECTS, 0,
                enabled ? new IntPtr(1) : IntPtr.Zero, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        }
        catch { /* cosmetic only — never let a UI-effect call break a tweak */ }
    }

    /// <summary>Broadcasts WM_SETTINGCHANGE for the given settings area (e.g. "ImmersiveColorSet")
    /// with a short timeout so one hung window can't stall the tweak.</summary>
    public static void BroadcastSettingChange(string area)
    {
        try { SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, area, SMTO_ABORTIFHUNG, 200, out _); }
        catch { /* best effort */ }
    }
}
