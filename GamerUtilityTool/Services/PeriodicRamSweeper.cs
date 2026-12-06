using System.Diagnostics;
using System.Threading;

namespace GamerUtilityTool.Services;

/// <summary>
/// Pro feature — runs the standby-list / working-set flush automatically every
/// X minutes, but ONLY while a game is actively running, to fight memory-leak
/// stutter in long sessions. The clean action is injected so this stays decoupled
/// from the memory service.
///
/// Adapted from the supplied snippet: <see cref="Configure"/> lets the interval
/// and enabled-state change at runtime (the original Start was one-shot).
/// </summary>
public sealed class PeriodicRamSweeper : IDisposable
{
    private readonly Action _cleanRamAction;
    private readonly object _gate = new();

    private Timer? _timer;
    private bool _enabled;
    private bool _isGameActive;
    private int _minutes = -1;

    public PeriodicRamSweeper(Action cleanRamAction) => _cleanRamAction = cleanRamAction;

    /// <summary>
    /// Applies the latest config: starts/stops the timer and re-arms it when the
    /// interval changes. Safe to call repeatedly.
    /// </summary>
    public void Configure(bool enabled, int intervalMinutes)
    {
        intervalMinutes = Math.Clamp(intervalMinutes, 1, 120);

        lock (_gate)
        {
            _enabled = enabled;

            if (!enabled)
            {
                StopTimerLocked();
                return;
            }

            if (_timer is null || intervalMinutes != _minutes)
            {
                _minutes = intervalMinutes;
                StopTimerLocked();
                TimeSpan interval = TimeSpan.FromMinutes(intervalMinutes);
                _timer = new Timer(ExecuteSweep, null, interval, interval);
                Debug.WriteLine($"[RamSweeper] Armed: every {intervalMinutes} min (in-game only).");
            }
        }
    }

    /// <summary>Tells the sweeper whether a game is currently running.</summary>
    public void SetGameState(bool isGameRunning) => _isGameActive = isGameRunning;

    private void ExecuteSweep(object? state)
    {
        if (_enabled && _isGameActive)
        {
            Debug.WriteLine("[RamSweeper] Game active — running periodic standby flush.");
            try { _cleanRamAction(); }
            catch (Exception ex) { Debug.WriteLine($"[RamSweeper] sweep failed: {ex.Message}"); }
        }
    }

    private void StopTimerLocked()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public void Dispose()
    {
        lock (_gate) StopTimerLocked();
    }
}
