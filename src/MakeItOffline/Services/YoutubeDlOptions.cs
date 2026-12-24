using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Puts yt-dlp options in youtube-dl's words (DL24, Tartube's filter of yt-dlp's own options): what youtube-dl calls
/// something else is renamed, and what it does not have is left out and named, because it stops at an unknown option.
/// </summary>
internal sealed partial class YoutubeDlOptions : IDisposable
{
    /// <summary>youtube-dl's options that take a value (2021.12.17, the last release; its nightly builds have them all).</summary>
    private static readonly HashSet<string> WithValue = new(StringComparer.Ordinal)
    {
        "--default-search", "--config-location", "--proxy", "--socket-timeout", "--source-address", "--geo-verification-proxy",
        "--cn-verification-proxy", "--geo-bypass-country", "--geo-bypass-ip-block", "--playlist-start", "--playlist-end",
        "--playlist-items", "--match-title", "--reject-title", "--max-downloads", "--min-filesize", "--max-filesize", "--date",
        "--datebefore", "--dateafter", "--min-views", "--max-views", "--match-filter", "--age-limit", "--download-archive",
        "-u", "--username", "-p", "--password", "-2", "--twofactor", "--video-password", "--ap-mso", "--ap-username",
        "--ap-password", "-f", "--format", "--merge-output-format", "--sub-format", "--sub-lang", "-r", "--limit-rate",
        "--rate-limit", "-R", "--retries", "--fragment-retries", "--buffer-size", "--http-chunk-size", "--external-downloader",
        "--external-downloader-args", "--encoding", "--user-agent", "--referer", "--add-header", "--sleep-interval",
        "--min-sleep-interval", "--max-sleep-interval", "-a", "--batch-file", "-o", "--output", "--output-na-placeholder",
        "--autonumber-size", "--autonumber-start", "--load-info-json", "--load-info", "--cookies", "--cache-dir", "--audio-format",
        "--audio-quality", "--recode-video", "--postprocessor-args", "--metadata-from-title", "--fixup", "--ffmpeg-location",
        "--exec", "--convert-subs", "--convert-subtitles"
    };

    /// <summary>youtube-dl's switches.</summary>
    private static readonly HashSet<string> Switches = new(StringComparer.Ordinal)
    {
        "-i", "--ignore-errors", "--abort-on-error", "--dump-user-agent", "--list-extractors", "--extractor-descriptions",
        "--force-generic-extractor", "--ignore-config", "--flat-playlist", "--mark-watched", "--no-mark-watched", "--no-color",
        "-4", "--force-ipv4", "-6", "--force-ipv6", "--geo-bypass", "--no-geo-bypass", "--no-playlist", "--yes-playlist",
        "--include-ads", "-n", "--netrc", "--ap-list-mso", "--all-formats", "--prefer-free-formats", "-F", "--list-formats",
        "--youtube-skip-dash-manifest", "--write-sub", "--write-auto-sub", "--write-automatic-sub", "--all-subs", "--list-subs",
        "--skip-unavailable-fragments", "--abort-on-unavailable-fragment", "--keep-fragments", "--no-resize-buffer",
        "--playlist-reverse", "--playlist-random", "--xattr-set-filesize", "--hls-prefer-native", "--hls-prefer-ffmpeg",
        "--hls-use-mpegts", "--no-check-certificate", "--prefer-insecure", "--bidi-workaround", "-q", "--quiet", "--no-warnings",
        "-s", "--simulate", "--skip-download", "-g", "--get-url", "-e", "--get-title", "--get-id", "--get-thumbnail",
        "--get-description", "--get-duration", "--get-filename", "--get-format", "-j", "--dump-json", "-J", "--dump-single-json",
        "--print-json", "--newline", "--no-progress", "--console-title", "-v", "--verbose", "--dump-pages", "--write-pages",
        "--print-traffic", "--no-call-home", "--id", "--restrict-filenames", "-w", "--no-overwrites", "-c", "--continue",
        "--no-continue", "--no-part", "--no-mtime", "--write-description", "--write-info-json", "--write-annotations",
        "--no-cache-dir", "--rm-cache-dir", "--write-thumbnail", "--write-all-thumbnails", "--list-thumbnails", "-x",
        "--extract-audio", "-k", "--keep-video", "--no-post-overwrites", "--embed-subs", "--embed-thumbnail", "--add-metadata",
        "--xattrs", "--prefer-avconv", "--prefer-ffmpeg"
    };

