using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The rules a download profile must follow. A profile changes the file name and the yt-dlp options only:
/// the folder always comes from the channel or playlist, and companion files stay next to the video.
/// The profile manager shows these messages as the user types, and the service refuses to save without them.
/// </summary>
public static partial class ProfileValidator
{
    public const int MaxNameLength = 100;
    public const int MaxTemplateLength = 500;
    public const int MaxArgumentsLength = 1000;

    /// <summary>
    /// yt-dlp options a profile cannot use: they would run programs or load code, write files outside their channel's
    /// folder, read another configuration or URL list, or skip videos the library does not know about.
    /// </summary>
    public static readonly IReadOnlyList<string> ForbiddenArguments =
    [
        "--exec", "--exec-before-download", "-o", "--output", "-P", "--paths",
        "--config-location", "--config-locations", "--batch-file", "-a", "--download-archive",
        "--netrc-cmd", "--use-postprocessor", "--plugin-dirs", "--alias", "--print-to-file",
        // Programs yt-dlp starts, and replacing yt-dlp itself: Jo3ba has settings for these
        "--downloader", "--external-downloader", "--downloader-args", "--external-downloader-args", "--ffmpeg-location",
        "--js-runtimes", "--update", "-U", "--update-to"
    ];

    /// <summary>
    /// Options the user's own profiles may have, but not a profile from a file, which can come from a stranger: they
    /// read files or logins of this computer, write elsewhere, send downloads through another server, or hand FFmpeg
    /// arguments past <see cref="NamesAFilePlace"/>, or change what is downloaded through the video's own fields.
    /// </summary>
    private static readonly string[] NotFromAFile =
    [
        "--cookies", "--cookies-from-browser", "--netrc", "--netrc-location", "-n", "--load-info", "--load-info-json",
        "--client-certificate", "--client-certificate-key", "--client-certificate-password", "--cache-dir", "--rm-cache-dir",
        "--write-pages", "--enable-file-urls", "--proxy", "--geo-verification-proxy", "--cn-verification-proxy",
        "--no-check-certificates", "--no-check-certificate", "--sponsorblock-api", "--remote-components",
        "--postprocessor-args", "--ppa", "--parse-metadata", "--replace-in-metadata", "--metadata-from-title"
    ];

    /// <summary>yt-dlp's long options that take a value (it also takes the start of their names).</summary>
    private static readonly string[] LongOptionsWithValue =
    [
        "--add-headers", "--age-limit", "--alias", "--ap-mso", "--ap-password", "--ap-username", "--audio-format", "--audio-quality",
        "--autonumber-size", "--autonumber-start", "--batch-file", "--break-match-filters", "--buffer-size", "--cache-dir",
        "--client-certificate", "--client-certificate-key", "--client-certificate-password", "--cn-verification-proxy", "--color",
        "--compat-options", "--concat-playlist", "--concurrent-fragments", "--config-locations", "--convert-subs",
        "--convert-subtitles", "--convert-thumbnails", "--cookies", "--cookies-from-browser", "--date", "--dateafter", "--datebefore",
        "--default-search", "--download-archive", "--download-sections", "--downloader", "--downloader-args", "--encoding", "--exec",
        "--exec-before-download", "--external-downloader", "--external-downloader-args", "--extractor-args", "--extractor-retries",
        "--ffmpeg-location", "--file-access-retries", "--fixup", "--format", "--format-sort", "--fragment-retries",
        "--geo-bypass-country", "--geo-bypass-ip-block", "--geo-verification-proxy", "--http-chunk-size", "--ies", "--impersonate",
        "--js-runtimes", "--limit-rate", "--load-info-json", "--match-filters", "--match-title", "--max-downloads", "--max-filesize",
        "--max-sleep-interval", "--max-views", "--merge-output-format", "--metadata-from-title", "--min-filesize",
        "--min-sleep-interval", "--min-views", "--netrc-cmd", "--netrc-location", "--output", "--output-na-placeholder",
        "--parse-metadata", "--password", "--paths", "--playlist-end", "--playlist-items", "--playlist-start", "--plugin-dirs",
        "--postprocessor-args", "--ppa", "--preset-alias", "--print", "--print-to-file", "--progress-delta", "--progress-template",
        "--proxy", "--rate-limit", "--recode-video", "--referer", "--reject-title", "--remote-components", "--remove-chapters",
        "--remux-video", "--replace-in-metadata", "--retries", "--retry-sleep", "--skip-playlist-after-errors", "--sleep-interval",
        "--sleep-requests", "--sleep-subtitles", "--socket-timeout", "--source-address", "--sponskrub-args", "--sponskrub-location",
        "--sponsorblock-api", "--sponsorblock-chapter-title", "--sponsorblock-mark", "--sponsorblock-remove", "--srt-langs",
        "--sub-format", "--sub-langs", "--throttled-rate", "--trim-file-names", "--trim-filenames", "--twofactor", "--update-to",
        "--use-extractors", "--use-postprocessor", "--user-agent", "--username", "--video-password", "--wait-for-video", "--xff"
    ];

