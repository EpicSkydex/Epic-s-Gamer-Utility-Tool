using System.Diagnostics;
using System.Windows.Threading;
using GamerUtilityTool.Models;
using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>
/// Identifies the game that triggered the optimization state.
/// <paramref name="AtLaunch"/> is true only when the game was caught right after its process
/// started — the one moment where the Cortex-style RAM boost (+ "freed" animation) helps
/// instead of hurting. A game found later (already in its menu / in a match, or already
/// running when this tool started) gets every other optimization but no RAM clean.
/// </summary>
public sealed record GameInfo(int Pid, string ProcessName, bool ViaFullscreen, bool AtLaunch);

/// <summary>
/// Feature #1 — Game Detection Engine.
///
/// A game is detected when EITHER:
///   • a process whose name is on the user's watch list is running, OR
///   • <see cref="AppConfig.DetectFullscreen"/> is on and the foreground window
///     covers an entire monitor (exclusive/borderless fullscreen).
///
/// A game found via fullscreen is LEARNED: its exe is reported through
/// <see cref="GameLearned"/> so it joins the watch list, and from the next launch on it is
/// caught the moment its process starts (like Razer Cortex's game library) instead of
/// whenever its window first goes fullscreen — which for e.g. Minecraft is the main menu
/// or the world itself.
///
/// Once detected, the game is tracked by PID and considered active until that
/// process exits — so alt-tabbing out of a fullscreen game does NOT prematurely
/// revert to the Normal state.
///
/// Scanning runs on a background timer (one cheap Toolhelp snapshot per tick); only the
/// resulting <see cref="GameStarted"/> / <see cref="GameStopped"/> / <see cref="GameLearned"/>
/// events are raised on the UI thread.
/// </summary>
public sealed class GameDetectionService : IDisposable
{
    // Shell / system / overlay / capture processes that must NEVER be mistaken for
    // a game even when their window is fullscreen. UWP apps are hosted by
    // ApplicationFrameHost, so that single entry covers most Store/overlay apps.
    private static readonly HashSet<string> ShellProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        // Shell / desktop
        "explorer", "GamerUtilityTool", "dwm", "LockApp", "LogonUI",
        // UWP / WinUI hosts and system surfaces
        "ApplicationFrameHost", "ShellExperienceHost", "StartMenuExperienceHost",
        "TextInputHost", "SystemSettings", "SearchHost", "SearchApp",
        "ShellHost", "WidgetService", "Widgets", "WidgetBoard",
        // Screenshot / snipping / capture overlays (the reported false positives)
        "SnippingTool", "ScreenClippingHost", "ScreenSketch", "ScreenClip",
        "GameBar", "GameBarFTServer", "Xbox", "XboxGameBarWidgets",
        // Magnifier / on-screen keyboard / launchers
        "Magnify", "osk", "PowerToys", "PowerLauncher", "PowerToys.PowerLauncher"
    };

    // Everyday apps that are commonly run fullscreen/borderless (a maximised browser,
    // a YouTube video, Discord, a media player) but are NEVER games. Excluded from the
    // fullscreen heuristic so they don't trigger the optimization state (and are never
    // learned into the watch list). Actual games are matched via the watch list anyway.
    private static readonly HashSet<string> NonGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        // Browsers
        "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi",
        "iexplore", "arc", "zen", "librewolf", "waterfox", "tor", "chromium",
        // Communication
        "Discord", "DiscordPTB", "DiscordCanary", "Slack", "Teams", "ms-teams",
        "Zoom", "Telegram", "WhatsApp", "Skype", "Element", "Signal",
        // Media / music / photos
        "Spotify", "vlc", "mpc-hc64", "mpc-hc", "mpc-be64", "PotPlayerMini64",
        "PotPlayer64", "wmplayer", "foobar2000", "Music.UI", "Netflix",
        "mpv", "Video.UI", "Microsoft.Media.Player", "Photos", "Microsoft.Photos", "PhotosApp",
        // Streaming / capture
        "obs64", "obs32", "obs", "XSplit.Core", "StreamlabsOBS", "Streamlabs OBS",
        // Dev / office / launchers / misc
        "Code", "devenv", "rider64", "idea64", "pycharm64", "sublime_text",
        "notepad++", "notepad", "WINWORD", "EXCEL", "POWERPNT", "OUTLOOK",
        "AcroRd32", "Acrobat", "steam", "steamwebhelper", "EpicGamesLauncher",
        "Battle.net", "GalaxyClient", "EADesktop", "Origin", "Overwolf", "claude"
    };

    // A fullscreen window must be observed for this many consecutive polls before
    // it is treated as a game. Transient overlays (snip selection, alt-tab UI,
    // splash screens) vanish within one cycle and are therefore ignored.
    private const int FullscreenConfirmTicks = 2;

    /// <summary>A game whose process is younger than this counts as "just launched".</summary>
    private static readonly TimeSpan LaunchWindow = TimeSpan.FromSeconds(15);

    private readonly ConfigService _config;
    private readonly Dispatcher _ui;
    private readonly System.Threading.Timer _timer;
    private readonly object _tickGate = new();
    private volatile bool _running;

    // Tick-thread state (only touched while holding _tickGate).
    private int _pendingFullscreenPid;
    private int _pendingFullscreenCount;
    private Process? _gameProcess;     // tracked instance; null when idle
    private HashSet<int> _previousPids = new();
    private bool _hasScanned;

    private volatile GameInfo? _activeGame;

    public GameInfo? ActiveGame => _activeGame;
    public bool IsGaming => _activeGame is not null;

    /// <summary>Raised (UI thread) when a game first becomes active.</summary>
    public event Action<GameInfo>? GameStarted;
    /// <summary>Raised (UI thread) when the tracked game process exits.</summary>
    public event Action<GameInfo>? GameStopped;
    /// <summary>Raised (UI thread) with "name.exe" when a fullscreen game should join the watch list.</summary>
    public event Action<string>? GameLearned;

    /// <summary>Must be constructed on the UI thread (captures its dispatcher).</summary>
    public GameDetectionService(ConfigService config)
    {
        _config = config;
        _ui = Dispatcher.CurrentDispatcher;
        _timer = new System.Threading.Timer(OnTick, null, Timeout.Infinite, Timeout.Infinite);
    }

    private TimeSpan PollInterval => TimeSpan.FromSeconds(Math.Clamp(_config.Config.DetectionPollSeconds, 1, 10));

    public void Start()
    {
        _running = true;
        _timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    public void Stop()
    {
        _running = false;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    // One-shot timer re-armed at the END of each tick: two scans can never overlap,
    // however slow a snapshot is.
    private void OnTick(object? _)
    {
        if (!Monitor.TryEnter(_tickGate)) return;
        try
        {
            if (_running) Scan();
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Detection] scan failed: {ex.Message}");
        }
        finally
        {
            Monitor.Exit(_tickGate);
            if (_running) _timer.Change(PollInterval, Timeout.InfiniteTimeSpan);
        }
    }

    private void Scan()
    {
        AppConfig cfg = _config.Config;
        if (!cfg.GameDetectionEnabled || !cfg.MasterEnabled)
            return;

        if (_activeGame is not null)
        {
            // Already gaming — only watch for the tracked process to exit.
            if (_gameProcess is null || HasExited(_gameProcess))
            {
                GameInfo ended = _activeGame;
                CleanupTracked();
                Post(() => GameStopped?.Invoke(ended));
            }
            return;
        }

        // Idle — look for a new game. Watch-list matches are explicit and trigger
        // immediately; fullscreen candidates must pass the confirmation debounce.
        ProcessSnapshot snap = ProcessSnapshot.Take();
        GameInfo? found = DetectWatchListGame(snap, cfg) ?? DetectConfirmedFullscreenGame(snap, cfg);
        RememberPids(snap);
        if (found is null) return;

        try { _gameProcess = Process.GetProcessById(found.Pid); }
        catch { _gameProcess = null; } // race: it just exited
        _activeGame = found;

        Trace.WriteLine($"[Detection] game {found.ProcessName} (pid {found.Pid}) " +
                        $"via {(found.ViaFullscreen ? "fullscreen" : "watch list")}, atLaunch={found.AtLaunch}");

        Post(() =>
        {
            if (found.ViaFullscreen) GameLearned?.Invoke(found.ProcessName + ".exe");
            GameStarted?.Invoke(found);
        });
    }

    // --------------------------------------------------------- detection

    private GameInfo? DetectWatchListGame(ProcessSnapshot snap, AppConfig cfg)
    {
        // Copy first: the UI thread may edit the list while we scan.
        string[] entries;
        try { entries = cfg.GameExecutables.ToArray(); }
        catch { return null; }

        var watched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? entry in entries)
        {
            string name = ProcessSnapshot.StripExe(entry);
            if (name.Length > 0) watched.Add(name);
        }
        if (watched.Count == 0) return null;

        foreach (ProcessEntry p in snap.Entries)
        {
            if (watched.Contains(p.Name))
                return new GameInfo(p.Pid, p.Name, ViaFullscreen: false, AtLaunch: IsJustLaunched(p.Pid));
        }
        return null;
    }

    /// <summary>
    /// Wraps <see cref="DetectFullscreenGame"/> with a confirmation counter: the
    /// same fullscreen PID must be seen <see cref="FullscreenConfirmTicks"/> times
    /// in a row, which filters out transient fullscreen overlays.
    /// </summary>
    private GameInfo? DetectConfirmedFullscreenGame(ProcessSnapshot snap, AppConfig cfg)
    {
        GameInfo? candidate = cfg.DetectFullscreen ? DetectFullscreenGame(snap) : null;

        if (candidate is null)
        {
            _pendingFullscreenPid = 0;
            _pendingFullscreenCount = 0;
            return null;
        }

        if (candidate.Pid == _pendingFullscreenPid)
        {
            _pendingFullscreenCount++;
        }
        else
        {
            _pendingFullscreenPid = candidate.Pid;
            _pendingFullscreenCount = 1;
        }

        return _pendingFullscreenCount >= FullscreenConfirmTicks ? candidate : null;
    }

    private GameInfo? DetectFullscreenGame(ProcessSnapshot snap)
    {
        IntPtr hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        if (!IsWindowFullscreen(hwnd)) return null;

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || !snap.TryGet((int)pid, out ProcessEntry proc)) return null;

        if (ShellProcesses.Contains(proc.Name)) return null;
        if (NonGameProcesses.Contains(proc.Name)) return null; // browser/Discord/media/launcher
        return new GameInfo(proc.Pid, proc.Name, ViaFullscreen: true, AtLaunch: IsJustLaunched(proc.Pid));
    }

    /// <summary>
    /// True when the process started within <see cref="LaunchWindow"/>. If its start time
    /// can't be read, fall back to "it wasn't there on the previous scan" — and on the very
    /// first scan (tool just started, game already running) that is false: never boost a
    /// game that is already in progress.
    /// </summary>
    private bool IsJustLaunched(int pid)
    {
        TimeSpan? age = ProcessSnapshot.GetProcessAge(pid);
        if (age is { } a) return a <= LaunchWindow;
        return _hasScanned && !_previousPids.Contains(pid);
    }

    private void RememberPids(ProcessSnapshot snap)
    {
        var pids = new HashSet<int>(snap.Entries.Count);
        foreach (ProcessEntry p in snap.Entries) pids.Add(p.Pid);
        _previousPids = pids;
        _hasScanned = true;
    }

    /// <summary>True when the window's bounds exactly cover its monitor.</summary>
    private static bool IsWindowFullscreen(IntPtr hwnd)
    {
        if (!NativeMethods.GetWindowRect(hwnd, out RECT wr)) return false;

        IntPtr mon = NativeMethods.MonitorFromWindow(hwnd, Win32Constants.MONITOR_DEFAULTTONEAREST);
        var mi = MONITORINFO.Create();
        if (!NativeMethods.GetMonitorInfo(mon, ref mi)) return false;

        RECT m = mi.rcMonitor;
        // Allow a 1px tolerance for borderless windows.
        return wr.Left <= m.Left + 1 && wr.Top <= m.Top + 1 &&
               wr.Right >= m.Right - 1 && wr.Bottom >= m.Bottom - 1;
    }

    private static bool HasExited(Process p)
    {
        try { return p.HasExited; }
        catch { return true; }
    }

    private void CleanupTracked()
    {
        _pendingFullscreenPid = 0;
        _pendingFullscreenCount = 0;
        _gameProcess?.Dispose();
        _gameProcess = null;
        _activeGame = null;
    }

    private void Post(Action action)
    {
        if (_ui.HasShutdownStarted) return;
        _ui.BeginInvoke(action);
    }

    public void Dispose()
    {
        Stop();
        _timer.Dispose();
        lock (_tickGate) { _gameProcess?.Dispose(); _gameProcess = null; }
    }
}
