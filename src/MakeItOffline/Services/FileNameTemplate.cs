using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Which level's file-name rules a download uses.</summary>
public enum FileNameSource
{
    /// <summary>Settings → Downloads.</summary>
    Settings,

    /// <summary>The download profile.</summary>
    Profile,

    /// <summary>The channel or playlist.</summary>
    Subscription
}

/// <summary>
/// The place of a video in a playlist of the library, for the playlist fields of a file name. A video is downloaded
/// from its own address, where yt-dlp knows no playlist, so Jo3ba gives yt-dlp these values.
/// </summary>
/// <param name="Index">1 for the first video of the playlist as the library lists it.</param>
public sealed record PlaylistPlace(int PlaylistId, string PlaylistName, int Index, FileNameRules? Rules);

/// <summary>
/// yt-dlp file-name templates (-o): reading them, checking them, a sample name for the editors, the name a download
/// will get, and the yt-dlp options for a set of <see cref="FileNameRules"/>. A template is a file name only: the
/// folder always comes from the channel, the playlist or Settings.
/// </summary>
public static partial class FileNameTemplate
{
    public const string Default = "%(title)s.%(ext)s";
    public const int MaxTemplateLength = 500;

    /// <summary>The shortest and longest name length "Maximum length" accepts.</summary>
    public const int MinMaxLength = 10;
    public const int MaxMaxLength = 250;

    public const int MaxReplaceCharacters = 50;
    public const int MaxReplaceWithLength = 10;

    private static readonly char[] FolderSeparators = ['/', '\\'];

    /// <summary>Characters Windows does not allow in a file name.</summary>
    private static readonly char[] NotInFileNames = ['<', '>', ':', '"', '|', '?', '*'];

    /// <summary>Characters the replacement cannot have: they cannot be in a file name, or would change how yt-dlp reads it.</summary>
    private static readonly char[] NotInReplacement = ['/', '\\', '<', '>', ':', '"', '|', '?', '*', '%'];

    /// <summary>The fields yt-dlp fills for a video (its "OUTPUT TEMPLATE" list).</summary>
    public static IReadOnlySet<string> KnownFields { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "id", "title", "fulltitle", "alt_title", "ext", "description", "display_id", "uploader", "uploader_id",
        "uploader_url", "license", "creator", "creators", "timestamp", "upload_date", "release_date",
        "release_timestamp", "release_year", "modified_date", "modified_timestamp", "channel", "channel_id",
        "channel_url", "channel_follower_count", "channel_is_verified", "location", "duration", "duration_string",
        "view_count", "concurrent_view_count", "like_count", "dislike_count", "repost_count", "average_rating",
        "comment_count", "age_limit", "live_status", "is_live", "was_live", "playable_in_embed", "availability",
        "media_type", "start_time", "end_time", "extractor", "extractor_key", "epoch", "autonumber",
        "video_autonumber", "n_entries", "playlist_id", "playlist_title", "playlist", "playlist_count",
        "playlist_index", "playlist_autonumber", "playlist_uploader", "playlist_uploader_id", "playlist_channel",
        "playlist_channel_id", "playlist_webpage_url", "webpage_url", "webpage_url_basename", "webpage_url_domain",
        "original_url", "categories", "tags", "cast", "chapter", "chapter_number", "chapter_id", "series",
        "series_id", "season", "season_number", "season_id", "episode", "episode_number", "episode_id", "track",
        "track_number", "track_id", "artist", "artists", "genre", "genres", "album", "album_type", "album_artist",
        "album_artists", "disc_number", "composer", "composers", "section_title", "section_number",
        "section_start", "section_end", "format", "format_id", "format_note", "width", "height", "aspect_ratio",
        "resolution", "dynamic_range", "tbr", "abr", "acodec", "asr", "vbr", "fps", "vcodec", "container",
        "filesize", "filesize_approx", "protocol", "language", "audio_channels", "stretched_ratio", "thumbnail",
        "heatmap", "subtitles", "automatic_captions", "chapters", "formats", "thumbnails", "requested_formats",
        "requested_downloads", "url", "manifest_url", "has_drm", "_type"
    };

