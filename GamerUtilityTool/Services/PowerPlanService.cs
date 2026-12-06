using System.Diagnostics;
using System.Text.RegularExpressions;
using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>
/// Feature #3 — Smart Power Plan + CPU Core Director.
///
/// Activation is done with the native <c>PowerSetActiveScheme</c> (instant, no
/// flicker). The plumbing that has no clean public API — creating the hidden
/// "Ultimate Performance" scheme and editing the core-parking value — is done by
/// shelling out to <c>powercfg</c>.
///
/// All scheme lookups use the well-known, language-independent GUIDs, because
/// scheme display names are localised (this matters on non-English Windows).
/// </summary>
public sealed class PowerPlanService
{
    // Canonical, language-independent scheme GUIDs.
    private static readonly Guid Balanced       = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid PowerSaver      = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid UltimateSeed    = new("e9a42b02-d5df-448d-aa00-03f14749eb61");

    // Core-parking power setting coordinates (subgroup + setting GUIDs).
    private static readonly Guid SubProcessor   = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid CpMinCores     = new("0cc5b647-c1df-4637-891a-dec35c318583"); // "min unparked cores %"

    private Guid? _resolvedUltimate;   // cached for the session
    private Guid? _previousScheme;      // so we can restore exactly what was active

    /// <summary>Switches to Ultimate Performance and unparks all cores.</summary>
    public void ApplyGamingState(bool unparkAllCores)
    {
        _previousScheme ??= GetActiveScheme();

        Guid ultimate = EnsureUltimateScheme();

        if (unparkAllCores)
        {
            // 100% min cores == nothing is ever parked while gaming.
            SetCoreParkingMinCores(ultimate, 100);
        }

        SetActiveScheme(ultimate);
    }

    /// <summary>
    /// Restores the idle plan and (optionally) configures aggressive core parking
    /// to drop temperatures/power when no game is running.
    /// </summary>
    public void ApplyIdleState(string idlePlanName, bool parkIdleCores, int idleMinUnparkedPercent)
    {
        Guid idle = idlePlanName.Equals("PowerSaver", StringComparison.OrdinalIgnoreCase)
            ? PowerSaver
            : Balanced;

        if (parkIdleCores)
        {
            int pct = Math.Clamp(idleMinUnparkedPercent, 0, 100);
            SetCoreParkingMinCores(idle, pct);
        }

        SetActiveScheme(idle);
        _previousScheme = null;
    }

    // ---------------------------------------------------------------- helpers

    private Guid GetActiveScheme()
    {
        if (NativeMethods.PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr) == 0 && ptr != IntPtr.Zero)
        {
            try { return System.Runtime.InteropServices.Marshal.PtrToStructure<Guid>(ptr); }
            finally { /* buffer is owned by the system; freeing via LocalFree is optional here */ }
        }
        return Balanced;
    }

    private void SetActiveScheme(Guid scheme)
    {
        Guid g = scheme;
        uint rc = NativeMethods.PowerSetActiveScheme(IntPtr.Zero, ref g);
        if (rc != 0)
        {
            // Fall back to powercfg if the native call is refused for any reason.
            RunPowercfg($"/setactive {scheme:D}");
        }
    }

    /// <summary>
    /// Returns the GUID of the Ultimate Performance scheme, creating it if the
    /// machine doesn't expose it yet. Cached after first resolution.
    /// </summary>
    private Guid EnsureUltimateScheme()
    {
        if (_resolvedUltimate is { } cached) return cached;

        var existing = ListSchemeGuids();
        if (existing.Contains(UltimateSeed))
        {
            _resolvedUltimate = UltimateSeed;
            return UltimateSeed;
        }

        // Duplicate the hidden seed scheme. The new scheme usually inherits the
        // same GUID, but we parse the output to be safe across Windows builds.
        string output = RunPowercfg($"-duplicatescheme {UltimateSeed:D}");
        Match m = Regex.Match(output, "([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
        Guid resolved = m.Success ? Guid.Parse(m.Value) : UltimateSeed;

        _resolvedUltimate = resolved;
        return resolved;
    }

    /// <summary>
    /// Sets "Processor performance core parking min cores" for both AC and DC on
    /// the given scheme. 100 = never park; lower = park more idle cores.
    /// </summary>
    private void SetCoreParkingMinCores(Guid scheme, int percent)
    {
        RunPowercfg($"-setacvalueindex {scheme:D} {SubProcessor:D} {CpMinCores:D} {percent}");
        RunPowercfg($"-setdcvalueindex {scheme:D} {SubProcessor:D} {CpMinCores:D} {percent}");
        // Re-activate so the changed parking value takes effect immediately.
        RunPowercfg($"-setactive {scheme:D}");
    }

    private static List<Guid> ListSchemeGuids()
    {
        var guids = new List<Guid>();
        string output = RunPowercfg("/list");
        foreach (Match m in Regex.Matches(output,
                     "([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})"))
        {
            if (Guid.TryParse(m.Value, out Guid g)) guids.Add(g);
        }
        return guids;
    }

    private static string RunPowercfg(string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powercfg.exe",
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return string.Empty;
            string outp = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return outp;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[PowerPlan] powercfg {args} failed: {ex.Message}");
            return string.Empty;
        }
    }
}
