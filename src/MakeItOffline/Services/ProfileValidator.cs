using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The rules a download profile must follow. A profile changes the file name and the yt-dlp options only:
/// the folder always comes from the channel or playlist, and companion files stay next to the video.
/// The profile manager shows these messages as the user types, and the service refuses to save without them.
/// </summary>
public static class ProfileValidator
{
    public const int MaxNameLength = 100;
    public const int MaxTemplateLength = 500;
    public const int MaxArgumentsLength = 1000;

    /// <summary>
    /// yt-dlp options a profile cannot use: they would run programs, move files out of their channel's folder,
    /// read another configuration or URL list, or skip videos the library does not know about.
    /// </summary>
    public static readonly IReadOnlyList<string> ForbiddenArguments =
    [
        "--exec", "--exec-before-download", "-o", "--output", "-P", "--paths",
        "--config-location", "--config-locations", "--batch-file", "-a", "--download-archive"
    ];

    private static readonly char[] FolderSeparators = ['/', '\\'];

    /// <summary>Characters Windows does not allow in a file name.</summary>
    private static readonly char[] NotInFileNames = ['<', '>', ':', '"', '|', '?', '*'];

    /// <summary>The first problem of the profile, or null when it can be saved.</summary>
    public static string? Validate(DownloadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return ValidateName(profile.Name)
            ?? ValidateOutputTemplate(profile.OutputTemplate)
            ?? ValidateCustomArguments(profile.CustomArguments)
            ?? ValidateRemoveChapters(profile.RemoveChapters)
            ?? ValidateExternalDownloader(profile.ExternalDownloader)
            ?? ValidateExternalDownloaderArgs(profile.ExternalDownloaderArgs, profile.ExternalDownloader);
    }

    public static string? ValidateExternalDownloader(string? downloader)
    {
        if (string.IsNullOrWhiteSpace(downloader))
            return null;
        var trimmed = downloader.Trim();
        if (trimmed.Length > MaxTemplateLength)
            return $"The external downloader path must be {MaxTemplateLength} characters or less.";
        if (trimmed.IndexOfAny(['"', '\r', '\n', '\0']) >= 0 || trimmed.StartsWith('-'))
            return "The external downloader cannot start with '-' or contain quotes or control characters.";
        return null;
    }

    public static string? ValidateExternalDownloaderArgs(string? arguments, string? downloader = null)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            return null;
        var trimmed = arguments.Trim();
        if (trimmed.Length > MaxArgumentsLength)
            return $"The external downloader arguments must be {MaxArgumentsLength} characters or less.";
        if (trimmed.IndexOfAny(['"', '\r', '\n', '\0']) >= 0 || trimmed.EndsWith('\\'))
            return "External downloader arguments cannot contain double quotes, newlines, or end with '\\'. Use single quotes instead.";

        var checkArgs = trimmed;
        var isStreamlink = downloader != null &&
            (downloader.Trim().Equals("streamlink", StringComparison.OrdinalIgnoreCase) ||
             System.IO.Path.GetFileNameWithoutExtension(downloader.Trim()).Equals("streamlink", StringComparison.OrdinalIgnoreCase));
        if (isStreamlink && checkArgs.StartsWith("streamlink:", StringComparison.OrdinalIgnoreCase))
            checkArgs = checkArgs["streamlink:".Length..];

        IReadOnlyList<string> tokens;
        try
        {
            tokens = Tokenize(checkArgs);
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }

        if (isStreamlink)
        {
            foreach (var token in tokens)
            {
                if (token == "--" || token == "-o" || token == "--output" || token.StartsWith("--output=", StringComparison.OrdinalIgnoreCase))
                    return $"'{token}' cannot be used in Streamlink arguments because output capture is managed automatically.";
            }
        }

