using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Reads what yt-dlp prints.
/// </summary>
public static partial class YtDlpOutput
{
    private const string FirstVersionWithJavaScriptRuntimes = "2025.11.12";

    /// <summary>
    /// The errors without the warnings around them. Everything when no line is marked as an error.
    /// </summary>
    public static string[] GetErrors(string[]? output)
    {
        var lines = output ?? [];
        var errors = lines.Where(l => l.StartsWith("ERROR", StringComparison.Ordinal)).ToArray();
        return errors.Length > 0 ? errors : lines;
    }

    public static bool IsForbidden(string[]? output) =>
        GetErrors(output).Any(l => l.Contains("HTTP Error 403", StringComparison.Ordinal));

    public static bool IsRangeRejected(string[]? output) =>
        GetErrors(output).Any(l => l.Contains("HTTP Error 416", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The bytes of a size such as "27.20MiB", or of a speed such as "1.5MiB/s".
    /// </summary>
    public static long? ParseSize(string? text)
    {
        var match = SizePattern().Match(text ?? string.Empty);
        if (!match.Success || !double.TryParse(match.Groups["number"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        var step = match.Groups["binary"].Success ? 1024 : 1000;
        var power = match.Groups["unit"].Success ? "KMGT".IndexOf(char.ToUpperInvariant(match.Groups["unit"].Value[0])) + 1 : 0;
        return (long)(number * Math.Pow(step, power));
    }

    /// <summary>
    /// A time such as "00:12" or "1:02:03".
    /// </summary>
    public static TimeSpan? ParseTime(string? text)
    {
        var seconds = 0;
        foreach (var part in (text ?? string.Empty).Split(':'))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                return null;
            }

            seconds = (seconds * 60) + value;
        }

        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>
    /// Older versions end with an error when they get an option that they do not know.
    /// </summary>
    public static bool SupportsJavaScriptRuntimes(string? version) =>
        !string.IsNullOrEmpty(version) &&
        char.IsDigit(version[0]) &&
        string.CompareOrdinal(version, FirstVersionWithJavaScriptRuntimes) >= 0;

    [GeneratedRegex(@"^~?\s*(?<number>\d+(\.\d+)?)\s*((?<unit>[KMGTkmgt])(?<binary>i)?)?B(/s)?$")]
    private static partial Regex SizePattern();
}
