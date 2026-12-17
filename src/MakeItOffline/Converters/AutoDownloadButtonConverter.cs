using System;
using System.Globalization;
using Avalonia.Data.Converters;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Converters;

/// <summary>What a click on the auto-download switch does: turn it off when it is on, and on when it is off.</summary>
public class AutoDownloadButtonConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is bool autoDownload)
        {
            return Loc.T(autoDownload ? "Subscriptions.DisableAutoDownload" : "Subscriptions.EnableAutoDownload");
        }
        return Loc.T("Subscriptions.ToggleAutoDownload");
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
