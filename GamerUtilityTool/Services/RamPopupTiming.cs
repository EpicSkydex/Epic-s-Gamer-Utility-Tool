using GamerUtilityTool.Models;

namespace GamerUtilityTool.Services;

/// <summary>
/// Timeline of the RAM-clean "freed" popup, shared by the popup itself and by the
/// coordinator (which keeps the heavy in-game engage off the CPU while it animates).
/// </summary>
public static class RamPopupTiming
{
    /// <summary>Spawn float-up + fade-in.</summary>
    public const int SpawnMs = 500;
    /// <summary>How long the full ring stays on screen after the fill.</summary>
    public const int HoldMs = 1200;
    /// <summary>Float-away + fade-out.</summary>
    public const int FadeMs = 500;

    /// <summary>Ring fill / counter duration — the user's "popup duration" setting.</summary>
    public static int FillMs(AppConfig c) => Math.Clamp(c.PopupDurationMs, 800, 6000);

    /// <summary>From show to close.</summary>
    public static int LifetimeMs(AppConfig c) => FillMs(c) + HoldMs + FadeMs;
}
