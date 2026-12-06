using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>Which page the sidebar can route to.</summary>
public enum PageKind
{
    Dashboard,
    GameMode, Gaming, Fps, Latency, Mouse, Presets,
    Cleanup, Power, Network, Startup, Benchmark, Advisor,
    Osd, Customize,
    Server
}

/// <summary>A single sidebar entry. <see cref="Section"/> drives the grouped headers.</summary>
public sealed class NavItem
{
    public string Title { get; init; } = "";
    public string Glyph { get; init; } = "";   // Segoe MDL2 Assets / Fluent Icons glyph
    public string Section { get; init; } = "";  // "OVERVIEW" / "OPTIMIZATION" / "SYSTEM"
    public PageKind Kind { get; init; }
}

/// <summary>
/// Root view-model for the new Krypt-style shell: owns the sidebar items and the
/// currently-shown page view-model. Pages are created lazily and cached. Built
/// PARALLEL to the existing window — it only reads shared services, so the live
/// FPS/OSD pipeline is never disturbed.
/// </summary>
public sealed class ShellViewModel : ViewModelBase
{
    private readonly ConfigService _config;
    private readonly HardwareTelemetryService _hardware;
    private readonly SystemInfoService _sysInfo;
    private readonly MainViewModel _main;
    private readonly Action _onCleanRam;
    private readonly Func<bool> _isOsdActive;
    private readonly ServerModeManager _serverManager;

    private readonly Dictionary<PageKind, object> _pageCache = new();
    private bool _isShellActive;

    public ObservableCollection<NavItem> NavItems { get; } = new();

    /// <summary>Section-grouped view of <see cref="NavItems"/> for the sidebar headers.</summary>
    public ICollectionView NavView { get; }

    /// <summary>Window background brush (colour + the user's chosen transparency) — shared
    /// with the existing dashboard so customization carries over.</summary>
    public Brush DashboardBackgroundBrush => _main.DashboardBackgroundBrush;

