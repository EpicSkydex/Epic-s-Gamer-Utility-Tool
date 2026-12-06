using System.Diagnostics;
using System.Runtime.InteropServices;
using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>
/// Hosts ONE global WH_KEYBOARD_LL hook on its own dedicated thread.
///
/// WHY: Windows delivers every keystroke of the whole system to a low-level hook by
/// sending a message to the thread that installed it, and holds the key back until that
/// thread answers. The SOCD cleaner and Clutch Mode used to install their hooks on the WPF
/// UI thread — so any UI work (popup creation, a GC, a busy dispatcher) and, worst of all,
/// a CPU-saturating game at HIGH priority starving our normal-priority UI thread, delayed
/// EVERY key in the game. Windows' anti-starvation boost only rescues a starved thread after
/// ~4 s — exactly the "press A, wait 4 seconds" lag — and a hook that times out is silently
/// removed by Windows, which is what left keys stuck down until an alt-tab.
///
/// This thread does nothing but pump messages for the hook, at TIME_CRITICAL priority, so
/// the callback always runs within microseconds regardless of what the UI or the game does.
/// </summary>
internal sealed class LowLevelKeyboardHook : IDisposable
{
    /// <summary>
    /// Called on the hook thread for every key event. Return true to SWALLOW the event.
    /// Must be fast and must never block.
    /// </summary>
    public delegate bool KeyHandler(int message, in KBDLLHOOKSTRUCT data);

    private readonly string _name;
    private readonly KeyHandler _handler;
    private readonly Action? _onStopping;
    // Keep the delegate alive for the hook's lifetime (a collected delegate crashes the process).
    private readonly NativeMethods.LowLevelKeyboardProc _proc;
    private readonly object _gate = new();

    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook;

    /// <param name="name">Thread name (diagnostics).</param>
    /// <param name="handler">Per-key callback, runs on the hook thread.</param>
    /// <param name="onStopping">Runs ON the hook thread right before unhooking (e.g. release held keys).</param>
    public LowLevelKeyboardHook(string name, KeyHandler handler, Action? onStopping = null)
    {
        _name = name;
        _handler = handler;
        _onStopping = onStopping;
        _proc = HookCallback;
    }

    public bool IsRunning
    {
        get { lock (_gate) return _thread is not null; }
    }

    /// <summary>Starts the hook thread and installs the hook. Idempotent, any thread.</summary>
    public bool Start()
    {
        lock (_gate)
        {
            if (_thread is not null) return true;

            using var ready = new ManualResetEventSlim(false);
            bool installed = false;

            var t = new Thread(() =>
            {
                // Above every game thread (HIGH class tops out at 15 only for its own
                // time-critical threads) — the callback is tiny, so this costs nothing.
                NativeMethods.SetThreadPriority(NativeMethods.GetCurrentThread(),
                    Win32Constants.THREAD_PRIORITY_TIME_CRITICAL);

                _threadId = NativeMethods.GetCurrentThreadId();
                // Force the message queue to exist BEFORE Stop() can PostThreadMessage to it.
                NativeMethods.PeekMessage(out _, IntPtr.Zero, 0, 0, Win32Constants.PM_NOREMOVE);

                _hook = NativeMethods.SetWindowsHookEx(Win32Constants.WH_KEYBOARD_LL, _proc,
                    NativeMethods.GetModuleHandle(null), 0);
                installed = _hook != IntPtr.Zero;
                if (!installed)
                    Trace.WriteLine($"[{_name}] SetWindowsHookEx failed: {Marshal.GetLastWin32Error()}");
                ready.Set();
                if (!installed) return;

                // LL hooks need no dispatch — the callback is invoked from inside GetMessage.
                while (NativeMethods.GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }

                try { _onStopping?.Invoke(); }
                catch (Exception ex) { Trace.WriteLine($"[{_name}] stop callback failed: {ex.Message}"); }

                NativeMethods.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            })
            {
                IsBackground = true, // never keeps the process alive on exit
                Name = _name
            };

            t.Start();
            ready.Wait();

            if (!installed)
            {
                t.Join(1000);
                return false;
            }

            _thread = t;
            return true;
        }
    }

    /// <summary>
    /// Runs the stop callback on the hook thread, removes the hook and ends the thread.
    /// Idempotent, any thread. Waits (bounded) so no callback can run after this returns.
    /// </summary>
    public void Stop()
    {
        lock (_gate)
        {
            Thread? t = _thread;
            if (t is null) return;
            _thread = null;

            if (!NativeMethods.PostThreadMessage(_threadId, Win32Constants.WM_QUIT, IntPtr.Zero, IntPtr.Zero))
                Trace.WriteLine($"[{_name}] PostThreadMessage(WM_QUIT) failed: {Marshal.GetLastWin32Error()}");
            if (!t.Join(2000))
                Trace.WriteLine($"[{_name}] hook thread did not exit in time");
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                // Field reads instead of Marshal.PtrToStructure: no boxing/allocation per key.
                var data = new KBDLLHOOKSTRUCT
                {
                    vkCode = (uint)Marshal.ReadInt32(lParam, 0),
                    scanCode = (uint)Marshal.ReadInt32(lParam, 4),
                    flags = (uint)Marshal.ReadInt32(lParam, 8),
                    time = (uint)Marshal.ReadInt32(lParam, 12),
                    dwExtraInfo = (UIntPtr)(ulong)Marshal.ReadIntPtr(lParam, 16).ToInt64()
                };
                if (_handler((int)wParam, in data)) return (IntPtr)1; // swallow
            }
            catch (Exception ex)
            {
                // Never let an exception escape into user32 — just pass the key through.
                Trace.WriteLine($"[{_name}] hook handler failed: {ex.Message}");
            }
        }
        return NativeMethods.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose() => Stop();
}