    /// <summary>Options without a value that are also the start of one with a value.</summary>
    private static readonly string[] FlagsThatStartOthers = ["--geo-bypass", "--netrc", "--progress", "--sponskrub", "--update"];

    /// <summary>Options of their own that are also the start of a forbidden one.</summary>
    private static readonly string[] AllowedStarts = ["--netrc", "--print"];

    /// <summary>yt-dlp's one-letter options that take a value: what follows the letter in the same word is the value.</summary>
    private const string ShortOptionsWithValue = "tINrRaPoOfSup2";

    /// <summary>The first problem of the profile, or null when it can be saved.</summary>
    public static string? Validate(DownloadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return ValidateName(profile.Name)
            ?? FileNameTemplate.ValidateRules(profile.GetFileNameRules())
            ?? ValidateCustomArguments(profile.CustomArguments)
            ?? ValidateExtractorArguments(profile.ExtractorArguments)
            ?? ValidateRemoveChapters(profile.RemoveChapters)
            ?? ValidateFormatString(profile.FormatString)
            ?? ValidateRemuxVideo(profile.RemuxVideo)
            ?? ValidateRecodeVideo(profile.RecodeVideo)
            ?? ValidateConvertThumbnails(profile.ConvertThumbnails)
            ?? ValidateConcurrentFragments(profile.ConcurrentFragments)
            ?? ValidateFixupPolicy(profile.FixupPolicy)
            ?? ValidatePostProcessorArguments(profile.PostProcessorArguments)
            ?? NetworkArguments.DescribeLimits(profile.SocketTimeoutSeconds, profile.Retries, profile.ExtractorRetries)
            ?? NetworkArguments.DescribeSourceAddressProblem(profile.SourceAddress)
            ?? SubtitleArgs.DescribeFormatListProblem(profile.SubtitleFormatList)
            ?? ProfileAdvancedOptions.DescribeProblem(profile.ThrottledRate, profile.SkipPlaylistAfterErrors)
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
    /// A file-name template only: videos already go into their channel's or playlist's folder. See
    /// <see cref="FileNameTemplate.Validate"/>.
    /// </summary>
    public static string? ValidateOutputTemplate(string? template) => FileNameTemplate.Validate(template);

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

    public const int MaxFormatStringLength = 200;

    /// <summary>The containers --remux-video can make, as yt-dlp lists them.</summary>
    public static readonly IReadOnlyList<string> RemuxFormats =
        ["avi", "flv", "gif", "mkv", "mov", "mp4", "webm", "aac", "aiff", "alac", "flac", "m4a", "mka", "mp3", "ogg", "opus", "vorbis", "wav"];

    /// <summary>The formats --recode-video can make (the same list as --remux-video).</summary>
    public static IReadOnlyList<string> RecodeFormats => RemuxFormats;

    /// <summary>The formats --convert-thumbnails can make.</summary>
    public static readonly IReadOnlyList<string> ThumbnailFormats = ["jpg", "png", "webp"];

    /// <summary>
    /// A yt-dlp format string (-f), such as <c>bv*[height&lt;=720]+ba/b</c> or <c>137+140</c>: one word, brackets and
    /// parentheses closed, no quotes or control characters, and not an option.
    /// </summary>
    public static string? ValidateFormatString(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
            return null;
        var trimmed = format.Trim();
        if (trimmed.Length > MaxFormatStringLength)
            return Loc.F("Profile.FormatStringTooLong", MaxFormatStringLength);
        if (trimmed.StartsWith('-') || trimmed.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '"' or '\'' or '`' or '\\'))
            return Loc.T("Profile.FormatStringBadCharacters");

        var open = new Stack<char>();
        foreach (var c in trimmed)
        {
            if (c is '[' or '(')
                open.Push(c);
            else if (c is ']' or ')')
            {
                if (open.Count == 0 || open.Pop() != (c == ']' ? '[' : '('))
                    return Loc.T("Profile.FormatStringNotClosed");
            }
        }

        return open.Count == 0 ? null : Loc.T("Profile.FormatStringNotClosed");
    }