    public ShellViewModel(
        ConfigService config,
        HardwareTelemetryService hardware,
        SystemInfoService sysInfo,
        MainViewModel main,
        Action onCleanRam,
        Func<bool> isOsdActive,
        ServerModeManager serverManager)
    {
        _config = config;
        _hardware = hardware;
        _sysInfo = sysInfo;
        _main = main;
        _onCleanRam = onCleanRam;
        _isOsdActive = isOsdActive;
        _serverManager = serverManager;

        // Mirror the user's live appearance (accent/background/transparency) changes.
        _main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.DashboardBackgroundBrush))
                OnPropertyChanged(nameof(DashboardBackgroundBrush));
        };

        BuildNav();

        NavView = CollectionViewSource.GetDefaultView(NavItems);
        NavView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NavItem.Section)));

        SelectedNav = NavItems.FirstOrDefault();
    }

    private void BuildNav()
    {
        // Glyph code points are Segoe MDL2 Assets (kept as ints so the source stays ASCII).
        void Add(string title, int glyph, string section, PageKind kind)
            => NavItems.Add(new NavItem
            {
                Title = title,
                Glyph = char.ConvertFromUtf32(glyph),
                Section = section,
                Kind = kind
            });

        Add("Dashboard", 0xE80F, "OVERVIEW", PageKind.Dashboard);

        Add("Presets", 0xE945, "OPTIMIZATION", PageKind.Presets);
        Add("Game Mode", 0xE7FC, "OPTIMIZATION", PageKind.GameMode);
        Add("Gaming", 0xE713, "OPTIMIZATION", PageKind.Gaming);
        Add("FPS", 0xEB05, "OPTIMIZATION", PageKind.Fps);
        Add("Latency", 0xE839, "OPTIMIZATION", PageKind.Latency);
        Add("Mouse", 0xE962, "OPTIMIZATION", PageKind.Mouse);

        Add("Cleanup", 0xE894, "SYSTEM", PageKind.Cleanup);
        Add("Power", 0xE7E8, "SYSTEM", PageKind.Power);
        Add("Network", 0xE701, "SYSTEM", PageKind.Network);
        Add("Startup", 0xE768, "SYSTEM", PageKind.Startup);
        Add("Benchmark", 0xE916, "SYSTEM", PageKind.Benchmark);
        Add("Advisor", 0xE721, "SYSTEM", PageKind.Advisor);

        Add("OSD", 0xE7F4, "DISPLAY", PageKind.Osd);
        Add("Customize", 0xE790, "DISPLAY", PageKind.Customize);
        // NOTE: "Server Mode" is intentionally NOT added here — it's a hidden entry
        // revealed only via the Ctrl+F11 easter egg (see RevealServerMode).
    }

    private bool _serverRevealed;

    /// <summary>
    /// Easter egg (Ctrl+F11 on the dashboard): reveals the otherwise-hidden Server Mode
    /// entry in the sidebar and navigates to it. Normal users never see it.
    /// </summary>
    public void RevealServerMode()
    {
        if (!_serverRevealed)
        {
            NavItems.Add(new NavItem
            {
                Title = "Server Mode",
                Glyph = char.ConvertFromUtf32(0xE753),
                Section = "HOST",
                Kind = PageKind.Server
            });
            _serverRevealed = true;
        }
        Navigate(PageKind.Server);
    }

    private NavItem? _selectedNav;
    public NavItem? SelectedNav
    {
        get => _selectedNav;
        set
        {
            object? leaving = _currentPage;
            if (!SetProperty(ref _selectedNav, value) || value is null) return;

            if (leaving is DashboardViewModel oldDash) oldDash.Deactivate();
            CurrentPage = ResolvePage(value.Kind);
            if (_isShellActive && CurrentPage is DashboardViewModel newDash) newDash.Activate();
        }
    }

    private object? _currentPage;
    public object? CurrentPage
    {
        get => _currentPage;
        private set => SetProperty(ref _currentPage, value);
    }

    /// <summary>Called by the window on show/hide so a CLOSED shell does zero work.</summary>
    public void SetActive(bool active)
    {
        _isShellActive = active;
        if (CurrentPage is not DashboardViewModel dash) return;
        if (active) dash.Activate();
        else dash.Deactivate();
    }

    private object ResolvePage(PageKind kind)
    {
        if (_pageCache.TryGetValue(kind, out object? cached)) return cached;

        object page = kind switch
        {
            PageKind.Dashboard => new DashboardViewModel(_hardware, _sysInfo, _main, _onCleanRam, Navigate, _isOsdActive),
            PageKind.GameMode => new GameModePageViewModel(_main),
            PageKind.Gaming => new TweakCategoryViewModel("Gaming",
                "Core gaming toggles that fix the usual Windows defaults quietly stealing frames.", TweakCatalog.Gaming, _config),
            PageKind.Fps => new TweakCategoryViewModel("FPS",
                "Reduce Desktop Window Manager overhead, cut animations, and free your GPU to push frames.", TweakCatalog.Fps, _config),
            PageKind.Latency => new TweakCategoryViewModel("Latency",
                "Input and network responsiveness — removes throttles and prioritises games.", TweakCatalog.Latency, _config),
            PageKind.Mouse => new MouseViewModel(_main, _config),
            PageKind.Presets => new PresetsViewModel(TweakCatalog.Presets, TweakCatalog.All, _config),
            PageKind.Cleanup => new CleanupPageViewModel(_main),
            PageKind.Power => new PowerPageViewModel(_main),
            PageKind.Network => new NetworkViewModel(),
            PageKind.Startup => new StartupPageViewModel(_main),
            PageKind.Benchmark => new BenchmarkViewModel(_config),
            PageKind.Advisor => new AdvisorViewModel(),
            PageKind.Osd => new OsdPageViewModel(_main),
            PageKind.Customize => new CustomizePageViewModel(_main),
            PageKind.Server => new ServerModeViewModel(_serverManager),
            _ => new PlaceholderViewModel(TitleFor(kind), "This category is coming soon.")
        };
        _pageCache[kind] = page;
        return page;
    }

    /// <summary>Lets a page (e.g. a Dashboard quick action) jump to another section.</summary>
    public void Navigate(PageKind kind)
    {
        NavItem? target = NavItems.FirstOrDefault(n => n.Kind == kind);
        if (target is not null) SelectedNav = target; // setter swaps the page + highlights the row
    }

    private string TitleFor(PageKind kind)
        => NavItems.FirstOrDefault(n => n.Kind == kind)?.Title ?? kind.ToString();
}

/// <summary>Stand-in page for sections not built yet (keeps the nav complete + navigable).</summary>
public sealed class PlaceholderViewModel : ViewModelBase
{
    public string Title { get; }
    public string Message { get; }

    public PlaceholderViewModel(string title, string message)
    {
        Title = title;
        Message = message;
    }
}
