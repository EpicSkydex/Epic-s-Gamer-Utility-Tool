using System.Diagnostics;
using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>
/// Feature #4 — Smart Process Pauser 2.0.
///
/// The old version only had one hammer: freeze everything ticked. That broke voice/chat
/// apps (a suspended Discord drops its connection). This rewrite applies the RIGHT action
/// per app, in three tiers:
///
///   • Tier 0 — CRITICAL (never touched): Windows core + our own process. Suspending any
///     of these hangs or bugchecks the session, so they are unconditionally protected.
///   • Tier 1 — ECO (Efficiency mode + RAM trim, never frozen): communication / streaming /
///     audio / overlay apps that MUST keep running to hold connections. They get EcoQoS
///     (efficiency-core, low-power) + BelowNormal priority + a working-set trim — lighter
///     on CPU/RAM but still alive. Discord, Teams, TeamSpeak, OBS, Spotify, etc. are here
///     automatically, so they are never deep-frozen even if ticked.
///   • Tier 2 — DEEP FREEZE (NtSuspendProcess + trim): everything else the user ticked —
///     browsers, launchers, office. Fully suspended to 0% CPU and its RAM handed back.
///
/// Every PID we change is tracked so revert is precise and idempotent — we only ever
/// resume/restore what WE changed. Fail-safe: <see cref="RevertAll"/> runs on game exit
/// AND on app shutdown, so nothing is ever left frozen or throttled.
/// </summary>
public sealed class ProcessPauserService
{
    /// <summary>
    /// Tier 0 — Windows-critical processes. Suspending any of these can hang the session
    /// or bugcheck the kernel, so they are protected unconditionally.
    /// </summary>
    private static readonly HashSet<string> CriticalProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "registry", "idle", "memory compression",
        "smss", "csrss", "wininit", "winlogon", "services", "lsass",
        "svchost", "fontdrvhost", "dwm", "explorer", "taskhostw",
        "sihost", "ctfmon", "audiodg", "conhost", "WUDFHost",
        "LogonUI", "spoolsv", "SearchIndexer",
        "MsMpEng", "SecurityHealthService", "NisSrv", // Defender — protected anyway
        // Anti-cheat — a suspended anti-cheat gets you kicked (or flagged) instantly.
        "vgc", "vgtray", "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService", "BEService_x64",
        "FACEIT", "FACEITService", "faceitclient", "EAAntiCheat.GameServiceLauncher",
        "GameGuard", "PnkBstrA", "PnkBstrB", "mhyprot",
        "GamerUtilityTool"                            // never suspend ourselves
    };

    /// <summary>
    /// Game launchers / platform clients. NEVER deep-frozen, even if ticked: running games
    /// talk to them over IPC (Steam API, overlay, achievements, cloud saves, Steam Input) or
    /// pipes (the Minecraft launcher reads the game's log) and HANG when the other side is
    /// suspended. If the user ticks one, it gets the gentle Eco treatment instead.
    /// </summary>
    private static readonly HashSet<string> LauncherProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "steamwebhelper", "steamservice", "GameOverlayUI",
        "EpicGamesLauncher", "EpicWebHelper", "EpicOnlineServices", "EOSOverlayRenderer-Win64-Shipping",
        "Battle.net", "Agent", "EADesktop", "EABackgroundService", "Origin", "OriginWebHelperService",
        "GalaxyClient", "GalaxyClientService", "GOG Galaxy Notifications Renderer",
        "upc", "UbisoftConnect", "UplayWebCore", "RiotClientServices", "RiotClientUx",
        "RiotClientUxRender", "RiotClientCrashHandler", "MinecraftLauncher", "Minecraft.Launcher",
        "XboxPcApp", "XboxPcAppFT", "GamingServices", "GamingServicesNet",
        "Playnite.DesktopApp", "Playnite.FullscreenApp", "ModrinthApp", "CurseForge",
        "PrismLauncher", "MultiMC", "ATLauncher", "Overwolf", "OverwolfBrowser", "OverwolfHelper"
    };

    /// <summary>
    /// Tier 1 — apps that must stay connected/responsive, so they are ECO'd instead of
    /// frozen. This is the "auto-whitelist against freezing" the user asked for: Discord,
    /// Teams &amp; friends can never be deep-frozen (which would drop their connection).
    /// </summary>
    private static readonly HashSet<string> EcoProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        // Voice / chat
        "Discord", "DiscordPTB", "DiscordCanary", "Teams", "ms-teams",
        "ts3client_win64", "ts3client_win32", "TeamSpeak", "Slack", "Element", "Signal",
        "WhatsApp", "Telegram", "Skype", "Zoom",
        // Streaming / capture
        "obs64", "obs32", "obs", "StreamlabsOBS", "Streamlabs OBS", "twitchstudio", "XSplit.Core",
        // Audio / music
        "Spotify", "voicemeeter", "voicemeeter8", "voicemeeter8x64",
        // Overlays / vendor gaming services (keep alive so overlays/hotkeys work)
        "nvcontainer", "amdow", "RadeonSoftware", "AMDRSServ",
        "RTSS", "MSIAfterburner", "SteelSeriesGG", "SteelSeriesSonar",
        "LGHUB", "lghub_agent", "iCUE", "obs-browser-page"
    };

    /// <summary>
    /// Our own process id. HARD guard: we must never eco/freeze/pin OURSELVES — a frozen
    /// tuning tool can never thaw anything again, which would leave the whole machine stuck.
    /// This is checked by PID (not just by name) so renaming the .exe can't defeat it.
    /// </summary>
    private static readonly int OwnPid = Environment.ProcessId;

    // PIDs we deep-froze, and PIDs we put into eco mode (→ exe name) — tracked separately so
    // revert is precise and never thaws/restores something we didn't change. The name lets
    // RevertAll thaw the app the user just switched to FIRST.
    private readonly Dictionary<int, string> _frozenPids = new();
    private readonly Dictionary<int, string> _ecoPids = new();
    // PIDs whose working set was already trimmed this game session. Each app is trimmed
    // ONCE: re-trimming on every return to the game paged the app out again each time, so
    // every alt-tab to it had to fault its whole UI back in from disk ("hangs for seconds").
    private readonly HashSet<int> _trimmedPids = new();
    private readonly object _gate = new();

    // Pins the apps we manage to the background CPU cores (E-cores on Intel hybrid) so
    // they can't steal the game's cores/cache. Originals are restored in RevertAll.
    private readonly CpuAffinityService _affinity = new();

    /// <summary>
    /// Enumerates only USER-FACING applications — processes that own a visible main
    /// window — so the picker shows real apps (Chrome, Spotify, Discord…) instead of
    /// hundreds of invisible services. Critical/self processes are excluded.
    /// PERF: one EnumWindows pass + one Toolhelp snapshot. The old Process.GetProcesses()
    /// + MainWindowHandle walked every window once PER PROCESS (and built a full Process
    /// object each), which froze the dashboard for a moment on every refresh.
    /// </summary>
    public static IReadOnlyList<string> GetUserFacingProcesses()
    {
        var windowPids = new HashSet<int>();
        try
        {
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                // Same rule as Process.MainWindowHandle: visible + no owner.
                if (NativeMethods.IsWindowVisible(hwnd) &&
                    NativeMethods.GetWindow(hwnd, Win32Constants.GW_OWNER) == IntPtr.Zero)
                {
                    NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                    windowPids.Add((int)pid);
                }
                return true;
            }, IntPtr.Zero);
        }
        catch { /* partial list is fine */ }

        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ProcessEntry p in ProcessSnapshot.Take().Entries)
        {
            if (p.Pid != OwnPid && p.Pid > 4 && windowPids.Contains(p.Pid) &&
                !string.IsNullOrWhiteSpace(p.Name) && !CriticalProcesses.Contains(p.Name))
            {
                names.Add(p.Name);
            }
        }
        return names.ToList();
    }

    /// <summary>True when a process name is auto-protected from freezing (Tier 1 or a launcher).</summary>
    public static bool IsEcoProtected(string processName)
    {
        string name = StripExe(processName);
        return EcoProcesses.Contains(name) || LauncherProcesses.Contains(name);
    }

    /// <summary>
    /// Engages gaming mode in a SINGLE pass over the process list (one cheap Toolhelp
    /// snapshot): comms/streaming apps go to Efficiency mode, the ticked resource hogs get
    /// deep-frozen, and — if enabled — both are pinned to the background cores. Idempotent
    /// (already-handled PIDs are skipped) so it is safe to call on every tab back into the
    /// game. Never touched: this process, the game's whole process tree (game, same-named
    /// processes, its helpers and the launcher chain that started it), critical/anti-cheat
    /// processes; launchers are never frozen.
    /// </summary>
    /// <returns>How many processes were newly frozen vs. eco'd.</returns>
    public (int frozen, int eco) EngageGamingMode(
        IEnumerable<string> selected,
        IEnumerable<string> whitelist,
        string? gameProcessName,
        int gamePid,
        bool autoEcoAllComms,
        bool pinToBackgroundCores,
        bool trimFrozenRam)
    {
        var picked = Normalize(selected);
        var white = Normalize(whitelist);
        string? game = StripExe(gameProcessName);
        int frozen = 0, eco = 0;

        ProcessSnapshot snap = ProcessSnapshot.Take();
        HashSet<int> gameTree = snap.GetGameTree(gamePid, game);

        foreach (ProcessEntry proc in snap.Entries)
        {
            try
            {
                int pid = proc.Pid;
                if (pid <= 4 || pid == OwnPid) continue;   // NEVER touch System/Idle or ourselves
                if (gameTree.Contains(pid)) continue;      // NEVER touch the game or its launcher/helpers

                string name = proc.Name;
                if (white.Contains(name) || CriticalProcesses.Contains(name)) continue;
                if (game is not null && name.Equals(game, StringComparison.OrdinalIgnoreCase)) continue;

                bool isLauncher = LauncherProcesses.Contains(name);
                if (EcoProcesses.Contains(name) || isLauncher)
                {
                    // Tier 1 — comms/streaming (auto) or a ticked launcher: Efficiency mode,
                    // never frozen. Launchers are only touched when explicitly ticked.
                    bool autoEco = autoEcoAllComms && !isLauncher;
                    if (!autoEco && !picked.Contains(name)) continue;
                    lock (_gate) { if (_ecoPids.ContainsKey(pid)) continue; }
                    if (TryEco(pid))
                    {
                        lock (_gate) _ecoPids[pid] = name;
                        if (pinToBackgroundCores) _affinity.ApplyBackground(pid);
                        eco++;
                    }
                }
                else if (picked.Contains(name))
                {
                    // Tier 2 — ticked resource hog: deep-freeze. Pin BEFORE suspending
                    // (a frozen process can't be modified reliably).
                    lock (_gate) { if (_frozenPids.ContainsKey(pid)) continue; }
                    if (pinToBackgroundCores) _affinity.ApplyBackground(pid);
                    if (TryFreeze(pid))
                    {
                        bool trimNow;
                        lock (_gate)
                        {
                            _frozenPids[pid] = name;
                            trimNow = trimFrozenRam && _trimmedPids.Add(pid);
                        }
                        // Optional: hand the frozen app's RAM back to the game. Safe to trim
                        // now that it's SUSPENDED (it won't fault the pages back in until it
                        // thaws), and a big win on low-end / RAM-tight PCs. Only the FIRST
                        // freeze per app and session trims (see _trimmedPids).
                        if (trimNow) TrimWorkingSet(pid);
                        frozen++;
                    }
                }
            }
            catch { /* exited / protected — skip */ }
        }
        return (frozen, eco);
    }

    /// <summary>Starts a new game session: forgets which apps were already RAM-trimmed.</summary>
    public void BeginSession()
    {
        lock (_gate) _trimmedPids.Clear();
    }

    /// <summary>Reverts EVERYTHING this service changed: thaws frozen apps, restores eco'd
    /// apps to normal scheduling, and puts every touched CPU affinity back. Safe to call
    /// repeatedly / on shutdown.</summary>
    /// <param name="foregroundPid">
    /// The process the user just switched to. Every process of that app (all chrome.exe,
    /// all Discord.exe, …) is restored FIRST, so the window being looked at wakes up before
    /// the rest of the list is walked.
    /// </param>
    public void RevertAll(int foregroundPid = 0)
    {
        KeyValuePair<int, string>[] frozen, eco;
        string? focusName = null;
        lock (_gate)
        {
            if (foregroundPid > 0 &&
                !_frozenPids.TryGetValue(foregroundPid, out focusName) &&
                !_ecoPids.TryGetValue(foregroundPid, out focusName))
            {
                focusName = null;
            }
            frozen = FocusFirst(_frozenPids, focusName); _frozenPids.Clear();
            eco = FocusFirst(_ecoPids, focusName); _ecoPids.Clear();
        }

        foreach (var kv in frozen) { try { TryResume(kv.Key); } catch { /* closed while frozen */ } }
        foreach (var kv in eco) { try { RestoreEco(kv.Key); } catch { /* closed */ } }
        _affinity.RestoreAll(); // restore original core affinities of every app we pinned
    }

    /// <summary>The entries of the app named <paramref name="focusName"/> first, then the rest.</summary>
    private static KeyValuePair<int, string>[] FocusFirst(Dictionary<int, string> map, string? focusName)
    {
        var items = map.ToArray();
        if (focusName is null || items.Length < 2) return items;
        return items
            .OrderBy(kv => kv.Value.Equals(focusName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToArray();
    }

    /// <summary>Legacy alias kept for the shutdown path — reverts every change.</summary>
    public void ResumeAll() => RevertAll();

    public bool HasActive
    {
        get { lock (_gate) return _frozenPids.Count > 0 || _ecoPids.Count > 0; }
    }

    // ---------------------------------------------------------------- tier 2: freeze

    private static bool TryFreeze(int pid)
        // Just suspend — do NOT force a working-set trim. A suspended process isn't touching
        // its pages, so Windows reclaims them to the standby list on its own under pressure.
        // Forcing EmptyWorkingSet here paged everything out to disk and caused the whole-system
        // stutter (slow taskbar, laggy game) when re-accessed. The RAM benefit still happens,
        // just lazily and without the hitch.
        => WithHandle(pid, Win32Constants.PROCESS_SUSPEND_RESUME,
            h => NtStatusOk(NativeMethods.NtSuspendProcess(h)));

    private static bool TryResume(int pid) => WithHandle(pid, Win32Constants.PROCESS_SUSPEND_RESUME,
        h => NtStatusOk(NativeMethods.NtResumeProcess(h)));

    /// <summary>Pages a (already-suspended) process's working set out to free its RAM.</summary>
    private static void TrimWorkingSet(int pid)
    {
        WithHandle(pid, Win32Constants.PROCESS_SET_QUOTA | Win32Constants.PROCESS_QUERY_INFORMATION,
            h => NativeMethods.EmptyWorkingSet(h));
    }

    // ---------------------------------------------------------------- tier 1: eco

    private static bool TryEco(int pid)
    {
        // Only PROCESS_SET_INFORMATION is needed (EcoQoS + priority). We deliberately do NOT
        // trim the working set here: paging a live comms app out made it redraw slowly when
        // you glance at it, for no real benefit. Eco is a CPU lever, not a RAM one.
        const uint access = Win32Constants.PROCESS_SET_INFORMATION;
        return WithHandle(pid, access, h =>
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = Win32Constants.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = Win32Constants.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = Win32Constants.PROCESS_POWER_THROTTLING_EXECUTION_SPEED, // enable EcoQoS
            };
            NativeMethods.SetProcessInformation(h, Win32Constants.ProcessPowerThrottling,
                ref state, (uint)System.Runtime.InteropServices.Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            // BelowNormal (not Idle) — comms stay smooth but yield to the game.
            NativeMethods.SetPriorityClass(h, Win32Constants.BELOW_NORMAL_PRIORITY_CLASS);
            return true;
        });
    }

    private static void RestoreEco(int pid)
    {
        const uint access = Win32Constants.PROCESS_SET_INFORMATION;
        WithHandle(pid, access, h =>
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = Win32Constants.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = 0, // hand scheduling back to Windows
                StateMask = 0,
            };
            NativeMethods.SetProcessInformation(h, Win32Constants.ProcessPowerThrottling,
                ref state, (uint)System.Runtime.InteropServices.Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            NativeMethods.SetPriorityClass(h, Win32Constants.NORMAL_PRIORITY_CLASS);
            return true;
        });
    }

    // ---------------------------------------------------------------- native plumbing

    private static bool WithHandle(int pid, uint access, Func<IntPtr, bool> action)
    {
        IntPtr handle = NativeMethods.OpenProcess(access, false, (uint)pid);
        if (handle == IntPtr.Zero) return false;
        try { return action(handle); }
        finally { NativeMethods.CloseHandle(handle); }
    }

    private static bool NtStatusOk(uint status) => status == Win32Constants.STATUS_SUCCESS;

    // ---------------------------------------------------------------- naming

    private static HashSet<string> Normalize(IEnumerable<string> names)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string n in names)
        {
            string s = StripExe(n);
            if (!string.IsNullOrWhiteSpace(s)) set.Add(s);
        }
        return set;
    }

    private static string StripExe(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        name = name.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}
