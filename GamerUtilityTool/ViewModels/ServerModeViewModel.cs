using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>
/// Shell page that explains Dedicated Server Mode and lets the user enter it. The
/// actual transition (backup + apply + restart) lives in <see cref="ServerModeManager"/>;
/// this VM is just the entry point. The confirm dialog is shown by the view.
/// </summary>
public sealed class ServerModeViewModel : ViewModelBase
{
    private readonly ServerModeManager _server;

    public ServerModeViewModel(ServerModeManager server) => _server = server;

    /// <summary>Backs up current state, applies the server profile, and restarts the app.</summary>
    public void Enable() => _server.EnableServerMode();
}