    /// <summary>The only values youtube-dl takes for some options: it stops at another one, or makes a wrong file name of it.</summary>
    private static readonly Dictionary<string, string[]> Values = new(StringComparer.Ordinal)
    {
        ["--recode-video"] = ["mp4", "flv", "webm", "ogg", "mkv", "avi"],
        ["--merge-output-format"] = ["mkv", "mp4", "ogg", "webm", "flv"],
        ["--audio-format"] = ["best", "aac", "flac", "mp3", "m4a", "opus", "vorbis", "wav"],
        ["--convert-subs"] = ["srt", "vtt", "ass", "lrc"],
        ["--convert-subtitles"] = ["srt", "vtt", "ass", "lrc"],
        ["--fixup"] = ["never", "warn", "detect_or_warn"]
    };

    /// <summary>What yt-dlp calls something else.</summary>
    private static readonly Dictionary<string, string> Renamed = new(StringComparer.Ordinal)
    {
        ["--write-subs"] = "--write-sub",
        ["--write-auto-subs"] = "--write-auto-sub",
        ["--write-automatic-subs"] = "--write-auto-sub",
        ["--sub-langs"] = "--sub-lang",
        ["-I"] = "--playlist-items",
        ["--srt-langs"] = "--sub-lang",
        ["--config-locations"] = "--config-location",
        ["--match-filters"] = "--match-filter",
        ["--downloader"] = "--external-downloader",
        ["--downloader-args"] = "--external-downloader-args",
        ["--add-headers"] = "--add-header",
        ["--no-check-certificates"] = "--no-check-certificate",
        ["--embed-metadata"] = "--add-metadata",
        ["--no-colors"] = "--no-color",
        ["--no-abort-on-error"] = "--ignore-errors",
        ["--dump-intermediate-pages"] = "--dump-pages",
        ["--dump-headers"] = "--print-traffic"
    };

    /// <summary>
    /// Options left out without a word: youtube-dl does the same by itself, or they only serve how Jo3ba reads yt-dlp.
    /// </summary>
    private static readonly HashSet<string> NotMissed = new(StringComparer.Ordinal)
    {
        "--print", "--print-to-file", "--progress", "--progress-delta", "--no-quiet", "--part", "--force-overwrites",
        "--no-force-overwrites", "--no-simulate", "--no-js-runtimes"
    };

    /// <summary>The start of an output template that is for one kind of file, such as "thumbnail:"; a drive is one letter.</summary>
    [GeneratedRegex(@"^(?<type>[a-z_][a-z0-9_]+):", RegexOptions.IgnoreCase)]
    private static partial Regex OutputType();

    /// <summary>A template field with more than its name: alternatives, a date format, a replacement or a default.</summary>
    [GeneratedRegex(@"(?<!%)(?<escaped>(?:%%)*)%\((?<field>\w+)[^\w)][^)]*\)[^A-Za-z]*[A-Za-z]")]
    private static partial Regex ComplexField();

    /// <summary>A text field in one of the ways only yt-dlp writes text (bytes, sanitised and so on).</summary>
    [GeneratedRegex(@"(?<!%)(?<start>(?:%%)*%\(\w+\)[^A-Za-z%]*)[BjhlqDSU]")]
    private static partial Regex YtDlpConversion();

    /// <summary>A filter in brackets, or a format's name or ID, with yt-dlp's * for "may hold both video and audio".</summary>
    [GeneratedRegex(@"\[[^\]]*\]|(?<name>[\w.\-]+)(?<star>\*?)")]
    private static partial Regex FormatPart();

