using GamerUtilityTool.Models;
using static GamerUtilityTool.Models.RegHive;
using static GamerUtilityTool.Models.TweakRisk;

namespace GamerUtilityTool.Services;

/// <summary>
/// The full catalogue of optimization tweaks, ported (registry keys + defaults) from
/// Krypt Tweaker's <c>electron/tweaks/*.ts</c>. Everything is reversible. No Debloat /
/// app-removal category — the tool stays safe + intuitive by design.
/// </summary>
public static class TweakCatalog
{
    // ------------------------------------------------------------------ factories

    /// <summary>A DWORD-valued tweak: on = <paramref name="enabledValue"/>, off restores
    /// <paramref name="defaultValue"/> (or deletes the value when null).</summary>
    private static Tweak Dword(string id, string name, string desc, TweakRisk risk,
        bool admin, bool reboot, RegHive hive, string key, string value,
        int enabledValue, int? defaultValue) => new()
    {
        Id = id, Name = name, Description = desc, Risk = risk,
        RequiresAdmin = admin, RequiresReboot = reboot,
        ReadEnabled = () => RegistryHelper.GetDword(hive, key, value) == enabledValue,
        Apply = () => RegistryHelper.SetDword(hive, key, value, enabledValue),
        Revert = () =>
        {
            if (defaultValue is int d) RegistryHelper.SetDword(hive, key, value, d);
            else RegistryHelper.DeleteValue(hive, key, value);
        }
    };

    // ------------------------------------------------------------------ Gaming

    public static IReadOnlyList<Tweak> Gaming { get; } = new[]
    {
        new Tweak
        {
            // BUG FIX: the old definition reverted to 1 — the same value Apply wrote —
            // so switching the toggle off was a no-op and it always snapped back to ON.
            // Off now genuinely disables Game Mode; a missing value counts as ON
            // (that's the Windows default when the key was never touched).
            Id = "gaming.game-mode", Name = "Windows Game Mode",
            Description = "Prioritises CPU/GPU for the foreground game and suppresses non-essential background tasks.",
            Risk = Safe, RequiresAdmin = false, RequiresReboot = false,
            ReadEnabled = () => (RegistryHelper.GetDword(HKCU, GameBarKey, "AutoGameModeEnabled") ?? 1) != 0,
            Apply = () => RegistryHelper.SetDword(HKCU, GameBarKey, "AutoGameModeEnabled", 1),
            Revert = () => RegistryHelper.SetDword(HKCU, GameBarKey, "AutoGameModeEnabled", 0)
        },

        new Tweak
        {
            // BUG FIX: this used to write "GameDVR_Enabled" under the GameDVR policy key —
            // a value Windows never reads there, so the toggle did nothing. The real
            // switches are AppCaptureEnabled (GameDVR key) + GameDVR_Enabled (GameConfigStore).
            Id = "gaming.disable-game-dvr", Name = "Disable Game DVR & Game Bar",
            Description = "Disables background recording and Xbox Game Bar overlays. Reduces input latency and CPU/GPU overhead in games.",
            Risk = Safe, RequiresAdmin = false, RequiresReboot = false,
            ReadEnabled = () => RegistryHelper.GetDword(HKCU, GameDvrKey, "AppCaptureEnabled") == 0
                             && RegistryHelper.GetDword(HKCU, GameConfigStoreKey, "GameDVR_Enabled") == 0,
            Apply = () =>
            {
                RegistryHelper.SetDword(HKCU, GameDvrKey, "AppCaptureEnabled", 0);
                RegistryHelper.SetDword(HKCU, GameConfigStoreKey, "GameDVR_Enabled", 0);
            },
            Revert = () =>
            {
                RegistryHelper.SetDword(HKCU, GameDvrKey, "AppCaptureEnabled", 1);
                RegistryHelper.SetDword(HKCU, GameConfigStoreKey, "GameDVR_Enabled", 1);
            }
        },

        Dword("gaming.fse-optimized", "Fullscreen optimizations (modern)",
            "Uses the modern Flip Model fullscreen path so games keep low-latency exclusive fullscreen.",
            Safe, false, false, HKCU, @"System\GameConfigStore", "GameDVR_FSEBehaviorMode", 2, null),

        Dword("gaming.hardware-gpu-scheduling", "Hardware-accelerated GPU scheduling",
            "Moves GPU scheduling onto the GPU. Can reduce input latency on supported GPUs. Needs a reboot.",
            Balanced, true, true, HKLM, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2, 1),

        // NOTE: "Disable mouse acceleration" lived here as gaming.mouse-accel-off, but it
        // duplicated the Mouse tab's "Set raw mouse input (disable Enhance Pointer
        // Precision)". Mouse handling now belongs entirely to the Mouse tab, so the tweak
        // was removed from here (and from the presets that referenced it).

        new Tweak
        {
            Id = "gaming.menu-show-delay", Name = "Instant menu show delay",
            Description = "Removes the 400 ms delay before Start / context menus appear. Cosmetic, but makes the desktop feel snappier.",
            Risk = Safe, RequiresAdmin = false, RequiresReboot = false,
            ReadEnabled = () => RegistryHelper.GetString(HKCU, @"Control Panel\Desktop", "MenuShowDelay") == "0",
            Apply = () => RegistryHelper.SetString(HKCU, @"Control Panel\Desktop", "MenuShowDelay", "0"),
            Revert = () => RegistryHelper.SetString(HKCU, @"Control Panel\Desktop", "MenuShowDelay", "400")
        },
    };

