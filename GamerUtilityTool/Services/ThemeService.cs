using System.Windows;
using System.Windows.Media;

namespace GamerUtilityTool.Services;

/// <summary>
/// Deep theming. Replaces the app-level <c>AccentColor/AccentBrush</c> and
/// <c>BackgroundColor/BackgroundBrush</c> resources at runtime; every control that
/// references them via <c>DynamicResource</c> (cards, buttons, toggles, chips,
/// sliders, text highlights, rings) updates instantly.
/// </summary>
public static class ThemeService
{
    public static void ApplyAccent(string hex)
    {
        if (!TryColor(hex, out Color c)) return;
        var res = Application.Current.Resources;
        var brush = Freeze(c);
        res["AccentColor"] = c;
        res["AccentBrush"] = brush;
        res["AppAccentColor"] = c;     // overlay / widget alias
        res["AppAccentBrush"] = brush;
    }

    public static void ApplyBackground(string hex)
    {
        if (!TryColor(hex, out Color c)) return;
        var res = Application.Current.Resources;
        var brush = Freeze(c);
        res["BackgroundColor"] = c;
        res["BackgroundBrush"] = brush;
        res["AppBackgroundColor"] = c; // overlay / widget alias
        res["AppBackgroundBrush"] = brush;
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static bool TryColor(string hex, out Color color)
    {
        try { color = (Color)ColorConverter.ConvertFromString(hex); return true; }
        catch { color = Colors.Transparent; return false; }
    }
}
