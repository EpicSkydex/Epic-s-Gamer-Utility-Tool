using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using Hardcodet.Wpf.TaskbarNotification;
using GamerUtilityTool.Services;
using GamerUtilityTool.Native;
using GamerUtilityTool.ViewModels;
using GamerUtilityTool.Views;

namespace GamerUtilityTool;

/// <summary>
/// Composition root + lifetime owner. Builds every service by hand (no DI
/// container — keeping the dependency surface tiny), sets up the system tray,
/// wires the coordinator's events to the UI, and runs entirely in the background.
/// </summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = "Global\\GamerUtilityTool_SingleInstance";
    private Mutex? _instanceMutex;

    // Services (composition root holds them for the process lifetime).
    private ConfigService _config = null!;
    private GameDetectionService _detection = null!;
    private MemoryCleanerService _memory = null!;
    private PowerPlanService _power = null!;
    private ProcessPauserService _pauser = null!;
    private SocdCleanerService _socd = null!;
    private HardwareTelemetryService _hardware = null!;
    private StartupService _startup = null!;
    private OptimizationCoordinator _coordinator = null!;

    // UI
    private MainViewModel _mainVm = null!;
    private OsdWindow? _osd;
    private OsdViewModel _osdVm = null!;
    private OsdController _osdController = null!;
    private TaskbarIcon? _tray;

    // New Krypt-style shell (built parallel; opened from the tray for now).
    private SystemInfoService? _sysInfo;
    private ShellViewModel? _shellVm;
    private ShellWindow? _shell;

    // Dedicated Server Mode (lean stack; only the active mode's UI is built).
    private ServerModeManager? _serverManager;
    private ServerDashboardWindow? _serverDash;
    private ServerOsdWindow? _serverOsd;
    private ServerOsdViewModel? _serverOsdVm;
    private ProcessOptimizerService? _processOptimizer;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // ---- Global safety net: never let one bad action kill the whole app ----
        DispatcherUnhandledException += (_, ex) =>
        {
            System.Diagnostics.Trace.WriteLine($"[Unhandled UI] {ex.Exception}");
            MessageBox.Show($"Something went wrong:\n\n{ex.Exception.Message}",
                "Gamer Utility Tool", MessageBoxButton.OK, MessageBoxImage.Warning);
            ex.Handled = true; // keep running
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
            System.Diagnostics.Trace.WriteLine($"[Unhandled] {ex.ExceptionObject}");
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            System.Diagnostics.Trace.WriteLine($"[Unobserved task] {ex.Exception}");
            ex.SetObserved();
        };

        // ---- Single-instance guard --------------------------------------
        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out bool isNew);
        if (!isNew)
        {
            MessageBox.Show("Gamer Utility Tool is already running (check the system tray).",
                "Gamer Utility Tool", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // ---- Enable the Windows privileges the native calls need --------
        Privileges.EnableAll();

        // ---- Composition root -------------------------------------------
        _config = new ConfigService();
        _config.Load();

        // Dedicated Server Mode boots a completely separate, lean stack — the gaming UI
        // (detection, OSD, coordinator, dashboard) is never created, to keep RAM minimal.
        if (_config.Config.ServerModeEnabled)
        {
            StartServerMode();
            return;
        }

        // Re-apply the tweaks the user switched ON in Gaming/FPS/Latency: Windows
        // updates and games rewrite some of those registry values (GameConfigStore!),
        // which used to silently undo them across reboots. Background + best-effort.
        _ = Task.Run(() => TweakCatalog.ReapplySaved(_config.Config));

        _detection = new GameDetectionService(_config);
        _memory = new MemoryCleanerService();
        _power = new PowerPlanService();
        _pauser = new ProcessPauserService();
        _socd = new SocdCleanerService();
        _hardware = new HardwareTelemetryService();
        _startup = new StartupService();
        _coordinator = new OptimizationCoordinator(_config, _detection, _memory, _power, _pauser);
        _osdController = new OsdController(_config, _hardware);

        // Lightweight — lets the tray "Switch to Server Mode" enter the server profile.
        _serverManager = new ServerModeManager(_config, new WindowsServiceManager(), new NetworkOptimizer(), RestartApp);

        // Keep the StartWithWindows toggle in sync with reality on launch.
        if (_config.Config.StartWithWindows != _startup.IsInstalled())
            _config.Config.StartWithWindows = _startup.IsInstalled();

        _mainVm = new MainViewModel(_config, _coordinator, _startup, _socd, _osdController, _hardware)
        {
            ConfirmSocdRisk = ConfirmSocdRisk
        };

        // ---- UI windows (created hidden; tray-first) --------------------
        // NOTE: the legacy MainWindow is intentionally NOT built any more. It was never
        // shown (the shell replaced it) but its full visual tree sat in RAM from startup.
        _osdVm = new OsdViewModel(_hardware, _config.Config);
        _osd = new OsdWindow(_osdVm, _config.Config);
        _osdController.AttachWindow(_osd);

        // Live appearance updates: when the user drags a customization slider or
        // changes a colour/position, refresh the (possibly visible) OSD instantly.
        _mainVm.AppearanceChanged += () => _osdController.ApplyAppearance();

        BuildTray();

        // ---- Event wiring -----------------------------------------------
        // A game first caught via fullscreen joins the watch list, so its next launch is
        // detected the moment its process starts (boost + popup at app start, Cortex-style).
        _detection.GameLearned += _mainVm.LearnGame;
        _coordinator.MemoryCleaned += OnMemoryCleaned;
        _coordinator.OptimizationStarted += OnOptimizationStarted;
        _coordinator.OptimizationEnded += OnOptimizationEnded;

        // ---- Kick everything off ----------------------------------------
        _coordinator.InitializeIdleState();
        _detection.Start();

        // Absolute persistence: restore the exact saved SOCD state. The hook is
        // re-installed at startup only if it was enabled AND the anti-cheat risk
        // was previously acknowledged.
        if (_config.Config.SocdCleanerEnabled && _config.Config.SocdRiskAcknowledged)
            _socd.Start(_config.Config.SocdKeyA, _config.Config.SocdKeyB);

        _osdController.Refresh();

        // Start-minimized: show the dashboard on launch only if the user opted out
        // of "Start minimized to system tray".
        if (!_config.Config.StartMinimizedToTray)
            ShowShell();
        else
            TrimSelfSoon(6000); // tray-only boot: flush startup/JIT pages once things settle
    }

    /// <summary>
    /// Schedules a working-set self-trim on the thread pool. Delayed so it runs after
    /// whatever allocation burst triggered it (window teardown, popup, startup) is over.
    /// NEVER while a game is running: the trim forces blocking full GCs (which pause every
    /// managed thread of this app) and pages the OSD out — both would hitch the game. The
    /// game-end handler trims instead. While the SOCD keyboard hook is installed our pages
    /// stay resident (GC compaction only) so no keystroke ever waits for a page-in.
    /// </summary>
    private void TrimSelfSoon(int delayMs = 2000)
        => _ = Task.Delay(delayMs).ContinueWith(_ =>
        {
            if (_detection?.IsGaming == true) return;
            MemoryCleanerService.TrimSelf(emptyWorkingSet: _socd?.IsRunning != true);
        }, TaskScheduler.Default);

    /// <summary>True while the dashboard shell is on screen (self-trims are skipped then).</summary>
    private bool IsShellVisible => _shell is { IsVisible: true };

    // ===================================================================
    //  System tray
    // ===================================================================
    private void BuildTray()
    {
        var menu = new ContextMenu();

        // BUG FIX: force the dark theme on the tray menu (it otherwise inherits the
        // Windows light theme → invisible white-on-white text). The implicit
        // MenuItem/Separator styles live in the menu's own resource scope so they
        // affect only this menu.
        menu.Style = (Style)Application.Current.FindResource("DarkContextMenu");
        menu.Resources[typeof(MenuItem)] = Application.Current.FindResource("DarkMenuItem");

        var openItem = new MenuItem { Header = "Open Dashboard" };
        openItem.Click += (_, _) => ShowShell();

        var cleanItem = new MenuItem { Header = "Clean RAM now" };
        cleanItem.Click += async (_, _) => await _coordinator.CleanNowAsync();

        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) => Shutdown();

        // NOTE: no Server Mode entry in the tray by design — it's a hidden feature
        // reached only via the Ctrl+F11 easter egg on the dashboard.
        menu.Items.Add(openItem);
        menu.Items.Add(cleanItem);
        menu.Items.Add(MakeMenuSeparator());
        menu.Items.Add(exitItem);

        _tray = new TaskbarIcon
        {
            Icon = IconFactory.CreateLogoIcon(32),
            // No tooltip at all: a custom TrayToolTip element got stuck top-left after
            // resume (and threw the window-closed error), and a plain ToolTipText shows
            // an ugly empty white box. The user doesn't want either — so none.
            ContextMenu = menu,
            Visibility = Visibility.Visible
        };
        _tray.TrayMouseDoubleClick += (_, _) => ShowShell();
    }

    /// <summary>Opens the new Krypt-style shell (lazy-built; self-heals if torn down).</summary>
    private void ShowShell()
    {
        if (_shell is null) CreateShell();
        try
        {
            ActivateShell();
        }
        catch (InvalidOperationException)
        {
            // The window was closed/torn down (e.g. after sleep-resume). Rather than
            // throw "Show after a window was closed", rebuild a fresh instance.
            _shell = null;
            CreateShell();
            ActivateShell();
        }
    }

    private void CreateShell()
    {
        _sysInfo ??= new SystemInfoService();
        _shellVm = new ShellViewModel(
            _config, _hardware, _sysInfo, _mainVm,
            () => _ = _coordinator.CleanNowAsync(),
            () => _osdController.IsOverlayVisible,
            _serverManager!);
        _shell = new ShellWindow
        {
            DataContext = _shellVm,
            Icon = IconFactory.CreateLogoImageSource(256) // transparent G — taskbar icon
        };
        _shell.Closed += (_, _) => _shell = null; // a closed shell is rebuilt next open
        // Going tray-only (hide or close) → give the freed page/render memory back to
        // the OS so the app doesn't sit at hundreds of MB while idle in the tray.
        _shell.IsVisibleChanged += (s, _) =>
        {
            if (s is Window { IsVisible: false }) TrimSelfSoon();
        };
    }

    private void ActivateShell()
    {
        _shell!.Show();
        _shell.WindowState = WindowState.Normal;
        _shell.Activate();
        _shell.Topmost = true;
        _shell.Topmost = false;
    }

    // ===================================================================
    //  Dedicated Server Mode
    // ===================================================================
    private void StartServerMode()
    {
        _memory = new MemoryCleanerService();
        _processOptimizer = new ProcessOptimizerService();
        _serverManager = new ServerModeManager(_config, new WindowsServiceManager(), new NetworkOptimizer(), RestartApp);

        var dashVm = new ServerDashboardViewModel(_config, _memory, _processOptimizer, _serverManager);
        _serverDash = new ServerDashboardWindow
        {
            DataContext = dashVm,
            Icon = IconFactory.CreateLogoImageSource(256)
        };

        _serverOsdVm = new ServerOsdViewModel();
        _serverOsd = new ServerOsdWindow { DataContext = _serverOsdVm };

        BuildServerTray();

        // Server mode is the RAM-critical profile — shed our own startup weight, and
        // again whenever the dashboard goes back to the tray.
        _serverDash.IsVisibleChanged += (s, _) =>
        {
            if (s is Window { IsVisible: false }) TrimSelfSoon();
        };

        dashVm.StartRuntime();  // process-priority lock + auto RAM flush
        _serverOsd.Show();
        if (!_config.Config.StartMinimizedToTray) _serverDash.Show();
        TrimSelfSoon(6000);
    }

    private void BuildServerTray()
    {
        var menu = new ContextMenu();
        menu.Style = (Style)Application.Current.FindResource("DarkContextMenu");
        menu.Resources[typeof(MenuItem)] = Application.Current.FindResource("DarkMenuItem");

        var openItem = new MenuItem { Header = "Open Server Dashboard" };
        openItem.Click += (_, _) => ShowServerDashboard();

        var cleanItem = new MenuItem { Header = "Clean RAM now" };
        // Standby-only purge in Server Mode: never trim the game server's working set
        // (that causes hard-faults → client timeouts). Our OWN working set is fair game.
        cleanItem.Click += (_, _) => _ = System.Threading.Tasks.Task.Run(() =>
        {
            _memory.PurgeStandbyOnly();
            MemoryCleanerService.TrimSelf();
        });

        var exitItem = new MenuItem { Header = "Exit" };
        exitItem.Click += (_, _) => Shutdown();

        // Leaving Server Mode is done from the dashboard's red "Exit Server Mode" button —
        // intentionally not in the tray (no Server Mode logic in the system tray).
        menu.Items.Add(openItem);
        menu.Items.Add(cleanItem);
        menu.Items.Add(MakeMenuSeparator());
        menu.Items.Add(exitItem);

        _tray = new TaskbarIcon
        {
            Icon = IconFactory.CreateLogoIcon(32),
            ContextMenu = menu,
            Visibility = Visibility.Visible
        };
        _tray.TrayMouseDoubleClick += (_, _) => ShowServerDashboard();
    }

    /// <summary>
    /// A full-width dark separator for the tray menus. The style must be set LOCALLY:
    /// WPF's menu container preparation re-keys separators to MenuItem.SeparatorStyleKey,
    /// which silently overrides implicit (Resources[typeof(Separator)]) styles — that's
    /// why the old separator rendered as the default indented light line.
    /// </summary>
    private static Separator MakeMenuSeparator() => new()
    {
        Style = (Style)Application.Current.FindResource("DarkMenuSeparator")
    };

    private void ShowServerDashboard()
    {
        if (_serverDash is null) return;
        _serverDash.Show();
        _serverDash.WindowState = WindowState.Normal;
        _serverDash.Activate();
    }

    /// <summary>
    /// Relaunches the .exe and shuts down this instance so RAM is fully flushed and the
    /// new process boots into whichever mode the (just-saved) config selects. Releases
    /// the single-instance lock first so the new process starts cleanly.
    /// </summary>
    public void RestartApp()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (exe is not null)
            {
                try { _instanceMutex?.ReleaseMutex(); } catch { /* not owned */ }
                try { _instanceMutex?.Dispose(); } catch { /* ignore */ }
                _instanceMutex = null;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
            }
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[Restart] {ex.Message}"); }
        finally { Shutdown(); }
    }

    // ===================================================================
    //  Coordinator → UI reactions
    // ===================================================================
    private void OnMemoryCleaned(MemoryCleanResult result)
    {
        // While a game runs the popup goes on the GAME's monitor (not the launcher's).
        if (_config.Config.ShowCleanPopup && result.FreedBytes > 0)
            RamCleanerOverlay.ShowResult(result, _config.Config, _detection.ActiveGame?.Pid ?? 0);

        // After cleaning everyone else, shed our own weight too (once the popup is gone).
        // Skipped while the dashboard is open so its live rings don't page-fault, and while
        // gaming (see TrimSelfSoon) — then it happens when the game closes.
        if (!IsShellVisible && !_detection.IsGaming)
            TrimSelfSoon(Math.Clamp(_config.Config.PopupDurationMs, 800, 6000) + 2500); // popup fill + 1.2 s hold + fade
    }

    private void OnOptimizationStarted(GameInfo game)
    {
        _hardware.TargetPid = game.Pid; // so the ETW FPS counter measures the game
        if (_osd is not null) _osd.GamePid = game.Pid; // OSD goes on the game's monitor
        if (_config.Config.ShowStateNotifications)
            _tray?.ShowBalloonTip("Optimization ON", $"Game detected: {game.ProcessName}", BalloonIcon.Info);
        _osdVm.StartPlaytime();
        _osdController.SetGaming(true);
    }

    private void OnOptimizationEnded()
    {
        _hardware.TargetPid = null;
        if (_osd is not null) _osd.GamePid = 0;
        if (_config.Config.ShowStateNotifications)
            _tray?.ShowBalloonTip("Optimization OFF", "Reverted to normal state.", BalloonIcon.Info);
        _osdVm.StopPlaytime();
        _osdController.SetGaming(false);

        // The game is gone — now give back what the session (OSD, popup) allocated.
        if (!IsShellVisible) TrimSelfSoon(3000);
    }

    // ===================================================================
    //  SOCD anti-cheat acknowledgement gate
    // ===================================================================
    private bool ConfirmSocdRisk()
    {
        var result = MessageBox.Show(
            "⚠ ANTI-CHEAT WARNING\n\n" +
            "The SOCD Cleaner injects synthetic keystrokes via a global keyboard " +
            "hook. This emulates 'Snap Tap' / null-bind behaviour and is BANNABLE " +
            "in titles such as CS2 and VALORANT.\n\n" +
            "Only enable this if you fully understand and accept the risk of losing " +
            "your game account.\n\nEnable the SOCD Cleaner anyway?",
            "SOCD Cleaner — Risk Acknowledgement",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        return result == MessageBoxResult.Yes;
    }

    // ===================================================================
    //  Shutdown / cleanup
    // ===================================================================
    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _socd?.Dispose();           // unhook keyboard + release held keys
            _pauser?.RevertAll();       // never leave processes frozen or throttled
            _detection?.Dispose();
            _coordinator?.Dispose();    // stop the periodic sweeper timer
            _hardware?.Dispose();
            _processOptimizer?.Dispose(); // server mode: revert any High-priority locks
            _serverOsdVm?.Dispose();
            // Restore a sane idle power plan on the way out.
            if (_config?.Config is { PowerPlanEnabled: true } cfg)
                _power?.ApplyIdleState(cfg.IdlePowerPlan,
                    cfg.CpuCoreDirectorEnabled && cfg.ParkCoresOnIdle, cfg.IdleMinUnparkedPercent);
            _config?.SaveNow();
            _tray?.Dispose();
        }
        catch { /* best-effort cleanup */ }
        finally
        {
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
        }
        base.OnExit(e);
    }
}
