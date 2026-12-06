using System.Windows.Media;
using GamerUtilityTool.Models;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>
/// Binds one <see cref="Tweak"/> to a TweakRow: name, badges, and a toggle whose
/// apply/revert + state re-read run on a worker thread so the UI never blocks. The
/// toggle is "echoed back" from the real registry state after the write, so a failed
/// write simply snaps back instead of lying about success.
/// </summary>
public sealed class TweakItemViewModel : ViewModelBase
{
    private static readonly Brush SafeBrush = Frozen(0xFF, 0x22, 0xC5, 0x5E);     // green-500
    private static readonly Brush BalancedBrush = Frozen(0xFF, 0xF5, 0x9E, 0x0B); // amber-500

    private readonly Tweak _tweak;
    private readonly Action<string, bool>? _onStateCommitted;
    private bool _suppress;

    /// <param name="onStateCommitted">Called with (tweak id, actual state) after every
    /// apply/revert so the owner can persist which tweaks are ON (startup re-apply).</param>
    public TweakItemViewModel(Tweak tweak, Action<string, bool>? onStateCommitted = null)
    {
        _tweak = tweak;
        _onStateCommitted = onStateCommitted;
    }

    public string Name => _tweak.Name;
    public string Description => _tweak.Description;
    public string RiskText => _tweak.Risk == TweakRisk.Safe ? "Safe" : "Balanced";
    public Brush RiskBrush => _tweak.Risk == TweakRisk.Safe ? SafeBrush : BalancedBrush;
    public bool RequiresAdmin => _tweak.RequiresAdmin;
    public bool RequiresReboot => _tweak.RequiresReboot;

    private bool _isOn;
    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (!SetProperty(ref _isOn, value) || _suppress) return;
            _ = ApplyAsync(value);
        }
    }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }

    /// <summary>Reads the live state without firing apply (used on page load / refresh).</summary>
    public async Task RefreshStateAsync()
    {
        bool on = await Task.Run(_tweak.ReadEnabled).ConfigureAwait(true);
        SetOnQuiet(on);
    }

    private async Task ApplyAsync(bool on)
    {
        IsBusy = true;
        try
        {
            await Task.Run(() =>
            {
                if (on) _tweak.Apply();
                else _tweak.Revert();
            }).ConfigureAwait(true);

            bool actual = await Task.Run(_tweak.ReadEnabled).ConfigureAwait(true);
            SetOnQuiet(actual); // reflect reality, not the request
            _onStateCommitted?.Invoke(_tweak.Id, actual);

            // The change went through but only counts after a restart — say so,
            // instead of silently letting the user believe it's already active.
            if (_tweak.RequiresReboot && actual == on)
                RebootNotice.NotifyRebootRequired(_tweak.Name);
        }
        catch
        {
            SetOnQuiet(!on);
            _onStateCommitted?.Invoke(_tweak.Id, !on);
        }
        finally { IsBusy = false; }
    }

    private void SetOnQuiet(bool value)
    {
        _suppress = true;
        IsOn = value;
        _suppress = false;
    }

    private static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }
}
