using System.Runtime.InteropServices;

namespace GamerUtilityTool.Services;

/// <summary>
/// Pro feature — forces the global Windows timer resolution to its maximum
/// (0.5 ms / 5000 100-ns units) while a game runs, which tightens timer-driven
/// waits and can shave input latency. Reverted when the game closes.
///
/// WINDOWS 11 FIX: since Win10 2004 / Win11, Windows IGNORES timer-resolution
/// requests from processes that are minimised or in the background — and this app
/// always runs as a background tray process, so the request silently did nothing.
/// We opt out of that behaviour once via SetProcessInformation
/// (PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION, StateMask = 0 → "always
/// honour my resolution"), which makes the 0.5 ms request effective again.
/// </summary>
public sealed class TimerResolutionManager
{
    [DllImport("ntdll.dll", EntryPoint = "NtSetTimerResolution")]
    private static extern int NtSetTimerResolution(uint DesiredResolution, bool SetResolution, out uint CurrentResolution);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr hProcess, int ProcessInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE ProcessInformation, uint ProcessInformationSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    private const int ProcessPowerThrottling = 4; // PROCESS_INFORMATION_CLASS
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION = 0x4;

    private bool _wasSet = false;
    private bool _optedOutOfThrottling = false;

    public void EnableMaximumResolution()
    {
        OptOutOfTimerThrottlingOnce();
        try { NtSetTimerResolution(5000, true, out uint currentRes); _wasSet = true; } catch { }
    }

    public void RevertResolution()
    {
        if (!_wasSet) return;
        try { NtSetTimerResolution(0, false, out uint currentRes); _wasSet = false; } catch { }
    }

    /// <summary>Tells Windows to honour our timer-resolution request even while we are a
    /// background process. No-op on Windows 10 builds that don't know the flag.</summary>
    private void OptOutOfTimerThrottlingOnce()
    {
        if (_optedOutOfThrottling) return;
        _optedOutOfThrottling = true;
        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
                StateMask = 0 // 0 = do NOT ignore my timer resolution when backgrounded
            };
            SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling,
                ref state, (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
        }
        catch { /* older Windows — the classic global behaviour already applies */ }
    }
}