    /// <summary>The program or step that yt-dlp's postprocessor arguments are for, such as "ffmpeg:" or "Merger+ffmpeg_o:".</summary>
    [GeneratedRegex(@"^(?<step>\w+(?:\+\w+)?):")]
    private static partial Regex PostprocessorStep();

    /// <summary>A range of items as only yt-dlp writes it, "2:5" or ":5".</summary>
    [GeneratedRegex(@"(?<=^|,)\s*(?<from>\d*):(?<to>\d+)\s*(?=,|$)")]
    private static partial Regex ItemRange();

    /// <summary>yt-dlp's login config files merged into one, deleted at the end; null when nothing was merged.</summary>
    private string? _mergedLogin;

    private YoutubeDlOptions(OptionSet options, IReadOnlyList<string> leftOut)
    {
        Options = options;
        LeftOut = leftOut;
    }

    /// <summary>The options youtube-dl knows, their values already safe for the command line.</summary>
    public OptionSet Options { get; }

    /// <summary>The options left out, without their values (which can be secrets).</summary>
    public IReadOnlyList<string> LeftOut { get; }

    public void Dispose() => LoginConfigFiles.Delete(_mergedLogin);

    /// <summary>
    /// The options as the downloader in Settings takes them: unchanged (with safe values) for yt-dlp, and for another one
    /// that gets yt-dlp's own options too.
    /// </summary>
    public static OptionSet For(Models.AppSettings? settings, OptionSet options)
    {
        if (!DownloaderChoice.IsFiltered(settings))
            return options.Escaped();
        return Translate(options, out _);
    }

    /// <summary>
    /// The options for a run of youtube-dl. It reads one config file, so a download's own login files become one; dispose
    /// this after the run.
    /// </summary>
    public static YoutubeDlOptions Prepare(OptionSet options)
    {
        var translated = Translate(options, out var leftOut);
        var logins = (translated.CustomOptions ?? []).Where(o => o.DefaultOptionString == ConfigLocation).ToList();
        if (logins.Count < 2)
            return new YoutubeDlOptions(translated, leftOut);

        var merged = LoginConfigFiles.Merge(logins.Cast<Argument>().Select(o => o.Value!));
        translated.CustomOptions =
        [
            .. translated.CustomOptions!.Where(o => o.DefaultOptionString != ConfigLocation),
            new Argument(ConfigLocation, merged)
        ];
        return new YoutubeDlOptions(translated, leftOut) { _mergedLogin = merged };
    }

    private const string ConfigLocation = "--config-location";

    /// <summary>youtube-dl's version of the options, and the names of those it does not have.</summary>
    internal static OptionSet Translate(OptionSet options, out IReadOnlyList<string> leftOut)
    {
        var given = options.Escaped().GetOptionFlags().Select(Argument.Parse).ToList();
        var kept = new List<Argument>();
        var missing = new List<string>();
        var toMp3 = given.Any(a => a.Name is "--extract-audio" or "-x") &&
                    given.LastOrDefault(a => a.Name == "--audio-format")?.Value == "mp3";

        // youtube-dl's FFmpeg cannot be kept off the network, so with a proxy FFmpeg ignores it gets nothing to download
        if (given.Any(a => a.Value == FFmpegProxy.RtmpByFFmpeg))
        {
            var format = given.LastOrDefault(a => a.Name is "--format" or "-f")?.Value ??
                (DownloadService.ExtractsAudio(options) ? DownloadService.FormatForAudio(options) : DownloadService.BestFormat);
            given.RemoveAll(a => a.Name is "--format" or "-f" || a.Value == FFmpegProxy.RtmpByFFmpeg);
            given.Add(new Argument("--format", $"({format}){VpnRoutes.ProxiedProtocols}"));
        }

        foreach (var argument in given)
        {
            if (Known(argument, toMp3) is { } known)
                kept.AddRange(known);
            else if (!NotMissed.Contains(argument.Name) && argument.Value != VpnRoutes.FFmpegReadsOnlyFiles && argument is not { Name: "--downloader" or "--external-downloader" })
                missing.Add(argument.Name);
        }

        leftOut = missing.Distinct(StringComparer.Ordinal).ToList();
        return new OptionSet { CustomOptions = [.. kept] };
    }

