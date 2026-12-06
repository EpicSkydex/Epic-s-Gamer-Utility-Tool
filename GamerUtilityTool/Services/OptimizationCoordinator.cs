using System.Windows;
using GamerUtilityTool.Models;

namespace GamerUtilityTool.Services;

/// <summary>
/// The orchestration brain. Subscribes to the <see cref="GameDetectionService"/>
/// and drives every enabled feature into its "Optimization" state on game start
/// and back to "Normal" on game exit. Each step is independently gated by the
/// matching toggle in <see cref="AppConfig"/>, so the tool is fully modular.
///
/// UI-facing results are surfaced via events that are always marshalled to the UI
/// thread; the heavy/blocking work (powercfg, working-set sweep) runs off-thread
/// so the tray UI never janks.
/// </summary>
public sealed class OptimizationCoordinator : IDisposable
{
    private readonly ConfigService _config;
    private readonly GameDetectionService _detection;
    private readonly MemoryCleanerService _memory;
    private readonly PowerPlanService _power;
    private readonly ProcessPauserService _pauser;
    private readonly ProcessPriorityManager _priority = new();
    private readonly PeriodicRamSweeper _sweeper;
    private readonly ClutchModeService _clutch = new();
    private readonly NetworkOptimizer _network = new();
    private readonly TimerResolutionManager _timerRes = new();
    private readonly MouseAccelerationManager _mouseAccel = new();
    private readonly GameDvrManager _gameDvr = new();
    private readonly AccessibilityKeysManager _a11yKeys = new();
    private readonly BackgroundServicePauser _svcPauser = new();
    private readonly TcpOptimizer _tcp = new();
    private volatile bool _networkThrottled; // true while we've disabled throttling
    private ForegroundGameWatcher? _foregroundWatcher; // alt-tab wake for the process pauser

    // Game start/stop transitions run strictly one after another. Without this, a game that
    // exits while its start sequence is still awaiting (power plan, services) let the start
    // finish AFTER the revert — leaving the gaming power plan / stopped services behind.
    private Task _transition = Task.CompletedTask;
    private readonly CpuAffinityService _gameAffinity = new(); // opt-in game core isolation

    private AppConfig Cfg => _config.Config;

    /// <summary>Raised (on UI thread) after a clean, carrying the bytes freed.</summary>
    public event Action<MemoryCleanResult>? MemoryCleaned;
    /// <summary>Raised (on UI thread) when the optimization state engages.</summary>
    public event Action<GameInfo>? OptimizationStarted;
    /// <summary>Raised (on UI thread) when the optimization state reverts.</summary>
    public event Action? OptimizationEnded;

    public OptimizationCoordinator(
        ConfigService config,
        GameDetectionService detection,
        MemoryCleanerService memory,
        PowerPlanService power,
        ProcessPauserService pauser)
    {
        _config = config;
        _detection = detection;
        _memory = memory;
        _power = power;
        _pauser = pauser;

        // Periodic in-game sweep — GENTLE so it never lags the game: it does NOT trim
        // working sets (that evicts the game's pages → stutter), and it only purges the
        // standby cache when free RAM is actually low (<25%), so the brief stall almost
        // never happens mid-match. No popup.
        _sweeper = new PeriodicRamSweeper(() =>
        {
            if (Cfg.PurgeStandbyList && _memory.AvailablePercent() < 25.0)
                _memory.PurgeStandbyOnly();
        });

        _detection.GameStarted += OnGameStarted;
        _detection.GameStopped += OnGameStopped;
    }

    /// <summary>Re-applies the periodic-sweeper config (enabled + interval). Call on startup and when settings change.</summary>
    public void ReconfigurePeriodicSweep()
        => _sweeper.Configure(Cfg.PeriodicSweepEnabled, Cfg.PeriodicSweepMinutes);

    /// <summary>
    /// Engages Clutch Mode (Win-key block) only when it is enabled AND a game is
    /// active; disables it otherwise. Call on game start/stop and on toggle.
    /// The hook runs on its own thread, so this is safe from any thread.
    /// </summary>
    public void RefreshClutch()
    {
        if (Cfg.ClutchModeEnabled && _detection.IsGaming) _clutch.Enable();
        else _clutch.Disable();
    }

    /// <summary>Apply the idle power/parking profile once at startup (no game yet).</summary>
    public void InitializeIdleState()
    {
        ReconfigurePeriodicSweep();
        if (!Cfg.MasterEnabled || !Cfg.PowerPlanEnabled) return;
        _ = Task.Run(() => _power.ApplyIdleState(Cfg.IdlePowerPlan, ParkOnIdle, Cfg.IdleMinUnparkedPercent));
    }

    // BUG FIX: the "CPU Core Director" master toggle was bound in the UI but never
    // consulted — parking followed the two sub-switches alone. It now gates both.
    private bool UnparkOnGame => Cfg.CpuCoreDirectorEnabled && Cfg.UnparkCoresOnGame;
    private bool ParkOnIdle => Cfg.CpuCoreDirectorEnabled && Cfg.ParkCoresOnIdle;