    /// <summary>
    /// --remux-video: a container ("mp4"), or rules from source to container ("aac>m4a/mov>mp4/mkv") as yt-dlp takes them.
    /// </summary>
    public static string? ValidateRemuxVideo(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        foreach (var rule in value.Trim().Split('/'))
        {
            var parts = rule.Split('>');
            if (parts.Length > 2 || parts.Any(p => p.Length == 0 || !p.All(char.IsAsciiLetterOrDigit)) ||
                !RemuxFormats.Contains(parts[^1].ToLowerInvariant()))
            {
                return Loc.F("Profile.RemuxNotValid", string.Join(", ", RemuxFormats));
            }
        }

        return null;
    }

    /// <summary>--recode-video: a format (or source rules, as for remuxing).</summary>
    public static string? ValidateRecodeVideo(string? value) =>
        ValidateRemuxVideo(value) == null ? null : Loc.F("Profile.RecodeNotValid", string.Join(", ", RecodeFormats));

    /// <summary>--convert-thumbnails: jpg, png or webp.</summary>
    public static string? ValidateConvertThumbnails(string? value) =>
        string.IsNullOrWhiteSpace(value) || ThumbnailFormats.Contains(value.Trim().ToLowerInvariant())
            ? null
            : Loc.F("Profile.ConvertThumbnailsNotValid", string.Join(", ", ThumbnailFormats));

    /// <summary>Fragments at the same time: empty (Settings) or 1 to <see cref="Models.DownloadSettings.MaxConcurrentFragments"/>.</summary>
    public static string? ValidateConcurrentFragments(int? fragments) =>
        fragments is null or (>= 1 and <= Models.DownloadSettings.MaxConcurrentFragments)
            ? null
            : Loc.F("Profile.ConcurrentFragmentsRange", Models.DownloadSettings.MaxConcurrentFragments);

    /// <summary>What --fixup can do.</summary>
    public static readonly IReadOnlyList<string> FixupPolicies = ["never", "warn", "detect_or_warn", "force"];

    /// <summary>--fixup: empty (yt-dlp's default) or one of <see cref="FixupPolicies"/>.</summary>
    public static string? ValidateFixupPolicy(string? policy) =>
        string.IsNullOrWhiteSpace(policy) || FixupPolicies.Contains(policy.Trim())
            ? null
            : Loc.F("Profile.FixupNotValid", string.Join(", ", FixupPolicies));

