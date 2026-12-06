using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using GamerUtilityTool.Models;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>The Presets page — a grid of one-click optimization bundles.</summary>
public sealed class PresetsViewModel : ViewModelBase
{
    public ObservableCollection<PresetItemViewModel> Presets { get; } = new();

    public PresetsViewModel(IEnumerable<TweakPreset> presets, IReadOnlyDictionary<string, Tweak> catalog, ConfigService config)
    {
        foreach (TweakPreset p in presets) Presets.Add(new PresetItemViewModel(p, catalog, config));
        RebootNotice.Changed += () => OnPropertyChanged(nameof(RebootPending));
    }

    /// <summary>True once any reboot-requiring tweak was changed this session.</summary>
    public bool RebootPending => RebootNotice.IsPending;
}

/// <summary>One preset card; applying runs every tweak in the bundle on a worker thread.</summary>
public sealed class PresetItemViewModel : ViewModelBase
{
    private static readonly Brush SafeBrush = Frozen(0xFF, 0x22, 0xC5, 0x5E);
    private static readonly Brush BalancedBrush = Frozen(0xFF, 0xF5, 0x9E, 0x0B);

    private readonly TweakPreset _preset;
    private readonly IReadOnlyDictionary<string, Tweak> _catalog;
    private readonly ConfigService _config;

    public PresetItemViewModel(TweakPreset preset, IReadOnlyDictionary<string, Tweak> catalog, ConfigService config)
    {
        _preset = preset;
        _catalog = catalog;
        _config = config;
        ApplyCommand = new RelayCommand(() => _ = ApplyAsync(), () => !IsBusy);
    }

    public string Name => _preset.Name;
    public string Description => _preset.Description;
    public string RiskText => _preset.Risk == TweakRisk.Safe ? "Safe" : "Balanced";
    public Brush RiskBrush => _preset.Risk == TweakRisk.Safe ? SafeBrush : BalancedBrush;
    public int TweakCount => _preset.TweakIds.Length;

    public ICommand ApplyCommand { get; }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        private set { if (SetProperty(ref _isBusy, value)) OnPropertyChanged(nameof(StatusText)); }
    }

    private int _applied;
    public string StatusText => IsBusy ? "Applying..." : _applied > 0 ? $"Applied {_applied} tweaks" : $"{TweakCount} tweaks";

    private async Task ApplyAsync()
    {
        IsBusy = true;
        int count = 0;
        int rebootChanges = 0;
        var appliedIds = new List<string>();
        await Task.Run(() =>
        {
            foreach (string id in _preset.TweakIds)
            {
                if (!_catalog.TryGetValue(id, out Tweak? t)) continue;
                try
                {
                    bool wasOn = false;
                    try { wasOn = t.ReadEnabled(); } catch { /* treat unreadable as off */ }
                    t.Apply();
                    count++;
                    appliedIds.Add(id);
                    // Count reboot-tweaks the preset ACTUALLY changed (already-on ones don't need a restart).
                    if (t.RequiresReboot && !wasOn) rebootChanges++;
                }
                catch { /* skip a failed tweak, keep going */ }
            }
        }).ConfigureAwait(true);

        // Persist what the preset switched on so it is re-applied at every app start
        // (and so the Gaming/FPS/Latency toggles survive Windows resetting values).
        foreach (string id in appliedIds)
            TweakCategoryViewModel.RecordTweakState(_config, id, on: true);

        if (rebootChanges > 0)
            RebootNotice.NotifyRebootRequired(
                $"{rebootChanges} tweak{(rebootChanges == 1 ? "" : "s")} from the '{_preset.Name}' preset");

        _applied = count;
        IsBusy = false;
        OnPropertyChanged(nameof(StatusText));
    }

    private static SolidColorBrush Frozen(byte a, byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        br.Freeze();
        return br;
    }
}
