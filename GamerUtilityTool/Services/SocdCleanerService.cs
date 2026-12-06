using System.Diagnostics;
using GamerUtilityTool.Native;

namespace GamerUtilityTool.Services;

/// <summary>
/// Feature #5 — SOCD Cleaner ("Snap Tap" / null binds), LAST-INPUT-PRIORITY.
///
/// ┌──────────────────────────────────────────────────────────────────────┐
/// │  ⚠  ANTI-CHEAT WARNING                                                 │
/// │  Emulating Snap-Tap in software is detectable and is BANNABLE in       │
/// │  titles such as CS2 and VALORANT. Enable at your own risk. The UI      │
/// │  forces an explicit acknowledgement before this can be turned on.      │
/// └──────────────────────────────────────────────────────────────────────┘
///
/// Behaviour (the classic A/D strafe fix):
///   • Hold A  → A is output.
///   • Press D while A held → A is released, only D is output (last wins).
///   • Release D while A still physically held → A is instantly re-output.
///
/// Implementation: a global WH_KEYBOARD_LL hook SUPPRESSES every physical event
/// for the two managed keys and we fully SYNTHESISE the correct output via
/// SendInput. Our synthetic events are stamped in dwExtraInfo so the hook ignores
/// its own output (no feedback loop). Scan-code injection is used for the widest
/// in-game compatibility.
///
/// THREADING: the hook lives on its own TIME_CRITICAL thread
/// (<see cref="LowLevelKeyboardHook"/>), NOT on the WPF UI thread — a busy or starved UI
/// thread used to delay every A/D press by seconds and leave keys stuck. All key state
/// below is owned by that hook thread. <see cref="Start"/>/<see cref="Stop"/> may be
/// called from any thread.
///
/// LIMITATION: games that read input exclusively via Raw Input may not observe
/// SendInput-injected keys. This is an inherent constraint of user-mode SOCD.
/// </summary>
public sealed class SocdCleanerService : IDisposable
{
    private enum LastKey { None, A, B }

    private readonly LowLevelKeyboardHook _hook;

    private ushort _vkA = 0x41; // 'A'
    private ushort _vkB = 0x44; // 'D'

    // Physical key state (what the user is really holding).
    private bool _aPhysical;
    private bool _bPhysical;
    private LastKey _last = LastKey.None;

    // Synthetic output state (what we have told the OS is currently down).
    private bool _aOut;
    private bool _bOut;

    public bool IsRunning => _hook.IsRunning;

    public SocdCleanerService()
    {
        _hook = new LowLevelKeyboardHook("SOCD hook", OnKey, ReleaseHeldKeys);
    }

    /// <summary>
    /// Installs the hook for the given opposing key pair (any thread).
    /// Keys are single characters (e.g. "A"/"D"); maps directly to A-Z / 0-9 VKs.
    /// </summary>
    public void Start(string keyA, string keyB)
    {
        if (IsRunning) return;

        // Safe to touch the state here: the hook thread doesn't exist yet.
        _vkA = ToVirtualKey(keyA, 0x41);
        _vkB = ToVirtualKey(keyB, 0x44);
        ResetState();

        if (!_hook.Start())
            Trace.WriteLine("[SOCD] hook could not be installed");
    }

    /// <summary>
    /// Removes the hook. Any keys we were holding down are released ON the hook thread
    /// first (<see cref="ReleaseHeldKeys"/>), so the user is never left with a stuck key.
    /// </summary>
    public void Stop() => _hook.Stop();

    /// <summary>Runs on the hook thread right before it unhooks.</summary>
    private void ReleaseHeldKeys()
    {
        if (_aOut) SendKey(_vkA, keyUp: true);
        if (_bOut) SendKey(_vkB, keyUp: true);
        ResetState();
    }

    private void ResetState()
    {
        _aPhysical = _bPhysical = false;
        _aOut = _bOut = false;
        _last = LastKey.None;
    }

