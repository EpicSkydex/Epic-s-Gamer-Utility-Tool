using System.Collections.ObjectModel;
using System.Windows.Input;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>The Network page — DNS presets applied to the chosen adapter, plus a flush.</summary>
public sealed class NetworkViewModel : ViewModelBase
{
    public ObservableCollection<string> Adapters { get; } = new();
    public IReadOnlyList<DnsPreset> Presets => DnsService.Presets;

    public ICommand ApplyCommand { get; }
    public ICommand FlushCommand { get; }

    public NetworkViewModel()
    {
        foreach (string a in DnsService.GetActiveAdapters()) Adapters.Add(a);
        _selectedAdapter = Adapters.FirstOrDefault();

        ApplyCommand = new RelayCommand(p => _ = ApplyAsync(p as DnsPreset), _ => !IsBusy && SelectedAdapter is not null);
        FlushCommand = new RelayCommand(() => _ = FlushAsync(), () => !IsBusy);
    }

    private string? _selectedAdapter;
    public string? SelectedAdapter { get => _selectedAdapter; set => SetProperty(ref _selectedAdapter, value); }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }

    private string _status = "Pick a DNS provider to apply to the selected adapter.";
    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    private async Task ApplyAsync(DnsPreset? preset)
    {
        if (preset is null || SelectedAdapter is null) return;
        IsBusy = true;
        Status = $"Applying {preset.Name} to {SelectedAdapter}...";
        bool ok = await DnsService.ApplyAsync(preset, SelectedAdapter);
        Status = ok ? $"DNS set to {preset.Name} on {SelectedAdapter}." : $"Failed to set DNS on {SelectedAdapter}.";
        IsBusy = false;
    }

    private async Task FlushAsync()
    {
        IsBusy = true;
        Status = "Flushing DNS cache...";
        bool ok = await DnsService.FlushAsync();
        Status = ok ? "DNS cache flushed." : "Flush failed.";
        IsBusy = false;
    }
}
