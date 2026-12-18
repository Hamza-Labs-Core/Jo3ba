using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Errors and warnings Settings → Downloads ignores, as Tartube's "ignore errors" options do: a download whose error
/// is one of them is skipped instead of failing, and a warning with one is not shown with the download. Three kinds
/// can be switched on by name (not found, copyright, age restriction); the rest is the user's own list, one text per
/// line, matched as plain text (any case) or as regular expressions.
/// </summary>
public sealed class IgnoredMessages
{
    /// <summary>
    /// The list a new installation starts with: warnings YouTube downloads print that never change the result.
    /// </summary>
    public const string Defaults =
        "Some formats may be missing\n" +
        "formats have been skipped as they are missing a url\n" +
        "Falling back to generic n function search";

    /// <summary>What yt-dlp prints for a video that is not there (Tartube's ignore_http_404_error_flag).</summary>
    internal static readonly string[] NotFoundTexts = ["HTTP Error 404", "404: Not Found"];

    /// <summary>What yt-dlp prints for a video blocked on copyright grounds (Tartube's ignore_yt_copyright_flag).</summary>
    internal static readonly string[] CopyrightTexts =
        ["copyright grounds", "copyright claim", "due to a copyright", "on copyright"];

    /// <summary>What yt-dlp prints for an age-restricted video (Tartube's ignore_yt_age_restrict_flag).</summary>
    internal static readonly string[] AgeRestrictedTexts =
        ["Sign in to confirm your age", "age-restricted", "age restricted", "inappropriate for some users"];

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    private readonly List<string> _texts = [];
    private readonly List<Regex> _patterns = [];

    private IgnoredMessages()
    {
    }

    /// <summary>Whether nothing is ignored.</summary>
    public bool IsEmpty => _texts.Count == 0 && _patterns.Count == 0;

    /// <summary>What <paramref name="settings"/> ignore. A regular expression that cannot be read is left out.</summary>
    public static IgnoredMessages From(DownloadSettings? settings)
    {
        var ignored = new IgnoredMessages();
        if (settings == null)
            return ignored;

        if (settings.IgnoreNotFoundErrors)
            ignored._texts.AddRange(NotFoundTexts);
        if (settings.IgnoreCopyrightErrors)
            ignored._texts.AddRange(CopyrightTexts);
        if (settings.IgnoreAgeRestrictedErrors)
            ignored._texts.AddRange(AgeRestrictedTexts);

        foreach (var line in Lines(settings.IgnoredMessages))
        {
            if (!settings.IgnoredMessagesAreRegex)
            {
                ignored._texts.Add(line);
                continue;
            }

            try
            {
                ignored._patterns.Add(new Regex(line, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout));
            }
            catch (ArgumentException)
            {
                // Settings shows the problem under the list (Validate); the other lines still work
            }
        }

        return ignored;
    }

    /// <summary>The lines of the list, trimmed, without empty ones.</summary>
    public static IReadOnlyList<string> Lines(string? list) =>
        (list ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Why the list cannot be used, or null: with regular expressions on, a line that is not one.</summary>
    public static string? Validate(string? list, bool regex)
    {
        if (!regex)
            return null;
        foreach (var line in Lines(list))
        {
            try
            {
                _ = new Regex(line, RegexOptions.None, RegexTimeout);
            }
            catch (ArgumentException ex)
            {
                return Loc.F("IgnoredMessages.NotARegex", line, ex.Message);
            }
        }

        return null;
    }

    /// <summary>The ignored text or pattern <paramref name="line"/> has, or null when it has none.</summary>
    public string? Match(string? line)
    {
        if (string.IsNullOrEmpty(line))
            return null;
        var text = _texts.FirstOrDefault(t => line.Contains(t, StringComparison.OrdinalIgnoreCase));
        if (text != null)
            return text;

        foreach (var pattern in _patterns)
        {
            try
            {
                if (pattern.IsMatch(line))
                    return pattern.ToString();
            }
            catch (RegexMatchTimeoutException)
            {
                // A pattern too slow for this line does not match it
            }
        }

        return null;
    }

    /// <summary>Whether <paramref name="line"/> has an ignored text.</summary>
    public bool Matches(string? line) => Match(line) != null;

    /// <summary>The lines that have no ignored text, in order.</summary>
    public IReadOnlyList<string> Without(IEnumerable<string>? lines) =>
        IsEmpty ? (lines ?? []).ToList() : (lines ?? []).Where(line => !Matches(line)).ToList();
}