    /// <summary>Text fields: "Replace characters" changes these, never numbers, dates or IDs.</summary>
    private static readonly HashSet<string> TextFields = new(StringComparer.Ordinal)
    {
        "title", "fulltitle", "alt_title", "description", "uploader", "uploader_id", "creator", "creators",
        "channel", "location", "playlist", "playlist_title", "playlist_uploader", "playlist_channel", "chapter",
        "series", "season", "episode", "track", "artist", "artists", "genre", "genres", "album", "album_artist",
        "album_artists", "composer", "composers", "section_title", "license", "format_note"
    };

    /// <summary>The values of the sample name in the editors.</summary>
    private static readonly Dictionary<string, string> SampleValues = new(StringComparer.Ordinal)
    {
        ["title"] = "How To Build Offline Archives",
        ["fulltitle"] = "How To Build Offline Archives",
        ["id"] = "dQw4w9WgXcQ",
        ["display_id"] = "dQw4w9WgXcQ",
        ["uploader"] = "Tech Archive",
        ["channel"] = "Tech Archive",
        ["uploader_id"] = "@techarchive",
        ["channel_id"] = "UCtecharchive",
        ["upload_date"] = "20261210",
        ["release_date"] = "20261210",
        ["timestamp"] = "1797004800",
        ["playlist_index"] = "1",
        ["playlist_autonumber"] = "1",
        ["playlist_title"] = "Tutorials",
        ["playlist"] = "Tutorials",
        ["playlist_id"] = "PLtutorials",
        ["playlist_count"] = "12",
        ["n_entries"] = "12",
        ["autonumber"] = "1",
        ["video_autonumber"] = "1",
        ["resolution"] = "1920x1080",
        ["height"] = "1080",
        ["width"] = "1920",
        ["fps"] = "60",
        ["vcodec"] = "vp9",
        ["acodec"] = "opus",
        ["format_id"] = "248+251",
        ["duration"] = "754",
        ["duration_string"] = "12:34",
        ["view_count"] = "42500",
        ["like_count"] = "1200",
        ["extractor"] = "youtube",
        ["extractor_key"] = "Youtube",
        ["webpage_url_domain"] = "youtube.com",
        ["section_number"] = "1",
        ["section_title"] = "Introduction",
        ["language"] = "en"
    };

    /// <summary>One piece of a template: text as it is, or a field such as %(title)s.</summary>
    public sealed record Part(string Text, string? Key = null, string Spec = "")
    {
        public bool IsField => Key != null;
    }

    /// <summary>One way to fill a field: a field name and an optional date format (after '&gt;').</summary>
    private sealed record Alternative(string Field, string? DateFormat);

    /// <summary>A field split into its alternatives, the text that replaces a value (after '&amp;') and its default (after '|').</summary>
    private sealed record FieldKey(IReadOnlyList<Alternative> Alternatives, string? Replacement, string? DefaultValue);

    // A field's type: flags, width, precision and the conversion, as yt-dlp reads them after %(name)
    [GeneratedRegex(@"\G[#0\- +]*\d*(?:\.\d+)?[diouxXeEfFgGcrsaBjhlqDSU]")]
    private static partial Regex SpecRegex();

    [GeneratedRegex(@"^(?<flags>[#0\- +]*)(?<width>\d*)(?:\.(?<precision>\d+))?(?<conversion>.)$")]
    private static partial Regex SpecPartsRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex FieldNameRegex();

    [GeneratedRegex(@"[\s.]$")]
    private static partial Regex WindowsTrailingRegex();

