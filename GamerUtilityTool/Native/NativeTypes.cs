using System.Runtime.InteropServices;

namespace GamerUtilityTool.Native;

// =============================================================================
//  NativeTypes.cs
//  All Win32 structs, enums and constants used by the P/Invoke layer live here
//  so the DllImport signatures in NativeMethods.cs stay short and readable.
// =============================================================================

#region Memory

/// <summary>
/// Mirror of the Win32 MEMORYSTATUSEX structure (kernel32!GlobalMemoryStatusEx).
/// We use it to measure available physical memory before/after a clean so the
/// UI can report the exact number of bytes that were actually freed.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MEMORYSTATUSEX
{
    public uint dwLength;          // sizeof(MEMORYSTATUSEX) — MUST be set before the call
    public uint dwMemoryLoad;      // 0..100 percentage of physical memory in use
    public ulong ullTotalPhys;
    public ulong ullAvailPhys;
    public ulong ullTotalPageFile;
    public ulong ullAvailPageFile;
    public ulong ullTotalVirtual;
    public ulong ullAvailVirtual;
    public ulong ullAvailExtendedVirtual;

    public static MEMORYSTATUSEX Create() => new() { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
}

/// <summary>
/// SYSTEM_INFORMATION_CLASS values we care about for ntdll!NtSetSystemInformation.
/// </summary>
internal enum SystemInformationClass
{
    SystemMemoryListInformation = 0x50 // 80 — controls the standby / modified page lists
}

/// <summary>
/// Mirror of PROCESS_POWER_THROTTLING_STATE (kernel32!SetProcessInformation). Toggling
/// EXECUTION_SPEED in the control + state masks turns the "Efficiency mode" (EcoQoS) on;
/// a zeroed control mask hands scheduling back to Windows.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PROCESS_POWER_THROTTLING_STATE
{
    public uint Version;
    public uint ControlMask;
    public uint StateMask;
}

/// <summary>
/// Commands accepted by SystemMemoryListInformation. Purging the standby list is
/// what kills the "first launch micro-stutter" caused by stale file cache.
/// </summary>
internal enum SystemMemoryListCommand
{
    MemoryCaptureAccessedBits = 0,
    MemoryCaptureAndResetAccessedBits = 1,
    MemoryEmptyWorkingSets = 2,            // flush working sets of every process (needs SeProfileSingleProcess)
    MemoryFlushModifiedList = 3,
    MemoryPurgeStandbyList = 4,            // the big one — frees the System (cached) memory
    MemoryPurgeLowPriorityStandbyList = 5
}

#endregion

#region Privileges (advapi32)

[StructLayout(LayoutKind.Sequential)]
internal struct LUID
{
    public uint LowPart;
    public int HighPart;
}

[StructLayout(LayoutKind.Sequential)]
internal struct LUID_AND_ATTRIBUTES
{
    public LUID Luid;
    public uint Attributes;
}

[StructLayout(LayoutKind.Sequential)]
internal struct TOKEN_PRIVILEGES
{
    public uint PrivilegeCount; // we only ever enable one privilege at a time
    public LUID_AND_ATTRIBUTES Privileges;
}

#endregion

#region Keyboard hook + SendInput (user32)

/// <summary>
/// Data passed to a WH_KEYBOARD_LL hook callback (user32!KBDLLHOOKSTRUCT).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct KBDLLHOOKSTRUCT
{
    public uint vkCode;        // virtual-key code
    public uint scanCode;      // hardware scan code
    public uint flags;         // LLKHF_* flags (bit 4 = injected)
    public uint time;
    public UIntPtr dwExtraInfo; // we stamp our synthetic events here to recognise them
}

internal enum InputType : uint
{
    Mouse = 0,
    Keyboard = 1,
    Hardware = 2
}

[StructLayout(LayoutKind.Sequential)]
internal struct KEYBDINPUT
{
    public ushort wVk;
    public ushort wScan;
    public uint dwFlags;
    public uint time;
    public UIntPtr dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MOUSEINPUT
{
    public int dx;
    public int dy;
    public uint mouseData;
    public uint dwFlags;
    public uint time;
    public UIntPtr dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
internal struct HARDWAREINPUT
{
    public uint uMsg;
    public ushort wParamL;
    public ushort wParamH;
}

[StructLayout(LayoutKind.Explicit)]
internal struct InputUnion
{
    [FieldOffset(0)] public KEYBDINPUT ki;
    [FieldOffset(0)] public MOUSEINPUT mi;
    [FieldOffset(0)] public HARDWAREINPUT hi;
}

[StructLayout(LayoutKind.Sequential)]
internal struct INPUT
{
    public InputType type;
    public InputUnion u;
}

#endregion

#region Windowing / monitor (user32) — used to place the click-through OSD

[StructLayout(LayoutKind.Sequential)]
internal struct RECT
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MONITORINFO
{
    public uint cbSize;
    public RECT rcMonitor;
    public RECT rcWork;
    public uint dwFlags;

    public static MONITORINFO Create() => new() { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
}

#endregion

#region Toolhelp snapshot + message loop (kernel32 / user32)

/// <summary>One row of a Toolhelp process snapshot (kernel32!PROCESSENTRY32W).</summary>
[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal struct PROCESSENTRY32W
{
    public uint dwSize;
    public uint cntUsage;
    public uint th32ProcessID;
    public IntPtr th32DefaultHeapID;
    public uint th32ModuleID;
    public uint cntThreads;
    public uint th32ParentProcessID;
    public int pcPriClassBase;
    public uint dwFlags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
    public string szExeFile;

    public static PROCESSENTRY32W Create() => new() { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
}

/// <summary>user32!MSG — only needed so the hook thread can pump GetMessage.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MSG
{
    public IntPtr hwnd;
    public uint message;
    public IntPtr wParam;
    public IntPtr lParam;
    public uint time;
    public int ptX;
    public int ptY;
}

#endregion

/// <summary>
/// Central bag of raw Win32 numeric constants. Keeping them named and in one
/// place makes the call sites self-documenting.
/// </summary>
internal static class Win32Constants
{
    // ---- OpenProcess access rights ----
    public const uint PROCESS_QUERY_INFORMATION = 0x0400;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint PROCESS_SET_QUOTA = 0x0100;       // required by EmptyWorkingSet
    public const uint PROCESS_SUSPEND_RESUME = 0x0800;  // required by Nt(Suspend|Resume)Process
    public const uint PROCESS_SET_INFORMATION = 0x0200; // affinity / priority / EcoQoS

    // ---- Efficiency mode (EcoQoS) + priority classes for the Smart Process Pauser ----
    public const int ProcessPowerThrottling = 4; // PROCESS_INFORMATION_CLASS value
    public const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    public const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
    public const uint IDLE_PRIORITY_CLASS = 0x00000040;
    public const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;
    public const uint NORMAL_PRIORITY_CLASS = 0x00000020;
    public const uint ABOVE_NORMAL_PRIORITY_CLASS = 0x00008000;
    public const uint HIGH_PRIORITY_CLASS = 0x00000080;

    // ---- Window enumeration / broadcast ----
    public const uint GW_OWNER = 4;
    public static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
    public const uint WM_SETTINGCHANGE = 0x001A;

    // ---- Token / privilege ----
    public const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    public const uint TOKEN_QUERY = 0x0008;
    public const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    public const string SE_PROF_SINGLE_PROCESS_NAME = "SeProfileSingleProcessPrivilege"; // standby purge
    public const string SE_INC_QUOTA_NAME = "SeIncreaseQuotaPrivilege";                  // working-set trim
    public const string SE_DEBUG_NAME = "SeDebugPrivilege";                              // open foreign processes

    // ---- Clutch Mode: Windows keys to block while gaming ----
    public const uint VK_LWIN = 0x5B;
    public const uint VK_RWIN = 0x5C;

    // ---- Low-level keyboard hook ----
    public const int WH_KEYBOARD_LL = 13;
    public const int WM_KEYDOWN = 0x0100;
    public const int WM_KEYUP = 0x0101;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_SYSKEYUP = 0x0105;
    public const uint LLKHF_INJECTED = 0x10;

    // ---- SendInput key flags ----
    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_SCANCODE = 0x0008;

    // Magic value stamped into dwExtraInfo on keys WE synthesise, so the hook
    // can ignore its own output and avoid an infinite feedback loop.
    public static readonly UIntPtr SOCD_SYNTHETIC_TAG = new(0x47555401u); // "GUT\x01"

    // ---- Extended window styles for the OSD overlay ----
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x00000020; // click-through (mouse falls through)
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_TOOLWINDOW = 0x00000080;  // hide from Alt-Tab
    public const int WS_EX_NOACTIVATE = 0x08000000;  // never steal focus from the game

    // SetWindowDisplayAffinity: omit the overlay from ALL screen-capture pipelines
    // (BitBlt, Desktop Duplication, DWM thumbnailing) — anti-cheat screenshot/stream
    // scrapers see a pristine game frame while the OSD stays on the physical monitor.
    // Win10 2004+. NOTE: this also hides the OSD from OBS/Win+Shift+S and the user's
    // own screenshots, which is the documented trade-off for capture immunity.
    public const uint WDA_NONE = 0x00000000;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    // ---- Monitor ----
    public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    public const uint MONITOR_DEFAULTTOPRIMARY = 0x00000001;

    // ---- SetWindowPos ----
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;

    // ---- Toolhelp ----
    public const uint TH32CS_SNAPPROCESS = 0x00000002;
    public static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    // ---- Hook thread ----
    public const int THREAD_PRIORITY_TIME_CRITICAL = 15;
    public const uint WM_QUIT = 0x0012;
    public const uint PM_NOREMOVE = 0x0000;

    // ntdll success code
    public const uint STATUS_SUCCESS = 0x00000000;
}
