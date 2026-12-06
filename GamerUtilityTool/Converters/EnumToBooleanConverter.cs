using System.Globalization;
using System.Windows.Data;

namespace GamerUtilityTool.Converters;

/// <summary>
/// Two-way enum ↔ bool for grouped RadioButtons: <c>IsChecked</c> is true when the
/// bound enum equals the ConverterParameter; checking a button writes that enum
/// value back. Used by the Cortex-style OSD position grid.
/// </summary>
public sealed class EnumToBooleanConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not null && parameter is not null &&
           string.Equals(value.ToString(), parameter.ToString(), StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        // Only act when a button becomes checked; ignore the un-check of the old one.
        if (value is true && parameter is not null)
            return Enum.Parse(targetType, parameter.ToString()!);
        return Binding.DoNothing;
    }
}
