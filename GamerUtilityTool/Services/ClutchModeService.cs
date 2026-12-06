using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>
/// Pro feature — "Clutch Mode". While active, a low-level keyboard hook swallows
/// the Left/Right Windows keys so an accidental tap can't minimise a fullscreen
/// game mid-clutch. It is engaged ONLY when the user has enabled it AND a game is
/// detected, and removed the moment either condition ends.
///
/// THREADING: the hook runs on its own TIME_CRITICAL thread
/// (<see cref="LowLevelKeyboardHook"/>) instead of the WPF UI thread, so a busy UI or a
/// CPU-hungry game can never delay the user's keystrokes. Enable/Disable work from any thread.
/// </summary>
public sealed class ClutchModeService : IDisposable
{
    private readonly LowLevelKeyboardHook _hook;

    public bool IsActive => _hook.IsRunning;

    public ClutchModeService() => _hook = new LowLevelKeyboardHook("Clutch hook", OnKey);

    /// <summary>Installs the Win-key blocking hook (idempotent).</summary>
    public void Enable() => _hook.Start();

    /// <summary>Removes the hook (idempotent).</summary>
    public void Disable() => _hook.Stop();

    // Swallow both key-down and key-up for the Win keys; everything else passes through.
    private static bool OnKey(int message, in KBDLLHOOKSTRUCT data)
        => data.vkCode is Win32Constants.VK_LWIN or Win32Constants.VK_RWIN;

    public void Dispose() => Disable();
}