    /// <summary>The lines of the post-processor or extractor arguments that say something, trimmed.</summary>
    public static IReadOnlyList<string> PostProcessorLines(string? arguments) =>
        (arguments ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    [GeneratedRegex(@"[A-Za-z]:[\\/]|\\\\|\.\.[\\/]|(^|[\s=:'|,\[\]])(/|~|file:|tee:)", RegexOptions.IgnoreCase)]
    private static partial Regex FilePlace();

    /// <summary>
    /// Post-processor arguments of an imported profile that name a place on the disk: FFmpeg would write a file there,
    /// for example one that starts with the computer. Your own profiles may use them.
    /// </summary>
    public static bool NamesAFilePlace(string? postProcessorArguments) =>
        PostProcessorLines(postProcessorArguments).Any(line => FilePlace().IsMatch(line[(line.IndexOf(':') + 1)..]));

    /// <summary>
    /// The FFmpeg arguments of an imported profile's post-processors that may not travel (<see cref="FFmpegArgumentGuard"/>).
    /// </summary>
    public static IReadOnlyList<string> RefusedPostProcessorArguments(string? postProcessorArguments) =>
        PostProcessorLines(postProcessorArguments)
            .SelectMany(line => FFmpegArgumentGuard.Refused(line[(line.IndexOf(':') + 1)..])).Distinct().ToList();

    /// <summary>
    /// --ppa: one <c>NAME:ARGUMENTS</c> per line, the name as yt-dlp writes it (<c>Merger</c>, <c>Merger+ffmpeg_o</c>).
    /// </summary>
    public static string? ValidatePostProcessorArguments(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            return null;
        if (arguments.Length > MaxArgumentsLength)
            return Loc.F("Profile.PostProcessorArgumentsTooLong", MaxArgumentsLength);
        foreach (var line in PostProcessorLines(arguments))
        {
            // Quoted for the command line as one word: a double quote or a backslash at the end would end it early
            if (line.Contains('"') || line.EndsWith('\\') || line.Any(char.IsControl))
                return Loc.T("Profile.PostProcessorArgumentsBadCharacters");
            if (!PostProcessorLine().IsMatch(line))
                return Loc.F("Profile.PostProcessorArgumentsNotValid", line);
            try
            {
                _ = Tokenize(line);
            }
            catch (FormatException ex)
            {
                return ex.Message;
            }
        }

        return null;
    }

    [GeneratedRegex(@"^\w+(\+\w+)?:\s*\S")]
    private static partial Regex PostProcessorLine();

    /// <summary>--extractor-args: one <c>SITE:ARGUMENTS</c> per line, the site as yt-dlp names its extractor.</summary>
    public static string? ValidateExtractorArguments(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            return null;
        if (arguments.Length > MaxArgumentsLength)
            return Loc.F("Profile.ExtractorArgumentsTooLong", MaxArgumentsLength);
        foreach (var line in PostProcessorLines(arguments))
        {
            // Quoted for the command line as one word, as a post-processor argument
            if (line.Contains('"') || line.EndsWith('\\') || line.Any(char.IsControl))
                return Loc.T("Profile.ExtractorArgumentsBadCharacters");
            if (!ExtractorLine().IsMatch(line))
                return Loc.F("Profile.ExtractorArgumentsNotValid", line);
        }

        return null;
    }

    [GeneratedRegex(@"^[\w.-]+:\S")]
    private static partial Regex ExtractorLine();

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

        if (ParseArguments(arguments).Any(a => AllowsUnsafeFiles(a.Flag, a.Value)))
            return "--compat-options cannot turn on allow-unsafe-ext in a profile: a site could then save a program as a video.";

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
            // --name=value: the value on its own, so that it is quoted on the command line
            var equals = tokens[index].StartsWith("--", StringComparison.Ordinal) ? tokens[index].IndexOf('=') : -1;
            if (equals > 0)
            {
                result.Add((tokens[index][..equals], tokens[index][(equals + 1)..]));
                continue;
            }
            var value = index + 1 < tokens.Count && !IsOption(tokens[index + 1]) ? tokens[index + 1] : null;
            result.Add((tokens[index], value));
            if (value != null)
                index++;
        }

