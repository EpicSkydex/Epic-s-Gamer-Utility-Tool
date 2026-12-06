namespace GamerUtilityTool.Models;

/// <summary>How the OSD arranges its hardware metrics.</summary>
/// <remarks>
/// Values are appended (never reordered) — they are persisted by index in the config,
/// and the OSD layout ComboBox binds to that index via <c>OsdLayoutModeIndex</c>.
/// </remarks>
public enum OsdLayoutMode
{
    /// <summary>Stacked vertically, inside the background card.</summary>
    List,
    /// <summary>Side-by-side horizontally, inside the background card.</summary>
    Block,
    /// <summary>Identical to <see cref="List"/> but with the background card/border removed — text only.</summary>
    MinimalList,
    /// <summary>Identical to <see cref="Block"/> but with the background card/border removed — text only.</summary>
    MinimalBlock,
    /// <summary>FPS number only, Razer-green with a drop shadow, no card — Razer Cortex style.</summary>
    Cortex
}
