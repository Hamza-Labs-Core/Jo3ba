using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Extracts deduplicated HTTP(S) URLs from text, browser link drags, and dropped shortcut files
/// (<c>.url</c>, <c>.webloc</c>, <c>.desktop</c>, and <c>.txt</c>).
/// </summary>
public static partial class UrlDropParser
{
    private const long MaxInspectableFileBytes = 256 * 1024;
    private const int MaxUrlsPerDrop = 200;

    private static readonly HashSet<string> SupportedShortcutExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".url", ".webloc", ".desktop", ".txt"
    };

    private static readonly char[] TrailingTrimChars = [')', ']', '}', ',', '.', ';', '>', '"', '\''];

    /// <summary>Extracts deduplicated http(s) URLs from arbitrary text in original order.</summary>
    public static IReadOnlyList<string> ExtractFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        var results = new List<string>();
        // Video IDs that differ only in capitals are different videos
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match match in HttpUrlRegex().Matches(text))
        {
            var cleaned = CleanUrl(match.Value);
            if (cleaned != null && seen.Add(cleaned))
            {
                results.Add(cleaned);
                if (results.Count >= MaxUrlsPerDrop)
                    break;
            }
        }

        return results;
    }

    /// <summary>Extracts URLs from a dropped shortcut or plain-text file.</summary>
    public static IReadOnlyList<string> ExtractFromFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return [];

        var ext = Path.GetExtension(filePath);
        if (!SupportedShortcutExtensions.Contains(ext))
            return [];

        try
        {
            var info = new FileInfo(filePath);
            if (info.Length == 0 || info.Length > MaxInspectableFileBytes)
                return [];

            var content = File.ReadAllText(filePath);
            if (ext.Equals(".url", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".desktop", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var line in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = line.Trim();
                    if (trimmed.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                    {
                        var extracted = ExtractFromText(trimmed[4..]);
                        if (extracted.Count > 0)
                            return extracted;
                    }
                }
            }

            if (ext.Equals(".webloc", StringComparison.OrdinalIgnoreCase))
            {
                var match = WeblocStringRegex().Match(content);
                if (match.Success)
                {
                    var extracted = ExtractFromText(match.Groups[1].Value);
                    if (extracted.Count > 0)
                        return extracted;
                }
            }

            return ExtractFromText(content);
        }
        catch
        {
            return [];
        }
    }

    /// <summary>The video and audio files among dropped files, each once. Folders are not looked into.</summary>
    public static IReadOnlyList<string> MediaFiles(IEnumerable<string>? droppedFilePaths) =>
        (droppedFilePaths ?? []).Select(path => path.Trim())
            .Where(path => MediaFileTypes.IsMedia(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Combines URLs from dropped text and dropped shortcut files, preserving order without duplicates.</summary>
    public static IReadOnlyList<string> ExtractAll(string? droppedText, IEnumerable<string>? droppedFilePaths)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddRange(IEnumerable<string> urls)
        {
            foreach (var url in urls)
            {
                if (seen.Add(url))
                {
                    results.Add(url);
                    if (results.Count >= MaxUrlsPerDrop)
                        return;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(droppedText))
            AddRange(ExtractFromText(droppedText));

        if (droppedFilePaths != null)
        {
            foreach (var path in droppedFilePaths)
            {
                if (results.Count >= MaxUrlsPerDrop)
                    break;
                AddRange(ExtractFromFile(path));
            }
        }

        return results;
    }

    private static string? CleanUrl(string raw)
    {
        var candidate = raw.Trim();
        while (candidate.Length > 0 && TrailingTrimChars.Contains(candidate[^1]))
        {
            // Keep balanced closing parenthesis if the URL itself contains an opening one (e.g. Wikipedia links)
            if (candidate[^1] == ')' && candidate.Count(c => c == '(') >= candidate.Count(c => c == ')'))
                break;
            candidate = candidate[..^1];
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            return null;
        if (uri.Scheme is not ("http" or "https"))
            return null;

        return candidate;
    }

    [GeneratedRegex(@"https?://[^\s<>""'`]+", RegexOptions.IgnoreCase)]
    private static partial Regex HttpUrlRegex();

    [GeneratedRegex(@"<string>\s*(https?://[^<\s]+)\s*</string>", RegexOptions.IgnoreCase)]
    private static partial Regex WeblocStringRegex();
}
