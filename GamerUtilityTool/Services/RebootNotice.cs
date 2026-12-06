using System.Windows;

namespace GamerUtilityTool.Services;

/// <summary>
/// Central "you need to restart your PC" notifier. Tweaks flagged RequiresReboot
/// only take effect after a restart, but nothing used to tell the user — the toggle
/// flipped and silently nothing changed until the next boot.
///
/// Two layers: an immediate MessageBox when such a tweak is switched, and a sticky
/// <see cref="IsPending"/> flag the tweak/preset pages bind an amber "Restart pending"
/// banner to. The flag lives for the app session; after a real restart it is
/// naturally gone.
///
/// MUST be called on the UI thread (shows a MessageBox) — tweak commits already
/// continue on the UI thread, so that holds everywhere it's used.
/// </summary>
public static class RebootNotice
{
    /// <summary>True once any reboot-requiring change was made this session.</summary>
    public static bool IsPending { get; private set; }

    /// <summary>Raised whenever <see cref="IsPending"/> flips (for banner bindings).</summary>
    public static event Action? Changed;

    /// <summary>Marks a reboot as pending and tells the user right away.</summary>
    /// <param name="changeDescription">What was changed, e.g. a tweak name or
    /// "2 tweaks from the 'Competitive Gaming' preset".</param>
    public static void NotifyRebootRequired(string changeDescription)
    {
        if (!IsPending)
        {
            IsPending = true;
            Changed?.Invoke();
        }

        MessageBox.Show(
            $"\"{changeDescription}\" only takes effect after a PC restart.\n\n" +
            "Tip: finish selecting your tweaks first — a single restart applies all of them at once.",
            "Restart required",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }
}
