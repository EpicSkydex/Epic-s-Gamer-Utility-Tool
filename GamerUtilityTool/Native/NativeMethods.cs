using System.Runtime.InteropServices;

namespace GamerUtilityTool.Native;

// =============================================================================
//  NativeMethods.cs
//  Every raw P/Invoke signature the tool relies on. Nothing in here contains
//  business logic — services wrap these calls with safety checks and disposal.
//  SetLastError + Marshal.GetLastWin32Error() is used wherever a failure needs
//  to be diagnosable.
// =============================================================================
internal static class NativeMethods
{
    // -------------------------------------------------------------------------
    //  kernel32 — process handles & memory status
    // -------------------------------------------------------------------------
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    /// <summary>Frees a buffer the power API allocated for us (e.g. the active-scheme GUID).</summary>
    [DllImport("kernel32.dll")]
    public static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    /// <summary>Creation time of a process (needs PROCESS_QUERY_LIMITED_INFORMATION).</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessTimes(IntPtr hProcess, out long lpCreationTime,
        out long lpExitTime, out long lpKernelTime, out long lpUserTime);

    // -------------------------------------------------------------------------
    //  kernel32 — Toolhelp process snapshot. One cheap kernel call that yields
    //  every PID + parent PID + exe name, without allocating a Process object
    //  (and its thread list) per process like Process.GetProcesses() does.
    // -------------------------------------------------------------------------
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    // -------------------------------------------------------------------------
    //  kernel32/user32 — dedicated input-hook thread (own message loop + priority)
    // -------------------------------------------------------------------------
    [DllImport("kernel32.dll")]
    public static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetThreadPriority(IntPtr hThread, int nPriority);

    /// <summary>Returns &gt;0 for a message, 0 for WM_QUIT, -1 on error.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    // -------------------------------------------------------------------------
    //  psapi — flush a process's working set back to the standby list.
    //  Available on the target process handle; requires PROCESS_SET_QUOTA |
    //  PROCESS_QUERY_INFORMATION. (kernel32 also re-exports this as
    //  K32EmptyWorkingSet, but psapi.dll is the canonical name.)
    // -------------------------------------------------------------------------
    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EmptyWorkingSet(IntPtr hProcess);

    /// <summary>
    /// Puts a process into (or out of) EcoQoS — Windows' "Efficiency mode" — by setting
    /// PROCESS_POWER_THROTTLING_STATE. Needs PROCESS_SET_INFORMATION. This is the same
    /// mechanism behind the green-leaf icon in the Task Manager.
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetProcessInformation(IntPtr hProcess, int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation, uint processInformationSize);

    /// <summary>Sets a process's base scheduling priority class. Needs PROCESS_SET_INFORMATION.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetPriorityClass(IntPtr hProcess, uint dwPriorityClass);

    // -------------------------------------------------------------------------
    //  ntdll — undocumented but stable: suspend/resume a whole process and the
    //  system-wide memory list control used to purge the standby list.
    // -------------------------------------------------------------------------
    [DllImport("ntdll.dll", SetLastError = false)]
    public static extern uint NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll", SetLastError = false)]
    public static extern uint NtResumeProcess(IntPtr processHandle);

    /// <summary>
    /// We pass a single <see cref="SystemMemoryListCommand"/> by reference as the
    /// "information" buffer (length = 4). Used to purge the standby list.
    /// </summary>
    [DllImport("ntdll.dll", SetLastError = false)]
    public static extern uint NtSetSystemInformation(
        SystemInformationClass systemInformationClass,
        ref int systemInformation,
        int systemInformationLength);

    // -------------------------------------------------------------------------
    //  advapi32 — enable the privileges the above calls need (SeProfileSingle,
    //  SeIncreaseQuota, SeDebug). Without these, purge/trim silently no-ops.
    // -------------------------------------------------------------------------
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState,
        uint bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    // -------------------------------------------------------------------------
    //  powrprof — switch the active power scheme natively (faster + no flicker
    //  vs. shelling out to powercfg for the activation step).
    // -------------------------------------------------------------------------
    [DllImport("powrprof.dll")]
    public static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    public static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    // -------------------------------------------------------------------------
    //  user32 — global keyboard hook + synthetic input for the SOCD cleaner
    // -------------------------------------------------------------------------
    /// <summary>Signature for a WH_KEYBOARD_LL callback.</summary>
    public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    /// <summary>Maps a virtual-key to its hardware scan code (MAPVK_VK_TO_VSC = 0).</summary>
    [DllImport("user32.dll")]
    public static extern uint MapVirtualKey(uint uCode, uint uMapType);

    // -------------------------------------------------------------------------
    //  user32 — foreground window / monitor geometry for OSD placement and the
    //  fullscreen-game heuristic.
    // -------------------------------------------------------------------------
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    /// <summary>Moves a window in PHYSICAL pixels (bypasses WPF's DIP conversion).</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    // -------------------------------------------------------------------------
    //  user32 — extended window styles (make the OSD click-through / no-activate).
    //  64-bit safe variants.
    // -------------------------------------------------------------------------
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    /// <summary>
    /// Cloaks a window from screen capture (WDA_EXCLUDEFROMCAPTURE) so anti-cheat
    /// screenshot/stream scrapers never see the overlay. Win10 2004+.
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    // -------------------------------------------------------------------------
    //  kernel32 — priority class + CPU affinity by raw handle. The managed
    //  Process.GetProcessById() path enumerates EVERY process on the system for
    //  each call; on the alt-tab hot path (dozens of browser processes) that cost
    //  real milliseconds per process. These need only one OpenProcess.
    // -------------------------------------------------------------------------
    /// <summary>Returns the priority class, or 0 on failure. Needs PROCESS_QUERY_LIMITED_INFORMATION.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint GetPriorityClass(IntPtr hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessAffinityMask(IntPtr hProcess, out UIntPtr lpProcessAffinityMask, out UIntPtr lpSystemAffinityMask);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetProcessAffinityMask(IntPtr hProcess, UIntPtr dwProcessAffinityMask);

    // -------------------------------------------------------------------------
    //  user32 — top-level window enumeration (which apps can the user Alt-Tab to?)
    // -------------------------------------------------------------------------
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    /// <summary>GW_OWNER = 4 → the owner window (owned popups are not Alt-Tab entries).</summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

    /// <summary>
    /// Posts a message to every top-level window WITHOUT waiting for any of them. Used for
    /// the WM_SETTINGCHANGE broadcast: SystemParametersInfo(SPIF_SENDCHANGE) sends it
    /// synchronously, so a single busy window (a game that is still loading, a frozen app)
    /// blocked the calling thread — the UI thread — for as long as that window didn't pump.
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SendNotifyMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
