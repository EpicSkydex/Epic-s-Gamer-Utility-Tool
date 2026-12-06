using System.Diagnostics;
using GamerUtilityTool.Native;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace GamerUtilityTool.Services;

/// <summary>
/// Anti-cheat-safe, zero-injection framerate telemetry. Listens passively over ETW
/// to <b>Microsoft-Windows-DXGI</b> (PresentStart, Event ID 42) and
/// <b>Microsoft-Windows-D3D9</b> (Present, Event ID 1) so both modern (D3D10/11/12)
/// and legacy D3D9 titles are covered.
///
/// The <b>Microsoft-Windows-DxgKrnl</b> kernel provider (Present keyword only) adds
/// universal coverage — Vulkan and OpenGL presents are funnelled through WDDM too.
///
/// A 250 ms background loop tracks the foreground window's PID (GetForegroundWindow +
/// GetWindowThreadProcessId) into a volatile field; the ETW hot-path only records a
/// present when <c>data.ProcessID == _activeForegroundPid</c>. FPS is computed from
/// each frame's own QPC event timestamp (<c>TimeStampRelativeMSec</c>) over a 1 s
/// sliding window, so it is immune to ETW's batched (≈1 Hz) event delivery.
/// </summary>
public sealed class FramerateTelemetryMonitor : IDisposable
{
    private static readonly Guid DxgiGuid = new("ca11c036-0102-4a2d-a6ad-f03cfed5d3c9");
    private static readonly Guid D3d9Guid = new("783aca0a-790e-4d7f-8451-aa850511c6b9");
    // Kernel graphics provider — captures the present for EVERY API (D3D9/11/12,
    // Vulkan, OpenGL), unlike the user-mode DXGI provider. This is the universal source.
    private static readonly Guid DxgKrnlGuid = new("802ec45a-1e99-4b83-9920-87c98277ba9d");
    private const int DxgiPresentId = 42;
    private const int D3d9PresentId = 1;
    private const int DxgKrnlPresentInfoId = 184; // 0xB8 — DxgKrnl Present_Info (one per frame)

    // DxgKrnl "Present" keyword (bit 0x8000000). The per-frame Present_Info event
    // carries it (its full keyword is 0x4000000008000001). Enabling ONLY this bit
    // delivers one present event per frame for EVERY renderer (D3D9/11/12, Vulkan,
    // OpenGL) while EXCLUDING the high-volume Performance-channel events (DMA packets,
    // GPU scheduling). Previously this provider was enabled with ALL keywords, which
    // flooded the real-time session — ETW then dropped events session-wide (taking the
    // DXGI present events down too), so a 160 FPS game read as ~11 FPS.
    private const ulong DxgKrnlPresentKeyword = 0x0000000008000000;
    private const string SessionName = "GamerUtilityTool_FPS";

    private TraceEventSession? _session;
    private Thread? _etwThread;
    private CancellationTokenSource? _cts;

    private int _currentFps;
    private volatile int _activeForegroundPid;
    private bool _started;
    private bool _dxgKrnlEnabled;   // lazy fallback: turned on only for non-DXGI (Vulkan/OpenGL) titles
    private long _pidWatchWall;      // TickCount64 when the current foreground PID became active

    // --- frametime sliding window, driven by EVENT time (not processing time) ---
    // CRITICAL: ETW delivers events in batches (the real-time session flushes ~once a
    // second), so the moment an event reaches this consumer is NOT when the frame
    // happened. The previous design debounced and windowed on Stopwatch.GetTimestamp()
    // (processing time); a 1 s batch of ~160 presents drains in ~15 ms, so a 1.5 ms
    // debounce collapsed them to ~10 — the bogus "11 FPS". We now use each event's own
    // high-resolution QPC timestamp (TimeStampRelativeMSec), exactly like PresentMon.
    private readonly object _lock = new();
    private readonly Queue<double> _frameMs = new(); // frametimes (ms) inside the window
    private double _sumMs;                            // running sum of _frameMs
    private double _lastPresentMs = double.NaN;       // event time of the last counted present
    private long _lastSeenWall;                       // Environment.TickCount64 of last present

    private const double WindowMs = 1000.0;  // 1 s sliding window
    private const double DebounceMs = 1.0;   // collapse same-frame duplicates across providers (≤1000 FPS)
    private const double MaxGapMs = 500.0;   // a longer gap = alt-tab/stall → restart the window

    /// <summary>Frames in the trailing 1 s window for the foreground app (0 when none).</summary>
    public int CurrentFps => Volatile.Read(ref _currentFps);

