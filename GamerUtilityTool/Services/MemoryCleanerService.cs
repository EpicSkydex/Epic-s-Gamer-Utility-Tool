using System.Diagnostics;
using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>Outcome of a clean, surfaced to the UI for the "freed" animation.</summary>
public readonly record struct MemoryCleanResult(
    long FreedBytes,
    long AvailableBeforeBytes,
    long AvailableAfterBytes,
    ulong TotalPhysBytes,
    int ProcessesTrimmed,
    bool StandbyPurged)
{
    public double FreedMegabytes => FreedBytes / (1024d * 1024d);
    public double FreedGigabytes => FreedBytes / (1024d * 1024d * 1024d);
}

/// <summary>
/// Feature #2 — RAM Cleaner &amp; Standby-List Sweeper.
///
///  * <c>EmptyWorkingSet</c> trims each accessible process's resident pages down
///    to its minimum, pushing cold pages onto the standby list.
///  * Purging the standby list then frees that cached memory entirely, which is
///    what eliminates the "first level load" micro-stutter on memory-tight rigs.
///
/// The amount freed is measured as the real change in available physical memory
/// (GlobalMemoryStatusEx) before vs. after — no estimation.
///
/// ORDER MATTERS: the standby list is purged FIRST and the working sets are trimmed
/// AFTERWARDS. Trimmed pages land on the (now empty) standby list and still count as
/// available RAM, so an app that touches them again gets them back as a cheap soft fault.
/// The old order (trim, then purge) threw those pages away — every background app, every
/// input-hook owner (Discord PTT, mouse/keyboard software) and the game itself then had to
/// re-read them from disk, which is what made the PC hitch right after a clean.
/// </summary>
public sealed class MemoryCleanerService
{
    /// <summary>
    /// Runs a full clean on a background thread and reports the bytes freed.
    /// <paramref name="protectedPids"/> (the running game's process tree) are never trimmed.
    /// </summary>
    public Task<MemoryCleanResult> CleanAsync(bool purgeStandby, IReadOnlySet<int>? protectedPids = null)
        => Task.Run(() => Clean(purgeStandby, protectedPids));

    /// <summary>Free physical memory as a percentage of total (for pressure checks).</summary>
    public double AvailablePercent()
    {
        var m = QueryMemory();
        return m.ullTotalPhys == 0 ? 100.0 : (double)m.ullAvailPhys / m.ullTotalPhys * 100.0;
    }

    /// <summary>
    /// Standby-list purge ONLY — never trims working sets. Used by the in-game
    /// periodic sweep: trimming working sets evicts the running game's resident pages
    /// and causes lag spikes when it re-faults them, so we deliberately skip it.
    /// </summary>
    public bool PurgeStandbyOnly() => PurgeStandbyList();

