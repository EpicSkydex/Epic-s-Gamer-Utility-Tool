using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace GamerUtilityTool.Converters;

/// <summary>
/// Turns a 0–100 value into a circular-progress arc <see cref="Geometry"/> for the
/// OSD telemetry rings. ConverterParameter = ring radius (px). The arc starts at
/// 12 o'clock and sweeps clockwise; a freezable geometry is returned for perf.
/// </summary>
public sealed class PercentToArcGeometryConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        double percent = value switch
        {
            float f => f,
            double d => d,
            int i => i,
            _ => 0
        };
        percent = Math.Clamp(percent, 0, 100);

        double radius = 15;
        if (parameter is not null && double.TryParse(parameter.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out double r))
            radius = r;

        double angle = percent / 100.0 * 360.0;
        if (angle >= 360) angle = 359.999;       // a single ArcSegment can't draw a full 360°
        if (angle <= 0) angle = 0.001;

        const double startAngle = -90;            // 12 o'clock
        Point start = PointOnCircle(radius, radius, radius, startAngle);
        Point end = PointOnCircle(radius, radius, radius, startAngle + angle);

        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(
            end, new Size(radius, radius), 0,
            isLargeArc: angle > 180,
            SweepDirection.Clockwise, isStroked: true));

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        geometry.Freeze();
        return geometry;
    }

    private static Point PointOnCircle(double cx, double cy, double r, double angleDeg)
    {
        double rad = angleDeg * Math.PI / 180.0;
        return new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}