    /// <summary>True once the ETW session is live (false if not elevated / providers missing).</summary>
    public bool IsAvailable { get; private set; }

    /// <summary>Exact Windows error if the session failed (null when healthy).</summary>
    public string? LastError { get; private set; }

    /// <summary>The PID currently being measured (the foreground window).</summary>
    public int ActiveProcessId => _activeForegroundPid;

    public void Start()
    {
        if (_started) return;
        _started = true;
        _cts = new CancellationTokenSource();

        _etwThread = new Thread(RunEtwSession)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "ETW_FPS"
        };
        _etwThread.Start();

        _ = Task.Run(() => SampleLoopAsync(_cts.Token));
    }

    private void RunEtwSession()
    {
        try
        {
            StopStaleSession(); // a real-time session outlives a crashed process

            _session = new TraceEventSession(SessionName) { StopOnDispose = true };
            // DXGI/D3D9 are low-volume user-mode present providers — all keywords is fine.
            _session.EnableProvider(DxgiGuid, TraceEventLevel.Informational, unchecked((ulong)-1));
            _session.EnableProvider(D3d9Guid, TraceEventLevel.Informational, unchecked((ulong)-1));
            // DxgKrnl (the kernel present firehose) is NOT enabled up-front. It is only
            // switched on LAZILY (see SampleLoop) if the foreground app produces no
            // DXGI/D3D9 presents for ~2 s — i.e. a Vulkan/OpenGL title. D3D9/11/12 games
            // never pay its cost. When enabled it's restricted to the Present keyword.
            _session.Source.Dynamic.All += OnEvent;

            IsAvailable = true;
            LastError = null;
            _session.Source.Process(); // blocks until Stop()/Dispose()
        }
        catch (Exception ex)
        {
            IsAvailable = false;
            LastError = ex.Message;
            Debug.WriteLine($"[FpsTelemetry] ETW session failed: {ex}");
        }
    }

    /// <summary>
    /// Adds the DxgKrnl present provider to the ALREADY-RUNNING session. Safe to call
    /// on a live real-time session; only invoked once per gaming session, when a
    /// non-DXGI (Vulkan/OpenGL) title is detected.
    /// </summary>
    private void EnableDxgKrnl()
    {
        try
        {
            _session?.EnableProvider(DxgKrnlGuid, TraceEventLevel.Informational, DxgKrnlPresentKeyword);
            _dxgKrnlEnabled = true;
            Debug.WriteLine("[FpsTelemetry] DxgKrnl fallback enabled (no DXGI/D3D9 presents — Vulkan/OpenGL?).");
        }
        catch (Exception ex)
        {
            _dxgKrnlEnabled = true; // don't retry every 250 ms on failure
            Debug.WriteLine($"[FpsTelemetry] enable DxgKrnl failed: {ex.Message}");
        }
    }

    private static void StopStaleSession()
    {
        try
        {
            if (TraceEventSession.GetActiveSessionNames().Contains(SessionName))
            {
                using var stale = new TraceEventSession(SessionName, TraceEventSessionOptions.Attach);
                stale.Stop();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FpsTelemetry] stale-session cleanup failed: {ex.Message}");
        }
    }

    // HOT PATH — count exactly one present per frame for the foreground app.
    // DXGI/D3D9 catch D3D titles; DxgKrnl catches EVERYTHING (incl. Vulkan/OpenGL).
    // When several providers fire for the SAME frame they share (near-)identical event
    // timestamps, so the event-time debounce in RecordPresent collapses them to one.
    private void OnEvent(TraceEvent data)
    {
        if (data.ProcessID != _activeForegroundPid) return;

        Guid provider = data.ProviderGuid;
        bool isPresent;

        if (provider == DxgiGuid)
        {
            // ID 42 = PresentStart (fast path, no string alloc); name as fallback.
            isPresent = (int)data.ID == DxgiPresentId || IsPresentStartName(data);
        }
        else if (provider == D3d9Guid)
        {
            isPresent = (int)data.ID == D3d9PresentId || IsPresentStartName(data);
        }
        else if (provider == DxgKrnlGuid)
        {
            // Kernel present for ANY API (D3D9/11/12, Vulkan, OpenGL). Present_Info
            // (ID 184) is the canonical per-frame event on modern Windows; match it by
            // ID directly. For older builds fall back to a "Present…" Start event. We
            // gate the name path on the Start opcode so we never also count the matching
            // Present_Stop — that fires when the present unblocks (after the vsync wait),
            // which can be milliseconds later and would land in the next frame's window
            // and double the FPS. Exclude PresentHistory (the DWM-composited echo).
            isPresent = (int)data.ID == DxgKrnlPresentInfoId
                        || (data.Opcode == TraceEventOpcode.Start
                            && data.EventName.IndexOf("Present", StringComparison.OrdinalIgnoreCase) >= 0
                            && data.EventName.IndexOf("History", StringComparison.OrdinalIgnoreCase) < 0);
        }
        else
        {
            return;
        }

        if (!isPresent) return;

        RecordPresent(data.TimeStampRelativeMSec);
    }

    // Feed one present into the sliding window using the frame's own event timestamp.
    // FPS = frames / (sum of their frametimes) — robust against ETW's batched delivery.
    private void RecordPresent(double eventMs)
    {
        lock (_lock)
        {
            if (!double.IsNaN(_lastPresentMs))
            {
                double delta = eventMs - _lastPresentMs;

                // Same-frame duplicate (a second provider's echo) or an out-of-order
                // event from another buffer — ignore it and DON'T advance the anchor,
                // so the next real frame's delta is still measured correctly.
                if (delta < DebounceMs) return;

                if (delta <= MaxGapMs)
                {
                    _frameMs.Enqueue(delta);
                    _sumMs += delta;
                    while (_sumMs > WindowMs && _frameMs.Count > 0)
                        _sumMs -= _frameMs.Dequeue();

                    if (_sumMs > 0)
                        Volatile.Write(ref _currentFps, (int)Math.Round(_frameMs.Count / _sumMs * 1000.0));
                }
                else
                {
                    // Long gap (alt-tab / loading) — drop the stale window and restart.
                    _frameMs.Clear();
                    _sumMs = 0;
                }
            }

            _lastPresentMs = eventMs;
            Volatile.Write(ref _lastSeenWall, Environment.TickCount64);
        }
    }

    private void ResetWindow()
    {
        lock (_lock)
        {
            _frameMs.Clear();
            _sumMs = 0;
            _lastPresentMs = double.NaN;
            Volatile.Write(ref _currentFps, 0);
        }
    }

    private static bool IsPresentStartName(TraceEvent data)
    {
        string n = data.EventName;
        return n.IndexOf("Present", StringComparison.OrdinalIgnoreCase) >= 0
            && n.IndexOf("Start", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private async Task SampleLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(250, token).ConfigureAwait(false);

                // 1) Track the foreground PID (the only process we count). On a switch,
                //    drop the window so we never blend two apps' frames.
                int fg = GetForegroundProcessId();
                if (fg != _activeForegroundPid)
                {
                    _activeForegroundPid = fg;
                    _pidWatchWall = Environment.TickCount64;
                    ResetWindow();
                    continue;
                }

                // 2) Lazy DxgKrnl fallback: a foreground app that produced NO DXGI/D3D9
                //    present for ~2 s is a Vulkan/OpenGL title — only now do we turn on
                //    the kernel present provider (D3D games never pay for it). The
                //    _lastSeenWall < _pidWatchWall test means "no present seen since this
                //    app came to the foreground".
                if (!_dxgKrnlEnabled && fg != 0 &&
                    Volatile.Read(ref _lastSeenWall) < _pidWatchWall &&
                    Environment.TickCount64 - _pidWatchWall >= 2000)
                {
                    EnableDxgKrnl();
                }

                // 3) Frames stopped arriving (paused/minimised/capped to 0)? The window
                //    can't drain itself without new events, so zero it out here.
                if (Environment.TickCount64 - Volatile.Read(ref _lastSeenWall) > 1000)
                    ResetWindow();
            }
        }
        catch (OperationCanceledException) { /* normal on Stop */ }
    }

    private static int GetForegroundProcessId()
    {
        IntPtr hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return 0;
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        return (int)pid;
    }

    public void Stop()
    {
        if (!_started) return;
        _started = false;

        try { _cts?.Cancel(); } catch { /* ignore */ }
        try
        {
            if (_session is not null)
            {
                _session.Stop();
                _session.Dispose();
                _session = null;
            }
        }
        catch { /* ignore */ }

        _etwThread?.Join(1000);
        _etwThread = null;
        try { _cts?.Dispose(); } catch { /* ignore */ }
        _cts = null;

        ResetWindow();
        _activeForegroundPid = 0;
        _dxgKrnlEnabled = false;  // next session re-evaluates DXGI vs Vulkan from scratch
        _pidWatchWall = 0;
    }

    public void Dispose() => Stop();
}
