using System;
using System.Globalization;
using Avalonia.Data.Converters;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Converters;

/// <summary>
/// A translated StringFormat:
/// <c>{Binding Count, Converter={x:Static loc:LocFormatConverter.Instance}, ConverterParameter=Library.SelectedFormat}</c>
/// puts the bound value into the {0} of the catalog text <c>Library.SelectedFormat</c>.
/// <c>ConverterParameter=Key;NullKey</c> shows the text of <c>NullKey</c> when the value is null or empty.
/// </summary>
public sealed class LocFormatConverter : IValueConverter
{
    public static LocFormatConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (parameter is not string keys || keys.Length == 0)
            return value?.ToString();

        var separator = keys.IndexOf(';');
        if (separator >= 0)
        {
            if (value is null || value is string { Length: 0 })
                return Loc.T(keys[(separator + 1)..]);
            keys = keys[..separator];
        }

        return Loc.F(keys, value);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
