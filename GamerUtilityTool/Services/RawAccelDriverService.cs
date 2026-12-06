using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GamerUtilityTool.Services;

/// <summary>Install state of the Raw Accel kernel driver.</summary>
public enum DriverStatus { NotInstalled, InstalledPendingReboot, Active }

/// <summary>
/// Plug-and-play manager for the Raw Accel mouse-acceleration kernel driver. It ports
/// the official installer's steps into C# so the user never touches a console:
///
///   1. copy the signed rawaccel.sys into %SystemRoot%\System32\drivers,
///   2. register it as a demand-start kernel service via the SCM,
///   3. add "rawaccel" as an UpperFilter on the mouse device class.
///
/// Step 3 only takes effect after a reboot (Windows rebuilds the mouse filter stack at
/// boot) — that's a hard OS constraint, so install/uninstall flag <see cref="RebootNotice"/>.
/// The signed .sys shipped in Assets is the vendor's WHQL/attestation-signed binary; we
/// never build or self-sign a driver. All privileged calls need admin, which the app has.
/// </summary>
public sealed class RawAccelDriverService
{
    private const string ServiceName = "rawaccel";
    private const string DriverFileName = "rawaccel.sys";

    // Mouse device setup class — its UpperFilters MULTI_SZ is the filter stack.
    private const string MouseClassKey =
        @"SYSTEM\CurrentControlSet\Control\Class\{4D36E96F-E325-11CE-BFC1-08002BE10318}";

    private static string DriverDest =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", DriverFileName);

    private static string BundledDriver =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "rawaccel", DriverFileName);

    // ------------------------------------------------------------------ status

    /// <summary>Current install state, distinguishing "installed, reboot pending" from "live".</summary>
    public DriverStatus GetStatus()
    {
        bool serviceExists = ServiceExists();
        if (!serviceExists) return DriverStatus.NotInstalled;
        // The control device only exists once the filter is actually loaded (post-reboot).
        return DeviceReachable() ? DriverStatus.Active : DriverStatus.InstalledPendingReboot;
    }

    /// <summary>True when the driver's control device answers — i.e. curves can be applied now.</summary>
    public static bool DeviceReachable()
    {
        IntPtr h = CreateFileW(@"\\.\rawaccel", 0, 0, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h == INVALID_HANDLE_VALUE) return false;
        CloseHandle(h);
        return true;
    }

    // ------------------------------------------------------------------ install

    /// <summary>Full install: copy binary, register service, add the mouse upper-filter.
    /// Returns an error message on failure, or null on success (reboot then required).</summary>
    public string? Install()
    {
        try
        {
            if (!File.Exists(BundledDriver))
                return "Bundled driver not found (Assets\\rawaccel\\rawaccel.sys missing).";

            File.Copy(BundledDriver, DriverDest, overwrite: true);

            string? svc = CreateOrUpdateService();
            if (svc is not null) return svc;

            SetMouseUpperFilter(add: true);

            RebootNotice.NotifyRebootRequired("Raw Accel mouse driver installation");
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Full uninstall: remove the filter, delete the service and the binary.</summary>
    public string? Uninstall()
    {
        try
        {
            SetMouseUpperFilter(add: false);
            DeleteService();
            try { if (File.Exists(DriverDest)) File.Delete(DriverDest); } catch { /* in use until reboot */ }
            RebootNotice.NotifyRebootRequired("Raw Accel mouse driver removal");
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    // ------------------------------------------------------------------ mouse upper-filter

    /// <summary>Adds or removes "rawaccel" in the mouse class UpperFilters MULTI_SZ, keeping
    /// every other filter intact. Raw Accel installs itself first in the stack.</summary>
    private static void SetMouseUpperFilter(bool add)
    {
        using RegistryKey? key = Registry.LocalMachine.OpenSubKey(MouseClassKey, writable: true);
        if (key is null) throw new InvalidOperationException("Mouse device class key not accessible.");

        string[] current = key.GetValue("UpperFilters") as string[] ?? Array.Empty<string>();
        var list = current.Where(f => !f.Equals(ServiceName, StringComparison.OrdinalIgnoreCase)).ToList();

        if (add) list.Insert(0, ServiceName);

        if (list.Count == 0)
            key.DeleteValue("UpperFilters", throwOnMissingValue: false);
        else
            key.SetValue("UpperFilters", list.ToArray(), RegistryValueKind.MultiString);
    }

    // ------------------------------------------------------------------ SCM (service control)

    private bool ServiceExists()
    {
        IntPtr scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return false;
        try
        {
            IntPtr svc = OpenService(scm, ServiceName, SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) return false;
            CloseServiceHandle(svc);
            return true;
        }
        finally { CloseServiceHandle(scm); }
    }

    private string? CreateOrUpdateService()
    {
        IntPtr scm = OpenSCManager(null, null, SC_MANAGER_ALL_ACCESS);
        if (scm == IntPtr.Zero) return $"OpenSCManager failed ({Marshal.GetLastWin32Error()}). Run as admin.";
        try
        {
            IntPtr existing = OpenService(scm, ServiceName, SERVICE_ALL_ACCESS);
            if (existing != IntPtr.Zero)
            {
                bool ok = ChangeServiceConfig(existing, SERVICE_KERNEL_DRIVER, SERVICE_DEMAND_START,
                    SERVICE_ERROR_NORMAL, DriverDest, null, IntPtr.Zero, null, null, null, ServiceName);
                CloseServiceHandle(existing);
                return ok ? null : $"ChangeServiceConfig failed ({Marshal.GetLastWin32Error()}).";
            }

            IntPtr created = CreateService(scm, ServiceName, ServiceName, SERVICE_ALL_ACCESS,
                SERVICE_KERNEL_DRIVER, SERVICE_DEMAND_START, SERVICE_ERROR_NORMAL,
                DriverDest, null, IntPtr.Zero, null, null, null);
            if (created == IntPtr.Zero) return $"CreateService failed ({Marshal.GetLastWin32Error()}).";
            CloseServiceHandle(created);
            return null;
        }
        finally { CloseServiceHandle(scm); }
    }

    private void DeleteService()
    {
        IntPtr scm = OpenSCManager(null, null, SC_MANAGER_ALL_ACCESS);
        if (scm == IntPtr.Zero) return;
        try
        {
            IntPtr svc = OpenService(scm, ServiceName, SERVICE_ALL_ACCESS);
            if (svc == IntPtr.Zero) return;
            try { DeleteService(svc); }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    // ------------------------------------------------------------------ P/Invoke

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SC_MANAGER_ALL_ACCESS = 0xF003F;
    private const uint SERVICE_ALL_ACCESS = 0xF01FF;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const uint SERVICE_KERNEL_DRIVER = 0x00000001;
    private const uint SERVICE_DEMAND_START = 0x00000003;
    private const uint SERVICE_ERROR_NORMAL = 0x00000001;

    private const uint OPEN_EXISTING = 3;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint access);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenService(IntPtr scm, string serviceName, uint access);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateService(IntPtr scm, string serviceName, string displayName,
        uint desiredAccess, uint serviceType, uint startType, uint errorControl, string binaryPath,
        string? loadOrderGroup, IntPtr tagId, string? dependencies, string? serviceStartName, string? password);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ChangeServiceConfig(IntPtr service, uint serviceType, uint startType,
        uint errorControl, string binaryPath, string? loadOrderGroup, IntPtr tagId, string? dependencies,
        string? serviceStartName, string? password, string? displayName);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DeleteService(IntPtr service);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