    /// <summary>
    /// The pieces of <paramref name="template"/>; <paramref name="error"/> says why it cannot be read (then the
    /// pieces read so far are returned). "%%" is a '%', and a '%' that starts no field is text, as in yt-dlp.
    /// </summary>
    public static IReadOnlyList<Part> Parse(string template, out string? error)
    {
        error = null;
        var parts = new List<Part>();
        var literal = new StringBuilder();
        var i = 0;
        while (i < template.Length)
        {
            var c = template[i];
            if (c == '%' && i + 1 < template.Length && template[i + 1] == '%')
            {
                literal.Append('%');
                i += 2;
                continue;
            }

            if (c == '%' && i + 1 < template.Length && template[i + 1] == '(')
            {
                var close = template.IndexOf(')', i + 2);
                if (close < 0)
                {
                    error = Loc.T("FileNames.FieldNotFinished");
                    break;
                }

                var key = template[(i + 2)..close];
                var spec = SpecRegex().Match(template, close + 1);
                if (!spec.Success)
                {
                    error = Loc.F("FileNames.FieldNeedsType", key);
                    break;
                }

                if (literal.Length > 0)
                {
                    parts.Add(new Part(literal.ToString()));
                    literal.Clear();
                }

                parts.Add(new Part(template[i..(close + 1 + spec.Length)], key, spec.Value));
                i = close + 1 + spec.Length;
                continue;
            }

            literal.Append(c);
            i++;
        }

        if (literal.Length > 0)
            parts.Add(new Part(literal.ToString()));
        return parts;
    }

