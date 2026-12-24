using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using MakeItOffline.Models.Translation;

namespace MakeItOffline.Services.Translation;

/// <summary>
/// Base class for subtitle parsers providing common functionality
/// </summary>
public abstract class SubtitleParserBase : ISubtitleParser
{
    protected readonly ILogger? _logger;

    protected SubtitleParserBase(ILogger? logger = null)
    {
        _logger = logger;
    }

    /// <summary>
    /// File format supported by this parser (e.g., "srt", "vtt", "ass")
    /// </summary>
    protected abstract string SupportedFormat { get; }

    /// <summary>
    /// Check if parser supports the specified format
    /// </summary>
    public virtual bool SupportsFormat(string format)
    {
        // Remove leading dot if present
        var cleanFormat = format.TrimStart('.');

        return string.Equals(cleanFormat, SupportedFormat, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parse subtitle file into structured document
    /// </summary>
    public abstract Task<SubtitleDocument> ParseAsync(string filePath);

    /// <summary>
    /// Write subtitle document back to file
    /// </summary>
    public abstract Task WriteAsync(SubtitleDocument document, string filePath);

    /// <summary>
    /// Detect file encoding
    /// </summary>
    protected virtual async Task<Encoding> DetectEncodingAsync(string filePath)
    {
        try
        {
            // Check for BOM
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read);
            var bom = new byte[4];
            await stream.ReadAtLeastAsync(bom, bom.Length, throwOnEndOfStream: false);

            // UTF-8 BOM
            if (bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF)
                return Encoding.UTF8;

            // UTF-16 LE BOM
            if (bom[0] == 0xFF && bom[1] == 0xFE)
                return Encoding.Unicode;

            // UTF-16 BE BOM
            if (bom[0] == 0xFE && bom[1] == 0xFF)
                return Encoding.BigEndianUnicode;

            // UTF-32 LE BOM
            if (bom[0] == 0xFF && bom[1] == 0xFE && bom[2] == 0x00 && bom[3] == 0x00)
                return Encoding.UTF32;

            // Default to UTF-8
            return Encoding.UTF8;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to detect encoding for file {FilePath}, defaulting to UTF-8", filePath);
            return Encoding.UTF8;
        }
    }

    /// <summary>
    /// Read all lines from file with proper encoding
    /// </summary>
    protected virtual async Task<string[]> ReadAllLinesAsync(string filePath)
    {
        var encoding = await DetectEncodingAsync(filePath);
        var content = await File.ReadAllTextAsync(filePath, encoding);

        // Handle different line endings
        content = content.Replace("\r\n", "\n").Replace("\r", "\n");
        return content.Split('\n');
    }

    /// <summary>
    /// Write all lines to file with proper encoding
    /// </summary>
    protected virtual async Task WriteAllLinesAsync(string filePath, IEnumerable<string> lines, string? encoding = null)
    {
        var enc = GetEncodingFromString(encoding) ?? Encoding.UTF8;
        var content = string.Join(Environment.NewLine, lines);
        await File.WriteAllTextAsync(filePath, content, enc);
    }

    /// <summary>
    /// Get encoding from string name
    /// </summary>
    protected Encoding GetEncodingFromString(string? encoding)
    {
        if (string.IsNullOrEmpty(encoding))
            return Encoding.UTF8;

        return encoding.ToLowerInvariant() switch
        {
            "utf-8" => Encoding.UTF8,
            "utf8" => Encoding.UTF8,
            "utf-16" => Encoding.Unicode,
            "utf16" => Encoding.Unicode,
            "utf-16le" => Encoding.Unicode,
            "utf-16be" => Encoding.BigEndianUnicode,
            "utf-32" => Encoding.UTF32,
            "utf32" => Encoding.UTF32,
            "ascii" => Encoding.ASCII,
            "windows-1252" => Encoding.GetEncoding(1252),
            _ => Encoding.UTF8
        };
    }

    /// <summary>
    /// Parse time string in common formats (HH:MM:SS,mmm or HH:MM:SS.mmm)
    /// </summary>
    protected TimeSpan ParseTimeString(string timeString)
    {
        // Replace comma with period for consistent parsing
        timeString = timeString.Replace(',', '.');

        if (TimeSpan.TryParse(timeString, CultureInfo.InvariantCulture, out var result))
            return result;

        // Try custom parsing for HH:MM:SS.mmm format
        var parts = timeString.Split(':');
        if (parts.Length == 3)
        {
            if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            {
                var totalSeconds = seconds;
                var wholeSeconds = (int)totalSeconds;
                var milliseconds = (int)((totalSeconds - wholeSeconds) * 1000);

                return new TimeSpan(0, hours, minutes, wholeSeconds, milliseconds);
            }
        }

        _logger?.LogWarning("Failed to parse time string: {TimeString}", timeString);
        return TimeSpan.Zero;
    }

    /// <summary>
    /// Format TimeSpan as subtitle time string
    /// </summary>
    protected string FormatTimeString(TimeSpan time, char decimalSeparator = ',')
    {
        return $"{time.Hours:D2}:{time.Minutes:D2}:{time.Seconds:D2}{decimalSeparator}{time.Milliseconds:D3}";
    }

    /// <summary>
    /// Check if text is non-dialogue content (e.g., [MUSIC], [APPLAUSE])
    /// </summary>
    protected bool IsNonDialogueContent(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return true;

        var trimmed = text.Trim();

        // Check for common non-dialogue markers
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            return true;

        if (trimmed.StartsWith('(') && trimmed.EndsWith(')'))
            return true;

        // Check for common non-dialogue keywords
        var nonDialogueKeywords = new[]
        {
            "[music]", "[applause]", "[silence]", "[laughs]", "[laughter]",
            "[crying]", "[sighs]", "[gasps]", "[inaudible]", "[unintelligible]",
            "(music)", "(applause)", "(silence)", "(laughs)", "(laughter)"
        };

        foreach (var keyword in nonDialogueKeywords)
        {
            if (trimmed.Equals(keyword, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Clean and normalize subtitle text
    /// </summary>
    protected string CleanSubtitleText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        // Trim whitespace
        text = text.Trim();

        // Normalize multiple spaces
        while (text.Contains("  "))
            text = text.Replace("  ", " ");

        return text;
    }
}