namespace GamerUtilityTool.Models;

/// <summary>How risky a tweak is — drives the coloured badge in the UI.</summary>
public enum TweakRisk { Safe, Balanced }

/// <summary>Registry root a tweak writes to.</summary>
public enum RegHive { HKLM, HKCU }

/// <summary>
/// A single reversible optimization. Modelled after Krypt Tweaker's declarative tweak
/// definition: metadata for the UI badges plus three side-effect delegates. Everything
/// here is reversible by design — there is intentionally no "delete an app" style tweak.
/// </summary>
public sealed class Tweak
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public TweakRisk Risk { get; init; } = TweakRisk.Safe;
    public bool RequiresAdmin { get; init; }
    public bool RequiresReboot { get; init; }

    /// <summary>Reads the current on/off state from the system.</summary>
    public Func<bool> ReadEnabled { get; init; } = () => false;

    /// <summary>Turns the tweak on.</summary>
    public Action Apply { get; init; } = () => { };

    /// <summary>Restores the Windows default.</summary>
    public Action Revert { get; init; } = () => { };
}

/// <summary>A named one-click bundle of tweak ids (Safe Optimize, Competitive, ...).</summary>
public sealed class TweakPreset
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public TweakRisk Risk { get; init; } = TweakRisk.Safe;
    public string[] TweakIds { get; init; } = Array.Empty<string>();
}
