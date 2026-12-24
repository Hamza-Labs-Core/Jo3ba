using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace MakeItOffline.Avalonia.Converters;

/// <summary>
/// Converts decimal cost to formatted currency string
/// </summary>
public class CostConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not decimal cost)
            return "$0.00";

        return "$" + cost.ToString("F2", culture);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string str)
            return 0m;

        str = str.TrimStart('$');
        return decimal.TryParse(str, NumberStyles.Number, culture, out var result) ? result : 0m;
    }
}
