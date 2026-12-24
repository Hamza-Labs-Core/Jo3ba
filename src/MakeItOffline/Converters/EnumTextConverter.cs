using System;
using System.Globalization;
using Avalonia.Data.Converters;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Converters;

/// <summary>Shows a value like <c>DownloadStatus.Queued</c> by its name in the interface language (<see cref="Loc.Name"/>).</summary>
public sealed class EnumTextConverter : IValueConverter
{
    public static EnumTextConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is Enum name ? Loc.Name(name) : value?.ToString();

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
