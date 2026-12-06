using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using GamerUtilityTool.Models;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>
/// View-model for the lean Server dashboard. Reimplements nothing: RAM flush reuses
/// <see cref="MemoryCleanerService"/>, the priority lock reuses
/// <see cref="ProcessOptimizerService"/>, and every Windows-state change goes through
/// <see cref="ServerModeManager"/> (which guarantees a clean, persisted revert).
/// </summary>
public sealed class ServerDashboardViewModel : ViewModelBase
{
    private static readonly int[] FlushMinutesByIndex = { 0, 5, 10, 15, 30, 60 };

    private readonly ConfigService _config;
    private readonly MemoryCleanerService _memory;
    private readonly ProcessOptimizerService _optimizer;
    private readonly ServerModeManager _server;
    private readonly DispatcherTimer _autoClean;

    private AppConfig Cfg => _config.Config;

    public ServerDashboardViewModel(
        ConfigService config,
        MemoryCleanerService memory,
        ProcessOptimizerService optimizer,
        ServerModeManager server)
    {
        _config = config;
        _memory = memory;
        _optimizer = optimizer;
        _server = server;

        Processes = new ObservableCollection<string>(Cfg.ServerProcessNames);

        CleanRamCommand = new RelayCommand(FlushStandby);
        ExitServerModeCommand = new RelayCommand(() => _server.DisableServerMode());
        AddProcessCommand = new RelayCommand(AddProcess);
        RemoveProcessCommand = new RelayCommand(p => RemoveProcess(p as string));
        RefreshRunningCommand = new RelayCommand(RefreshRunning);
        RefreshRunning(); // populate the running-apps picker on launch

        _autoClean = new DispatcherTimer(DispatcherPriority.Background);
        _autoClean.Tick += (_, _) => FlushStandby();
    }

    /// <summary>
    /// Server-safe RAM flush: purges ONLY the standby (cached) list. It deliberately
    /// does NOT trim working sets — trimming would evict the running game server's
    /// resident pages, which then hard-fault on the next tick and cause the client
    /// timeouts. Runs off the UI thread.
    /// </summary>
    private void FlushStandby() => _ = Task.Run(() => _memory.PurgeStandbyOnly());

    /// <summary>Called once after the window is created: applies tweaks + starts runtime.</summary>
    public void StartRuntime()
    {
        _server.ApplyFromConfig();      // apply enabled tweaks (records originals to backup)
        _optimizer.SetTargets(Cfg.ServerProcessNames);
        _optimizer.Start();

        if (Cfg.ServerAutoRamFlush)
        {
            _autoClean.Interval = TimeSpan.FromMinutes(Math.Clamp(Cfg.ServerAutoRamFlushMinutes, 1, 120));
            _autoClean.Start();
        }
    }

    // ----------------------------------------------------- RAM flush interval
    public IReadOnlyList<string> FlushOptions { get; } =
        new[] { "Off", "5 min", "10 min", "15 min", "30 min", "60 min" };

    public int SelectedFlushIndex
    {
        get
        {
            if (!Cfg.ServerAutoRamFlush) return 0;
            int idx = Array.IndexOf(FlushMinutesByIndex, Cfg.ServerAutoRamFlushMinutes);
            return idx < 1 ? 3 : idx; // default to 15 min if the stored value is unusual
        }
        set
        {
            int minutes = FlushMinutesByIndex[Math.Clamp(value, 0, FlushMinutesByIndex.Length - 1)];
            _autoClean.Stop();
            if (minutes <= 0)
            {
                Cfg.ServerAutoRamFlush = false;
            }
            else
            {
                Cfg.ServerAutoRamFlush = true;
                Cfg.ServerAutoRamFlushMinutes = minutes;
                _autoClean.Interval = TimeSpan.FromMinutes(minutes);
                _autoClean.Start();
            }
            OnPropertyChanged();
            _config.RequestSave();
        }
    }

