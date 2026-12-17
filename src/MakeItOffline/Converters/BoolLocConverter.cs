using System;
using System.Globalization;
using Avalonia.Data.Converters;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Converters;

/// <summary>
/// The catalog text for a switch's state:
/// <c>{Binding DontCheck, Converter={x:Static converters:BoolLocConverter.Instance}, ConverterParameter=OnKey;OffKey}</c>
/// shows the text of <c>OnKey</c> when the value is true, and of <c>OffKey</c> otherwise.
/// </summary>
public sealed class BoolLocConverter : IValueConverter
{
    public static BoolLocConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (parameter is not string keys)
            return null;

        var separator = keys.IndexOf(';');
        if (separator < 0)
            return value is true ? Loc.T(keys) : null;

        return Loc.T(value is true ? keys[..separator] : keys[(separator + 1)..]);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
