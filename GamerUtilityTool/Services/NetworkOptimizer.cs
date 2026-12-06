using System.Diagnostics;
using Microsoft.Win32;

namespace GamerUtilityTool.Services;

/// <summary>
/// Pro feature — toggles the Windows multimedia "Network Throttling" off while
/// gaming (it normally caps non-multimedia network traffic to ~10 packets/ms,
/// which can add latency for online games) and restores the default on exit.
///
/// Writes to HKLM, so it needs admin (we run elevated). Every registry access is
/// wrapped in try/catch — a failure must never crash the optimizer.
/// </summary>
public sealed class NetworkOptimizer
{
    private const string RegPath =
        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";

    private object? _original;   // value before we touched it; null = value absent
    private bool _applied;

    /// <summary>0xFFFFFFFF disables throttling entirely. The previous value is
    /// snapshotted so <see cref="RestoreOriginal"/> can put back EXACTLY what was there.</summary>
    public void DisableThrottling()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(RegPath, writable: true);
            if (key is null) return;
            if (!_applied)
            {
                _original = key.GetValue("NetworkThrottlingIndex");
                _applied = true;
            }
            key.SetValue("NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
            Debug.WriteLine("[NetworkOptimizer] Throttling disabled.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[NetworkOptimizer] DisableThrottling failed: {ex.Message}");
        }
    }

    /// <summary>
    /// BUG FIX: this used to hard-write the Windows default (10) after every game —
    /// which silently undid the user's persistent "Disable network throttling" tweak
    /// from the Latency tab. Now it restores the snapshotted pre-game value, so a
    /// tweak that was already active stays active.
    /// </summary>
    public void RestoreOriginal()
    {
        if (!_applied) return;
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(RegPath, writable: true);
            if (key is null) return;
            if (_original is null)
                key.DeleteValue("NetworkThrottlingIndex", throwOnMissingValue: false);
            else
                key.SetValue("NetworkThrottlingIndex", _original, RegistryValueKind.DWord);
            Debug.WriteLine("[NetworkOptimizer] Throttling restored to pre-game value.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[NetworkOptimizer] RestoreOriginal failed: {ex.Message}");
        }
        finally { _applied = false; _original = null; }
    }

    /// <summary>Hard reset to the Windows default (10). Used only by Server Mode's
    /// no-backup fallback — the gaming path uses <see cref="RestoreOriginal"/>.</summary>
    public void RevertToDefault()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(RegPath, writable: true);
            key?.SetValue("NetworkThrottlingIndex", 10, RegistryValueKind.DWord);
            Debug.WriteLine("[NetworkOptimizer] Throttling reverted to default.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[NetworkOptimizer] RevertToDefault failed: {ex.Message}");
        }
    }
}
