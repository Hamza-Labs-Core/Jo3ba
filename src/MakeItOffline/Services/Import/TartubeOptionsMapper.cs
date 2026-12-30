using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Tartube's download options (options.OptionsManager) as a download profile. Only what differs from Tartube's own
/// defaults is taken over; the rest follows Jo3ba's settings. An option a profile has no place for, or whose value
/// cannot be used, is left out and named, never the whole set.
/// </summary>
internal static class TartubeOptionsMapper
{
    /// <summary>Tartube's codes of formats with a picture only (formats.py, VIDEO_OPTION_TYPE_DICT).</summary>
    private static readonly HashSet<string> VideoOnly =
    [
        "160", "133", "134", "135", "136", "298", "137", "299", "264", "138", "266", "242", "243", "244", "247", "302",
        "248", "303", "271", "308", "313", "315", "272"
    ];

    /// <summary>Those with sound only.</summary>
    private static readonly HashSet<string> AudioOnly =
    [
        "m4a", "139", "140", "256", "141", "258", "325", "327", "328", "380", "600", "249", "250", "251", "171", "172",
        "338", "599", "774"
    ];

    /// <summary>Tartube's file names by number (formats.py, FILE_OUTPUT_CONVERT_DICT); 0 is the user's own.</summary>
    private static readonly string[] FileNames =
    [
        "", "%(id)s.%(ext)s", DefaultFileName, "%(title)s-%(id)s.%(ext)s", "%(title)s-%(height)sp.%(ext)s",
        "%(title)s-%(id)s-%(height)sp.%(ext)s", "%(playlist_index)s-%(title)s.%(ext)s",
        "%(playlist_index)s-%(title)s-%(id)s.%(ext)s", "%(playlist_index)s-%(title)s-%(height)sp.%(ext)s",
        "%(playlist_index)s-%(title)s-%(id)s-%(height)sp.%(ext)s"
    ];

    private const string DefaultFileName = "%(title)s.%(ext)s";

    /// <summary>The bit rates yt-dlp's audio qualities 0 (best) to 9 come to with MP3, as the profile editor offers them.</summary>
    private static readonly string[] AudioRates = ["320", "192", "192", "192", "192", "128", "128", "128", "128", "128"];

    /// <summary>Options without a field in a profile that yt-dlp takes among the extra arguments.</summary>
    private static readonly (string Name, string Flag)[] Arguments =
    [
        ("geo_bypass", "--geo-bypass"), ("no_geo_bypass", "--no-geo-bypass"), ("geo_bypass_country", "--geo-bypass-country"),
        ("geo_bypass_ip_block", "--geo-bypass-ip-block"), ("abort_on_unavailable_fragment", "--abort-on-unavailable-fragment"),
        ("hls_prefer_ffmpeg", "--hls-prefer-ffmpeg"), ("prefer_insecure", "--prefer-insecure"), ("user_agent", "--user-agent"),
        ("referer", "--referer"), ("min_sleep_interval", "--sleep-interval"), ("max_sleep_interval", "--max-sleep-interval"),
        ("sleep_requests", "--sleep-requests"), ("sleep_subtitles", "--sleep-subtitles"), ("yt_skip_dash", "--youtube-skip-dash-manifest"),
        ("audio_multistreams", "--audio-multistreams"), ("check_formats", "--check-formats"), ("no_allow_dynamic_mpd", "--no-allow-dynamic-mpd")
    ];

    /// <summary>Options that Settings or a download rule have in Jo3ba, for every download.</summary>
    private static readonly string[] Elsewhere =
    [
        "live_from_start", "wait_for_video_min", "min_filesize", "max_filesize", "date", "date_before", "date_after", "min_views",
        "max_views", "match_filter", "age_limit", "match_title_list", "reject_title_list", "external_downloader",
        "external_arg_string", "nomtime", "no_overwrites", "force_overwrites", "write_link", "write_url_link",
        "write_webloc_link", "write_desktop_link", "check_fetch_comments", "dl_fetch_comments", "output_format_list",
        "output_path_list", "downloader_config", "direct_url_flag"
    ];

