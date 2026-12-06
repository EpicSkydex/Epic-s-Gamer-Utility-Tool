using GamerUtilityTool.Models;
using Microsoft.Win32;

namespace GamerUtilityTool.Services;

/// <summary>
/// Thin, defensive wrapper over the Windows registry for the tweak engine. All reads
/// swallow exceptions and return null/false (a missing key just means "not applied").
/// HKLM writes need elevation — the app already runs elevated for the ETW FPS counter.
/// </summary>
public static class RegistryHelper
{
    private static RegistryKey Root(RegHive h) =>
        h == RegHive.HKLM ? Registry.LocalMachine : Registry.CurrentUser;

    public static int? GetDword(RegHive hive, string key, string name)
    {
        try
        {
            using RegistryKey? k = Root(hive).OpenSubKey(key);
            object? v = k?.GetValue(name);
            return v switch { int i => i, long l => unchecked((int)l), _ => null };
        }
        catch { return null; }
    }

    public static string? GetString(RegHive hive, string key, string name)
    {
        try
        {
            using RegistryKey? k = Root(hive).OpenSubKey(key);
            return k?.GetValue(name) as string;
        }
        catch { return null; }
    }

    public static void SetDword(RegHive hive, string key, string name, int value)
    {
        using RegistryKey k = Root(hive).CreateSubKey(key);
        k.SetValue(name, value, RegistryValueKind.DWord);
    }

    public static void SetString(RegHive hive, string key, string name, string value)
    {
        using RegistryKey k = Root(hive).CreateSubKey(key);
        k.SetValue(name, value, RegistryValueKind.String);
    }

    public static void DeleteValue(RegHive hive, string key, string name)
    {
        try
        {
            using RegistryKey? k = Root(hive).OpenSubKey(key, writable: true);
            k?.DeleteValue(name, throwOnMissingValue: false);
        }
        catch { /* already gone */ }
    }
}