    /// <summary>The field names a template uses, in order, each once ("ext" included).</summary>
    public static IReadOnlyList<string> Fields(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
            return [];
        return Parse(template, out _)
            .Where(p => p.IsField)
            .SelectMany(p => ReadKey(p.Key!).Alternatives.Select(a => a.Field))
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// What a name made with <paramref name="template"/> has before and after the title, as patterns; null when the
    /// template has no title.
    /// </summary>
    internal static (Regex Before, Regex After)? AroundTitle(string template)
    {
        var parts = Parse(template, out _);
        var title = parts.ToList().FindIndex(IsTitle);
        if (title < 0)
            return null;
        return (Pattern(parts.Take(title)), Pattern(parts.Skip(title + 1)));

        static Regex Pattern(IEnumerable<Part> around) => new(
            "^" + string.Concat(around.Select(p => p.IsField ? FieldPattern(ReadKey(p.Key!)) : Regex.Escape(p.Text))) + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }

    /// <summary>Whether the template itself shortens the title ("%(title).80s").</summary>
    internal static bool ShortensTitle(string template) =>
        Parse(template, out _).Any(p => IsTitle(p) && p.Spec.Contains('.'));

    private static bool IsTitle(Part part) => part.IsField && ReadKey(part.Key!).Alternatives[0].Field is "title" or "fulltitle";

    private static string FieldPattern(FieldKey key)
    {
        if (key.DefaultValue != null || key.Replacement != null)
            return ".*?";
        if (key.Alternatives.Count > 1 || key.Alternatives[0].DateFormat != null)
            return ".+?";
        var value = key.Alternatives[0].Field switch
        {
            "ext" => "[a-z0-9]+",
            "id" or "display_id" => @"[\w-]+",
            "upload_date" or "release_date" => @"\d{8}",
            "resolution" => @"\d+x\d+|audio only",
            "playlist_index" or "playlist_autonumber" or "autonumber" or "video_autonumber" or "playlist_count" or "n_entries" or
                "height" or "width" or "duration" or "view_count" or "like_count" or "timestamp" => @"[\d ]+",
            _ => ".+?"
        };
        return $"(?:{value}|NA)";
    }

    /// <summary>
    /// Why <paramref name="template"/> cannot name files, or null when it can (empty uses the default). A template is a
    /// file name only: no folders, no characters a file name cannot have, fields yt-dlp knows, and %(ext)s.
    /// </summary>
    public static string? Validate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
            return null;
        if (template.Length > MaxTemplateLength)
            return Loc.F("FileNames.TemplateTooLong", MaxTemplateLength);
        if (template.Any(char.IsControl))
            return Loc.T("FileNames.TemplateControlCharacters");
        if (template.IndexOfAny(FolderSeparators) >= 0)
            return Loc.T("FileNames.TemplateHasFolders");
        if (template.Contains("..", StringComparison.Ordinal))
            return Loc.T("FileNames.TemplateHasDotDot");

        var parts = Parse(template, out var error);
        if (error != null)
            return error;

        var bad = parts.Where(p => !p.IsField).SelectMany(p => p.Text).Where(c => NotInFileNames.Contains(c)).Distinct().ToArray();
        if (bad.Length > 0)
            return Loc.F("FileNames.TemplateBadCharacters", string.Join(" ", bad.Select(c => $"'{c}'")));

        foreach (var part in parts.Where(p => p.IsField))
        {
            foreach (var alternative in ReadKey(part.Key!).Alternatives)
            {
                if (alternative.Field.Length == 0)
                    return Loc.T("FileNames.FieldEmpty");
                if (!KnownFields.Contains(alternative.Field))
                    return Loc.F("FileNames.FieldUnknown", alternative.Field);
            }
        }

        return parts.Any(p => p.IsField && ReadKey(p.Key!).Alternatives.Any(a => a.Field == "ext"))
            ? null
            : Loc.T("FileNames.TemplateNeedsExt");
    }

    /// <summary>Why <paramref name="rules"/> cannot be used, or null when they can.</summary>
    public static string? ValidateRules(FileNameRules? rules)
    {
        if (rules == null)
            return null;
        var problem = Validate(rules.Template) ?? FileTypeNames.Validate(rules);
        if (problem != null)
            return problem;
        if (rules.MaxLength is int length && length != 0 && length is < MinMaxLength or > MaxMaxLength)
            return Loc.F("FileNames.MaxLengthRange", MinMaxLength, MaxMaxLength);
        if (string.IsNullOrEmpty(rules.ReplaceCharacters))
            return null;
        if (rules.ReplaceCharacters.EnumerateRunes().Count() > MaxReplaceCharacters)
            return Loc.F("FileNames.ReplaceTooMany", MaxReplaceCharacters);
        if (rules.ReplaceCharacters.Any(char.IsControl))
            return Loc.T("FileNames.ReplaceControlCharacters");
        var with = rules.ReplaceWith ?? string.Empty;
        return with.Length > MaxReplaceWithLength || with.IndexOfAny(NotInReplacement) >= 0 || with.Any(char.IsControl)
            ? Loc.F("FileNames.ReplaceWithNotAllowed", MaxReplaceWithLength)
            : null;
    }

    /// <summary>
    /// The rules a download uses: the channel's or playlist's when it sets any, else the profile's, else Settings'.
    /// The level that is used decides everything: its template and its options together.
    /// </summary>
    public static (FileNameRules Rules, FileNameSource Source) Resolve(FileNameRules? subscription, FileNameRules? profile, FileNameRules? settings)
    {
        if (subscription is { HasAny: true })
            return (subscription, FileNameSource.Subscription);
        if (profile is { HasAny: true })
            return (profile, FileNameSource.Profile);
        return (settings ?? new FileNameRules(), FileNameSource.Settings);
    }

    /// <summary>A sample file name for the editors, with the options applied as yt-dlp would.</summary>
    public static string Preview(FileNameRules? rules, string? extension = "mp4")
    {
        var ext = string.IsNullOrWhiteSpace(extension) || string.Equals(extension, "best", StringComparison.OrdinalIgnoreCase)
            ? "mp4"
            : extension.Trim().TrimStart('.');
        return Render(rules ?? new FileNameRules(), field => SampleValues.GetValueOrDefault(field), ext);
    }

    /// <summary>
    /// The name yt-dlp will most likely give the file of <paramref name="video"/>, for tracking its unfinished file.
    /// The saved path always comes from yt-dlp itself once the download ends.
    /// </summary>
    public static string PredictFileName(FileNameRules? rules, VideoData video, string extension, PlaylistPlace? playlist = null)
    {
        ArgumentNullException.ThrowIfNull(video);
        string? Lookup(string field) => field switch
        {
            "id" or "display_id" => video.ID,
            "title" or "fulltitle" => video.Title,
            "alt_title" => video.AltTitle,
            "uploader" => video.Uploader,
            "uploader_id" => video.UploaderID,
            "channel" => video.Channel,
            "channel_id" => video.ChannelID,
            "upload_date" => video.UploadDate?.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            "release_date" => video.ReleaseDate?.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            "timestamp" => video.Timestamp is { } at ? new DateTimeOffset(at).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) : null,
            "duration" => video.Duration?.ToString(CultureInfo.InvariantCulture),
            "extractor" => video.Extractor,
            "extractor_key" => video.ExtractorKey,
            "series" => video.Series,
            "season" => video.Season,
            "episode" => video.Episode,
            "track" => video.Track,
            "artist" => video.Artist,
            "album" => video.Album,
            "playlist_index" => playlist?.Index.ToString(CultureInfo.InvariantCulture),
            "playlist" or "playlist_title" => playlist?.PlaylistName,
            _ => null
        };
        return Render(rules ?? new FileNameRules(), Lookup, string.IsNullOrWhiteSpace(extension) ? "mp4" : extension.TrimStart('.'));
    }