    // ----------------------------------------------------- server tweak toggles
    public bool NetworkThrottleOff
    {
        get => Cfg.ServerNetworkThrottleOff;
        set { if (Cfg.ServerNetworkThrottleOff == value) return; _server.SetNetworkThrottle(value); OnPropertyChanged(); }
    }

    public bool TcpNoDelay
    {
        get => Cfg.ServerTcpNoDelay;
        set { if (Cfg.ServerTcpNoDelay == value) return; _server.SetTcpNoDelay(value); OnPropertyChanged(); }
    }

    public bool HighPerfPower
    {
        get => Cfg.ServerHighPerfPower;
        set { if (Cfg.ServerHighPerfPower == value) return; _server.SetHighPerfPower(value); OnPropertyChanged(); }
    }

    public bool DebloatEnabled
    {
        get => Cfg.ServerDebloatEnabled;
        set
        {
            if (Cfg.ServerDebloatEnabled == value) return;
            if (value) _server.ApplyDebloat(); else _server.RevertDebloat();
            OnPropertyChanged();
        }
    }

    // ----------------------------------------------------- process priority list
    /// <summary>Executables the optimizer locks to High priority. Editable add/remove.</summary>
    public ObservableCollection<string> Processes { get; }

    /// <summary>
    /// Currently running user-facing apps (same detection as the Smart Process Pauser).
    /// Ticking one puts it on the priority-lock list without any typing.
    /// </summary>
    public ObservableCollection<ProcessItemViewModel> RunningProcesses { get; } = new();

    private string _newProcess = "";
    /// <summary>Text in the "add process" box (e.g. "PalServer.exe").</summary>
    public string NewProcess { get => _newProcess; set => SetProperty(ref _newProcess, value); }

    private void AddProcess()
    {
        string name = NewProcess?.Trim() ?? "";
        if (name.Length == 0 || IsLocked(name)) return;
        Processes.Add(name);
        NewProcess = "";
        CommitProcesses();
    }

    private void RemoveProcess(string? name)
    {
        if (name is null) return;
        string? match = Processes.FirstOrDefault(p => p.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (match is not null) Processes.Remove(match);
        CommitProcesses();
    }

    private void RefreshRunning()
    {
        RunningProcesses.Clear();
        foreach (string name in ProcessPauserService.GetUserFacingProcesses())
            RunningProcesses.Add(new ProcessItemViewModel(name, IsLocked(name), OnRunningToggled));
    }

    private void OnRunningToggled(ProcessItemViewModel item)
    {
        if (item.IsSelected)
        {
            // Store with ".exe" to match the existing config entries (PalServer.exe, …).
            if (!IsLocked(item.Name)) Processes.Add(item.Name + ".exe");
        }
        else
        {
            string? match = Processes.FirstOrDefault(p => NamesMatch(p, item.Name));
            if (match is not null) Processes.Remove(match);
        }
        CommitProcesses();
    }

    private void CommitProcesses()
    {
        Cfg.ServerProcessNames = Processes.ToList();
        _optimizer.SetTargets(Cfg.ServerProcessNames);
        _config.RequestSave();

        // Keep the picker toggles honest after a manual add/remove.
        foreach (ProcessItemViewModel item in RunningProcesses)
            item.SetSelectedQuiet(IsLocked(item.Name));
    }

    private bool IsLocked(string name) => Processes.Any(p => NamesMatch(p, name));

    /// <summary>Case-insensitive compare that ignores a trailing ".exe" on either side.</summary>
    private static bool NamesMatch(string a, string b) =>
        string.Equals(StripExe(a), StripExe(b), StringComparison.OrdinalIgnoreCase);

    private static string StripExe(string name)
    {
        name = name.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    // ----------------------------------------------------- commands
    public ICommand CleanRamCommand { get; }
    public ICommand ExitServerModeCommand { get; }
    public ICommand AddProcessCommand { get; }
    public ICommand RemoveProcessCommand { get; }
    public ICommand RefreshRunningCommand { get; }
}