        return result;
    }

    /// <summary>Whether yt-dlp must not be given this option (in any of its spellings).</summary>
    public static bool IsForbidden(string flag, string? value = null) => ForbiddenName(flag) != null || AllowsUnsafeFiles(flag, value);

    /// <summary>
    /// The extra arguments of an imported profile without those of <see cref="NotFromAFile"/>, and the names of the
    /// ones left out. Unchanged when there are none. The arguments must be valid (<see cref="ValidateCustomArguments"/>).
    /// </summary>
    public static (string? Arguments, IReadOnlyList<string> LeftOut) WithoutUnsafeForImport(string? arguments)
    {
        var parsed = ParseArguments(arguments);
        var leftOut = parsed.Where(a => IsUnsafeFromAFile(a.Flag, a.Value)).Select(a => a.Flag).Distinct().ToList();
        if (leftOut.Count == 0)
            return (arguments, []);

        var kept = parsed.Where(a => !IsUnsafeFromAFile(a.Flag, a.Value))
            .Select(a => a.Value == null ? a.Flag : $"{a.Flag} {Quoted(a.Value)}").ToList();
        return (kept.Count == 0 ? null : string.Join(' ', kept), leftOut);
    }

    /// <summary>
    /// Why the extra arguments of an imported profile can't be used, or null. A word after an option that takes none is
    /// one more address to yt-dlp, and an option without its value takes the next option for it. The arguments must be
    /// valid (<see cref="ValidateCustomArguments"/>).
    /// </summary>
    public static string? ValidateImportedValues(string? arguments)
    {
        foreach (var (flag, value) in ParseArguments(arguments))
        {
            var takesValue = TakesNextWord(flag);
            if (!takesValue && value != null)
                return Loc.F("Profile.ImportedStrayWord", value, flag);
            if (takesValue && string.IsNullOrEmpty(value))
                return Loc.F("Profile.ImportedValueMissing", flag);
        }

        return null;
    }

    /// <summary>Whether a short option (its letter) has a value: the rest of its word, or the next one.</summary>
    internal static bool TakesValue(char option) => ShortOptionsWithValue.Contains(option);

    private static bool TakesNextWord(string flag)
    {
        if (flag.StartsWith("--", StringComparison.Ordinal))
            return !FlagsThatStartOthers.Contains(flag, StringComparer.Ordinal) &&
                   LongOptionsWithValue.Any(name => name.StartsWith(flag, StringComparison.Ordinal));
        // Joined short options: the first one that takes a value has the rest of the word, when there is any
        var index = flag.IndexOfAny(ShortOptionsWithValue.ToCharArray(), 1);
        return index >= 0 && index == flag.Length - 1;
    }

    private static string Quoted(string value) =>
        value.Contains('"') ? $"'{value}'" : value.Length == 0 || value.Contains('\'') || value.Any(char.IsWhiteSpace) ? $"\"{value}\"" : value;

    private static bool IsUnsafeFromAFile(string flag, string? value)
    {
        if (flag.StartsWith("--", StringComparison.Ordinal))
        {
            // Extractor arguments can name another server, or a file with a login
            if (flag.StartsWith("--extractor-a", StringComparison.Ordinal))
                return value != null && ServerInValue().IsMatch(value);
            return NotFromAFile.Any(name => name.StartsWith(flag, StringComparison.Ordinal));
        }

        foreach (var letter in flag.Skip(1))
        {
            if (NotFromAFile.Contains($"-{letter}", StringComparer.Ordinal))
                return true;
            if (ShortOptionsWithValue.Contains(letter))
                break;
        }
        return false;
    }

    [GeneratedRegex(@"://|(url|host|hostname|server|file|path|script|home)=", RegexOptions.IgnoreCase)]
    private static partial Regex ServerInValue();

    private static bool AllowsUnsafeFiles(string flag, string? value) =>
        flag.StartsWith("--comp", StringComparison.Ordinal) && value != null &&
        value.Split(',', StringSplitOptions.TrimEntries).Any(v => v is "all" or "allow-unsafe-ext");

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
    /// An option starts with '-'; "-1" or "-5.5" is a value, except yt-dlp's -4 and -6 (--force-ipv4, --force-ipv6),
    /// also joined with other short options ("-4x").
    /// </summary>
    private static bool IsOption(string token) =>
        token is "-4" or "-6" || JoinedIpVersion().IsMatch(token) ||
        (token.Length > 1 && token[0] == '-' && !char.IsDigit(token[1]) && token[1] != '.');

    [GeneratedRegex(@"\A-[46]+[A-Za-z]")]
    private static partial Regex JoinedIpVersion();

    private static string? ForbiddenName(string token)
    {
        // The name goes on the command line as it is: "--no-part --exec x" in quotes would be two options there
        var written = token.StartsWith("--", StringComparison.Ordinal) ? token.Split('=', 2)[0] : token;
        if (written.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '"' or '\\'))
            return written;

        if (token.StartsWith("--", StringComparison.Ordinal))
        {
            // yt-dlp also takes the start of an option's name: --exec-b is --exec-before-download
            var name = token.Split('=', 2)[0];
            return !AllowedStarts.Contains(name, StringComparer.Ordinal) &&
                   ForbiddenArguments.Any(forbidden => forbidden.StartsWith(name, StringComparison.Ordinal))
                ? name
                : null;
        }

        // Short options may be joined (-xo is -x -o) and carry their value (-o%(title)s)
        foreach (var letter in token.Skip(1))
        {
            var shortName = $"-{letter}";
            if (ForbiddenArguments.Contains(shortName, StringComparer.Ordinal))
                return shortName;
            if (ShortOptionsWithValue.Contains(letter))
                break;
        }
        return null;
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
