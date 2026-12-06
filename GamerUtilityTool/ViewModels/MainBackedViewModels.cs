namespace GamerUtilityTool.ViewModels;

/// <summary>
/// Base for shell pages that simply re-present the existing <see cref="MainViewModel"/>
/// in the new Krypt-style layout. The page binds to <c>M.SomeProperty</c>, so ALL the
/// original logic (config persistence, side-effects, live OSD preview) is reused — the
/// new UI is just a different face on the same view-model. Distinct subclasses exist
/// only so the shell's DataTemplates can route each one to its own page.
/// </summary>
public abstract class MainBackedViewModel : ViewModelBase
{
    public MainViewModel M { get; }
    protected MainBackedViewModel(MainViewModel main) => M = main;
}

/// <summary>OSD overlay settings (metrics, layout, position, appearance, RAM-clean popup).</summary>
public sealed class OsdPageViewModel : MainBackedViewModel
{
    public OsdPageViewModel(MainViewModel main) : base(main) { }
}

/// <summary>App appearance — accent, background colour, transparency, window layout.</summary>
public sealed class CustomizePageViewModel : MainBackedViewModel
{
    public CustomizePageViewModel(MainViewModel main) : base(main) { }
}

/// <summary>RAM cleaner + standby sweeper, manual clean, periodic sweep.</summary>
public sealed class CleanupPageViewModel : MainBackedViewModel
{
    public CleanupPageViewModel(MainViewModel main) : base(main) { }
}

/// <summary>Power-plan automation (Ultimate while gaming, core park/unpark).</summary>
public sealed class PowerPageViewModel : MainBackedViewModel
{
    public PowerPageViewModel(MainViewModel main) : base(main) { }
}

/// <summary>Startup behaviour — start with Windows, start minimized, tray notifications.</summary>
public sealed class StartupPageViewModel : MainBackedViewModel
{
    public StartupPageViewModel(MainViewModel main) : base(main) { }
}

/// <summary>The Game-Mode automation: detection + everything applied while a game runs.</summary>
public sealed class GameModePageViewModel : MainBackedViewModel
{
    public GameModePageViewModel(MainViewModel main) : base(main) { }
}