    /// <summary>
    /// Sets the yt-dlp options for <paramref name="rules"/>: the output template in <paramref name="folder"/> and the
    /// options for characters and length. A saved template or value that is not allowed (any more) is left out with
    /// a warning, and the default is used instead. Returns the template that is used.
    /// </summary>
    public static string Apply(OptionSet options, FileNameRules rules, string folder, ILoggerService logger, PlaylistPlace? playlist = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(rules);

        var template = rules.EffectiveTemplate;
        var problem = Validate(template);
        if (problem != null)
        {
            logger.LogWarning("File-name template {Template} is not used: {Problem}", template, problem);
            template = Default;
        }

        options.Output = Path.Combine(folder, template);

        if (rules.RestrictToAscii)
            options.RestrictFilenames = true;
        if (rules.WindowsSafe)
            options.WindowsFilenames = true;
        if (rules.MaxLength is int length && length != 0)
        {
            if (length is >= MinMaxLength and <= MaxMaxLength)
                options.TrimFilenames = length;
            else
                logger.LogWarning("File-name length limit {Length} is not used: it must be between {Min} and {Max}", length, MinMaxLength, MaxMaxLength);
        }

        var allTemplates = FileTypeNames.Validate(rules) == null && rules.NormalizedTemplates() is { } types
            ? string.Join(" ", types.Values.Prepend(template)) : template;
        ApplyReplacement(options, rules, allTemplates, logger);
        ApplyPlaylistFields(options, allTemplates, playlist, logger);
        return template;
    }

    /// <summary>
    /// "Replace characters": one --replace-in-metadata for the text fields the template uses. Each character is
    /// written as \uXXXX in the regular expression, so no character the user lists can change the command line.
    /// </summary>
    private static void ApplyReplacement(OptionSet options, FileNameRules rules, string template, ILoggerService logger)
    {
        if (string.IsNullOrEmpty(rules.ReplaceCharacters))
            return;
        var problem = ValidateRules(new FileNameRules { ReplaceCharacters = rules.ReplaceCharacters, ReplaceWith = rules.ReplaceWith });
        if (problem != null)
        {
            logger.LogWarning("Characters to replace in file names are not used: {Problem}", problem);
            return;
        }

        var fields = Fields(template).Where(TextFields.Contains).ToList();
        if (fields.Count == 0)
        {
            logger.LogDebug("Characters to replace are not used: the template {Template} has no text fields", template);
            return;
        }

        options.AddCustomOption(ReplaceOption(fields, rules.ReplaceCharacters), rules.ReplaceWith ?? string.Empty);
    }

