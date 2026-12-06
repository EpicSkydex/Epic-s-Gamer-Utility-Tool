using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>One process from a <see cref="ProcessSnapshot"/>. <see cref="Name"/> has no ".exe".</summary>
public readonly record struct ProcessEntry(int Pid, int ParentPid, string Name);

/// <summary>
/// A cheap, allocation-light view of every running process (Toolhelp32 snapshot: PID,
/// parent PID and exe name in ONE kernel call). Replaces <c>Process.GetProcesses()</c> /
/// <c>Process.GetProcessesByName()</c> on the hot paths — those build a full Process
/// object incl. its thread list for EVERY process, and the detector used to do that once
/// per watched game every poll.
///
/// It also answers "which processes belong to the game?" (<see cref="GetGameTree"/>) so
/// the RAM cleaner and the process pauser can never touch the game itself, its helpers,
/// or the launcher that hosts it (e.g. the Minecraft launcher reads javaw's log pipe —
/// freezing it makes the game block on its next log line).
/// </summary>
public sealed class ProcessSnapshot
{
    private readonly List<ProcessEntry> _entries;
    private readonly Dictionary<int, ProcessEntry> _byPid;

    private ProcessSnapshot(List<ProcessEntry> entries)
    {
        _entries = entries;
        _byPid = new Dictionary<int, ProcessEntry>(entries.Count);
        foreach (var e in entries) _byPid[e.Pid] = e;
    }

    public IReadOnlyList<ProcessEntry> Entries => _entries;

    public bool TryGet(int pid, out ProcessEntry entry) => _byPid.TryGetValue(pid, out entry);

    /// <summary>Takes a snapshot. Never throws — returns an empty snapshot on failure.</summary>
    public static ProcessSnapshot Take()
    {
        var list = new List<ProcessEntry>(400);
        IntPtr snap = NativeMethods.CreateToolhelp32Snapshot(Win32Constants.TH32CS_SNAPPROCESS, 0);
        if (snap == Win32Constants.INVALID_HANDLE_VALUE || snap == IntPtr.Zero)
            return new ProcessSnapshot(list);

        try
        {
            var pe = PROCESSENTRY32W.Create();
            if (!NativeMethods.Process32FirstW(snap, ref pe)) return new ProcessSnapshot(list);
            do
            {
                list.Add(new ProcessEntry((int)pe.th32ProcessID, (int)pe.th32ParentProcessID, StripExe(pe.szExeFile)));
                pe.dwSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<PROCESSENTRY32W>();
            }
            while (NativeMethods.Process32NextW(snap, ref pe));
        }
        catch { /* partial snapshot is still useful */ }
        finally { NativeMethods.CloseHandle(snap); }

        return new ProcessSnapshot(list);
    }

    /// <summary>
    /// Every PID that belongs to the game: the game process, every process with the same
    /// exe name (multi-process games), all their descendants (helpers, crash handlers, CEF
    /// sub-processes) and the chain of ancestors (the launcher / Steam / Epic that started it
    /// and that the game talks to over IPC or pipes). Errors are always on the SAFE side:
    /// a reused parent PID only means one extra process is left alone.
    /// </summary>
    public HashSet<int> GetGameTree(int gamePid, string? gameName)
    {
        var tree = new HashSet<int>();
        if (gamePid > 0) tree.Add(gamePid);

        string? name = string.IsNullOrWhiteSpace(gameName) ? null : StripExe(gameName);
        if (name is not null)
            foreach (var e in _entries)
                if (e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) tree.Add(e.Pid);

        // Ancestors of every game process (launcher chain). Bounded walk guards against
        // parent-PID cycles caused by PID reuse.
        foreach (int root in tree.ToArray())
        {
            int pid = root;
            for (int depth = 0; depth < 16 && _byPid.TryGetValue(pid, out var cur); depth++)
            {
                int parent = cur.ParentPid;
                if (parent <= 4 || parent == pid || !tree.Add(parent)) break;
                pid = parent;
            }
        }

        // Descendants of the game processes (NOT of the ancestors — that would pull in
        // every app Explorer ever started). Iterate until no new child is found.
        var gameRoots = new HashSet<int> { gamePid };
        if (name is not null)
            foreach (var e in _entries)
                if (e.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) gameRoots.Add(e.Pid);

        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var e in _entries)
            {
                if (e.Pid > 4 && gameRoots.Contains(e.ParentPid) && gameRoots.Add(e.Pid))
                {
                    tree.Add(e.Pid);
                    grew = true;
                }
            }
        }

        tree.Remove(0);
        tree.Remove(4);
        return tree;
    }

    /// <summary>
    /// Every process of every app the user can Alt-Tab to: the owners of visible, unowned,
    /// non-tool top-level windows, expanded to all processes with the same exe name (a
    /// browser's window belongs to one process, but its tabs / GPU process are siblings with
    /// the same name — trimming those is just as noticeable when you switch to it).
    /// </summary>
    public HashSet<int> GetOpenAppProcesses()
    {
        var owners = new HashSet<int>();
        try
        {
            NativeMethods.EnumWindows((hwnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hwnd)) return true;
                if (NativeMethods.GetWindow(hwnd, Win32Constants.GW_OWNER) != IntPtr.Zero) return true;
                long ex = NativeMethods.GetWindowLongPtr(hwnd, Win32Constants.GWL_EXSTYLE).ToInt64();
                if ((ex & Win32Constants.WS_EX_TOOLWINDOW) != 0) return true; // tray helpers, overlays
                NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid > 4) owners.Add((int)pid);
                return true;
            }, IntPtr.Zero);
        }
        catch { /* partial result is still useful */ }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (int pid in owners)
            if (_byPid.TryGetValue(pid, out var e) && e.Name.Length > 0) names.Add(e.Name);

        var result = new HashSet<int>(owners);
        foreach (var e in _entries)
            if (names.Contains(e.Name)) result.Add(e.Pid);
        result.Remove(0);
        result.Remove(4);
        return result;
    }

    /// <summary>
    /// How long ago the process was created, or null if it can't be queried (exited, or a
    /// protected process that denies even limited query access).
    /// </summary>
    public static TimeSpan? GetProcessAge(int pid)
    {
        IntPtr h = NativeMethods.OpenProcess(Win32Constants.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            if (!NativeMethods.GetProcessTimes(h, out long created, out _, out _, out _) || created <= 0)
                return null;
            TimeSpan age = DateTime.UtcNow - DateTime.FromFileTimeUtc(created);
            return age < TimeSpan.Zero ? TimeSpan.Zero : age;
        }
        catch { return null; }
        finally { NativeMethods.CloseHandle(h); }
    }

    public static string StripExe(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        name = name.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}