        return null;
    }

    public static string? ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "A profile needs a name.";
        return name.Length > MaxNameLength ? $"The name must be {MaxNameLength} characters or less." : null;
    }

    /// <summary>
    /// A file-name template only: videos already go into their channel's or playlist's folder.
    /// </summary>
    public static string? ValidateOutputTemplate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
            return null;
        if (template.Length > MaxTemplateLength)
            return $"The file-name template must be {MaxTemplateLength} characters or less.";

        if (template.IndexOfAny(FolderSeparators) >= 0)
            return "The file-name template is a file name only: '/' and '\\' would put the file in another folder. Videos already go into their channel's or playlist's folder.";
        if (template.Contains("..", StringComparison.Ordinal))
            return "The file-name template cannot contain '..'.";
        if (template.Contains("%(channel)s", StringComparison.Ordinal) || template.Contains("%(uploader)s", StringComparison.Ordinal))
            return "The file-name template cannot use %(channel)s or %(uploader)s: videos already go into their channel's folder.";
        if (!template.Contains("%(ext)s", StringComparison.Ordinal))
            return "The file-name template must contain %(ext)s, so files keep their type (for example %(title)s.%(ext)s).";
        var bad = template.Where(c => NotInFileNames.Contains(c)).Distinct().ToArray();
        return bad.Length > 0
            ? $"The file-name template contains {string.Join(" ", bad.Select(c => $"'{c}'"))}, which cannot be in a file name."
            : null;
    }

    /// <summary>
    /// "Remove chapters matching": a regular expression for chapter titles, or a time range that starts with '*'
    /// (for example *10:15-15:00), as yt-dlp's --remove-chapters takes them.
    /// </summary>
    public static string? ValidateRemoveChapters(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return null;
        var trimmed = pattern.Trim();
        if (trimmed.Length > MaxTemplateLength)
            return Loc.F("Profile.RemoveChaptersTooLong", MaxTemplateLength);
        if (trimmed.IndexOfAny(['"', '\r', '\n', '\0']) >= 0)
            return Loc.T("Profile.RemoveChaptersBadCharacters");
        if (trimmed.StartsWith('*'))
            return null;

        try
        {
            _ = new Regex(trimmed, RegexOptions.None, TimeSpan.FromSeconds(1));
            return null;
        }
        catch (ArgumentException ex)
        {
            return Loc.F("Profile.RemoveChaptersNotValid", ex.Message);
        }
    }

    /// <summary>
    /// Extra yt-dlp options: each one starts with '-', values may be quoted, and none of
    /// <see cref="ForbiddenArguments"/> is used.
    /// </summary>
    public static string? ValidateCustomArguments(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            return null;
        if (arguments.Length > MaxArgumentsLength)
            return $"The extra arguments must be {MaxArgumentsLength} characters or less.";

        IReadOnlyList<string> tokens;
        try
        {
            tokens = Tokenize(arguments);
        }
        catch (FormatException ex)
        {
            return ex.Message;
        }

        var forbidden = tokens.Where(IsOption).Select(ForbiddenName).Where(name => name != null).Distinct().ToList();
        if (forbidden.Count > 0)
            return $"{string.Join(", ", forbidden)} cannot be used in a profile: it would run programs, put files in other folders or skip videos.";

        var stray = FindStrayWord(tokens);
        return stray == null
            ? null
            : $"'{stray}' is not an option. Extra arguments are yt-dlp options that start with '-', for example --no-mtime.";
    }

    /// <summary>
    /// The options and their values, in order. Words in quotes stay together. Throws FormatException for an
    /// unclosed quote.
    /// </summary>
    public static IReadOnlyList<(string Flag, string? Value)> ParseArguments(string? arguments)
    {
        var result = new List<(string Flag, string? Value)>();
        if (string.IsNullOrWhiteSpace(arguments))
            return result;

        var tokens = Tokenize(arguments);
        for (var index = 0; index < tokens.Count; index++)
        {
            if (!IsOption(tokens[index]))
                continue;
            var value = index + 1 < tokens.Count && !IsOption(tokens[index + 1]) ? tokens[index + 1] : null;
            result.Add((tokens[index], value));
            if (value != null)
                index++;
        }

        return result;
    }

    /// <summary>Whether yt-dlp must not be given this option (in any of its spellings).</summary>
    public static bool IsForbidden(string flag) => ForbiddenName(flag) != null;

    /// <summary>
    /// Splits the arguments like a command line: spaces separate them, and double or single quotes keep
    /// spaces inside one argument.
    /// </summary>
    public static IReadOnlyList<string> Tokenize(string arguments)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        var inToken = false;

        foreach (var c in arguments)
        {
            if (quote != null)
            {
                if (c == quote)
                    quote = null;
                else
                    current.Append(c);
                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
                inToken = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    inToken = false;
                }
            }
            else
            {
                current.Append(c);
                inToken = true;
            }
        }

        if (quote != null)
            throw new FormatException($"A {(quote == '"' ? "double" : "single")} quote is not closed in the extra arguments.");
        if (inToken)
            tokens.Add(current.ToString());
        return tokens;
    }

    /// <summary>
    /// An option starts with '-'; "-1" or "-5.5" is a value, except yt-dlp's -4 and -6 (--force-ipv4, --force-ipv6).
    /// </summary>
    private static bool IsOption(string token) =>
        token is "-4" or "-6" ||
        (token.Length > 1 && token[0] == '-' && !char.IsDigit(token[1]) && token[1] != '.');

    private static string? ForbiddenName(string token)
    {
        if (token.StartsWith("--", StringComparison.Ordinal))
        {
            var name = token.Split('=', 2)[0];
            return ForbiddenArguments.Contains(name, StringComparer.Ordinal) ? name : null;
        }

        // Short options may carry their value: -o%(title)s
        var shortName = token.Length >= 2 ? token[..2] : token;
        return ForbiddenArguments.Contains(shortName, StringComparer.Ordinal) ? shortName : null;
    }

    /// <summary>A word that is neither an option nor the value right after one, such as a URL.</summary>
    private static string? FindStrayWord(IReadOnlyList<string> tokens)
    {
        var afterOption = false;
        foreach (var token in tokens)
        {
            if (IsOption(token))
            {
                afterOption = !token.Contains('=', StringComparison.Ordinal);
                continue;
            }

            if (!afterOption)
                return token;
            afterOption = false;
        }

        return null;
    }
}
