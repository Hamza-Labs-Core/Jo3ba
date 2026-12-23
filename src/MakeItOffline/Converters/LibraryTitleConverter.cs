using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace MakeItOffline.Avalonia.Converters;

/// <summary>
/// The name a video shows in the Library (SU22): its nickname (the title it was given in Jo3ba), or, when Settings
/// shows nicknames off, the name the site has for it. Takes the title, the title on the site and whether nicknames
/// are shown.
/// </summary>
public sealed class LibraryTitleConverter : IMultiValueConverter
{
    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        // Before there is a video there is nothing to show; without the setting the nickname is shown
        if (values.Count != 3 || values[0] is not string title)
            return AvaloniaProperty.UnsetValue;

        return values[2] is false && values[1] is string { Length: > 0 } onSite ? onSite : title;
    }
}
