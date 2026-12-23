using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Validates and formats user-entered clip start/end timestamps into a yt-dlp <c>--download-sections</c>
/// argument (e.g. <c>*00:01:30-00:03:00</c>).
/// </summary>
public static partial class DownloadSectionParser
{
    // Accepts SS, MM:SS, HH:MM:SS (each with optional .ms fractional part) or "inf".
    [GeneratedRegex(@"^(?:inf|\d+(?:\.\d+)?|\d{1,3}:\d{2}(?:\.\d+)?|\d{1,3}:\d{2}:\d{2}(?:\.\d+)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex TimestampPattern();

    public static bool TryBuild(
        string? startTime,
        string? endTime,
        out string? sectionArgument,
        out string? errorMessage)
    {
        var start = startTime?.Trim() ?? string.Empty;
        var end = endTime?.Trim() ?? string.Empty;

        if (start.Length == 0 && end.Length == 0)
        {
            sectionArgument = null;
            errorMessage = null;
            return true;
        }

        if (start.Length > 0 && !TryParseSeconds(start, out _))
        {
            sectionArgument = null;
            errorMessage = Loc.T("Download.SectionStartTimeMustBe");
            return false;
        }

        if (end.Length > 0 && !string.Equals(end, "inf", StringComparison.OrdinalIgnoreCase) && !TryParseSeconds(end, out _))
        {
            sectionArgument = null;
            errorMessage = Loc.T("Download.SectionEndTimeMustBe");
            return false;
        }

        if (start.Length > 0 &&
            end.Length > 0 &&
            !string.Equals(end, "inf", StringComparison.OrdinalIgnoreCase) &&
            TryParseSeconds(start, out var startSeconds) &&
            TryParseSeconds(end, out var endSeconds) &&
            endSeconds <= startSeconds)
        {
            sectionArgument = null;
            errorMessage = Loc.T("Download.SectionEndAfterStart");
            return false;
        }

        var normalizedStart = start.Length == 0 ? "0:00" : start;
        var normalizedEnd = end.Length == 0 ? "inf" : end.ToLowerInvariant();
        sectionArgument = $"*{normalizedStart}-{normalizedEnd}";
        errorMessage = null;
        return true;
    }

    public static bool TryParseSeconds(string input, out double totalSeconds)
    {
        totalSeconds = 0;
        if (string.IsNullOrWhiteSpace(input) || !TimestampPattern().IsMatch(input))
            return false;

        if (string.Equals(input, "inf", StringComparison.OrdinalIgnoreCase))
            return false;

        var parts = input.Split(':');
        if (parts.Length == 1)
        {
            return double.TryParse(parts[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out totalSeconds)
                   && totalSeconds >= 0;
        }

        if (parts.Length == 2)
        {
            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
                !double.TryParse(parts[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) ||
                seconds >= 60)
            {
                return false;
            }

            totalSeconds = minutes * 60 + seconds;
            return true;
        }

        if (parts.Length == 3)
        {
            if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes) ||
                !double.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) ||
                minutes >= 60 ||
                seconds >= 60)
            {
                return false;
            }

            totalSeconds = hours * 3600 + minutes * 60 + seconds;
            return true;
        }

        return false;
    }
}
