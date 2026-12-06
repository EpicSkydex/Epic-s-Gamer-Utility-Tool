using System.Diagnostics;
using System.Windows.Threading;

namespace GamerUtilityTool.Services;

/// <summary>
/// Generic "watch these executables and lock them to High priority" engine. The same
/// priority logic the gaming path uses (<see cref="ProcessPriorityManager"/>) is reused
/// here — Normal mode feeds it games, Server mode feeds it PalServer/java/srcds/etc.
///
/// Safety: every PID it boosts is tracked, and <see cref="Stop"/> reverts them all to
/// Normal, so nothing is left elevated when the feature is turned off.
/// </summary>
public sealed class ProcessOptimizerService : IDisposable
{
    private readonly ProcessPriorityManager _priority = new();
    private readonly DispatcherTimer _timer;
    private readonly HashSet<int> _boosted = new();
    private List<string> _targets = new();

    public ProcessOptimizerService(int pollSeconds = 5)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(Math.Max(2, pollSeconds))
        };
        _timer.Tick += (_, _) => Scan();
    }

    /// <summary>Sets the executable names to watch (with or without ".exe").</summary>
    public void SetTargets(IEnumerable<string> exeNames)
        => _targets = exeNames.Select(Strip).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public void Start()
    {
        _timer.Start();
        Scan();
    }

    public void Stop()
    {
        _timer.Stop();
        RevertAll();
    }

    private void Scan()
    {
        foreach (string name in _targets)
        {
            Process[] matches;
            try { matches = Process.GetProcessesByName(name); }
            catch { continue; }
            foreach (Process p in matches)
            {
                try { if (_boosted.Add(p.Id)) _priority.SetHighPriority(p.Id); }
                finally { p.Dispose(); }
            }
        }
        _boosted.RemoveWhere(pid => !IsAlive(pid)); // forget processes that have exited
    }

    private void RevertAll()
    {
        foreach (int pid in _boosted) _priority.RevertToNormalPriority(pid);
        _boosted.Clear();
    }

    private static bool IsAlive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch { return false; }
    }

    private static string Strip(string name)
    {
        name = name.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    public void Dispose() => Stop();
}
