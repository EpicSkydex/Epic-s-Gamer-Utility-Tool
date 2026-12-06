using System.Windows.Input;
using GamerUtilityTool.Models;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>The Benchmark page — runs the CPU/Memory/Disk micro-bench and shows scores.
/// The last result is persisted to config so it survives app/PC restarts.</summary>
public sealed class BenchmarkViewModel : ViewModelBase
{
    private readonly ConfigService _config;

    public ICommand RunCommand { get; }

    public BenchmarkViewModel(ConfigService config)
    {
        _config = config;
        RunCommand = new RelayCommand(() => _ = RunAsync(), () => !IsRunning);
        LoadSavedResult();
    }

    /// <summary>Restores the last run's scores from config (no-op if never ran).</summary>
    private void LoadSavedResult()
    {
        AppConfig c = _config.Config;
        if (c.BenchTotalScore <= 0) return;

        CpuScore = c.BenchCpuScore;
        MemScore = c.BenchMemScore;
        DiskScore = c.BenchDiskScore;
        TotalScore = c.BenchTotalScore;
        CpuRaw = $"{c.BenchCpuMops:0.0} Mops/s";
        MemRaw = $"{c.BenchMemGBs:0.0} GB/s";
        DiskRaw = $"{c.BenchDiskMBs:0} MB/s";
        HasResult = true;
    }

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        private set { if (SetProperty(ref _isRunning, value)) OnPropertyChanged(nameof(RunButtonText)); }
    }

    public string RunButtonText => IsRunning ? "Running..." : HasResult ? "Run again" : "Run benchmark";

    private double _progress;
    public double Progress { get => _progress; private set => SetProperty(ref _progress, value); }

    private string _phase = "";
    public string Phase { get => _phase; private set => SetProperty(ref _phase, value); }

    private bool _hasResult;
    public bool HasResult { get => _hasResult; private set => SetProperty(ref _hasResult, value); }

    private int _cpuScore, _memScore, _diskScore, _totalScore;
    public int CpuScore { get => _cpuScore; private set => SetProperty(ref _cpuScore, value); }
    public int MemScore { get => _memScore; private set => SetProperty(ref _memScore, value); }
    public int DiskScore { get => _diskScore; private set => SetProperty(ref _diskScore, value); }
    public int TotalScore { get => _totalScore; private set => SetProperty(ref _totalScore, value); }

    private string _cpuRaw = "-", _memRaw = "-", _diskRaw = "-";
    public string CpuRaw { get => _cpuRaw; private set => SetProperty(ref _cpuRaw, value); }
    public string MemRaw { get => _memRaw; private set => SetProperty(ref _memRaw, value); }
    public string DiskRaw { get => _diskRaw; private set => SetProperty(ref _diskRaw, value); }

    private async Task RunAsync()
    {
        IsRunning = true;
        Progress = 0;
        var progress = new Progress<(string phase, double pct)>(p =>
        {
            Phase = p.phase;
            Progress = p.pct * 100.0;
        });

        try
        {
            BenchResult r = await BenchmarkService.RunAsync(progress);

            CpuScore = r.CpuScore; MemScore = r.MemScore; DiskScore = r.DiskScore; TotalScore = r.TotalScore;
            CpuRaw = $"{r.CpuRaw:0.0} Mops/s";
            MemRaw = $"{r.MemRaw:0.0} GB/s";
            DiskRaw = $"{r.DiskRaw:0} MB/s";
            HasResult = true;

            AppConfig c = _config.Config;
            c.BenchCpuScore = r.CpuScore; c.BenchMemScore = r.MemScore;
            c.BenchDiskScore = r.DiskScore; c.BenchTotalScore = r.TotalScore;
            c.BenchCpuMops = r.CpuRaw; c.BenchMemGBs = r.MemRaw; c.BenchDiskMBs = r.DiskRaw;
            _config.RequestSave();
        }
        catch
        {
            Phase = "Benchmark failed - try again.";
        }
        finally
        {
            IsRunning = false;
        }
    }
}
