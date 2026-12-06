using System.Diagnostics;
using System.ServiceProcess;

namespace GamerUtilityTool.Services;

/// <summary>
/// Pro feature ("Ping Protector") — stops noisy background services (Windows Update
/// <c>wuauserv</c> and the Background Intelligent Transfer Service <c>BITS</c>) while
/// a game runs so a surprise download can't spike latency, then restarts exactly the
/// ones it stopped. Needs admin (we run elevated); every call is try/caught.
///
/// Note: these services don't support Pause/Continue, so we Stop/Start them.
/// </summary>
public sealed class BackgroundServicePauser
{
    private static readonly string[] ManagedServices = { "wuauserv", "BITS" };
    private readonly List<string> _stoppedByUs = new();

    public void PauseAll()
    {
        _stoppedByUs.Clear();
        foreach (string name in ManagedServices)
        {
            try
            {
                using var sc = new ServiceController(name);
                if (sc.Status == ServiceControllerStatus.Running)
                {
                    sc.Stop();
                    _stoppedByUs.Add(name); // only resume what we actually stopped
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SvcPauser] stop {name} failed (admin?): {ex.Message}");
            }
        }
    }

    public void ResumeAll()
    {
        foreach (string name in _stoppedByUs.ToArray())
        {
            try
            {
                using var sc = new ServiceController(name);
                if (sc.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)
                    sc.Start();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SvcPauser] start {name} failed: {ex.Message}");
            }
        }
        _stoppedByUs.Clear();
    }
}
