using System.Diagnostics;
using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>
/// Pro feature — raises the detected game's process priority to High while you are
/// actually playing it, and puts it back the moment you leave it. Every handle access is
/// wrapped so a strict anti-cheat blocking handle access can never crash the app.
///
/// WHY "only while focused": a game left at High priority keeps rendering in the
/// background when you alt-tab, and at High it pre-empts every Normal-priority app you
/// switched to — Discord, the browser, Explorer then stutter or hang until you go back.
/// <see cref="Boost"/> / <see cref="Restore"/> are driven by the foreground watcher, and the
/// game's ORIGINAL class is remembered so a game that sets its own priority gets exactly
/// that back (not a blanket "Normal").
/// Thread-safe: called from the foreground watcher's timer thread and the coordinator.
/// </summary>
public sealed class ProcessPriorityManager
{
    private readonly Dictionary<int, uint> _original = new();
    private readonly object _gate = new();

    /// <summary>Raises <paramref name="processId"/> to High, remembering its original class once.</summary>
    public void Boost(int processId)
    {
        if (processId <= 4) return;
        IntPtr h = NativeMethods.OpenProcess(
            Win32Constants.PROCESS_QUERY_LIMITED_INFORMATION | Win32Constants.PROCESS_SET_INFORMATION,
            false, (uint)processId);
        if (h == IntPtr.Zero) return; // anti-cheat / exited — non-fatal
        try
        {
            uint current = NativeMethods.GetPriorityClass(h);
            if (current == 0) return;
            lock (_gate)
            {
                if (!_original.ContainsKey(processId)) _original[processId] = current;
            }
            if (current != Win32Constants.HIGH_PRIORITY_CLASS)
                NativeMethods.SetPriorityClass(h, Win32Constants.HIGH_PRIORITY_CLASS);
        }
        catch (Exception ex) { Debug.WriteLine($"[PriorityManager] boost failed: {ex.Message}"); }
        finally { NativeMethods.CloseHandle(h); }
    }

    /// <summary>
    /// Puts the process back to the class it had before <see cref="Boost"/>. Keeps the
    /// remembered original (a later Boost re-raises it) unless <paramref name="forget"/>.
    /// No-op if it was never boosted.
    /// </summary>
    public void Restore(int processId, bool forget = false)
    {
        uint original;
        lock (_gate)
        {
            if (!_original.TryGetValue(processId, out original)) return;
            if (forget) _original.Remove(processId);
        }
        SetClass(processId, original);
    }

    /// <summary>Restores every boosted process (see <see cref="Restore"/>).</summary>
    public void RestoreAll(bool forget = false)
    {
        KeyValuePair<int, uint>[] items;
        lock (_gate)
        {
            items = _original.ToArray();
            if (forget) _original.Clear();
        }
        foreach (var kv in items) SetClass(kv.Key, kv.Value);
    }

    // ---- legacy API (Server Mode's ProcessOptimizerService) ----

    public void SetHighPriority(int processId) => SetClass(processId, Win32Constants.HIGH_PRIORITY_CLASS);

    public void RevertToNormalPriority(int processId) => SetClass(processId, Win32Constants.NORMAL_PRIORITY_CLASS);

    private static void SetClass(int processId, uint priorityClass)
    {
        // Never touch System/Idle/Registry (PIDs 0/4/etc.).
        if (processId <= 4) return;
        IntPtr h = NativeMethods.OpenProcess(Win32Constants.PROCESS_SET_INFORMATION, false, (uint)processId);
        if (h == IntPtr.Zero) return; // access denied (anti-cheat), process already exited, etc.
        try { NativeMethods.SetPriorityClass(h, priorityClass); }
        catch (Exception ex) { Debug.WriteLine($"[PriorityManager] set 0x{priorityClass:X} failed: {ex.Message}"); }
        finally { NativeMethods.CloseHandle(h); }
    }
}
