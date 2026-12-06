using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>
/// The Performance Advisor page — runs the honest bottleneck scan and lists the
/// findings, worst first. Scans on first open and on demand; detection only, the
/// scan never changes anything on the system.
/// </summary>
public sealed class AdvisorViewModel : ViewModelBase
{
    public ObservableCollection<AdvisorFindingViewModel> Findings { get; } = new();
    public ICommand RescanCommand { get; }

    public AdvisorViewModel()
    {
        RescanCommand = new RelayCommand(() => _ = ScanAsync(), () => !IsScanning);
        _ = ScanAsync();
    }

    private bool _isScanning;
    public bool IsScanning
    {
        get => _isScanning;
        private set { if (SetProperty(ref _isScanning, value)) OnPropertyChanged(nameof(ScanButtonText)); }
    }

    public string ScanButtonText => IsScanning ? "Scanning..." : "Rescan";

    private string _summary = "";
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    private async Task ScanAsync()
    {
        IsScanning = true;
        try
        {
            IReadOnlyList<AdvisorFinding> results = await PerformanceAdvisorService.ScanAsync();

            Findings.Clear();
            foreach (AdvisorFinding f in results)
                Findings.Add(new AdvisorFindingViewModel(f));

            int critical = results.Count(f => f.Severity == AdvisorSeverity.Critical);
            int warnings = results.Count(f => f.Severity == AdvisorSeverity.Warning);
            int passed = results.Count(f => f.Severity == AdvisorSeverity.Ok);
            Summary = critical + warnings == 0
                ? $"No real bottlenecks found — {passed} checks passed. This rig is set up right."
                : $"{critical} real bottleneck{(critical == 1 ? "" : "s")}, {warnings} warning{(warnings == 1 ? "" : "s")} — " +
                  "fixing these beats any registry tweak.";
        }
        finally { IsScanning = false; }
    }
}

/// <summary>One finding row with its severity colour/label for the card list.</summary>
public sealed class AdvisorFindingViewModel
{
    private static readonly Brush CriticalBrush = Frozen(0xEF, 0x44, 0x44); // red-500
    private static readonly Brush WarningBrush = Frozen(0xF5, 0x9E, 0x0B);  // amber-500
    private static readonly Brush InfoBrush = Frozen(0x3B, 0x82, 0xF6);     // blue-500
    private static readonly Brush OkBrush = Frozen(0x22, 0xC5, 0x5E);       // green-500

    public AdvisorFindingViewModel(AdvisorFinding f)
    {
        Category = f.Category;
        Title = f.Title;
        Detail = f.Detail;
        (SeverityLabel, SeverityBrush) = f.Severity switch
        {
            AdvisorSeverity.Critical => ("Bottleneck", CriticalBrush),
            AdvisorSeverity.Warning => ("Warning", WarningBrush),
            AdvisorSeverity.Info => ("Hint", InfoBrush),
            _ => ("OK", OkBrush),
        };
    }

    public string Category { get; }
    public string Title { get; }
    public string Detail { get; }
    public string SeverityLabel { get; }
    public Brush SeverityBrush { get; }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }
}
