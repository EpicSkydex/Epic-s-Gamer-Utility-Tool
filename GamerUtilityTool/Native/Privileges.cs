using System.Diagnostics;

namespace GamerUtilityTool.Native;

/// <summary>
/// Enables the security privileges that the low-level memory and process APIs
/// need. Being a member of Administrators is necessary but NOT sufficient —
/// privileges are disabled in the token by default and must be explicitly
/// turned on. Call <see cref="EnableAll"/> once at startup.
/// </summary>
internal static class Privileges
{
    /// <summary>
    /// Enables every privilege the tool relies on. Safe to call multiple times.
    /// Returns false if any privilege could not be enabled (logged, not thrown).
    /// </summary>
    public static bool EnableAll()
    {
        bool ok = true;
        ok &= Enable(Win32Constants.SE_DEBUG_NAME);            // open processes in other sessions
        ok &= Enable(Win32Constants.SE_PROF_SINGLE_PROCESS_NAME); // purge standby / empty working sets
        ok &= Enable(Win32Constants.SE_INC_QUOTA_NAME);        // trim working sets
        return ok;
    }

    /// <summary>
    /// Enables a single named privilege on the current process token.
    /// </summary>
    public static bool Enable(string privilegeName)
    {
        if (!NativeMethods.OpenProcessToken(
                NativeMethods.GetCurrentProcess(),
                Win32Constants.TOKEN_ADJUST_PRIVILEGES | Win32Constants.TOKEN_QUERY,
                out IntPtr token))
        {
            Trace.WriteLine($"[Privileges] OpenProcessToken failed: {Marshal_LastError()}");
            return false;
        }

        try
        {
            if (!NativeMethods.LookupPrivilegeValue(null, privilegeName, out LUID luid))
            {
                Trace.WriteLine($"[Privileges] LookupPrivilegeValue({privilegeName}) failed: {Marshal_LastError()}");
                return false;
            }

            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privileges = new LUID_AND_ATTRIBUTES
                {
                    Luid = luid,
                    Attributes = Win32Constants.SE_PRIVILEGE_ENABLED
                }
            };

            if (!NativeMethods.AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
            {
                Trace.WriteLine($"[Privileges] AdjustTokenPrivileges({privilegeName}) failed: {Marshal_LastError()}");
                return false;
            }

            // AdjustTokenPrivileges returns success even when it only partially
            // applied; ERROR_NOT_ALL_ASSIGNED (1300) means the privilege isn't held.
            int lastError = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            if (lastError == 1300)
            {
                Trace.WriteLine($"[Privileges] {privilegeName} not assigned to this token (not elevated?).");
                return false;
            }

            return true;
        }
        finally
        {
            NativeMethods.CloseHandle(token);
        }
    }

    private static string Marshal_LastError() =>
        new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error()).Message;
}
