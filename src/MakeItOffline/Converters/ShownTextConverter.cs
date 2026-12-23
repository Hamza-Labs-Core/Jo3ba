using System;
using System.Globalization;
using Avalonia.Data.Converters;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Converters;

/// <summary>Shows a text a service saved or handed on in the interface language (<see cref="Loc.Shown"/>).</summary>
public sealed class ShownTextConverter : IValueConverter
{
    public static ShownTextConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Loc.Shown(value as string);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