    private static Argument[]? Known(Argument argument, bool toMp3)
    {
        var name = Renamed.GetValueOrDefault(argument.Name, argument.Name);
        if (argument.Value == null)
        {
            // Into anything but MP3, youtube-dl fails the finished download unless AtomicParsley is installed
            if (name == "--embed-thumbnail" && !toMp3)
                return null;
            return Switches.Contains(name) ? [new Argument(name)] : null;
        }

        if (!WithValue.Contains(name))
            return null;

        if (Values.TryGetValue(name, out var values) && !values.Contains(argument.Value))
            return null;

        switch (name)
        {
            case "--playlist-items":
                return [new Argument(name, ItemRange().Replace(argument.Value,
                    m => $"{(m.Groups["from"].Value is { Length: > 0 } from ? from : "1")}-{m.Groups["to"].Value}"))];
            // youtube-dl gives its arguments to FFmpeg at every step, so those for one step cannot be passed on
            case "--postprocessor-args" when PostprocessorStep().Match(argument.Value) is { Success: true } step:
                return step.Groups["step"].Value.Equals("ffmpeg", StringComparison.OrdinalIgnoreCase)
                    ? [new Argument(name, argument.Value[step.Length..])]
                    : null;
            // youtube-dl knows no socks5h; its socks5 always has the proxy look up names (make_socks_conn_class: remote DNS)
            case "--proxy" or "--geo-verification-proxy" when argument.Value.StartsWith("socks5h://", StringComparison.OrdinalIgnoreCase):
                return [new Argument(name, "socks5" + argument.Value["socks5h".Length..])];
            case "--output" or "-o":
                return OutputType().IsMatch(argument.Value) ? null : [new Argument(name, Template(argument.Value))];
            case "--format" or "-f":
                return [new Argument(name, Format(argument.Value))];
            case "--sub-lang" when argument.Value.Split(',').Contains("all", StringComparer.OrdinalIgnoreCase):
                return [new Argument("--all-subs")];
            // The user's yt-dlp config file is for yt-dlp; only the logins Jo3ba writes are passed on
            case ConfigLocation when !LoginConfigFiles.IsOwn(argument.Value):
                return null;
            // "native" and "m3u8:native" choose yt-dlp's own downloader, which youtube-dl uses anyway
            case "--external-downloader" when argument.Value.EndsWith("native", StringComparison.Ordinal):
                return null;
            // Only yt-dlp has arguments for one program; a route's format filter leaves youtube-dl's FFmpeg nothing to do
            case "--external-downloader-args" when argument.Value == VpnRoutes.FFmpegReadsOnlyFiles:
                return null;
            // yt-dlp's "aria2c:-x 8" names the program the arguments are for
            case "--external-downloader-args":
                return [new Argument(name, OutputType().Replace(argument.Value, string.Empty))];
            default:
                return [new Argument(name, argument.Value)];
        }
    }

    /// <summary>
    /// A file-name template with yt-dlp's extras removed: <c>%(uploader,channel|Unknown)s</c> becomes <c>%(uploader)s</c>.
    /// </summary>
    internal static string Template(string template) => YtDlpConversion().Replace(
        ComplexField().Replace(template, "${escaped}%(${field})s"), "${start}s");

    /// <summary>A format selector without yt-dlp's short names and regular expressions.</summary>
    internal static string Format(string format)
    {
        format = format.Replace(VpnRoutes.ProxiedProtocols, "[protocol^=http]", StringComparison.Ordinal);
        return FormatPart().Replace(format, match =>
        {
            var name = match.Groups["name"].Value switch
            {
                "b" => "best",
                "bv" => "bestvideo",
                "ba" => "bestaudio",
                "w" => "worst",
                "wv" => "worstvideo",
                "wa" => "worstaudio",
                _ => match.Groups["name"].Value
            };
            if (match.Groups["star"].Length == 0)
                return match.Groups["name"].Success ? name : match.Value;

            // With a *, one format with both is meant too: youtube-dl has a name for that only when nothing is merged
            return name switch
            {
                "best" or "worst" => name,
                "bestvideo" or "bestaudio" => IsMerged(format, match.Index, match.Index + match.Length) ? name : "best",
                "worstvideo" or "worstaudio" => IsMerged(format, match.Index, match.Index + match.Length) ? name : "worst",
                _ => match.Value
            };
        });
    }

