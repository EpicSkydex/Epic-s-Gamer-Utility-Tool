namespace GamerUtilityTool.Models;

/// <summary>
/// On-disk snapshot of every Windows setting Server Mode changed, so it can be
/// restored EXACTLY — even across the app restart that entering/leaving server mode
/// performs. This is the backbone of the "everything reverts" safety guarantee.
/// </summary>
public sealed class ServerStateBackup
{
    /// <summary>Original start mode + running state of every service we touched.</summary>
    public List<ServiceBackup> Services { get; set; } = new();

    /// <summary>True if we changed the NetworkThrottlingIndex.</summary>
    public bool NetworkThrottlingApplied { get; set; }

    /// <summary>Original NetworkThrottlingIndex (null = the value did not exist before).</summary>
    public int? OriginalNetworkThrottlingIndex { get; set; }

    /// <summary>True if TCP No-Delay was applied (revert = delete the values we added).</summary>
    public bool TcpApplied { get; set; }

    /// <summary>True if we switched the active power scheme.</summary>
    public bool PowerApplied { get; set; }

    /// <summary>Original active power-scheme GUID, to restore exactly on revert.</summary>
    public string? OriginalPowerSchemeGuid { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>Original state of a single Windows service before Server Mode disabled it.</summary>
public sealed class ServiceBackup
{
    public string Name { get; set; } = "";

    /// <summary>"Boot" | "System" | "Automatic" | "Manual" | "Disabled".</summary>
    public string StartMode { get; set; } = "Manual";

    /// <summary>Whether the service was running, so we can restart it on revert.</summary>
    public bool WasRunning { get; set; }
}