    /// <summary>
    /// Trims THIS process's own footprint: a full compacting GC (LOH included) followed
    /// by EmptyWorkingSet on ourselves, so startup/JIT/XAML pages leave the working set.
    /// Called whenever the app goes tray-only — a RAM saver shouldn't be the RAM hog.
    /// Cold pages land on the standby list and fault back in on demand, so the only
    /// cost is a slightly slower next window-open.
    ///
    /// <paramref name="emptyWorkingSet"/> = false keeps our pages resident (GC compaction
    /// only). Used while a global keyboard hook (SOCD) is installed: Windows routes EVERY
    /// keystroke through it, and if its code had been paged out and then repurposed (a game
    /// loading GBs evicts fresh standby pages first), each key press would wait for disk
    /// reads — on a disk the game is saturating.
    /// </summary>
    public static void TrimSelf(bool emptyWorkingSet = true)
    {
        try
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

            if (!emptyWorkingSet) return;
            using Process self = Process.GetCurrentProcess();
            NativeMethods.EmptyWorkingSet(self.Handle);
        }
        catch { /* cosmetic — a failed trim must never break anything */ }
    }

    public MemoryCleanResult Clean(bool purgeStandby, IReadOnlySet<int>? protectedPids = null)
    {
        var before = QueryMemory();

        // Purge BEFORE trimming (see class remarks) — the purge drops old cache, the trim
        // then parks the trimmed pages on standby where they stay instantly recoverable.
        bool purged = false;
        if (purgeStandby)
            purged = PurgeStandbyList();

        int trimmed = TrimAllWorkingSets(protectedPids);

        var after = QueryMemory();

        long avBefore = (long)before.ullAvailPhys;
        long avAfter = (long)after.ullAvailPhys;
        long freed = Math.Max(0, avAfter - avBefore);

        return new MemoryCleanResult(
            FreedBytes: freed,
            AvailableBeforeBytes: avBefore,
            AvailableAfterBytes: avAfter,
            TotalPhysBytes: before.ullTotalPhys,
            ProcessesTrimmed: trimmed,
            StandbyPurged: purged);
    }

    /// <summary>
    /// The shell + compositor + our own process. Trimming these paged the DESKTOP itself out
    /// to disk, which is exactly what made the taskbar crawl right after entering a game. They
    /// are excluded so a RAM clean never touches what the user is actively looking at.
    /// </summary>
    private static readonly HashSet<string> NeverTrim = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "ShellExperienceHost", "StartMenuExperienceHost",
        "SearchHost", "TextInputHost", "sihost", "ctfmon", "csrss", "winlogon",
        // Audio engine: trimming it makes the next audio buffers fault in → crackles.
        "audiodg",
        "GamerUtilityTool"
    };

    /// <summary>
    /// Calls EmptyWorkingSet on every process we are allowed to open, EXCEPT the shell /
    /// compositor / audio engine / our own process and the <paramref name="protectedPids"/>
    /// (the game's process tree — trimming a game that is loading or running is exactly what
    /// made it hang: e.g. Java/Minecraft then hard-faults its whole heap back in on the next
    /// GC). Processes we can't open (some protected system ones) are skipped silently.
    /// </summary>
    private static int TrimAllWorkingSets(IReadOnlySet<int>? protectedPids)
    {
        int trimmed = 0;
        int ownPid = Environment.ProcessId;
        foreach (ProcessEntry proc in ProcessSnapshot.Take().Entries)
        {
            if (proc.Pid <= 4 || proc.Pid == ownPid || NeverTrim.Contains(proc.Name))
                continue; // never page out the desktop/shell or ourselves
            if (protectedPids is not null && protectedPids.Contains(proc.Pid))
                continue; // never page out the game (or its launcher/helpers)

            IntPtr handle = NativeMethods.OpenProcess(
                Win32Constants.PROCESS_QUERY_INFORMATION | Win32Constants.PROCESS_SET_QUOTA,
                false,
                (uint)proc.Pid);

            if (handle == IntPtr.Zero)
                continue; // access denied / protected / already exited — ignore

            try
            {
                if (NativeMethods.EmptyWorkingSet(handle))
                    trimmed++;
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }
        return trimmed;
    }

    /// <summary>
    /// Purges the system standby list via NtSetSystemInformation. Requires
    /// SeProfileSingleProcessPrivilege (enabled at startup by <see cref="Privileges"/>).
    /// </summary>
    private static bool PurgeStandbyList()
    {
        int command = (int)SystemMemoryListCommand.MemoryPurgeStandbyList;
        uint status = NativeMethods.NtSetSystemInformation(
            SystemInformationClass.SystemMemoryListInformation,
            ref command,
            sizeof(int));

        if (status != Win32Constants.STATUS_SUCCESS)
        {
            Trace.WriteLine($"[MemoryCleaner] Standby purge returned NTSTATUS 0x{status:X8}");
            return false;
        }
        return true;
    }

    private static MEMORYSTATUSEX QueryMemory()
    {
        var mem = MEMORYSTATUSEX.Create();
        NativeMethods.GlobalMemoryStatusEx(ref mem);
        return mem;
    }
}