    // ------------------------------------------------------------------ FPS

    public static IReadOnlyList<Tweak> Fps { get; } = new[]
    {
        new Tweak
        {
            // BUG FIX: writing VisualFXSetting alone only moves the radio button in
            // sysdm.cpl — no effect actually changes. Now the individual effect values
            // are written too and SPI_SETUIEFFECTS applies them instantly.
            Id = "fps.visual-effects-performance", Name = "Visual effects: adjust for performance",
            Description = "Disables Windows animations, fades and shadows. Matches the classic \"Adjust for best performance\".",
            Risk = Safe, RequiresAdmin = false, RequiresReboot = false,
            ReadEnabled = () => RegistryHelper.GetDword(HKCU, VisualFxKey, "VisualFXSetting") == 2,
            Apply = () =>
            {
                RegistryHelper.SetDword(HKCU, VisualFxKey, "VisualFXSetting", 2);
                RegistryHelper.SetString(HKCU, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", "0");
                RegistryHelper.SetString(HKCU, @"Control Panel\Desktop", "DragFullWindows", "0");
                RegistryHelper.SetDword(HKCU, ExplorerAdvancedKey, "TaskbarAnimations", 0);
                RegistryHelper.SetDword(HKCU, ExplorerAdvancedKey, "ListviewAlphaSelect", 0);
                RegistryHelper.SetDword(HKCU, ExplorerAdvancedKey, "ListviewShadow", 0);
                SystemEffectsInterop.SetUiEffects(false);
            },
            Revert = () =>
            {
                RegistryHelper.SetDword(HKCU, VisualFxKey, "VisualFXSetting", 0); // "let Windows choose"
                RegistryHelper.SetString(HKCU, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", "1");
                RegistryHelper.SetString(HKCU, @"Control Panel\Desktop", "DragFullWindows", "1");
                RegistryHelper.SetDword(HKCU, ExplorerAdvancedKey, "TaskbarAnimations", 1);
                RegistryHelper.SetDword(HKCU, ExplorerAdvancedKey, "ListviewAlphaSelect", 1);
                RegistryHelper.SetDword(HKCU, ExplorerAdvancedKey, "ListviewShadow", 1);
                SystemEffectsInterop.SetUiEffects(true);
            }
        },

        new Tweak
        {
            // The registry value alone only kicks in after re-logon; the
            // ImmersiveColorSet broadcast makes DWM pick it up immediately.
            Id = "fps.transparency-off", Name = "Disable transparency effects",
            Description = "Turns off Windows transparency / acrylic. Reduces DWM GPU usage, especially on integrated graphics.",
            Risk = Safe, RequiresAdmin = false, RequiresReboot = false,
            ReadEnabled = () => RegistryHelper.GetDword(HKCU, PersonalizeKey, "EnableTransparency") == 0,
            Apply = () =>
            {
                RegistryHelper.SetDword(HKCU, PersonalizeKey, "EnableTransparency", 0);
                SystemEffectsInterop.BroadcastSettingChange("ImmersiveColorSet");
            },
            Revert = () =>
            {
                RegistryHelper.SetDword(HKCU, PersonalizeKey, "EnableTransparency", 1);
                SystemEffectsInterop.BroadcastSettingChange("ImmersiveColorSet");
            }
        },

        new Tweak
        {
            Id = "fps.disable-anim", Name = "Disable window animations",
            Description = "Turns off minimize / maximize / resize animations. Less DWM work, snappier desktop.",
            Risk = Safe, RequiresAdmin = false, RequiresReboot = false,
            ReadEnabled = () => RegistryHelper.GetString(HKCU, @"Control Panel\Desktop\WindowMetrics", "MinAnimate") == "0",
            Apply = () => RegistryHelper.SetString(HKCU, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", "0"),
            Revert = () => RegistryHelper.SetString(HKCU, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", "1")
        },

        Dword("fps.lower-gpu-latency-tolerance", "Lower GPU latency tolerance",
            "Keeps the graphics stack in more responsive power states instead of deep power-saving. Can reduce micro-stutter; may slightly raise idle power.",
            Safe, true, true, HKLM, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "MonitorLatencyTolerance", 1, null),

        Dword("fps.tdr-delay", "Increase GPU timeout (TDR)",
            "Raises the GPU unresponsiveness timeout to 10 s. Prevents false-positive driver resets during heavy shader compilation.",
            Balanced, true, true, HKLM, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "TdrDelay", 10, null),

        Dword("fps.disable-superfetch", "Disable Superfetch / SysMain",
            "SysMain preloads apps into RAM. Disabling cuts background disk I/O on SSDs with plenty of RAM. Leave on for HDDs.",
            Balanced, true, true, HKLM, @"SYSTEM\CurrentControlSet\Services\SysMain", "Start", 4, 2),
    };

    // ------------------------------------------------------------------ Latency

    public static IReadOnlyList<Tweak> Latency { get; } = new[]
    {
        Dword("latency.network-throttling-off", "Disable network throttling",
            "Removes the Windows 10 ms network throttle intended for multimedia apps. Recommended for competitive gaming.",
            Safe, true, false, HKLM, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
            "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), 10),

        Dword("latency.system-responsiveness", "Prioritize games (SystemResponsiveness)",
            "Shifts CPU budget away from low-priority multimedia tasks, giving more to foreground games.",
            Balanced, true, false, HKLM, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
            "SystemResponsiveness", 0, 20),

        Dword("latency.win32-priority-separation", "Foreground CPU boost (quantum)",
            "Gives the foreground app — your game — short, variable CPU time slices with maximum priority boost (the classic competitive value 0x26). Background tasks yield faster.",
            Balanced, true, false, HKLM, @"SYSTEM\CurrentControlSet\Control\PriorityControl",
            "Win32PrioritySeparation", 0x26, 2),

        Dword("latency.power-throttling-off", "Disable Power Throttling (EcoQoS)",
            "Stops Windows from parking helper processes (anticheat, launcher, voice) in low-power efficiency mode, which can add hitches and delayed inputs.",
            Balanced, true, false, HKLM, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling",
            "PowerThrottlingOff", 1, null),

        new Tweak
        {
            Id = "latency.mmcss-games", Name = "MMCSS: Games profile",
            Description = "Configures the Multimedia Class Scheduler so games get the highest CPU/GPU priority.",
            Risk = Balanced, RequiresAdmin = true, RequiresReboot = false,
            ReadEnabled = () => RegistryHelper.GetDword(HKLM, MmcssKey, "Priority") == 6,
            Apply = () =>
            {
                RegistryHelper.SetDword(HKLM, MmcssKey, "GPU Priority", 8);
                RegistryHelper.SetDword(HKLM, MmcssKey, "Priority", 6);
                RegistryHelper.SetString(HKLM, MmcssKey, "Scheduling Category", "High");
                RegistryHelper.SetString(HKLM, MmcssKey, "SFIO Priority", "High");
            },
            Revert = () =>
            {
                RegistryHelper.SetDword(HKLM, MmcssKey, "GPU Priority", 8);
                RegistryHelper.SetDword(HKLM, MmcssKey, "Priority", 2);
                RegistryHelper.SetString(HKLM, MmcssKey, "Scheduling Category", "Medium");
                RegistryHelper.SetString(HKLM, MmcssKey, "SFIO Priority", "Normal");
            }
        },
    };

    private const string MmcssKey =
        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games";
    private const string GameBarKey = @"SOFTWARE\Microsoft\GameBar";
    private const string GameDvrKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string GameConfigStoreKey = @"System\GameConfigStore";
    private const string VisualFxKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects";
    private const string ExplorerAdvancedKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string PersonalizeKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    // ------------------------------------------------------------------ startup re-apply

    /// <summary>
    /// Re-applies every tweak the user switched ON (persisted in
    /// <see cref="AppConfig.AppliedTweakIds"/>). Windows updates and games rewrite some
    /// of these values (GameConfigStore especially), silently undoing them — running
    /// this once at startup makes the ticked state stick across reboots. Best-effort:
    /// one failing tweak never blocks the rest.
    /// </summary>
    public static void ReapplySaved(AppConfig config)
    {
        foreach (string id in config.AppliedTweakIds.ToArray())
        {
            if (!All.TryGetValue(id, out Tweak? t)) continue;
            try { if (!t.ReadEnabled()) t.Apply(); }
            catch { /* e.g. HKLM write without elevation — skip */ }
        }
    }

    // ------------------------------------------------------------------ lookup + presets

    /// <summary>Every tweak keyed by id (for preset application).</summary>
    public static IReadOnlyDictionary<string, Tweak> All { get; } =
        Gaming.Concat(Fps).Concat(Latency).ToDictionary(t => t.Id);

    public static IReadOnlyList<TweakPreset> Presets { get; } = new[]
    {
        new TweakPreset
        {
            Id = "safe-optimize", Name = "Safe Optimize", Risk = Safe,
            Description = "Only reversible, low-risk tweaks. Ideal first pass on any PC.",
            TweakIds = new[]
            {
                "gaming.game-mode", "gaming.disable-game-dvr", "gaming.fse-optimized",
                "gaming.menu-show-delay",
                "fps.transparency-off", "latency.network-throttling-off",
            }
        },
        new TweakPreset
        {
            Id = "competitive", Name = "Competitive Gaming", Risk = Balanced,
            Description = "Balanced latency + FPS profile for ranked / competitive shooters.",
            TweakIds = new[]
            {
                "gaming.game-mode", "gaming.disable-game-dvr", "gaming.fse-optimized",
                "gaming.hardware-gpu-scheduling", "gaming.menu-show-delay",
                "fps.visual-effects-performance", "fps.transparency-off", "fps.disable-anim",
                "latency.network-throttling-off", "latency.system-responsiveness", "latency.mmcss-games",
                "latency.win32-priority-separation", "latency.power-throttling-off",
            }
        },
        new TweakPreset
        {
            Id = "max-fps", Name = "Max FPS", Risk = Balanced,
            Description = "Prioritises frames over visual polish. Disables animations, transparency and background bloat.",
            TweakIds = new[]
            {
                "gaming.game-mode", "gaming.disable-game-dvr", "gaming.hardware-gpu-scheduling",
                "fps.visual-effects-performance", "fps.transparency-off", "fps.disable-anim",
                "fps.tdr-delay", "latency.system-responsiveness",
                "latency.win32-priority-separation", "latency.power-throttling-off",
            }
        },
        new TweakPreset
        {
            Id = "low-latency", Name = "Low Latency", Risk = Balanced,
            Description = "Surgical tweaks aimed at minimising input and network delay. No cosmetic changes.",
            TweakIds = new[]
            {
                "gaming.hardware-gpu-scheduling",
                "latency.network-throttling-off", "latency.system-responsiveness", "latency.mmcss-games",
                "latency.win32-priority-separation", "latency.power-throttling-off",
            }
        },
    };
}
