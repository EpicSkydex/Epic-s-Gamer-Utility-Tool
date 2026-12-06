using System.Collections.ObjectModel;
using System.Windows.Input;
using GamerUtilityTool.Models;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>
/// A tweak page (Gaming / FPS / Latency): a titled list of <see cref="TweakItemViewModel"/>.
/// Live states are read on construction and on demand via <see cref="RefreshCommand"/>,
/// all off the UI thread. Every toggle is recorded in config so the ON set can be
/// re-applied at startup (see <see cref="TweakCatalog.ReapplySaved"/>).
/// </summary>
public sealed class TweakCategoryViewModel : ViewModelBase
{
    public string Title { get; }
    public string Subtitle { get; }
    public ObservableCollection<TweakItemViewModel> Tweaks { get; } = new();
    public ICommand RefreshCommand { get; }

    public TweakCategoryViewModel(string title, string subtitle, IEnumerable<Tweak> tweaks, ConfigService config)
    {
        Title = title;
        Subtitle = subtitle;
        foreach (Tweak t in tweaks)
            Tweaks.Add(new TweakItemViewModel(t, (id, on) => RecordTweakState(config, id, on)));

        RefreshCommand = new RelayCommand(() => _ = RefreshAllAsync());
        _ = RefreshAllAsync();

        // Sticky "Restart pending" banner: pages are cached for the app's lifetime,
        // so subscribing without unsubscribing is fine here.
        RebootNotice.Changed += () => OnPropertyChanged(nameof(RebootPending));
    }

    /// <summary>True once any reboot-requiring tweak was changed this session.</summary>
    public bool RebootPending => RebootNotice.IsPending;

    /// <summary>Keeps <see cref="AppConfig.AppliedTweakIds"/> in sync with the toggles.</summary>
    internal static void RecordTweakState(ConfigService config, string id, bool on)
    {
        List<string> list = config.Config.AppliedTweakIds;
        if (on)
        {
            if (!list.Contains(id)) list.Add(id);
        }
        else
        {
            list.Remove(id);
        }
        config.RequestSave();
    }

    private async Task RefreshAllAsync()
    {
        foreach (TweakItemViewModel t in Tweaks)
            await t.RefreshStateAsync();
    }
}