    /// <summary>Whether the part of a format selector from start to end, or a group in parentheses around it, stands beside a +.</summary>
    private static bool IsMerged(string format, int start, int end)
    {
        while (true)
        {
            // The part's filters belong to it
            while (end < format.Length && (format[end] == '[' || format[end] == ' '))
            {
                var close = format[end] == ' ' ? end : format.IndexOf(']', end);
                if (close < 0)
                    return false;
                end = close + 1;
            }

            if ((end < format.Length && format[end] == '+') || format[..start].TrimEnd().EndsWith('+'))
                return true;

            start = GroupEdge(format, start - 1, -1);
            end = GroupEdge(format, end, 1) + 1;
            if (start < 0 || end > format.Length)
                return false;
        }
    }

    /// <summary>The parenthesis that opens (step -1) or closes (step 1) the group around a place; outside the text without one.</summary>
    private static int GroupEdge(string format, int from, int step)
    {
        var (edge, inner) = step < 0 ? ('(', ')') : (')', '(');
        var depth = 0;
        var filtered = false;
        for (var i = from; i >= 0 && i < format.Length; i += step)
        {
            if (format[i] is '[' or ']')
                filtered = format[i] == (step < 0 ? ']' : '[');
            else if (filtered)
                continue;
            else if (format[i] == inner)
                depth++;
            else if (format[i] == edge && depth-- == 0)
                return i;
        }

        return step < 0 ? -1 : format.Length;
    }

    /// <summary>
    /// The details in youtube-dl's <c>--dump-single-json</c> output, or null. The videos of a YouTube list have only their
    /// ID as address there, where yt-dlp gives the whole one.
    /// </summary>
    internal static VideoData? ReadVideoData(IEnumerable<string?>? output)
    {
        foreach (var line in output ?? [])
        {
            if (line?.StartsWith('{') != true)
                continue;
            try
            {
                var data = JsonConvert.DeserializeObject<VideoData>(line, VideoDataJson.Settings);
                foreach (var entry in data?.Entries ?? [])
                {
                    if (entry != null && !string.IsNullOrEmpty(entry.ID) && entry.Url == entry.ID && entry.ID.Length == 11 &&
                        entry.ExtractorKey is null or "Youtube")
                        entry.Url = $"https://www.youtube.com/watch?v={entry.ID}";
                }

                return data;
            }
            catch (JsonException)
            {
                // Not the details: a line of another program
            }
        }

        return null;
    }

    /// <summary>One option as it stands on the command line, its value without the quotes around it.</summary>
    private sealed class Argument(string name, string? value = null) : IOption
    {
        public string Name => name;
        public string? Value => value;

        public static Argument Parse(string text)
        {
            var trimmed = text.Trim();
            var space = trimmed.IndexOf(' ');
            // A profile's own argument can be written as --option=value
            var equals = trimmed.IndexOf('=');
            if (space < 0 && equals < 0)
                return new Argument(trimmed);
            if (space < 0 || (equals >= 0 && equals < space))
                space = equals;
            var value = trimmed[(space + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                value = value[1..^1];
            return new Argument(trimmed[..space], value);
        }

        public string DefaultOptionString => name;
        public string[] OptionStrings => [name];
        public bool IsSet => true;
        public bool IsCustom => true;
        public void SetFromString(string s) => throw new NotSupportedException();
        public IEnumerable<string> ToStringCollection() => [ToString()];
        public override string ToString() => value == null ? name : $"{name} \"{value}\"";
    }
}