    // -------------------------------------------------------------- the hook

    /// <summary>Hook-thread callback. Returns true to swallow the physical key event.</summary>
    private bool OnKey(int msg, in KBDLLHOOKSTRUCT data)
    {
        // 1) Ignore our own synthetic events — break the feedback loop.
        if (data.dwExtraInfo == Win32Constants.SOCD_SYNTHETIC_TAG)
            return false;

        // 2) Only the two managed keys are intercepted; everything else flows through.
        bool isA = data.vkCode == _vkA;
        bool isB = data.vkCode == _vkB;
        if (!isA && !isB)
            return false;

        bool isDown = msg is Win32Constants.WM_KEYDOWN or Win32Constants.WM_SYSKEYDOWN;
        bool isUp = msg is Win32Constants.WM_KEYUP or Win32Constants.WM_SYSKEYUP;
        if (!isDown && !isUp)
            return false;

        // 3) Update physical state + "who was pressed last".
        if (isA)
        {
            if (isDown) { if (!_aPhysical) _last = LastKey.A; _aPhysical = true; }
            else _aPhysical = false;
        }
        else // isB
        {
            if (isDown) { if (!_bPhysical) _last = LastKey.B; _bPhysical = true; }
            else _bPhysical = false;
        }

        // 4) Recompute and emit the desired output, then SUPPRESS the physical key.
        Reconcile();
        return true; // swallow the original keystroke
    }

    /// <summary>
    /// Last-input-priority resolution: if both keys are physically held, only the
    /// most-recently-pressed one is output; otherwise the single held key is
    /// output; otherwise nothing. Diffs against current synthetic state and emits
    /// only the key events needed to get there.
    /// </summary>
    private void Reconcile()
    {
        bool desiredA, desiredB;

        if (_aPhysical && _bPhysical)
        {
            desiredA = _last == LastKey.A;
            desiredB = _last == LastKey.B;
        }
        else
        {
            desiredA = _aPhysical;
            desiredB = _bPhysical;
        }

        // RELEASES FIRST, then presses. The old A-then-B order re-pressed A before releasing
        // D (e.g. letting go of D while A is held, or pressing A while D is held), so for a
        // moment BOTH keys were down — the exact state SOCD exists to prevent (a game polling
        // in that instant sees a cancelled strafe).
        if (!desiredA && _aOut) { SendKey(_vkA, keyUp: true); _aOut = false; }
        if (!desiredB && _bOut) { SendKey(_vkB, keyUp: true); _bOut = false; }
        if (desiredA && !_aOut) { SendKey(_vkA, keyUp: false); _aOut = true; }
        if (desiredB && !_bOut) { SendKey(_vkB, keyUp: false); _bOut = true; }
    }

    // -------------------------------------------------------------- injection

    /// <summary>Injects a single tagged scan-code key event via SendInput.</summary>
    private static void SendKey(ushort vk, bool keyUp)
    {
        ushort scan = (ushort)NativeMethods.MapVirtualKey(vk, 0 /* MAPVK_VK_TO_VSC */);

        uint flags = Win32Constants.KEYEVENTF_SCANCODE;
        if (keyUp) flags |= Win32Constants.KEYEVENTF_KEYUP;

        var input = new INPUT
        {
            type = InputType.Keyboard,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = 0,            // ignored when KEYEVENTF_SCANCODE is set
                    wScan = scan,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = Win32Constants.SOCD_SYNTHETIC_TAG // mark as ours
                }
            }
        };

        NativeMethods.SendInput(1, new[] { input }, System.Runtime.InteropServices.Marshal.SizeOf<INPUT>());
    }

    private static ushort ToVirtualKey(string key, ushort fallback)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            char c = char.ToUpperInvariant(key.Trim()[0]);
            if (c is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
                return c; // A-Z / 0-9 virtual-key codes equal their ASCII value
        }
        return fallback;
    }

    public void Dispose() => Stop();
}
