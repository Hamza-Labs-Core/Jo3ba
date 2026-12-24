using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Behaviors;

/// <summary>
/// Makes every number box write and read numbers as the interface language does. On its own a
/// <see cref="NumericUpDown"/> keeps the format of the culture the program started with, so that "0,5" typed in
/// German became 5.
/// </summary>
internal static class NumberBoxFormat
{
    private static bool _registered;

    /// <summary>Call it once, when the app starts.</summary>
    public static void Register()
    {
        if (_registered)
            return;
        _registered = true;
        Control.LoadedEvent.AddClassHandler<NumericUpDown>((box, _) =>
            ShownText.Follow(box, () => Apply(box, CultureInfo.CurrentCulture.NumberFormat)));
    }

    private static void Apply(NumericUpDown box, NumberFormatInfo format)
    {
        if (Equals(box.NumberFormat, format))
            return;
        box.NumberFormat = format;
        // The box writes its number again only when the number changes
        if (box.Value is { } number)
            box.SetCurrentValue(NumericUpDown.TextProperty, number.ToString(box.FormatString, format));
    }
}
