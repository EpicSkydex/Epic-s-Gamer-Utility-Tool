using GamerUtilityTool.Views;

namespace GamerUtilityTool.Services;

/// <summary>
/// Window manager for the OSD overlay — the SINGLE source of truth for whether
/// the overlay is visible and whether the sensor/FPS pipeline is running.
///
/// This exists to fix the toggle bug: the "Enable OSD" switch used to only write
/// config, so the window never reacted. Now the view-model calls
/// <see cref="Refresh"/> the instant the toggle changes, and this class shows or
/// hides the window AND starts/stops the hardware monitor accordingly (so a
/// disabled OSD consumes zero background resources).
///
/// All methods touch a WPF Window, so they MUST be called on the UI thread —
/// which is always the case here (binding setters + dispatcher-marshalled events).
/// </summary>
public sealed class OsdController
{
    private readonly ConfigService _config;
    private readonly HardwareTelemetryService _hardware;
    private OsdWindow? _window;
    private bool _isGaming;

    public OsdController(ConfigService config, HardwareTelemetryService hardware)
    {
        _config = config;
        _hardware = hardware;
    }

    /// <summary>Wires the created OSD window. Called once at startup.</summary>
    public void AttachWindow(OsdWindow window) => _window = window;

    /// <summary>True while the overlay is on screen (so the OSD is actively using telemetry).</summary>
    public bool IsOverlayVisible => _window?.IsVisible == true;

    /// <summary>Updates the game state and re-evaluates visibility.</summary>
    public void SetGaming(bool gaming)
    {
        _isGaming = gaming;
        Refresh();
    }

    /// <summary>
    /// Re-evaluates OSD visibility from the current config + game state. Call this
    /// whenever <c>OsdEnabled</c>, <c>OsdOnlyWhenGaming</c>, or the game state
    /// changes. Idempotent and safe to call repeatedly.
    /// </summary>
    public void Refresh()
    {
        if (_window is null) return;

        var c = _config.Config;
        bool shouldShow = c.OsdEnabled && (_isGaming || !c.OsdOnlyWhenGaming);

        if (shouldShow)
        {
            _hardware.Start(c.OsdRefreshMs); // start sensor timer + ETW FPS listener
            _window.ShowOverlay();
        }
        else
        {
            _window.Hide();
            _hardware.Stop();                // free background resources when hidden
        }
    }

    /// <summary>Re-applies appearance (scale/layout/colours) to the live window.</summary>
    public void ApplyAppearance() => _window?.ApplyAppearance();
}
