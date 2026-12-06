using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace GamerUtilityTool.Converters;

/// <summary>
/// Maps a metric value (CPU/GPU temperature in °C, or a load %) to a ring colour:
/// cool blue → amber → red as it climbs, so the OSD ring "runs hot" visually.
/// Thresholds: ≥ 80 red, ≥ 70 amber, otherwise the cool accent blue.
/// </summary>
public sealed class MetricToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Cool = Freeze(Color.FromRgb(0x3B, 0x82, 0xF6)); // blue-500
    private static readonly SolidColorBrush Warm = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B)); // amber-500
    private static readonly SolidColorBrush Hot  = Freeze(Color.FromRgb(0xEF, 0x44, 0x44)); // red-500

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double v = value switch { float f => f, double d => d, int i => i, _ => 0 };
        if (v >= 80) return Hot;
        if (v >= 70) return Warm;
        return Cool;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
