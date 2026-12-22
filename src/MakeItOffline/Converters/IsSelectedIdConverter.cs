using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia.Data.Converters;

namespace MakeItOffline.Avalonia.Converters;

/// <summary>Whether a video is selected, from its id and the ids of the selected videos.</summary>
public sealed class IsSelectedIdConverter : IMultiValueConverter
{
    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
        values.Count == 2 && values[0] is int id && values[1] is IReadOnlySet<int> selected && selected.Contains(id);
}
