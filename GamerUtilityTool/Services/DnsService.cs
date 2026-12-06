using System.Diagnostics;
using System.Net.NetworkInformation;

namespace GamerUtilityTool.Services;

/// <summary>A selectable DNS resolver pair (Krypt's DNS presets).</summary>
public sealed class DnsPreset
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Primary { get; init; } = "";
    public string Secondary { get; init; } = "";
}

/// <summary>
/// DNS + adapter helpers. Adapter enumeration is managed (fast, no WMI); applying a
/// preset shells out to <c>netsh</c> (needs elevation, which the app already has).
/// </summary>
public static class DnsService
{
    public static IReadOnlyList<DnsPreset> Presets { get; } = new[]
    {
        new DnsPreset { Id = "cloudflare", Name = "Cloudflare", Description = "Fast, privacy-respecting (1.1.1.1).", Primary = "1.1.1.1", Secondary = "1.0.0.1" },
        new DnsPreset { Id = "google", Name = "Google", Description = "Reliable and globally peered (8.8.8.8).", Primary = "8.8.8.8", Secondary = "8.8.4.4" },
        new DnsPreset { Id = "quad9", Name = "Quad9", Description = "Security-focused, blocks malicious domains.", Primary = "9.9.9.9", Secondary = "149.112.112.112" },
        new DnsPreset { Id = "adguard", Name = "AdGuard", Description = "Blocks ads and trackers at the DNS layer.", Primary = "94.140.14.14", Secondary = "94.140.15.15" },
        new DnsPreset { Id = "dhcp", Name = "Automatic (DHCP)", Description = "Reset DNS back to your router / ISP default.", Primary = "", Secondary = "" },
    };

    /// <summary>Names of the operational, non-loopback adapters (match netsh interface names).</summary>
    public static List<string> GetActiveAdapters()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                            && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                            && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .Select(n => n.Name)
                .ToList();
        }
        catch { return new List<string>(); }
    }

    public static async Task<bool> ApplyAsync(DnsPreset preset, string adapter)
    {
        if (string.IsNullOrWhiteSpace(adapter)) return false;

        if (preset.Id == "dhcp")
        {
            bool reset = await RunAsync("netsh", $"interface ip set dns name=\"{adapter}\" dhcp");
            await FlushAsync();
            return reset;
        }

        bool primary = await RunAsync("netsh", $"interface ip set dns name=\"{adapter}\" static {preset.Primary} primary");
        await RunAsync("netsh", $"interface ip add dns name=\"{adapter}\" {preset.Secondary} index=2");
        await FlushAsync();
        return primary;
    }

    public static Task<bool> FlushAsync() => RunAsync("ipconfig", "/flushdns");

    private static Task<bool> RunAsync(string file, string args) => Task.Run(() =>
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (p is null) return false;
            p.WaitForExit(15000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    });
}