    /// <summary>
    /// --replace-in-metadata with the first two of its three values: YoutubeDLSharp passes one value per option, so these
    /// sit in the option's text. Neither can hold a quote (field names of our own, and an expression of \uXXXX only).
    /// </summary>
    internal static string ReplaceOption(IEnumerable<string> fields, string characters) =>
        $"--replace-in-metadata \"{string.Join(",", fields)}\" \"{CharacterClass(characters)}\"";

    /// <summary>A Python regular expression that matches any of <paramref name="characters"/>.</summary>
    internal static string CharacterClass(string characters)
    {
        var builder = new StringBuilder("[");
        foreach (var rune in characters.EnumerateRunes().Distinct())
        {
            builder.Append(rune.Value <= 0xFFFF
                ? string.Create(CultureInfo.InvariantCulture, $"\\u{rune.Value:x4}")
                : string.Create(CultureInfo.InvariantCulture, $"\\U{rune.Value:x8}"));
        }

        return builder.Append(']').ToString();
    }

    /// <summary>
    /// The playlist fields: a video is downloaded from its own address, where yt-dlp has no playlist, so its place
    /// in the library's playlist is given to yt-dlp (--parse-metadata). A name yt-dlp could misread is left out.
    /// </summary>
    private static void ApplyPlaylistFields(OptionSet options, string template, PlaylistPlace? playlist, ILoggerService logger)
    {
        var fields = Fields(template);
        var wantsIndex = fields.Contains("playlist_index");
        var wantsName = fields.Contains("playlist") || fields.Contains("playlist_title");
        if (!wantsIndex && !wantsName)
            return;
        if (playlist == null)
        {
            logger.LogDebug("The file-name template uses playlist fields, but the video is in no playlist of the library: yt-dlp fills them");
            return;
        }

        if (wantsIndex)
            options.AddCustomOption("--parse-metadata", $"{playlist.Index.ToString(CultureInfo.InvariantCulture)}:%(playlist_index)s");

        if (wantsName)
        {
            var name = playlist.PlaylistName;
            if (name.Length == 0 || name.IndexOfAny(['"', '\\', ')', ':', '%', '|', '&']) >= 0 || name.Any(char.IsControl))
            {
                logger.LogInformation("Playlist name {Playlist} is not given to yt-dlp for the file name: it has characters yt-dlp would misread", name);
                return;
            }

            // "%(playlist_title|Name)s" is a template whose value is the name (a bare word would be read as a field)
            options.AddCustomOption("--parse-metadata", $"%(playlist_title|{name})s:%(playlist_title)s");
            options.AddCustomOption("--parse-metadata", $"%(playlist|{name})s:%(playlist)s");
        }

        logger.LogDebug("Playlist fields for the file name: Playlist={Playlist}, Index={Index}", playlist.PlaylistName, playlist.Index);
    }

    /// <summary>The file name for <paramref name="rules"/> with each field's value from <paramref name="lookup"/>.</summary>
    internal static string Render(FileNameRules rules, Func<string, string?> lookup, string extension)
    {
        var template = rules.EffectiveTemplate;
        if (Validate(template) != null)
            template = Default;

        var replace = string.IsNullOrEmpty(rules.ReplaceCharacters) || ValidateRules(new FileNameRules
        {
            ReplaceCharacters = rules.ReplaceCharacters,
            ReplaceWith = rules.ReplaceWith
        }) != null
            ? null
            : rules.ReplaceCharacters.EnumerateRunes().ToHashSet();

        var name = new StringBuilder();
        foreach (var part in Parse(template, out _))
        {
            if (!part.IsField)
            {
                name.Append(part.Text);
                continue;
            }

            var key = ReadKey(part.Key!);
            if (key.Alternatives.Count == 1 && key.Alternatives[0].Field == "ext")
            {
                name.Append(extension);
                continue;
            }

            var value = Evaluate(key, part.Spec, field => field == "ext" ? extension : lookup(field));
            if (replace != null && key.Alternatives.Any(a => TextFields.Contains(a.Field)))
                value = ReplaceCharacters(value, replace, rules.ReplaceWith ?? string.Empty);
            name.Append(Sanitize(value, rules.RestrictToAscii));
        }

        var result = name.ToString();
        if (rules.WindowsSafe)
            result = WindowsTrailingRegex().Replace(result, "#");
        if (rules.MaxLength is int length and >= MinMaxLength and <= MaxMaxLength)
            result = Trim(result, length);
        return result;
    }

