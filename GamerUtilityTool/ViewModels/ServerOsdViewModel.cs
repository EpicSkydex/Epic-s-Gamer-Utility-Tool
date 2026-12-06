using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Windows.Threading;
using GamerUtilityTool.Native;
using GamerUtilityTool.Services;

namespace GamerUtilityTool.ViewModels;

/// <summary>One CPU core's live usage row in the server OSD.</summary>
public sealed class CoreUsage : ViewModelBase
{
    public string Label { get; }
    public CoreUsage(int index) => Label = $"C{index}";

    private double _percent;
    public double Percent { get => _percent; set => SetProperty(ref _percent, value); }

    private string _text = "0%";
    public string Text { get => _text; private set => SetProperty(ref _text, value); }

    public void Update(double pct) { Percent = pct; Text = $"{pct:0}%"; }
}

/// <summary>
/// View-model for the always-on-top RDP monitoring widget: per-core CPU, exact RAM,
/// and live network up/download in Mbps. Pure read-only sampling on a 1 s timer.
/// </summary>
public sealed class ServerOsdViewModel : ViewModelBase, IDisposable
{
    private readonly CpuCoreSampler _cpu = new();
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _netClock = Stopwatch.StartNew();
    private long _prevRx, _prevTx;
    private double _prevSeconds;

    public ObservableCollection<CoreUsage> Cores { get; } = new();

    public ServerOsdViewModel()
    {
        for (int i = 0; i < _cpu.CoreCount; i++) Cores.Add(new CoreUsage(i));

        (_prevRx, _prevTx) = ReadNetTotals();
        _prevSeconds = _netClock.Elapsed.TotalSeconds;

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Sample();
        _timer.Start();
        Sample();
    }

    private string _ramText = "—";
    public string RamText { get => _ramText; private set => SetProperty(ref _ramText, value); }

    private double _ramPercent;
    public double RamPercent { get => _ramPercent; private set => SetProperty(ref _ramPercent, value); }

    private string _downText = "0.0 Mbps";
    public string DownText { get => _downText; private set => SetProperty(ref _downText, value); }

    private string _upText = "0.0 Mbps";
    public string UpText { get => _upText; private set => SetProperty(ref _upText, value); }

    private void Sample()
    {
        // --- CPU per core ---
        double[] usage = _cpu.Sample();
        for (int i = 0; i < Cores.Count && i < usage.Length; i++) Cores[i].Update(usage[i]);

        // --- RAM (exact) ---
        var mem = MEMORYSTATUSEX.Create();
        if (NativeMethods.GlobalMemoryStatusEx(ref mem))
        {
            double totalGb = mem.ullTotalPhys / (1024.0 * 1024 * 1024);
            double usedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024 * 1024);
            RamText = $"{usedGb:0.0} GB / {totalGb:0.0} GB";
            RamPercent = mem.dwMemoryLoad;
        }

        // --- Network (Mbps) ---
        (long rx, long tx) = ReadNetTotals();
        double now = _netClock.Elapsed.TotalSeconds;
        double dt = now - _prevSeconds;
        if (dt > 0)
        {
            double down = (rx - _prevRx) * 8.0 / 1_000_000.0 / dt; // bytes→bits→Mb
            double up = (tx - _prevTx) * 8.0 / 1_000_000.0 / dt;
            DownText = $"{Math.Max(0, down):0.0} Mbps";
            UpText = $"{Math.Max(0, up):0.0} Mbps";
        }
        _prevRx = rx; _prevTx = tx; _prevSeconds = now;
    }

    private static (long rx, long tx) ReadNetTotals()
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    continue;
                IPv4InterfaceStatistics s = ni.GetIPv4Statistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
            }
        }
        catch { /* ignore — return whatever we summed */ }
        return (rx, tx);
    }

    public void Dispose() => _timer.Stop();
}