    /// <summary>The profile, not yet saved, and Tartube's names of the options it does without.</summary>
    public static (DownloadProfile Profile, IReadOnlyList<string> LeftOut) Map(TartubeOptions source, string name)
    {
        var values = new Values(source.Values ?? []);
        var leftOut = new List<string>(source.LeftOut ?? []);
        var profile = new DownloadProfile
        {
            Name = Cut(name, ProfileValidator.MaxNameLength),
            Description = string.IsNullOrWhiteSpace(source.Description) ? null : Cut(source.Description.Trim(), 500)
        };

        if (values.On("direct_cmd_flag"))
        {
            // Tartube gives yt-dlp these and nothing else of the set
            Keep("extra_cmd_string", values.Text("extra_cmd_string"), ArgumentsProblem, v => profile.CustomArguments = v);
            profile.OnlyCustomArguments = profile.CustomArguments != null;
            return (profile, leftOut);
        }

        MapFormat();
        MapSubtitles();
        MapFileNames();
        MapPlaylist();

        profile.EmbedThumbnail = values.On("embed_thumbnail");
        profile.EmbedMetadata = values.On("add_metadata") || values.On("embed_metadata");
        profile.SplitChapters = values.On("split_chapters");
        profile.KeepVideo = values.On("keep_video");
        Keep("remux_video", values.Text("remux_video"), ProfileValidator.ValidateRemuxVideo, v => profile.RemuxVideo = v);
        Keep("recode_video", values.Text("recode_video"), ProfileValidator.ValidateRecodeVideo, v => profile.RecodeVideo = v);
        Keep("convert_thumbnails", values.Text("convert_thumbnails"), ProfileValidator.ValidateConvertThumbnails, v => profile.ConvertThumbnails = v);
        Keep("fixup_policy", values.Text("fixup_policy"), ProfileValidator.ValidateFixupPolicy, v => profile.FixupPolicy = v);
        // Without a name in front Tartube gives them to every program yt-dlp starts, which a profile cannot
        Keep("pp_args", values.Text("pp_args"), PostProcessorProblem, v => profile.PostProcessorArguments = v);

        KeepNumber("socket_timeout", null, v => NetworkArguments.DescribeLimits(v, null, null), v => profile.SocketTimeoutSeconds = v);
        KeepNumber("retries", 10, v => NetworkArguments.DescribeLimits(null, v, null), v => profile.Retries = v);
        KeepNumber("extractor_retries", 3, v => NetworkArguments.DescribeLimits(null, null, v), v => profile.ExtractorRetries = v);
        Keep("source_address", values.Text("source_address"), NetworkArguments.DescribeSourceAddressProblem, v => profile.SourceAddress = v);
        if (values.On("force_ipv4"))
            profile.IpVersion = IpVersion.IPv4;
        else if (values.On("force_ipv6"))
            profile.IpVersion = IpVersion.IPv6;

        KeepNumber("concurrent_fragments", 1, ProfileValidator.ValidateConcurrentFragments, v => profile.ConcurrentFragments = v);
        KeepNumber("throttled_rate", 0, v => ProfileAdvancedOptions.DescribeProblem(Written(v), null), v => profile.ThrottledRate = Written(v));
        KeepNumber("skip_playlist_after_errors", 0, v => ProfileAdvancedOptions.DescribeProblem(null, v), v => profile.SkipPlaylistAfterErrors = v);
        profile.BreakOnExisting = values.On("break_on_existing");
        profile.BreakOnReject = values.On("break_on_reject");
        profile.WritePlaylistMetafiles = values.On("write_playlist_metafiles");
        profile.VideoMultistreams = values.On("video_multistreams");
        profile.PreferFreeFormats = values.On("prefer_free_formats");
        profile.AllowUnplayableFormats = values.On("allow_unplayable_formats");
        profile.KeepFullInfoJson = values.On("no_clean_info_json");
        profile.HlsSplitDiscontinuity = values.On("hls_split_discontinuity");
        profile.ForceWriteArchive = values.On("force_write_archive");
        Keep("extractor_args_list", Joined(values.List("extractor_args_list"), "\n"), ProfileValidator.ValidateExtractorArguments,
            v => profile.ExtractorArguments = v);

        profile.ThumbnailPlacement = Placement("thumbnail", keptByDefault: true);
        profile.DescriptionPlacement = Placement("description", keptByDefault: false);
        profile.InfoJsonPlacement = Placement("info", keptByDefault: false);

        MapArguments();
        leftOut.AddRange(Elsewhere.Where(values.IsSet));
        return (profile, leftOut);

        void Keep(string option, string? value, Func<string?, string?> problem, Action<string> set)
        {
            if (value == null)
                return;
            if (problem(value) == null)
                set(value);
            else
                leftOut.Add(option);
        }

        void KeepNumber(string option, int? byDefault, Func<int?, string?> problem, Action<int> set)
        {
            if (!values.IsSet(option) || (values.Number(option) is { } same && same == byDefault))
                return;
            if (values.Number(option) is { } value && problem(value) == null)
                set(value);
            else
                leftOut.Add(option);
        }

        void MapFormat()
        {
            var formats = values.List("video_format_list");
            // As Tartube does: a resolution anywhere in the list decides alone
            var resolution = formats.Where(f => f.Contains('p')).Select(f => f.TrimEnd('p')).FirstOrDefault(DownloadFormats.VideoQualities.Contains);
            if (resolution != null)
                profile.VideoQuality = resolution;
            else if (formats.Count > 0)
            {
                var mode = values.Text("video_format_mode");
                if (mode == "all")
                    leftOut.Add("video_format_mode");
                else
                    Keep("video_format_list", FormatString(formats, mode), ProfileValidator.ValidateFormatString, v => profile.FormatString = v);
            }

            var container = values.Text("merge_output_format")?.ToLowerInvariant();
            if (container != null && DownloadFormats.Containers.Contains(container))
                profile.Format = container;
            else if (container != null)
                leftOut.Add("merge_output_format");

            if (!values.On("extract_audio"))
                return;
            profile.AudioOnly = true;
            var format = values.Text("audio_format")?.ToLowerInvariant() ?? "best";
            if (!DownloadFormats.AudioFormats.Contains(format))
            {
                leftOut.Add("audio_format");
                format = "best";
            }

            profile.AudioFormat = format;
            if (format != "best")
                profile.AudioQuality = AudioRate(values.Text("audio_quality") ?? "5");
        }

        string? AudioRate(string quality)
        {
            if (int.TryParse(quality.TrimEnd('k', 'K'), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 0 and <= 1000)
                return number < AudioRates.Length ? AudioRates[number] : Written(number);
            leftOut.Add("audio_quality");
            return null;
        }

        void MapSubtitles()
        {
            var (own, automatic, all) = (values.On("write_subs"), values.On("write_auto_subs"), values.On("write_all_subs"));
            if (!own && !automatic && !all)
                return;
            profile.SubtitleMode = ProfileSubtitleMode.Custom;
            profile.DownloadAllSubtitles = all;
            profile.IncludeAutoGeneratedSubtitles = automatic;
            profile.SubtitleLanguages = Joined(values.List("subs_lang_list"), ",") ?? "en";
            profile.EmbedSubtitles = values.On("embed_subs");
            Keep("subs_format", values.Text("subs_format"), SubtitleArgs.DescribeFormatListProblem, v => profile.SubtitleFormatList = v);
        }

        void MapFileNames()
        {
            var number = values.Number("output_format") ?? 2;
            var template = number == 0 ? values.Text("output_template") : FileNames.ElementAtOrDefault(number);
            if (template != DefaultFileName)
                Keep("output_template", template, FileNameTemplate.Validate, v => profile.OutputTemplate = v);
            profile.RestrictFileNames = values.On("restrict_filenames");
            // On by default in Tartube on Windows, where names are always made that way
            profile.WindowsFileNames = values.On("windows_filenames") && !OperatingSystem.IsWindows();
            KeepNumber("trim_filenames", 0, v => FileNameTemplate.ValidateRules(new FileNameRules { MaxLength = v }), v => profile.MaxFileNameLength = v);
        }

        void MapPlaylist()
        {
            var start = values.Number("playlist_start") is > 1 and var first ? first : (int?)null;
            var end = values.Number("playlist_end") is > 0 and var last ? last : (int?)null;
            if (PlaylistRange.Validate(start, end, null) == null)
                (profile.PlaylistStart, profile.PlaylistEnd) = (start, end);
            else
                leftOut.Add("playlist_end");
            Keep("playlist_items", values.Text("playlist_items"), v => PlaylistRange.Validate(profile.PlaylistStart, profile.PlaylistEnd, null, v),
                v => profile.PlaylistItems = PlaylistRange.NormalizeItems(v));
            KeepNumber("max_downloads", 0, v => PlaylistRange.Validate(null, null, v), v => profile.MaxNewDownloads = v);
            profile.PlaylistOrder = values.On("playlist_random") ? PlaylistOrder.Random
                : values.On("playlist_reverse") ? PlaylistOrder.Reverse : PlaylistOrder.Normal;
        }

        CompanionPlacement? Placement(string file, bool keptByDefault)
        {
            var kept = values.Has($"keep_{file}") ? values.On($"keep_{file}") : keptByDefault;
            if (kept && values.On($"move_{file}"))
                return CompanionPlacement.SubFolder;
            return kept == keptByDefault ? null : kept ? CompanionPlacement.NextToVideo : CompanionPlacement.DeleteAfterDownload;
        }

        void MapArguments()
        {
            var arguments = new List<string>();
            foreach (var (option, flag) in Arguments.Where(a => values.IsSet(a.Name)))
                Add(option, values.On(option) ? flag : $"{flag} {ProfileValidator.Quoted(values.Text(option)!)}");
            if (values.Text("extra_cmd_string") is { } extra)
                Add("extra_cmd_string", extra.ReplaceLineEndings(" "));
            profile.CustomArguments = arguments.Count == 0 ? null : string.Join(' ', arguments);

            void Add(string option, string written)
            {
                if (ArgumentsProblem(string.Join(' ', arguments.Append(written))) == null)
                    arguments.Add(written);
                else
                    leftOut.Add(option);
            }
        }
    }

    /// <summary>The list as Tartube hands it to yt-dlp (OptionsParser.build_video_format).</summary>
    private static string FormatString(IReadOnlyList<string> formats, string? mode)
    {
        if (mode == "multiple")
            return string.Join(',', formats);
        return mode is null or "combine" && formats.All(f => VideoOnly.Contains(f) || AudioOnly.Contains(f)) &&
               formats.Any(VideoOnly.Contains) && formats.Any(AudioOnly.Contains)
            ? $"({string.Join('/', formats.Where(VideoOnly.Contains))})+({string.Join('/', formats.Where(AudioOnly.Contains))})"
            : string.Join('/', formats);
    }

    private static string? ArgumentsProblem(string? arguments) =>
        ProfileValidator.ValidateCustomArguments(arguments) ?? ProfileValidator.ValidateImportedValues(arguments);

    private static string? PostProcessorProblem(string? arguments) => ProfileValidator.ValidatePostProcessorArguments(arguments)
        ?? (ProfileValidator.NamesAFilePlace(arguments) || ProfileValidator.RefusedPostProcessorArguments(arguments).Count > 0 ? "refused" : null);

    private static string? Joined(IReadOnlyList<string> items, string separator) => items.Count == 0 ? null : string.Join(separator, items);

    private static string Written(int? number) => (number ?? 0).ToString(CultureInfo.InvariantCulture);

    private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;

    /// <summary>Tartube's options_dict: each value has the kind Tartube gives it, or counts as not set.</summary>
    private sealed class Values(Dictionary<string, JsonElement> values)
    {
        public bool Has(string name) => values.ContainsKey(name);

        public bool On(string name) => values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.True;

        /// <summary>Whether it is on, or has a text, items or a number other than 0.</summary>
        public bool IsSet(string name) => On(name) || List(name).Count > 0 || (Text(name) is { } text && text != "0");

        /// <summary>The text or the number as written, trimmed; null when there is none.</summary>
        public string? Text(string name) => values.TryGetValue(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String when !string.IsNullOrWhiteSpace(value.GetString()) => value.GetString()!.Trim(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            }
            : null;

        /// <summary>A whole number, also one Tartube keeps as text.</summary>
        public int? Number(string name) =>
            double.TryParse(Text(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && Math.Abs(number) < int.MaxValue ? (int)number : null;

        public IReadOnlyList<string> List(string name) => values.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!.Trim()).Where(i => i.Length > 0).ToList()
            : [];
    }
}