    private static FieldKey ReadKey(string key)
    {
        string? defaultValue = null;
        string? replacement = null;
        var head = key;
        var pipe = head.IndexOf('|');
        if (pipe >= 0)
        {
            defaultValue = head[(pipe + 1)..];
            head = head[..pipe];
        }

        var amp = head.IndexOf('&');
        if (amp >= 0)
        {
            replacement = head[(amp + 1)..];
            head = head[..amp];
        }

        var alternatives = head.Split(',').Select(alternative =>
        {
            var greater = alternative.IndexOf('>');
            var name = (greater >= 0 ? alternative[..greater] : alternative).Trim();
            var match = FieldNameRegex().Match(name);
            return new Alternative(match.Success ? match.Value : name, greater >= 0 ? alternative[(greater + 1)..] : null);
        }).ToList();
        return new FieldKey(alternatives, replacement, defaultValue);
    }

    private static string Evaluate(FieldKey key, string spec, Func<string, string?> lookup)
    {
        string? value = null;
        foreach (var alternative in key.Alternatives)
        {
            value = lookup(alternative.Field);
            if (value == null)
                continue;
            if (alternative.DateFormat != null)
                value = FormatDate(value, alternative.DateFormat);
            break;
        }

        if (value != null && key.Replacement != null)
            value = key.Replacement;
        value ??= key.DefaultValue ?? "NA";
        return FormatValue(value, spec);
    }

