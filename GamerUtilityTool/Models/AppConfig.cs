namespace GamerUtilityTool.Models;

/// <summary>
/// The entire persisted state of the application. One flat, serialisable POCO so
/// that <c>config.json</c> stays human-readable and diff-friendly. Every feature
/// is independently toggleable here — nothing is hard-wired on.
///
/// NOTE: this stays a plain POCO. The MainViewModel wraps it and is responsible
/// for change-notification + debounced saving, keeping the model layer clean.
/// </summary>
public sealed class AppConfig
{
    // ---------------------------------------------------------------- Global
    /// <summary>Master kill-switch. When false the coordinator does nothing.</summary>
    public bool MasterEnabled { get; set; } = true;

    /// <summary>Whether the Task Scheduler logon task is installed (elevated autostart).</summary>
    public bool StartWithWindows { get; set; } = false;

    /// <summary>Show a tray balloon whenever the optimization state flips.</summary>
    public bool ShowStateNotifications { get; set; } = true;

    // ------------------------------------------------------ Game Detection
    public bool GameDetectionEnabled { get; set; } = true;

    /// <summary>Treat any borderless/exclusive fullscreen foreground app as a game.</summary>
    public bool DetectFullscreen { get; set; } = true;

    /// <summary>Explicit per-exe watch list (case-insensitive, with or without ".exe").</summary>
    public List<string> GameExecutables { get; set; } = new()
    {
        "cs2.exe", "valorant.exe", "LeagueOfLegends.exe", "RustClient.exe"
    };

    /// <summary>How often (seconds) the detector samples the foreground/process list.</summary>
    public int DetectionPollSeconds { get; set; } = 2;

    /// <summary>
    /// Games the user removed from the watch list. A game caught via fullscreen is normally
    /// added to <see cref="GameExecutables"/> automatically (so its next launch is detected
    /// instantly); names in here are never auto-added again. Adding a name manually takes it
    /// off this list.
    /// </summary>
    public List<string> DoNotLearnGames { get; set; } = new();

    // ------------------------------------------------------- Memory Cleaner
    public bool MemoryCleanerEnabled { get; set; } = true;

    /// <summary>Also purge the Windows standby (cached) list, not just working sets.</summary>
    public bool PurgeStandbyList { get; set; } = true;

    /// <summary>Show the animated "freed XXX MB" popup after a clean.</summary>
    public bool ShowCleanPopup { get; set; } = true;

    /// <summary>
    /// The game-start RAM boost leaves every app that has an open window (the ones you can
    /// Alt-Tab to — browser, Discord, Explorer windows…) alone. Trimming them is what made a
    /// quick tab-out of the game hang for seconds: the game's loading pushed their trimmed
    /// pages out to disk, and the app had to read its whole UI back in. Background-only
    /// processes are still trimmed. ON by default; turn off for the biggest "freed" number.
    /// </summary>
    public bool KeepOpenAppsResponsive { get; set; } = true;

    // --------------------------------------------------------- Power Plan
    public bool PowerPlanEnabled { get; set; } = true;

    /// <summary>Plan restored when no game is running. "Balanced" or "PowerSaver".</summary>
    public string IdlePowerPlan { get; set; } = "Balanced";

    // -------------------------------------------------- CPU Core Director
    public bool CpuCoreDirectorEnabled { get; set; } = true;

    /// <summary>Unpark 100% of cores while gaming (max responsiveness).</summary>
    public bool UnparkCoresOnGame { get; set; } = true;

    /// <summary>Aggressively park idle cores when no game runs (lower temps/power).</summary>
    public bool ParkCoresOnIdle { get; set; } = true;

    /// <summary>0-100. Min cores kept unparked while idle. Lower = more parking.</summary>
    public int IdleMinUnparkedPercent { get; set; } = 10;

    // ----------------------------------------------------- Process Pauser
    /// <summary>OFF by default — suspending the wrong app can hang it. Opt-in.</summary>
    public bool ProcessPauserEnabled { get; set; } = false;

    /// <summary>Automatically drop ALL running comms/streaming apps (Discord, Teams, OBS…)
    /// to Efficiency mode while gaming, without needing to tick each one.</summary>
    public bool AutoEcoCommsWhileGaming { get; set; } = true;

