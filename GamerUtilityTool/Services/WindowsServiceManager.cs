using System.Diagnostics;
using System.ServiceProcess;

namespace GamerUtilityTool.Services;

/// <summary>
/// Thin, defensive wrapper around Windows services used by Server Mode's debloat.
/// Reading uses <see cref="ServiceController"/>; changing the start mode shells out to
/// <c>sc.exe</c> (reliable, needs elevation — the app runs elevated). Every call is
/// guarded so a missing/locked service can never crash the caller.
/// </summary>
public sealed class WindowsServiceManager
{
    /// <summary>Original start mode, or null if the service doesn't exist on this machine.</summary>
    public ServiceStartMode? GetStartMode(string name)
    {
        try { using var sc = new ServiceController(name); return sc.StartType; }
        catch { return null; }
    }

    public bool IsRunning(string name)
    {
        try { using var sc = new ServiceController(name); return sc.Status == ServiceControllerStatus.Running; }
        catch { return false; }
    }

    public void SetStartMode(string name, ServiceStartMode mode)
        => RunSc($"config \"{name}\" start= {ScStartArg(mode)}");

    public void Stop(string name)
    {
        try
        {
            using var sc = new ServiceController(name);
            if (sc.CanStop && sc.Status != ServiceControllerStatus.Stopped)
            {
                sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
            }
        }
        catch (Exception ex) { Debug.WriteLine($"[Services] stop {name}: {ex.Message}"); }
    }

    public void Start(string name)
    {
        try
        {
            using var sc = new ServiceController(name);
            if (sc.Status != ServiceControllerStatus.Running)
            {
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
            }
        }
        catch (Exception ex) { Debug.WriteLine($"[Services] start {name}: {ex.Message}"); }
    }

    private static string ScStartArg(ServiceStartMode mode) => mode switch
    {
        ServiceStartMode.Boot => "boot",
        ServiceStartMode.System => "system",
        ServiceStartMode.Automatic => "auto",
        ServiceStartMode.Manual => "demand",
        ServiceStartMode.Disabled => "disabled",
        _ => "demand"
    };

    private static void RunSc(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("sc.exe", args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p?.WaitForExit(10000);
        }
        catch (Exception ex) { Debug.WriteLine($"[Services] sc {args}: {ex.Message}"); }
    }
}