    // ----------------------------------------------------- state transitions

    // Both handlers run on the UI thread (the detector posts there), so chaining needs no lock.
    private void OnGameStarted(GameInfo game) => _transition = Chain(_transition, () => StartAsync(game));
    private void OnGameStopped(GameInfo game) => _transition = Chain(_transition, () => StopAsync(game));

    private static async Task Chain(Task previous, Func<Task> next)
    {
        try { await previous; }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[Coordinator] transition failed: {ex}"); }
        try { await next(); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[Coordinator] transition failed: {ex}"); }
    }

    private async Task StartAsync(GameInfo game)
    {
        if (!Cfg.MasterEnabled) return;

        _pauser.BeginSession();

        // 0) Instant, cheap tweaks — OFF the UI thread. Some of them broadcast setting
        //    changes to every window (mouse) or touch the registry; at game start the game's
        //    own window is often busy loading, and a broadcast that waits for it froze the UI
        //    thread — and with it the RAM popup and the OSD — right when they appear.
        //    NOTE: the High-priority boost is NOT here any more: it follows the game's focus
        //    (see the foreground watcher below), so a backgrounded game never starves the
        //    app you tabbed to.
        await Task.Run(() =>
        {
            // Opt-in: pin the game to all cores except the background slice (experimental).
            if (Cfg.GameCoreIsolationEnabled) _gameAffinity.ApplyGame(game.Pid);
            if (Cfg.NetworkOptimizationEnabled)
            {
                _network.DisableThrottling();
                _networkThrottled = true;
            }
            if (Cfg.TimerResolutionEnabled) _timerRes.EnableMaximumResolution();
            if (Cfg.MouseRawInputEnabled) _mouseAccel.DisableAcceleration();
            if (Cfg.GameDvrSuppressEnabled) _gameDvr.DisableGameDvr();
            if (Cfg.DisableAccessibilityKeys) _a11yKeys.Disable();
        });
        RefreshClutch();              // engage Win-key block if enabled (own hook thread)
        _sweeper.SetGameState(true);

        // 1) The Cortex-style launch boost: RAM clean + "freed" animation, FIRST - before
        //    any slower step - so it lands while the game is starting up, not seconds later
        //    in its menu or mid-match. Only when the game was caught right at launch: a clean
        //    against a game that is already running is what made it hang and stutter, so a
        //    late detection (e.g. the first time a game is seen, via fullscreen) skips it.
        //    The game's whole process tree is protected from the trim either way, and (by
        //    default) so is every app with an open window — see KeepOpenAppsResponsive.
        long engageNotBefore = 0;
        if (Cfg.MemoryCleanerEnabled && game.AtLaunch)
        {
            bool keepOpenApps = Cfg.KeepOpenAppsResponsive;
            HashSet<int> protectedPids = await Task.Run(() =>
            {
                ProcessSnapshot snap = ProcessSnapshot.Take();
                HashSet<int> set = snap.GetGameTree(game.Pid, game.ProcessName);
                if (keepOpenApps) set.UnionWith(snap.GetOpenAppProcesses());
                return set;
            });
            MemoryCleanResult result = await _memory.CleanAsync(Cfg.PurgeStandbyList, protectedPids);
            Raise(() => MemoryCleaned?.Invoke(result));

            // The popup is about to animate: keep the boost + freeze from competing with it.
            if (Cfg.ShowCleanPopup && result.FreedBytes > 0)
                engageNotBefore = Environment.TickCount64 + RamPopupTiming.LifetimeMs(Cfg);
        }

        // Everything the user can see (OSD, status, FPS counter) is ready - tell the UI
        // now instead of after the slow steps below.
        Raise(() => OptimizationStarted?.Invoke(game));

        // System tweaks that touch services / registry - run off the UI thread.
        if (Cfg.PauseBackgroundServices || Cfg.ForceTcpNoDelay)
            await Task.Run(() =>
            {
                if (Cfg.PauseBackgroundServices) _svcPauser.PauseAll();
                if (Cfg.ForceTcpNoDelay) _tcp.Apply();
            });

        // 2) Power plan + core unparking (off-thread; powercfg is blocking).
        if (Cfg.PowerPlanEnabled)
            await Task.Run(() => _power.ApplyGamingState(UnparkOnGame));

        // 3) Focus-driven tweaks: the High-priority boost and the Smart Process Pauser
        //    (comms/streaming apps → Efficiency mode, ticked hogs → deep freeze). They only
        //    apply WHILE YOU ARE ACTIVELY IN THE GAME (its window is the foreground). The
        //    instant you tab out — to a browser, YouTube, Steam, the tray or this dashboard —
        //    EVERYTHING is restored (priority back, apps thawed, the app you switched to
        //    first); tab back into the game and it re-engages after a short settle time.
        if (Cfg.ProcessPauserEnabled || Cfg.AutoHighPriorityEnabled)
        {
            bool pin = Cfg.BackgroundCoreIsolationEnabled;
            _foregroundWatcher = new ForegroundGameWatcher(
                () => game.Pid,
                game.ProcessName,
                onGameFocused: focusedPid =>
                {
                    if (Cfg.AutoHighPriorityEnabled) _priority.Boost(focusedPid);
                    if (Cfg.ProcessPauserEnabled)
                        _pauser.EngageGamingMode(Cfg.PauseSelectedProcesses, Cfg.SuspendWhitelist, game.ProcessName,
                            game.Pid, Cfg.AutoEcoCommsWhileGaming, pin, Cfg.TrimFrozenAppsRam);
                },
                onGameUnfocused: foregroundPid =>
                {
                    _priority.RestoreAll();                           // CPU back to the app in front — instantly
                    if (_pauser.HasActive) _pauser.RevertAll(foregroundPid); // that app thaws first
                });
            int delay = engageNotBefore == 0 ? 0 : (int)Math.Max(0, engageNotBefore - Environment.TickCount64);
            _foregroundWatcher.Start(delay);
        }
    }

    private async Task StopAsync(GameInfo game)
    {
        // 0) Pro: stop sweeper, clutch.
        _sweeper.SetGameState(false);
        _clutch.Disable();

        // 1) FIRST thaw everything the pauser touched. The alt-tab watcher is stopped and
        //    an in-flight engage is awaited (off the UI thread), so nothing can be re-frozen
        //    after this; and every frozen window is alive again BEFORE the steps below
        //    notify all windows of setting changes.
        ForegroundGameWatcher? watcher = _foregroundWatcher;
        _foregroundWatcher = null;
        await Task.Run(() =>
        {
            watcher?.StopAndWait();
            watcher?.Dispose();
            // Always - even if the toggle was turned off mid-session, we must not leave
            // processes suspended or throttled.
            if (_pauser.HasActive) _pauser.RevertAll();
            _priority.RestoreAll(forget: true);
        });

        // 2) Every other revert — off the UI thread (registry, SPI, services). They revert
        //    only if they were actually applied (internal guards), so it's safe to call them
        //    even if a toggle was switched off mid-session.
        await Task.Run(() =>
        {
            _gameAffinity.RestoreAll(); // undo game core isolation (no-op if it wasn't applied)
            if (_networkThrottled)
            {
                _network.RestoreOriginal(); // pre-game value, NOT the hard default — keeps the Latency tweak intact
                _networkThrottled = false;
            }
            _timerRes.RevertResolution();
            _mouseAccel.RevertAcceleration();
            _gameDvr.RevertGameDvr();
            _a11yKeys.Revert();
            _svcPauser.ResumeAll();
            _tcp.Revert();
        });

        // 3) Restore the idle power/parking profile.
        if (Cfg.PowerPlanEnabled)
            await Task.Run(() => _power.ApplyIdleState(Cfg.IdlePowerPlan, ParkOnIdle, Cfg.IdleMinUnparkedPercent));

        Raise(() => OptimizationEnded?.Invoke());
    }

    /// <summary>
    /// Manual "Clean now" button handler. If a game is running, its process tree is
    /// protected from the trim so a manual clean can't make it stutter.
    /// </summary>
    public async Task<MemoryCleanResult> CleanNowAsync()
    {
        GameInfo? game = _detection.ActiveGame;
        HashSet<int>? protectedPids = game is null
            ? null
            : await Task.Run(() => ProcessSnapshot.Take().GetGameTree(game.Pid, game.ProcessName));
        MemoryCleanResult result = await _memory.CleanAsync(Cfg.PurgeStandbyList, protectedPids);
        Raise(() => MemoryCleaned?.Invoke(result));
        return result;
    }

    /// <summary>Marshals an action onto the UI dispatcher (events touch the UI).</summary>
    private static void Raise(Action action)
    {
        var app = Application.Current;
        if (app is null) { action(); return; }
        if (app.Dispatcher.CheckAccess()) action();
        else app.Dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        _sweeper.Dispose();
        _foregroundWatcher?.StopAndWait();
        _foregroundWatcher?.Dispose();
        _priority.RestoreAll(forget: true); // never leave the game at High after we exit
        _gameAffinity.RestoreAll(); // never leave the game pinned after we exit
        _clutch.Disable();
        // Ensure we never leave any system-wide tweak applied after we exit.
        if (_networkThrottled)
        {
            _network.RestoreOriginal();
            _networkThrottled = false;
        }
        _timerRes.RevertResolution();
        _mouseAccel.RevertAcceleration();
        _gameDvr.RevertGameDvr();
        _a11yKeys.Revert();
        _svcPauser.ResumeAll();
        _tcp.Revert();
    }
}
