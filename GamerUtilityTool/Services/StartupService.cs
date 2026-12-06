using System.Diagnostics;

namespace GamerUtilityTool.Services;

/// <summary>
/// Manages elevated auto-start via the Windows Task Scheduler.
///
/// We deliberately do NOT use the Run registry key or the Startup folder: those
/// cannot launch an app elevated without a UAC prompt at every logon. A scheduled
/// task with "Run with highest privileges" (/RL HIGHEST) triggered "at logon"
/// (/SC ONLOGON) starts the tool silently and already-elevated — exactly what a
/// background optimizer needs.
/// </summary>
public sealed class StartupService
{
    private const string TaskName = "GamerUtilityTool Autostart";

    private static string ExePath =>
        Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName!;

    /// <summary>True if the scheduled task currently exists.</summary>
    public bool IsInstalled()
        => RunSchtasks($"/Query /TN \"{TaskName}\"").exitCode == 0;

    /// <summary>Creates (or replaces) the elevated logon task. Returns true on success.</summary>
    public bool Install()
    {
        // /TR value is double-quoted so a path containing spaces (or the "´" in
        // this folder name) survives Task Scheduler's own command parsing.
        string args =
            $"/Create /TN \"{TaskName}\" /TR \"\\\"{ExePath}\\\"\" /SC ONLOGON /RL HIGHEST /F";
        return RunSchtasks(args).exitCode == 0;
    }

    /// <summary>Removes the logon task. Returns true on success.</summary>
    public bool Uninstall()
        => RunSchtasks($"/Delete /TN \"{TaskName}\" /F").exitCode == 0;

    private static (int exitCode, string output) RunSchtasks(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p is null) return (-1, string.Empty);
            string outp = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            return (p.ExitCode, outp);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Startup] schtasks failed: {ex.Message}");
            return (-1, ex.Message);
        }
    }
}