    private static string FormatValue(string value, string spec)
    {
        var match = SpecPartsRegex().Match(spec);
        if (!match.Success)
            return value;
        var flags = match.Groups["flags"].Value;
        var width = int.TryParse(match.Groups["width"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var w) ? Math.Min(w, 50) : 0;
        var conversion = match.Groups["conversion"].Value[0];

        if (conversion is 'd' or 'i' && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            var digits = ((long)Math.Truncate(number)).ToString(CultureInfo.InvariantCulture);
            return flags.Contains('0') && !flags.Contains('-') ? PadNumber(digits, width) : Pad(digits, width, flags.Contains('-'));
        }

        if (conversion == 's' && int.TryParse(match.Groups["precision"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var precision))
            value = new string(value.EnumerateRunes().Take(precision).SelectMany(r => r.ToString()).ToArray());
        return Pad(value, width, flags.Contains('-'));
    }

    private static string PadNumber(string digits, int width)
    {
        var negative = digits.StartsWith('-');
        var body = negative ? digits[1..] : digits;
        var padded = body.PadLeft(Math.Max(0, width - (negative ? 1 : 0)), '0');
        return negative ? "-" + padded : padded;
    }

    private static string Pad(string value, int width, bool left) =>
        value.Length >= width ? value : left ? value.PadRight(width) : value.PadLeft(width);

    /// <summary>A date such as 20261210 or a Unix time, written with a strftime format such as %Y-%m-%d.</summary>
    private static string FormatDate(string value, string format)
    {
        DateTime at;
        if (value.Length == 8 && DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            at = day;
        else if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and < 253402300799)
            at = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
        else
            return value;

        var text = new StringBuilder();
        for (var i = 0; i < format.Length; i++)
        {
            if (format[i] != '%' || i + 1 >= format.Length)
            {
                text.Append(format[i]);
                continue;
            }

            i++;
            text.Append(format[i] switch
            {
                'Y' => at.ToString("yyyy", CultureInfo.InvariantCulture),
                'y' => at.ToString("yy", CultureInfo.InvariantCulture),
                'm' => at.ToString("MM", CultureInfo.InvariantCulture),
                'd' => at.ToString("dd", CultureInfo.InvariantCulture),
                'H' => at.ToString("HH", CultureInfo.InvariantCulture),
                'M' => at.ToString("mm", CultureInfo.InvariantCulture),
                'S' => at.ToString("ss", CultureInfo.InvariantCulture),
                'B' => at.ToString("MMMM", CultureInfo.InvariantCulture),
                'b' => at.ToString("MMM", CultureInfo.InvariantCulture),
                'j' => at.DayOfYear.ToString("000", CultureInfo.InvariantCulture),
                '%' => "%",
                var other => "%" + other
            });
        }

        return text.ToString();
    }

    private static string ReplaceCharacters(string value, HashSet<Rune> characters, string with)
    {
        var text = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
        {
            if (characters.Contains(rune))
                text.Append(with);
            else
                text.Append(rune.ToString());
        }

        return text.ToString();
    }

    /// <summary>A field's value as yt-dlp cleans it for a file name (sanitize_filename), with or without --restrict-filenames.</summary>
    internal static string Sanitize(string value, bool restricted)
    {
        var text = new StringBuilder(value.Length);
        foreach (var rune in value.EnumerateRunes())
        {
            if (!rune.IsBmp)
            {
                // Emoji and other characters outside the basic plane
                text.Append(restricted ? "_" : rune.ToString());
                continue;
            }

            var c = (char)rune.Value;
            if (restricted && c > 127 && Unaccent(c) is { } plain)
                text.Append(plain);
            else if (!restricted && c == '\n')
                text.Append(' ');
            else if (!restricted && "\"*:<>?|/\\".Contains(c))
                text.Append(c switch { '/' => '⧸', '\\' => '⧹', _ => (char)(c + 0xFEE0) });
            else if (c == '?' || c < 32 || c == 127)
                continue;
            else if (c == '"')
                text.Append(restricted ? string.Empty : "'");
            else if (c == ':')
                text.Append(restricted ? "_-" : " -");
            else if ("\\/|*<>".Contains(c))
                text.Append('_');
            else if (restricted && ("!&'()[]{}$;`^,#".Contains(c) || char.IsWhiteSpace(c) || c > 127))
                text.Append(CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format
                    or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
                    ? string.Empty
                    : "_");
            else
                text.Append(c);
        }

        var result = text.ToString();
        if (restricted)
        {
            while (result.Contains("__", StringComparison.Ordinal))
                result = result.Replace("__", "_", StringComparison.Ordinal);
            result = result.Trim('_');
            if (result.StartsWith("-_", StringComparison.Ordinal))
                result = result[2..];
        }

        if (result.StartsWith('-'))
            result = "_" + result[1..];
        result = result.TrimStart('.');
        return result.Length == 0 ? "_" : result;
    }

    /// <summary>A letter with an accent as its plain ASCII letter (é → e), or null when it has none.</summary>
    private static string? Unaccent(char c)
    {
        var plain = new string(c.ToString().Normalize(NormalizationForm.FormD)
            .Where(d => CharUnicodeInfo.GetUnicodeCategory(d) != UnicodeCategory.NonSpacingMark).ToArray());
        return plain.Length > 0 && plain.All(p => p <= 127) ? plain : null;
    }

    /// <summary>The name cut to <paramref name="length"/> characters before its extension, as --trim-filenames does.</summary>
    private static string Trim(string name, int length)
    {
        var dot = name.LastIndexOf('.');
        var stem = dot > 0 ? name[..dot] : name;
        var extension = dot > 0 ? name[dot..] : string.Empty;
        var runes = stem.EnumerateRunes().ToList();
        return runes.Count <= length ? name : string.Concat(runes.Take(length).Select(r => r.ToString())) + extension;
    }
}
