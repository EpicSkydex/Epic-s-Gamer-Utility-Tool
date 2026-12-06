using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>
/// CPU core isolation via processor-affinity masks. Two masks are derived once from the
/// logical thread count:
///
///   • BACKGROUND — only the last ~25% of threads (on Intel hybrid CPUs these are the
///     E-cores). Paused/eco'd apps are pinned here so they can't steal the game's cores
///     or evict its L3 cache lines.
///   • GAME — every thread EXCEPT that background slice. Used only when the user opts into
///     game core isolation (off by default — pinning a game can REDUCE FPS in heavily
///     threaded titles and is anti-cheat-sensitive, so it stays an explicit choice).
///
/// Every process whose affinity we touch has its original mask saved first, and
/// <see cref="RestoreAll"/> puts them all back — the fail-safe that runs on game exit,
/// every alt-tab out of the game, and app shutdown.
///
/// PERF: works on raw process handles (one OpenProcess per PID). The managed
/// Process.GetProcessById() enumerates EVERY process on the system for each call — and
/// RestoreAll runs on the alt-tab hot path for dozens of browser processes, so that cost
/// was directly delaying the app the user had just switched to.
/// </summary>
public sealed class CpuAffinityService
{
    private const uint QueryAndSet = Win32Constants.PROCESS_QUERY_LIMITED_INFORMATION
                                   | Win32Constants.PROCESS_SET_INFORMATION;

    private readonly nuint _backgroundMask;
    private readonly nuint _gameMask;
    private readonly Dictionary<int, nuint> _saved = new();
    private readonly object _gate = new();

    /// <summary>False on CPUs too small to split meaningfully (≤ 3 threads) or &gt; 64
    /// threads (processor groups — out of scope). Then every call is a safe no-op.</summary>
    public bool Supported { get; }

    public CpuAffinityService()
    {
        int n = Environment.ProcessorCount;
        Supported = n is >= 4 and <= 64;
        if (!Supported) return;

        // Background slice: ~25% of threads, at least 2, but always leave the game ≥ 2.
        int bg = n <= 8 ? 2 : n <= 12 ? 3 : 4;
        bg = Math.Min(bg, n - 2);

        ulong full = n >= 64 ? ulong.MaxValue : (1UL << n) - 1;
        ulong bgMask = 0;
        for (int i = n - bg; i < n; i++) bgMask |= 1UL << i;

        _backgroundMask = (nuint)bgMask;
        _gameMask = (nuint)(full & ~bgMask);
    }

    /// <summary>Pins a background/eco'd app to the last cores.</summary>
    public void ApplyBackground(int pid) => Apply(pid, _backgroundMask);

    /// <summary>Pins the game to all cores except the background slice (opt-in isolation).</summary>
    public void ApplyGame(int pid) => Apply(pid, _gameMask);

    private void Apply(int pid, nuint mask)
    {
        if (!Supported || mask == 0 || pid <= 4) return;
        IntPtr h = NativeMethods.OpenProcess(QueryAndSet, false, (uint)pid);
        if (h == IntPtr.Zero) return; // access denied (anti-cheat) / exited — leave it alone
        try
        {
            if (!NativeMethods.GetProcessAffinityMask(h, out UIntPtr original, out _)) return;
            lock (_gate)
            {
                if (!_saved.ContainsKey(pid)) _saved[pid] = (nuint)original;
            }
            NativeMethods.SetProcessAffinityMask(h, (UIntPtr)mask);
        }
        catch { /* never let an affinity tweak break anything */ }
        finally { NativeMethods.CloseHandle(h); }
    }

    /// <summary>Restores every process we touched to its original affinity mask.</summary>
    public void RestoreAll()
    {
        KeyValuePair<int, nuint>[] items;
        lock (_gate) { items = _saved.ToArray(); _saved.Clear(); }

        foreach (var kv in items)
        {
            IntPtr h = NativeMethods.OpenProcess(Win32Constants.PROCESS_SET_INFORMATION, false, (uint)kv.Key);
            if (h == IntPtr.Zero) continue; // process gone — nothing to restore
            try { NativeMethods.SetProcessAffinityMask(h, (UIntPtr)kv.Value); }
            catch { /* best effort */ }
            finally { NativeMethods.CloseHandle(h); }
        }
    }
}
