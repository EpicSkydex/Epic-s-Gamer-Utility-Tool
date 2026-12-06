using Microsoft.Win32;

namespace GamerUtilityTool.Services;

/// <summary>
/// Pro feature — temporarily disables Windows Game DVR / Xbox Game Bar capture
/// (AppCaptureEnabled + GameDVR_Enabled under HKCU) while a game runs, removing
/// its background recording overhead, and restores the user's original values on
/// exit. All registry access is try/caught so it can never crash the optimizer.
/// </summary>
public sealed class GameDvrManager
{
    private const string AppCapturePath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string GameConfigPath = @"System\GameConfigStore";

    private int _originalAppCapture = 1;
    private int _originalGameDvr = 1;
    private bool _wasAltered = false;

    public void DisableGameDvr()
    {
        try
        {
            // Snapshot current values so we can restore them precisely.
            using (var k1 = Registry.CurrentUser.OpenSubKey(AppCapturePath))
                if (k1?.GetValue("AppCaptureEnabled") is int v1) _originalAppCapture = v1;
            using (var k2 = Registry.CurrentUser.OpenSubKey(GameConfigPath))
                if (k2?.GetValue("GameDVR_Enabled") is int v2) _originalGameDvr = v2;

            // Disable both.
            using (var k1 = Registry.CurrentUser.OpenSubKey(AppCapturePath, true))
                k1?.SetValue("AppCaptureEnabled", 0, RegistryValueKind.DWord);
            using (var k2 = Registry.CurrentUser.OpenSubKey(GameConfigPath, true))
                k2?.SetValue("GameDVR_Enabled", 0, RegistryValueKind.DWord);

            _wasAltered = true;
        }
        catch { }
    }

    public void RevertGameDvr()
    {
        if (!_wasAltered) return;
        try
        {
            using (var k1 = Registry.CurrentUser.OpenSubKey(AppCapturePath, true))
                k1?.SetValue("AppCaptureEnabled", _originalAppCapture, RegistryValueKind.DWord);
            using (var k2 = Registry.CurrentUser.OpenSubKey(GameConfigPath, true))
                k2?.SetValue("GameDVR_Enabled", _originalGameDvr, RegistryValueKind.DWord);
            _wasAltered = false;
        }
        catch { }
    }
}
