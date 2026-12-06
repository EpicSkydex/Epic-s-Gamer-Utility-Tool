using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media;
using GamerUtilityTool.Models;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>
/// View-model behind <c>MainWindow</c>. Wraps <see cref="AppConfig"/> so every
/// toggle is two-way bound and persisted on change, exposes the editable
/// black/white/game lists, surfaces live optimization status, and triggers the
/// side-effects that a toggle implies (start/stop SOCD hook, install/remove the
/// autostart task).
/// </summary>
public sealed class MainViewModel : ViewModelBase
{
    private readonly ConfigService _config;
    private readonly OptimizationCoordinator _coordinator;
    private readonly StartupService _startup;
    private readonly SocdCleanerService _socd;
    private readonly OsdController _osd;
    private readonly HardwareTelemetryService _hardware;

    private AppConfig Cfg => _config.Config;

    /// <summary>
    /// Set by the View. Shows the anti-cheat warning dialog and returns true if
    /// the user accepts the risk. Keeps the MessageBox out of the view-model.
    /// </summary>
    public Func<bool>? ConfirmSocdRisk { get; set; }

    /// <summary>Raised when an OSD/popup appearance setting changes (for live preview).</summary>
    public event Action? AppearanceChanged;

    /// <summary>A named accent colour for the customization picker.</summary>
    public sealed record ColorOption(string Name, string Hex);

    /// <summary>Predefined accent colours offered in the customization combo box.</summary>
    public IReadOnlyList<ColorOption> AccentColors { get; } = new[]
    {
        new ColorOption("Violet", "#7C4DFF"),
        new ColorOption("Cyan",   "#22D3EE"),
        new ColorOption("Green",  "#22C55E"),
        new ColorOption("Pink",   "#FF5470"),
        new ColorOption("Amber",  "#F59E0B"),
        new ColorOption("White",  "#F1F2F5"),
    };

    // ===================================================== Diagnostics (read-only)

    /// <summary>Exact reason the FPS counter is unavailable (empty when healthy).</summary>
    public string FpsErrorMessage => _hardware.FpsErrorMessage ?? "";

    /// <summary>Sensor status / CPU-temperature diagnostics (empty when healthy).</summary>
    public string HardwareStatus => _hardware.HardwareStatus ?? "";

    // ===================================================== Dashboard customization

    public double DashboardOpacity
    {
        get => Cfg.DashboardOpacity;
        set { Cfg.DashboardOpacity = value; OnPropertyChanged(); ApplyDashboardAppearance(); Save(); }
    }

    public string DashboardAccentColorHex
    {
        get => Cfg.DashboardAccentColorHex;
        set
        {
            if (Cfg.DashboardAccentColorHex == value) return;
            Cfg.DashboardAccentColorHex = value;
            OnPropertyChanged();
            ApplyDashboardAppearance();
            Save();
        }
    }

    public string AppBackgroundColorHex
    {
        get => Cfg.AppBackgroundColorHex;
        set
        {
            if (Cfg.AppBackgroundColorHex == value) return;
            Cfg.AppBackgroundColorHex = value;
            OnPropertyChanged();
            ApplyDashboardAppearance();
            Save();
        }
    }

    /// <summary>Background colour presets for the deep-theming picker.</summary>
    public IReadOnlyList<ColorOption> BackgroundColors { get; } = new[]
    {
        new ColorOption("Zinc",     "#09090B"),
        new ColorOption("Graphite", "#121212"),
        new ColorOption("Slate",    "#0B0F19"),
        new ColorOption("Black",    "#000000"),
    };

