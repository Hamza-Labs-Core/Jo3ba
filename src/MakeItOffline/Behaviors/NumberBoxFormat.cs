using System;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Behaviors;

/// <summary>
/// Makes every number box write numbers as the interface language does, and read them with a point or a comma before the
/// decimals in every language. On its own a <see cref="NumericUpDown"/> keeps the format of the culture the program
/// started with, and drops the other sign as a thousands separator: "0.5" typed in German became 5.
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
        {
            box.TextConverter ??= new NumberText(box);
            ShownText.Follow(box, () => Apply(box, CultureInfo.CurrentCulture.NumberFormat));
        });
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

    /// <summary>What <paramref name="box"/> shows, and what is typed into it, as a number. There are no thousands separators.</summary>
    private sealed class NumberText(NumericUpDown box) : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var text = (value as string)?.Trim();
            if (string.IsNullOrEmpty(text))
                return null;
            // The text can be shorter than the number it stands for, which stays as it is then
            if (box.Value is { } number && text == Write(number))
                return number;
            return decimal.Parse(text.Replace(',', '.').Replace('\u066b', '.').Replace('\u2212', '-'), NumberStyles.Number & ~NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture);
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is decimal number ? Write(number) : string.Empty;

        private string Write(decimal number) => number.ToString(box.FormatString, box.NumberFormat);
    }
}
