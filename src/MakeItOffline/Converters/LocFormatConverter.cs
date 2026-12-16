using System;
using System.Globalization;
using Avalonia.Data.Converters;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Converters;

/// <summary>
/// A translated StringFormat: <c>{Binding Count, Converter={StaticResource LocFormat}, ConverterParameter=Library.Selected}</c>
/// puts the bound value into the {0} of the catalog text <c>Library.Selected</c>.
/// </summary>
public sealed class LocFormatConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        parameter is string key ? Loc.F(key, value) : value?.ToString();

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