    /// <summary>0 = List (single column), 1 = Grid (two columns).</summary>
    public int DashboardLayout
    {
        get => Cfg.DashboardLayout;
        set
        {
            if (Cfg.DashboardLayout == value) return;
            Cfg.DashboardLayout = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DashboardWidth));
            OnPropertyChanged(nameof(DashboardCardWidth));
            Save();
        }
    }

    /// <summary>Window width — wider in Grid mode so two card columns fit comfortably.</summary>
    public double DashboardWidth => Cfg.DashboardLayout == 1 ? 920 : 540;

    /// <summary>WrapPanel ItemWidth for the feature cards (one vs two columns).</summary>
    public double DashboardCardWidth => Cfg.DashboardLayout == 1 ? 432 : 500;

    private Brush _dashboardBackgroundBrush = Brushes.Black;
    /// <summary>Window background brush with the user's chosen opacity (needs AllowsTransparency).</summary>
    public Brush DashboardBackgroundBrush { get => _dashboardBackgroundBrush; private set => SetProperty(ref _dashboardBackgroundBrush, value); }

    private Brush _dashboardAccentBrush = Brushes.MediumPurple;
    /// <summary>Dashboard accent brush bound to the title/accent surfaces.</summary>
    public Brush DashboardAccentBrush { get => _dashboardAccentBrush; private set => SetProperty(ref _dashboardAccentBrush, value); }

    private void ApplyDashboardAppearance()
    {
        // Deep theming: push accent + background into app-level resources so every
        // DynamicResource consumer (cards, buttons, toggles, chips, text highlights) re-themes.
        ThemeService.ApplyAccent(Cfg.DashboardAccentColorHex);
        ThemeService.ApplyBackground(Cfg.AppBackgroundColorHex);

        // Window background brush = chosen colour at the chosen opacity.
        byte alpha = (byte)(Math.Clamp(Cfg.DashboardOpacity, 0.3, 1.0) * 255);
        Color baseColor = ParseColor(Cfg.AppBackgroundColorHex, Color.FromRgb(0x09, 0x09, 0x0B));
        var bg = new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
        bg.Freeze();
        DashboardBackgroundBrush = bg;

        DashboardAccentBrush = MakeBrush(Cfg.DashboardAccentColorHex, Color.FromRgb(0x3B, 0x82, 0xF6));
    }

    private static Color ParseColor(string hex, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return fallback; }
    }

    private static Brush MakeBrush(string hex, Color fallback)
    {
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
        catch
        {
            var b = new SolidColorBrush(fallback);
            b.Freeze();
            return b;
        }
    }

    public MainViewModel(
        ConfigService config,
        OptimizationCoordinator coordinator,
        StartupService startup,
        SocdCleanerService socd,
        OsdController osd,
        HardwareTelemetryService hardware)
    {
        _config = config;
        _coordinator = coordinator;
        _startup = startup;
        _socd = socd;
        _osd = osd;
        _hardware = hardware;

        // Surface live hardware/FPS diagnostics to the dashboard.
        _hardware.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HardwareTelemetryService.FpsErrorMessage)) OnPropertyChanged(nameof(FpsErrorMessage));
            else if (e.PropertyName == nameof(HardwareTelemetryService.HardwareStatus)) OnPropertyChanged(nameof(HardwareStatus));
        };

        // Rebuild dashboard brushes from saved config.
        ApplyDashboardAppearance();

        GameExecutables = new ObservableCollection<string>(Cfg.GameExecutables);
        SuspendBlacklist = new ObservableCollection<string>(Cfg.SuspendBlacklist);
        SuspendWhitelist = new ObservableCollection<string>(Cfg.SuspendWhitelist);

        CleanNowCommand = new RelayCommand(async () => await CleanNowAsync());
        AddGameCommand = new RelayCommand(AddGame);
        RemoveGameCommand = new RelayCommand(RemoveGame);
        AddBlacklistCommand = new RelayCommand(() => AddTo(SuspendBlacklist, ref _newBlacklist, Cfg.SuspendBlacklist, nameof(NewBlacklist)));
        RemoveBlacklistCommand = new RelayCommand(p => RemoveFrom(SuspendBlacklist, p, Cfg.SuspendBlacklist));
        AddWhitelistCommand = new RelayCommand(() => AddTo(SuspendWhitelist, ref _newWhitelist, Cfg.SuspendWhitelist, nameof(NewWhitelist)));
        RemoveWhitelistCommand = new RelayCommand(p => RemoveFrom(SuspendWhitelist, p, Cfg.SuspendWhitelist));
        OpenConfigCommand = new RelayCommand(OpenConfigFolder);
        RefreshProcessesCommand = new RelayCommand(RefreshProcesses);
        RefreshProcesses(); // populate the running-apps picker on launch

        // Reflect live optimization state in the header (incl. the Active-Tweaks chips).
        _coordinator.OptimizationStarted += g => { IsOptimizing = true; StatusText = $"OPTIMIZING · {g.ProcessName}"; RaiseTweakChips(); };
        _coordinator.OptimizationEnded += () => { IsOptimizing = false; StatusText = "IDLE"; RaiseTweakChips(); };
        _coordinator.MemoryCleaned += r => LastCleanText = $"Freed {Format(r.FreedBytes)}";
    }

    // ============================================================ Global

    public bool MasterEnabled
    {
        get => Cfg.MasterEnabled;
        set { if (Cfg.MasterEnabled != value) { Cfg.MasterEnabled = value; OnPropertyChanged(); Save(); } }
    }

    public bool StartWithWindows
    {
        get => Cfg.StartWithWindows;
        set
        {
            if (Cfg.StartWithWindows == value) return;
            // Apply the side effect first; only commit config if it worked.
            bool ok = value ? _startup.Install() : _startup.Uninstall();
            Cfg.StartWithWindows = ok ? value : _startup.IsInstalled();
            OnPropertyChanged();
            Save();
        }
    }

    public bool ShowStateNotifications
    {
        get => Cfg.ShowStateNotifications;
        set { Cfg.ShowStateNotifications = value; OnPropertyChanged(); Save(); }
    }

    // ============================================================ Features

    public bool GameDetectionEnabled
    {
        get => Cfg.GameDetectionEnabled;
        set { Cfg.GameDetectionEnabled = value; OnPropertyChanged(); Save(); }
    }

    public bool DetectFullscreen
    {
        get => Cfg.DetectFullscreen;
        set { Cfg.DetectFullscreen = value; OnPropertyChanged(); Save(); }
    }

    public bool MemoryCleanerEnabled
    {
        get => Cfg.MemoryCleanerEnabled;
        set { Cfg.MemoryCleanerEnabled = value; OnPropertyChanged(); Save(); }
    }

    public bool PurgeStandbyList
    {
        get => Cfg.PurgeStandbyList;
        set { Cfg.PurgeStandbyList = value; OnPropertyChanged(); Save(); }
    }

    public bool ShowCleanPopup
    {
        get => Cfg.ShowCleanPopup;
        set { Cfg.ShowCleanPopup = value; OnPropertyChanged(); Save(); }
    }

    public bool KeepOpenAppsResponsive
    {
        get => Cfg.KeepOpenAppsResponsive;
        set { Cfg.KeepOpenAppsResponsive = value; OnPropertyChanged(); Save(); }
    }

    public bool PowerPlanEnabled
    {
        get => Cfg.PowerPlanEnabled;
        set { Cfg.PowerPlanEnabled = value; OnPropertyChanged(); Save(); }
    }

    public bool CpuCoreDirectorEnabled
    {
        get => Cfg.CpuCoreDirectorEnabled;
        set { Cfg.CpuCoreDirectorEnabled = value; OnPropertyChanged(); Save(); }
    }

    public bool UnparkCoresOnGame
    {
        get => Cfg.UnparkCoresOnGame;
        set { Cfg.UnparkCoresOnGame = value; OnPropertyChanged(); Save(); }
    }

    public bool ParkCoresOnIdle
    {
        get => Cfg.ParkCoresOnIdle;
        set { Cfg.ParkCoresOnIdle = value; OnPropertyChanged(); Save(); }
    }

    public bool ProcessPauserEnabled
    {
        get => Cfg.ProcessPauserEnabled;
        set { Cfg.ProcessPauserEnabled = value; OnPropertyChanged(); Save(); }
    }

    public bool AutoEcoCommsWhileGaming
    {
        get => Cfg.AutoEcoCommsWhileGaming;
        set { Cfg.AutoEcoCommsWhileGaming = value; OnPropertyChanged(); Save(); }
    }

    public bool TrimFrozenAppsRam
    {
        get => Cfg.TrimFrozenAppsRam;
        set { Cfg.TrimFrozenAppsRam = value; OnPropertyChanged(); Save(); }
    }

    public bool BackgroundCoreIsolationEnabled
    {
        get => Cfg.BackgroundCoreIsolationEnabled;
        set { Cfg.BackgroundCoreIsolationEnabled = value; OnPropertyChanged(); Save(); }
    }

    public bool GameCoreIsolationEnabled
    {
        get => Cfg.GameCoreIsolationEnabled;
        set { Cfg.GameCoreIsolationEnabled = value; OnPropertyChanged(); Save(); }
    }

    public bool OsdEnabled
    {
        get => Cfg.OsdEnabled;
        set
        {
            if (Cfg.OsdEnabled == value) return;
            Cfg.OsdEnabled = value;
            OnPropertyChanged();
            Save();
            // THE FIX: drive the actual window the instant the toggle changes.
            // Refresh() shows the OSD + starts the monitor when true, and hides it
            // + stops the sensor/FPS pipeline when false.
            _osd.Refresh();
        }
    }

    public bool OsdOnlyWhenGaming
    {
        get => Cfg.OsdOnlyWhenGaming;
        set
        {
            if (Cfg.OsdOnlyWhenGaming == value) return;
            Cfg.OsdOnlyWhenGaming = value;
            OnPropertyChanged();
            Save();
            _osd.Refresh(); // re-evaluate visibility right away
        }
    }

    // ===================================================== Appearance / Customization

    // ---- OSD ----
    public OsdPosition OsdPosition
    {
        get => Cfg.OsdPosition;
        set { if (Cfg.OsdPosition == value) return; Cfg.OsdPosition = value; OnPropertyChanged(); OnPropertyChanged(nameof(OsdPositionIndex)); SaveAndPreview(); }
    }

    /// <summary>ComboBox index: 0=Top-Left … 5=Bottom-Right (see <see cref="OsdPosition"/>).</summary>
    public int OsdPositionIndex
    {
        get => (int)Cfg.OsdPosition;
        set { OsdPosition = (OsdPosition)value; }
    }

    public double OsdOpacity
    {
        get => Cfg.OsdOpacity;
        set { Cfg.OsdOpacity = value; OnPropertyChanged(); SaveAndPreview(); }
    }

    public string OsdAccentColorHex
    {
        get => Cfg.OsdAccentColorHex;
        set { if (Cfg.OsdAccentColorHex == value) return; Cfg.OsdAccentColorHex = value; OnPropertyChanged(); SaveAndPreview(); }
    }

    public double OsdScale
    {
        get => Cfg.OsdScale;
        set { Cfg.OsdScale = value; OnPropertyChanged(); SaveAndPreview(); }
    }

    // ---- OSD metrics ----
    public bool ShowFps { get => Cfg.ShowFps; set { Cfg.ShowFps = value; OnPropertyChanged(); SaveAndPreview(); } }
    public bool ShowFrametimeGraph { get => Cfg.ShowFrametimeGraph; set { Cfg.ShowFrametimeGraph = value; OnPropertyChanged(); SaveAndPreview(); } }
    public bool ShowCpuTemp { get => Cfg.ShowCpuTemp; set { Cfg.ShowCpuTemp = value; OnPropertyChanged(); SaveAndPreview(); } }
    public bool ShowGpuTemp { get => Cfg.ShowGpuTemp; set { Cfg.ShowGpuTemp = value; OnPropertyChanged(); SaveAndPreview(); } }
    public bool ShowRamUsage { get => Cfg.ShowRamUsage; set { Cfg.ShowRamUsage = value; OnPropertyChanged(); SaveAndPreview(); } }
    public bool ShowPlaytime { get => Cfg.ShowPlaytime; set { Cfg.ShowPlaytime = value; OnPropertyChanged(); SaveAndPreview(); } }

    public OsdLayoutMode OsdLayoutMode
    {
        get => Cfg.OsdLayoutMode;
        set { if (Cfg.OsdLayoutMode == value) return; Cfg.OsdLayoutMode = value; OnPropertyChanged(); OnPropertyChanged(nameof(OsdLayoutModeIndex)); SaveAndPreview(); }
    }

    /// <summary>ComboBox-friendly index: 0=List, 1=Block, 2=Minimal List, 3=Minimal Block, 4=Cortex.</summary>
    public int OsdLayoutModeIndex
    {
        get => (int)Cfg.OsdLayoutMode;
        set { OsdLayoutMode = (OsdLayoutMode)value; }
    }

    public bool ShowOsdRings
    {
        get => Cfg.ShowOsdRings;
        set { Cfg.ShowOsdRings = value; OnPropertyChanged(); SaveAndPreview(); }
    }

    // ---- RAM clean popup ----
    public int PopupPosition
    {
        get => Cfg.PopupPosition;
        set { if (Cfg.PopupPosition == value) return; Cfg.PopupPosition = value; OnPropertyChanged(); Save(); }
    }

    public int PopupDurationMs
    {
        get => Cfg.PopupDurationMs;
        set { Cfg.PopupDurationMs = value; OnPropertyChanged(); Save(); }
    }

    public double PopupBackgroundOpacity
    {
        get => Cfg.PopupBackgroundOpacity;
        set { Cfg.PopupBackgroundOpacity = value; OnPropertyChanged(); Save(); }
    }

    // ===================================================== Pro features & startup

    public bool AutoHighPriorityEnabled
    {
        get => Cfg.AutoHighPriorityEnabled;
        set { Cfg.AutoHighPriorityEnabled = value; OnPropertyChanged(); Save(); }
    }

    public bool NetworkOptimizationEnabled
    {
        get => Cfg.NetworkOptimizationEnabled;
        set { Cfg.NetworkOptimizationEnabled = value; OnPropertyChanged(); Save(); }
    }

    public bool ClutchModeEnabled
    {
        get => Cfg.ClutchModeEnabled;
        set { Cfg.ClutchModeEnabled = value; OnPropertyChanged(); Save(); _coordinator.RefreshClutch(); }
    }

    public bool TimerResolutionEnabled
    {
        get => Cfg.TimerResolutionEnabled;
        set { Cfg.TimerResolutionEnabled = value; OnPropertyChanged(); Save(); RaiseTweakChips(); }
    }

    public bool MouseRawInputEnabled
    {
        get => Cfg.MouseRawInputEnabled;
        set { Cfg.MouseRawInputEnabled = value; OnPropertyChanged(); Save(); RaiseTweakChips(); }
    }

    public bool GameDvrSuppressEnabled
    {
        get => Cfg.GameDvrSuppressEnabled;
        set { Cfg.GameDvrSuppressEnabled = value; OnPropertyChanged(); Save(); RaiseTweakChips(); }
    }

    public bool DisableAccessibilityKeys
    {
        get => Cfg.DisableAccessibilityKeys;
        set { Cfg.DisableAccessibilityKeys = value; OnPropertyChanged(); Save(); RaiseTweakChips(); }
    }

    public bool PauseBackgroundServices
    {
        get => Cfg.PauseBackgroundServices;
        set { Cfg.PauseBackgroundServices = value; OnPropertyChanged(); Save(); RaiseTweakChips(); }
    }

    public bool ForceTcpNoDelay
    {
        get => Cfg.ForceTcpNoDelay;
        set { Cfg.ForceTcpNoDelay = value; OnPropertyChanged(); Save(); RaiseTweakChips(); }
    }

    // ===================================================== Active-Tweaks chips
    // Each is true ONLY while a game is running AND the feature is enabled.
    public bool TweakTimer => IsOptimizing && Cfg.TimerResolutionEnabled;
    public bool TweakRawInput => IsOptimizing && Cfg.MouseRawInputEnabled;
    public bool TweakGameDvr => IsOptimizing && Cfg.GameDvrSuppressEnabled;
    public bool TweakA11y => IsOptimizing && Cfg.DisableAccessibilityKeys;
    public bool TweakUpdates => IsOptimizing && Cfg.PauseBackgroundServices;
    public bool TweakTcp => IsOptimizing && Cfg.ForceTcpNoDelay;

    private void RaiseTweakChips()
    {
        OnPropertyChanged(nameof(TweakTimer));
        OnPropertyChanged(nameof(TweakRawInput));
        OnPropertyChanged(nameof(TweakGameDvr));
        OnPropertyChanged(nameof(TweakA11y));
        OnPropertyChanged(nameof(TweakUpdates));
        OnPropertyChanged(nameof(TweakTcp));
    }

    public bool PeriodicSweepEnabled
    {
        get => Cfg.PeriodicSweepEnabled;
        set { Cfg.PeriodicSweepEnabled = value; OnPropertyChanged(); Save(); _coordinator.ReconfigurePeriodicSweep(); }
    }

    public int PeriodicSweepMinutes
    {
        get => Cfg.PeriodicSweepMinutes;
        set { Cfg.PeriodicSweepMinutes = value; OnPropertyChanged(); Save(); _coordinator.ReconfigurePeriodicSweep(); }
    }

    public bool StartMinimizedToTray
    {
        get => Cfg.StartMinimizedToTray;
        set { Cfg.StartMinimizedToTray = value; OnPropertyChanged(); Save(); }
    }

    /// <summary>
    /// SOCD toggle with the mandatory anti-cheat gate: enabling it the first time
    /// requires explicit user acknowledgement, and flipping it starts/stops the
    /// global keyboard hook immediately.
    /// </summary>
    public bool SocdCleanerEnabled
    {
        get => Cfg.SocdCleanerEnabled;
        set
        {
            if (Cfg.SocdCleanerEnabled == value) return;

            if (value && !Cfg.SocdRiskAcknowledged)
            {
                bool accepted = ConfirmSocdRisk?.Invoke() ?? false;
                if (!accepted)
                {
                    OnPropertyChanged(); // snap the switch back to OFF
                    return;
                }
                Cfg.SocdRiskAcknowledged = true;
            }

            Cfg.SocdCleanerEnabled = value;
            if (value) _socd.Start(Cfg.SocdKeyA, Cfg.SocdKeyB);
            else _socd.Stop();

            OnPropertyChanged();
            Save();
        }
    }

    // ============================================================ Status

    private bool _isOptimizing;
    public bool IsOptimizing { get => _isOptimizing; private set => SetProperty(ref _isOptimizing, value); }

    private string _statusText = "IDLE";
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    private string _lastCleanText = "—";
    public string LastCleanText { get => _lastCleanText; private set => SetProperty(ref _lastCleanText, value); }

    // ============================================================ Lists

    public ObservableCollection<string> GameExecutables { get; }
    public ObservableCollection<string> SuspendBlacklist { get; }
    public ObservableCollection<string> SuspendWhitelist { get; }

    /// <summary>Live list of user-facing apps shown in the Smart Process Pauser picker.</summary>
    public ObservableCollection<ProcessItemViewModel> PausableProcesses { get; } = new();

    private string _newGame = "";
    public string NewGame { get => _newGame; set => SetProperty(ref _newGame, value); }

    private string _newBlacklist = "";
    public string NewBlacklist { get => _newBlacklist; set => SetProperty(ref _newBlacklist, value); }

    private string _newWhitelist = "";
    public string NewWhitelist { get => _newWhitelist; set => SetProperty(ref _newWhitelist, value); }

    // ============================================================ Commands

    public ICommand CleanNowCommand { get; }
    public ICommand AddGameCommand { get; }
    public ICommand RemoveGameCommand { get; }
    public ICommand AddBlacklistCommand { get; }
    public ICommand RemoveBlacklistCommand { get; }
    public ICommand AddWhitelistCommand { get; }
    public ICommand RemoveWhitelistCommand { get; }
    public ICommand OpenConfigCommand { get; }
    public ICommand RefreshProcessesCommand { get; }

    // ============================================================ Helpers

    private async Task CleanNowAsync()
    {
        var r = await _coordinator.CleanNowAsync();
        LastCleanText = $"Freed {Format(r.FreedBytes)}";
    }

    private void AddTo(ObservableCollection<string> view, ref string input, List<string> backing, string inputPropName)
    {
        string value = input?.Trim() ?? "";
        if (value.Length == 0 || view.Contains(value, StringComparer.OrdinalIgnoreCase)) return;
        view.Add(value);
        backing.Add(value);
        input = "";
        OnPropertyChanged(inputPropName);
        Save();
    }

    private static bool SameGame(string a, string b) =>
        string.Equals(ProcessSnapshot.StripExe(a), ProcessSnapshot.StripExe(b), StringComparison.OrdinalIgnoreCase);

    private void AddGame()
    {
        string value = _newGame.Trim();
        AddTo(GameExecutables, ref _newGame, Cfg.GameExecutables, nameof(NewGame));
        // Added by hand → it may be learned again later.
        if (value.Length > 0) Cfg.DoNotLearnGames.RemoveAll(x => SameGame(x, value));
    }

    private void RemoveGame(object? item)
    {
        RemoveFrom(GameExecutables, item, Cfg.GameExecutables);
        // Removed by hand → never auto-add it again from the fullscreen heuristic.
        if (item is string s && !Cfg.DoNotLearnGames.Any(x => SameGame(x, s)))
        {
            Cfg.DoNotLearnGames.Add(s);
            Save();
        }
    }

    /// <summary>
    /// Adds a game the detector caught via fullscreen to the watched executables (UI thread),
    /// so from its next launch on it is recognised the moment its process starts. Removable
    /// like any manual entry — and once removed, never auto-added again.
    /// </summary>
    public void LearnGame(string exeName)
    {
        string value = exeName?.Trim() ?? "";
        if (value.Length == 0) return;
        if (Cfg.GameExecutables.Any(x => SameGame(x, value))) return;
        if (Cfg.DoNotLearnGames.Any(x => SameGame(x, value))) return;

        Cfg.GameExecutables.Add(value);
        if (!GameExecutables.Any(x => SameGame(x, value)))
            GameExecutables.Add(value);
        Save();
    }

    private void RemoveFrom(ObservableCollection<string> view, object? item, List<string> backing)
    {
        if (item is not string s) return;
        view.Remove(s);
        backing.RemoveAll(x => string.Equals(x, s, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    private void OpenConfigFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{_config.ConfigFilePath}\""
            });
        }
        catch (Exception ex) { Trace.WriteLine($"[VM] OpenConfig failed: {ex.Message}"); }
    }

    private bool _refreshingProcesses;

    /// <summary>Re-lists the running apps. The scan runs off the UI thread so the page never hitches.</summary>
    private async void RefreshProcesses()
    {
        if (_refreshingProcesses) return;
        _refreshingProcesses = true;
        try
        {
            IReadOnlyList<string> names = await Task.Run(ProcessPauserService.GetUserFacingProcesses);
            PausableProcesses.Clear();
            foreach (string name in names)
            {
                bool selected = Cfg.PauseSelectedProcesses.Contains(name, StringComparer.OrdinalIgnoreCase);
                PausableProcesses.Add(new ProcessItemViewModel(name, selected, OnProcessToggled));
            }
        }
        catch (Exception ex) { Trace.WriteLine($"[VM] process refresh failed: {ex.Message}"); }
        finally { _refreshingProcesses = false; }
    }

    private void OnProcessToggled(ProcessItemViewModel item)
    {
        var list = Cfg.PauseSelectedProcesses;
        if (item.IsSelected)
        {
            if (!list.Contains(item.Name, StringComparer.OrdinalIgnoreCase)) list.Add(item.Name);
        }
        else
        {
            list.RemoveAll(n => string.Equals(n, item.Name, StringComparison.OrdinalIgnoreCase));
        }
        Save();
    }

    private void Save() => _config.RequestSave();

    /// <summary>Persist + push a live OSD appearance refresh.</summary>
    private void SaveAndPreview()
    {
        _config.RequestSave();
        AppearanceChanged?.Invoke();
    }

    private static string Format(long bytes)
    {
        double mb = bytes / (1024d * 1024d);
        return mb >= 1024 ? $"{mb / 1024d:0.00} GB" : $"{mb:0} MB";
    }
}
