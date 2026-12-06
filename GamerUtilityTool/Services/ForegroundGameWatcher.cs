using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>
/// Polls the foreground window while a game is running and reports whether the game
/// currently owns it. The Smart Process Pauser and the High-priority boost use this so they
/// ONLY act while you are actively in the game: they engage (boost + eco + freeze) when the
/// game window is focused, and fully revert the instant you tab out — to a browser, YouTube,
/// Steam, the tray, the desktop or this tool's own dashboard — so a game merely being open in
/// the background never throttles what you're doing. They re-engage when you return.
///
/// ASYMMETRIC TIMING — the key to alt-tab feeling instant:
///   • Leaving the game is acted on at the FIRST poll that sees it (≤ 100 ms). Thawing /
///     restoring is cheap, and the user is about to look at that app — the old 600 ms
///     debounce left it frozen (and the game at High priority) right when it was needed.
///     The Alt+Tab switcher itself belongs to Explorer, so the thaw already starts while
///     the user is still picking a window.
///   • Returning to the game must hold for <see cref="RefocusStableMs"/> before the heavy
///     engage (process snapshot + freeze) runs again. A quick look at Discord and back, or a
///     fullscreen game flickering the foreground for a frame, therefore costs nothing.
///
/// A game whose window belongs to a child / same-named process (Unreal "Game.exe" launching
/// "Game-Win64-Shipping.exe", multi-process games) still counts as the game; the callbacks
/// receive the PID that actually owns the window.
///
/// CONCURRENCY: the timer is ONE-SHOT and re-armed only after a tick has completed, so two
/// ticks (and therefore two engage/revert runs) can never overlap — a periodic
/// System.Threading.Timer would happily start a second callback while the first was still
/// walking the process list. <see cref="StopAndWait"/> blocks until an in-flight tick is done,
/// so nothing can be frozen AFTER the caller has started reverting.
/// </summary>
public sealed class ForegroundGameWatcher : IDisposable
{
    private const int PollMs = 100;
    private const long RefocusStableMs = 1500;

    private readonly System.Threading.Timer _timer;
    private readonly Func<int> _gamePid;
    private readonly string? _gameName;
    private readonly Action<int> _onGameFocused;    // arg: PID owning the game window → engage
    private readonly Action<int> _onGameUnfocused;  // arg: PID now in front → revert, that app first
    private readonly object _tickGate = new();      // held for the whole tick incl. the callback

    // Tick state — only touched while holding _tickGate.
    private bool? _committed;   // the state we've actually acted on
    private long _focusSince;   // TickCount64 when the game (re)gained the foreground; 0 = not focused
    private long _notBefore;    // never engage before this TickCount64 (launch popup still animating)
    private int _lastFgPid;     // memo for IsGameProcess — only re-checked when the foreground PID changes
    private bool _lastFgIsGame;

    private volatile bool _running;

    public ForegroundGameWatcher(Func<int> gamePid, string? gameName,
        Action<int> onGameFocused, Action<int> onGameUnfocused)
    {
        _gamePid = gamePid;
        _gameName = gameName;
        _onGameFocused = onGameFocused;
        _onGameUnfocused = onGameUnfocused;
        _timer = new System.Threading.Timer(Tick, null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <param name="engageDelayMs">
    /// Earliest first engage, from now. Used while the launch RAM-clean popup animates: the
    /// High-priority boost and the freeze would otherwise compete with it for the CPU at the
    /// exact moment it is on screen (a High-priority game loading on every core starves a
    /// Normal-priority animation → it stutters). Leaving the game is never delayed.
    /// </param>
    public void Start(int engageDelayMs = 0)
    {
        lock (_tickGate)
        {
            _committed = null;
            _focusSince = 0;
            _notBefore = Environment.TickCount64 + Math.Max(0, engageDelayMs);
            _lastFgPid = 0;
            _lastFgIsGame = false;
            _running = true;
        }
        _timer.Change(0, Timeout.Infinite);
    }

    /// <summary>
    /// Stops polling and WAITS for an in-flight tick (and its engage/revert) to finish.
    /// Call it off the UI thread — an engage can take a moment.
    /// </summary>
    public void StopAndWait()
    {
        _running = false;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        lock (_tickGate) { /* barrier: returns once no tick is running */ }
    }

    private void Tick(object? _)
    {
        if (!Monitor.TryEnter(_tickGate)) return;
        try
        {
            if (!_running) return;

            int gpid = _gamePid();
            if (gpid <= 0) return;

            // NULL foreground = a window is mid-(de)activation. No information — wait.
            IntPtr hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return;
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint fpidRaw);
            int fpid = (int)fpidRaw;

            // NOTE: our OWN windows deliberately count as "not the game". The overlays (OSD,
            // RAM popup) are WS_EX_NOACTIVATE and can never become the foreground, so the
            // only own windows that do are the dashboard and the tray menu — and those must
            // get the CPU back (and a thawed system) like any other app the user switches to.
            bool focused = fpid == gpid || IsGameProcess(fpid, gpid);
            long now = Environment.TickCount64;

            if (!focused)
            {
                _focusSince = 0;
                if (_committed == false) return;
                _committed = false;
                _onGameUnfocused(fpid); // immediately — see class remarks
                return;
            }

            if (_committed == true) return;
            if (_focusSince == 0) _focusSince = now;
            if (now - _focusSince < RefocusStableMs || now < _notBefore) return;

            _committed = true;
            _onGameFocused(fpid);
        }
        catch { /* transient — try again next tick */ }
        finally
        {
            Monitor.Exit(_tickGate);
            if (_running) _timer.Change(PollMs, Timeout.Infinite);
        }
    }

    /// <summary>
    /// True when <paramref name="pid"/> is part of the game: same exe name, or a descendant
    /// of the game process. Deliberately NOT its ancestors (Steam / Explorer launched it —
    /// switching to those must count as leaving the game). Memoized per foreground PID, so
    /// the snapshot only runs when the foreground app actually changes.
    /// </summary>
    private bool IsGameProcess(int pid, int gamePid)
    {
        if (pid <= 4) return false;
        if (pid == _lastFgPid) return _lastFgIsGame;

        bool result = false;
        ProcessSnapshot snap = ProcessSnapshot.Take();
        if (snap.TryGet(pid, out ProcessEntry entry))
        {
            if (!string.IsNullOrEmpty(_gameName) &&
                entry.Name.Equals(ProcessSnapshot.StripExe(_gameName), StringComparison.OrdinalIgnoreCase))
            {
                result = true;
            }
            else
            {
                // Walk up the parent chain (bounded — PID reuse can create cycles).
                int cur = entry.ParentPid;
                for (int depth = 0; depth < 8 && cur > 4; depth++)
                {
                    if (cur == gamePid) { result = true; break; }
                    if (!snap.TryGet(cur, out ProcessEntry parent) || parent.ParentPid == cur) break;
                    cur = parent.ParentPid;
                }
            }
        }

        _lastFgPid = pid;
        _lastFgIsGame = result;
        return result;
    }

    public void Dispose()
    {
        _running = false;
        _timer.Dispose();
    }
}