    /// <summary>Free the RAM of deep-frozen apps by trimming their working set (they're
    /// suspended, so it's stutter-free in-game). Great on low-end / RAM-tight PCs; the only
    /// cost is a brief page-in when you return to that app afterwards.</summary>
    public bool TrimFrozenAppsRam { get; set; } = true;

    /// <summary>Pin the paused/eco'd background apps to the last CPU cores (the E-cores on
    /// Intel 12th-gen+ hybrid CPUs) so they can't steal the game's cores or L3 cache.
    /// Best on Intel hybrid; off by default (on AMD the "last cores" can cross a CCX).</summary>
    public bool BackgroundCoreIsolationEnabled { get; set; } = false;

    /// <summary>EXPERIMENTAL, off by default: also pin the GAME to all cores except the
    /// background slice. Intel-hybrid oriented. Can reduce FPS in heavily-threaded games
    /// (e.g. Minecraft/Java) and is anti-cheat-sensitive.</summary>
    public bool GameCoreIsolationEnabled { get; set; } = false;

    /// <summary>Resource hogs to auto-suspend while gaming.</summary>
    public List<string> SuspendBlacklist { get; set; } = new()
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "OneDrive.exe",
        "Spotify.exe", "Teams.exe", "SearchHost.exe", "GoogleUpdate.exe",
        "AdobeUpdateService.exe", "CCXProcess.exe"
    };

    /// <summary>
    /// Gaming-essential apps that must NEVER be suspended even if they match the
    /// blacklist or a fullscreen rule (e.g. clip capture, voice, streaming).
    /// </summary>
    public List<string> SuspendWhitelist { get; set; } = new()
    {
        "SteelSeriesGG.exe", "obs64.exe", "obs32.exe", "Discord.exe",
        "nvcontainer.exe", "RTSS.exe", "MSIAfterburner.exe"
    };

    /// <summary>
    /// Process names the user explicitly ticked in the running-apps list to suspend
    /// while gaming. These (minus the hard-coded critical set) are what get frozen.
    /// </summary>
    public List<string> PauseSelectedProcesses { get; set; } = new();

    // ----------------------------------------------------- SOCD Cleaner
    /// <summary>OFF by default — bannable in many competitive titles. Opt-in only.</summary>
    public bool SocdCleanerEnabled { get; set; } = false;

    /// <summary>The user has explicitly acknowledged the anti-cheat ban risk.</summary>
    public bool SocdRiskAcknowledged { get; set; } = false;

    /// <summary>The opposing key pair to clean. Defaults to the classic A/D strafe.</summary>
    public string SocdKeyA { get; set; } = "A";
    public string SocdKeyB { get; set; } = "D";

    // ---------------------------------------------------------------- OSD
    public bool OsdEnabled { get; set; } = true;

    /// <summary>Only draw the OSD while a game is active (avoids desktop clutter).</summary>
    public bool OsdOnlyWhenGaming { get; set; } = true;

    /// <summary>On-screen anchor for the overlay (Cortex-style 3×2 grid).</summary>
    public OsdPosition OsdPosition { get; set; } = OsdPosition.TopRight;

    // ---- Metrics shown on the overlay ----
    public bool ShowFps { get; set; } = true;
    public bool ShowFrametimeGraph { get; set; } = true;
    public bool ShowCpuTemp { get; set; } = true;
    public bool ShowGpuTemp { get; set; } = true;
    public bool ShowRamUsage { get; set; } = true;
    public bool ShowPlaytime { get; set; } = true;

    /// <summary>OSD metric arrangement: List (vertical) or Block (horizontal).</summary>
    public OsdLayoutMode OsdLayoutMode { get; set; } = OsdLayoutMode.Block;

    /// <summary>Show circular telemetry rings (true) vs clean text stats (false).</summary>
    public bool ShowOsdRings { get; set; } = true;

    /// <summary>Sensor refresh interval in milliseconds.</summary>
    public int OsdRefreshMs { get; set; } = 1000;

    // ===================================================== Appearance / Customization

    // ---- OSD look ----
    /// <summary>Overall OSD opacity, 0.10–1.00.</summary>
    public double OsdOpacity { get; set; } = 0.92;

    /// <summary>OSD accent colour, #RRGGBB or #AARRGGBB.</summary>
    public string OsdAccentColorHex { get; set; } = "#3B82F6";

    /// <summary>OSD value text colour.</summary>
    public string OsdTextColorHex { get; set; } = "#FAFAFA";

    /// <summary>OSD overall size multiplier (applied via ScaleTransform), 0.70–1.80.</summary>
    public double OsdScale { get; set; } = 1.0;

    // ---- Dashboard (main window) look ----
    /// <summary>Main dashboard background opacity, 0.60–1.00.</summary>
    public double DashboardOpacity { get; set; } = 1.0;

    /// <summary>Global accent colour (deep theming — applies to all accent surfaces), #RRGGBB.</summary>
    public string DashboardAccentColorHex { get; set; } = "#3B82F6";

    /// <summary>Global app background colour (deep theming), #RRGGBB.</summary>
    public string AppBackgroundColorHex { get; set; } = "#09090B";

    /// <summary>Dashboard layout: 0 = List (single column), 1 = Grid (two columns).</summary>
    public int DashboardLayout { get; set; } = 0;

    // ---- RAM clean popup look ----
    /// <summary>Popup anchor: 0 = Top-Left, 1 = Top-Right, 2 = Bottom-Left, 3 = Bottom-Right, 4 = Bottom-Center.</summary>
    public int PopupPosition { get; set; } = 4;

    /// <summary>Total on-screen lifetime of the popup in ms (drives animation speed).</summary>
    public int PopupDurationMs { get; set; } = 2700;

    /// <summary>Popup background opacity, 0.50–1.00.</summary>
    public double PopupBackgroundOpacity { get; set; } = 0.95;

    // ===================================================== Pro features & startup

    /// <summary>Raise the detected game's process priority to High while gaming.</summary>
    public bool AutoHighPriorityEnabled { get; set; } = true;

    /// <summary>Disable Windows network throttling while gaming (HKLM registry).</summary>
    public bool NetworkOptimizationEnabled { get; set; } = false;

    /// <summary>"Clutch Mode": block the Win keys while a game is running. OFF by default.</summary>
    public bool ClutchModeEnabled { get; set; } = false;

    /// <summary>Force 0.5 ms system timer resolution while gaming (input-lag reducer). ON by default.</summary>
    public bool TimerResolutionEnabled { get; set; } = true;

    /// <summary>Disable "Enhance Pointer Precision" (mouse accel) while gaming. OFF by default.</summary>
    public bool MouseRawInputEnabled { get; set; } = false;

    /// <summary>Suppress Windows Game DVR / Xbox Game Bar capture while gaming. OFF by default.</summary>
    public bool GameDvrSuppressEnabled { get; set; } = false;

    /// <summary>Disable Windows accessibility hotkeys (Sticky/Toggle/Filter keys) while gaming. OFF by default.</summary>
    public bool DisableAccessibilityKeys { get; set; } = false;

    /// <summary>Stop wuauserv + BITS while gaming (Ping Protector). OFF by default.</summary>
    public bool PauseBackgroundServices { get; set; } = false;

    /// <summary>Force TCP No-Delay (kill Nagle / delayed ACK) while gaming. OFF by default.</summary>
    public bool ForceTcpNoDelay { get; set; } = false;

    /// <summary>Periodically flush the standby list while a game is running.</summary>
    public bool PeriodicSweepEnabled { get; set; } = false;

    /// <summary>Interval (minutes) for the in-game periodic standby sweep, 1–120.</summary>
    public int PeriodicSweepMinutes { get; set; } = 5;

    /// <summary>Launch hidden to the tray (don't show the dashboard window on startup).</summary>
    public bool StartMinimizedToTray { get; set; } = true;

    // ===================================================== Advanced Mouse (Raw Accel)
    /// <summary>Master switch for the advanced mouse acceleration curve engine (drives the driver).</summary>
    public bool MouseAccelEnabled { get; set; } = false;

    /// <summary>Curve mode: "Off", "Linear" or "Classic" (the fully-wired v1 set).</summary>
    public string MouseAccelMode { get; set; } = "Linear";

    /// <summary>Flat output sensitivity multiplier (1 = neutral).</summary>
    public double MouseSensMultiplier { get; set; } = 1.0;

    /// <summary>Y/X sensitivity ratio (1 = same on both axes).</summary>
    public double MouseYxRatio { get; set; } = 1.0;

    /// <summary>Whole-vector rotation of the input, in degrees.</summary>
    public double MouseRotation { get; set; } = 0.0;

    /// <summary>Gain (velocity) vs. legacy (sensitivity) curve interpretation.</summary>
    public bool MouseGain { get; set; } = true;

    /// <summary>Acceleration rate of the curve.</summary>
    public double MouseAcceleration { get; set; } = 0.02;

    /// <summary>Classic-mode exponent (Linear locks this to 2).</summary>
    public double MouseExponent { get; set; } = 2.0;

    /// <summary>Output cap — the sensitivity ceiling the curve is clamped to.</summary>
    public double MouseCapOutput { get; set; } = 1.5;

    /// <summary>Speed below which no acceleration is applied.</summary>
    public double MouseInputOffset { get; set; } = 0.0;

    /// <summary>Anisotropy: input-domain weights (X/Y) and output-range weights (X/Y).</summary>
    public double MouseDomainX { get; set; } = 1.0;
    public double MouseDomainY { get; set; } = 1.0;
    public double MouseRangeX { get; set; } = 1.0;
    public double MouseRangeY { get; set; } = 1.0;

    /// <summary>Distance norm for combining X/Y speed (2 = euclidean); Whole vs per-component.</summary>
    public double MouseLpNorm { get; set; } = 2.0;
    public bool MouseWhole { get; set; } = true;

    // ===================================================== Tweak persistence
    /// <summary>
    /// Ids of the Gaming/FPS/Latency tweaks the user switched ON (individually or via a
    /// preset). Re-applied at every app start so a Windows update or a game rewriting
    /// the registry (GameConfigStore!) can't silently undo a ticked tweak.
    /// </summary>
    public List<string> AppliedTweakIds { get; set; } = new();

    // ===================================================== Benchmark (last result)
    /// <summary>Scores of the most recent benchmark run; 0 = never ran. Persisted so
    /// the Benchmark page still shows the last result after an app/PC restart.</summary>
    public int BenchTotalScore { get; set; }
    public int BenchCpuScore { get; set; }
    public int BenchMemScore { get; set; }
    public int BenchDiskScore { get; set; }

    /// <summary>Raw throughput of the most recent run (Mops/s, GB/s, MB/s).</summary>
    public double BenchCpuMops { get; set; }
    public double BenchMemGBs { get; set; }
    public double BenchDiskMBs { get; set; }

    // ===================================================== Dedicated Server Mode
    /// <summary>When true the app boots the lean Server dashboard instead of the gaming UI.</summary>
    public bool ServerModeEnabled { get; set; } = false;

    /// <summary>Auto-run the RAM sweeper on an interval while in server mode.</summary>
    public bool ServerAutoRamFlush { get; set; } = true;

    /// <summary>Interval (minutes) for the server auto RAM flush, 1–120.</summary>
    public int ServerAutoRamFlushMinutes { get; set; } = 15;

    /// <summary>Whether the server debloat (services disabled) is currently applied.</summary>
    public bool ServerDebloatEnabled { get; set; } = false;

    /// <summary>Server process names to lock to High priority (with or without ".exe").</summary>
    public List<string> ServerProcessNames { get; set; } = new()
    {
        "PalServer.exe", "java.exe", "cmd.exe", "srcds.exe"
    };

    /// <summary>Server: disable Windows network throttling (recommended for hosts).</summary>
    public bool ServerNetworkThrottleOff { get; set; } = true;

    /// <summary>Server: force TCP No-Delay (kill Nagle / delayed ACK) on all NICs.</summary>
    public bool ServerTcpNoDelay { get; set; } = false;

    /// <summary>Server: switch to the High-Performance power plan (keeps cores unparked).</summary>
    public bool ServerHighPerfPower { get; set; } = true;
}
