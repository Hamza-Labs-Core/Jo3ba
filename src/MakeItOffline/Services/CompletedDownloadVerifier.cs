using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What a check of a finished file found.</summary>
public enum CompletionVerdict
{
    /// <summary>The file is this video's download and every expected stream runs its full length.</summary>
    Complete,

    /// <summary>The file is missing, cut short, the wrong kind or still has unfinished parts.</summary>
    Incomplete,

    /// <summary>Not enough evidence either way. Treated like <see cref="Incomplete"/>: nothing changes.</summary>
    Inconclusive
}

/// <summary>The outcome of <see cref="CompletedDownloadVerifier.VerifyAsync"/>.</summary>
public sealed record CompletionCheck(CompletionVerdict Verdict, string Reason, string? FilePath = null, long? SizeBytes = null,
    DateTime? LastWriteUtc = null)
{
    public bool IsComplete => Verdict == CompletionVerdict.Complete;
}

/// <summary>What is known about the video a file should hold.</summary>
public sealed record CompletionExpectation
{
    /// <summary>The file to check.</summary>
    public required string CandidatePath { get; init; }

    /// <summary>
    /// The site's ID of the video. Required: without it no file can be proven to be this video's download.
    /// </summary>
    public string? VideoId { get; init; }

    /// <summary>The video's length from the site, in seconds. Without it nothing is accepted.</summary>
    public double? DurationSeconds { get; init; }

    /// <summary>The file must have a picture stream (not just cover art).</summary>
    public bool ExpectsVideo { get; init; } = true;

    /// <summary>The file must have a sound stream.</summary>
    public bool ExpectsAudio { get; init; } = true;

    /// <summary>
    /// yt-dlp wrote this path through <c>--print-to-file after_move:filepath</c> during the run being checked: the run
    /// finished the file (merge and move included) and named it as its own.
    /// </summary>
    public bool RecordedByThisRun { get; init; }

    /// <summary>When the checked run started. A recorded file older than this came from an earlier attempt.</summary>
    public DateTime? RunStartedUtc { get; init; }

    /// <summary>A clip (download sections): its length is not the video's length, so it is never accepted.</summary>
    public bool IsClip { get; init; }

    /// <summary>Unfinished files this run named (its own <c>Destination:</c> lines).</summary>
    public IReadOnlyList<string> UnfinishedFiles { get; init; } = [];
}

/// <summary>One audio or video stream as ffprobe reports it.</summary>
public sealed record ProbedStream(string Kind, bool IsCoverArt, double? DurationSeconds);

/// <summary>
/// What ffprobe says about a file: its streams, its length and its identity tags (<c>purl</c> and <c>comment</c>, where
/// yt-dlp's --embed-metadata writes the video's web address). The description is left out: it often links other videos.
/// </summary>
public sealed record MediaProbeDetail(IReadOnlyList<ProbedStream> Streams, double? FormatDurationSeconds, IReadOnlyList<string> TagValues);

/// <summary>Reads a file's streams and tags. Returns null when the file cannot be read or no prober exists.</summary>
public interface IMediaDetailProbe
{
    Task<MediaProbeDetail?> ProbeAsync(string filePath, CancellationToken cancellationToken);
}

/// <summary>
/// File checks that give up after a time limit, so a disconnected network drive or a sleeping disk cannot hang a scan.
/// A location that timed out once is skipped for the rest of the check, and folder listings are kept.
/// </summary>
public class BoundedFileSystem
{
    private readonly ConcurrentDictionary<string, byte> _deadRoots = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string[]?> _listings = new(StringComparer.OrdinalIgnoreCase);

    public BoundedFileSystem(TimeSpan? timeout = null)
    {
        Timeout = timeout ?? TimeSpan.FromSeconds(5);
    }

    public TimeSpan Timeout { get; }

    /// <summary>True when a location stopped answering during this check.</summary>
    public bool IsDead(string path) => RootOf(path) is { } root && _deadRoots.ContainsKey(root);

    public Task<FileInfo?> GetFileAsync(string path, CancellationToken ct) =>
        RunAsync(path, () =>
        {
            var info = new FileInfo(path);
            return info.Exists ? info : null;
        }, ct);

    public Task<bool> FileExistsAsync(string path, CancellationToken ct) =>
        RunAsync(path, () => File.Exists(path), ct);

    public Task<string?> ReadTextAsync(string path, long maxBytes, CancellationToken ct) =>
        RunAsync(path, () =>
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > maxBytes)
                return null;
            return File.ReadAllText(path);
        }, ct);

    /// <summary>The names of the files in a folder, read once per check.</summary>
    public async Task<string[]?> ListFolderAsync(string folder, CancellationToken ct)
    {
        if (_listings.TryGetValue(folder, out var cached))
            return cached;

        var listed = await RunAsync(folder, () => Directory.Exists(folder)
            ? Directory.GetFiles(folder).Select(Path.GetFileName).OfType<string>().ToArray()
            : null, ct);
        _listings[folder] = listed;
        return listed;
    }

    /// <summary>Runs a file operation with the time limit. Null or false when it failed, timed out or the location is dead.</summary>
    protected virtual async Task<T?> RunAsync<T>(string path, Func<T> operation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var root = RootOf(path);
        if (root != null && _deadRoots.ContainsKey(root))
            return default;

        var work = Task.Run(operation, CancellationToken.None);
        try
        {
            return await work.WaitAsync(Timeout, ct);
        }
        catch (TimeoutException)
        {
            if (root != null)
                _deadRoots[root] = 0;
            return default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return default;
        }
    }

    private static string? RootOf(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            return string.IsNullOrEmpty(root) ? null : root;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>
/// Decides whether a download that yt-dlp reported as failed is in fact complete on disk.
/// </summary>
/// <remarks>
/// Only a positive answer changes anything. The file must be proven to be this video's download (the run recorded it,
/// or its info file or tags carry the video's ID), have no unfinished parts beside it, and every expected stream must
/// run the video's known length. Anything unknown (no ffprobe, no known length, a probe that did not answer in time)
/// is <see cref="CompletionVerdict.Inconclusive"/>, and the download stays failed with its part files kept.
/// </remarks>
public sealed partial class CompletedDownloadVerifier
{
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".m4v", ".mov", ".avi", ".flv", ".ts",
        ".m4a", ".mp3", ".opus", ".ogg", ".aac", ".flac", ".wav", ".mka", ".weba"
    };

    private readonly IMediaDetailProbe _probe;
    private readonly BoundedFileSystem _files;
    private readonly TimeSpan _probeTimeout;

    public CompletedDownloadVerifier(IMediaDetailProbe probe, BoundedFileSystem? files = null, TimeSpan? probeTimeout = null)
    {
        _probe = probe;
        _files = files ?? new BoundedFileSystem();
        _probeTimeout = probeTimeout ?? TimeSpan.FromSeconds(60);
    }

    public BoundedFileSystem Files => _files;

    /// <summary>
    /// How far a stream's length may be from the video's: max(1 s, 1%), at most 10 s.
    /// </summary>
    public static double ToleranceSeconds(double expectedSeconds) => Math.Min(10, Math.Max(1, expectedSeconds * 0.01));

    public async Task<CompletionCheck> VerifyAsync(CompletionExpectation expected, CancellationToken ct)
    {
        var path = expected.CandidatePath;
        if (expected.IsClip)
            return Inconclusive("The download is a clip: its length cannot be checked against the video's.");
        if (expected.DurationSeconds is not > 0)
            return Inconclusive("The video's length is not known.");
        if (string.IsNullOrWhiteSpace(path) || !MediaExtensions.Contains(Path.GetExtension(path)))
            return Inconclusive("No media file to check.");
        if (Path.GetFileName(path).Contains(".temp.", StringComparison.OrdinalIgnoreCase))
            return new CompletionCheck(CompletionVerdict.Incomplete, "The file is a merge still in progress.", path);
        if (string.IsNullOrWhiteSpace(expected.VideoId))
            return Inconclusive("The video's ID is not known, so the file cannot be matched to it.");

        var info = await _files.GetFileAsync(path, ct);
        if (info == null)
        {
            return _files.IsDead(path)
                ? Inconclusive("The drive did not answer in time.")
                : new CompletionCheck(CompletionVerdict.Incomplete, "The finished file is not on disk.", path);
        }

        if (info.Length <= 0)
            return new CompletionCheck(CompletionVerdict.Incomplete, "The file is empty.", path);

        // Parts left beside the file mean a merge or a transfer did not finish
        var leftover = await FindLeftoverAsync(path, expected.UnfinishedFiles, ct);
        if (leftover != null)
            return Inconclusive($"Unfinished parts are still there ({Path.GetFileName(leftover)}).");
        if (_files.IsDead(path))
            return Inconclusive("The drive did not answer in time.");

        MediaProbeDetail? probe;
        using (var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            probeCts.CancelAfter(_probeTimeout);
            try
            {
                probe = await _probe.ProbeAsync(path, probeCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Inconclusive("ffprobe did not answer in time.");
            }
        }

        if (probe == null)
            return Inconclusive("ffprobe could not read the file, or it is not installed.");

        // Identity: this run's own record of the file, its info file, or its tags. A name or a title is never enough
        var identity = await CheckIdentityAsync(path, expected, info, probe, ct);
        if (identity != null)
            return identity;

        var streams = CheckStreams(expected, probe);
        if (streams != null)
            return streams;

        return new CompletionCheck(CompletionVerdict.Complete,
            $"Every stream runs the video's full length ({expected.DurationSeconds:0.#} s) and the file is this video's.",
            path, info.Length, info.LastWriteTimeUtc);

        CompletionCheck Inconclusive(string reason) => new(CompletionVerdict.Inconclusive, reason, path);
    }

    private async Task<string?> FindLeftoverAsync(string path, IReadOnlyList<string> unfinished, CancellationToken ct)
    {
        foreach (var file in unfinished)
        {
            if (await _files.FileExistsAsync(file, ct))
                return file;
        }

        var folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder))
            return null;

        // A folder that cannot be listed is reported by the caller's IsDead check
        var names = await _files.ListFolderAsync(folder, ct);
        if (names == null)
            return null;

        var fileName = Path.GetFileName(path);
        var stem = Path.GetFileNameWithoutExtension(path);
        foreach (var name in names)
        {
            if (name.StartsWith(fileName + ".part", StringComparison.OrdinalIgnoreCase) ||
                name.Equals(fileName + ".ytdl", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(stem + ".temp.", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(folder, name);

            if (!name.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase) ||
                name.Contains(".set-aside-", StringComparison.OrdinalIgnoreCase))
                continue;

            // yt-dlp's format pieces (Title.f137.mp4, Title.f140.m4a.part) are deleted once merged, and any other
            // unfinished transfer of the same name (Title.mp4.part beside Title.mkv) means the run did not finish
            var rest = name[(stem.Length + 1)..];
            if (FormatPiecePattern().IsMatch(rest) ||
                rest.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
                rest.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase) ||
                rest.Contains(".part-Frag", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(folder, name);
        }

        return null;
    }

    private async Task<CompletionCheck?> CheckIdentityAsync(string path, CompletionExpectation expected, FileInfo info,
        MediaProbeDetail probe, CancellationToken ct)
    {
        var id = expected.VideoId!;

        // The info file yt-dlp writes beside the video names the video's ID
        var infoJsonPath = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty,
            Path.GetFileNameWithoutExtension(path) + ".info.json");
        var infoId = ReadInfoJsonId(await _files.ReadTextAsync(infoJsonPath, 64 * 1024 * 1024, ct));
        if (infoId != null && !infoId.Equals(id, StringComparison.Ordinal))
            return Conflict($"its info file names another video ({infoId})");

        var tagIds = IdsInTags(probe.TagValues);
        var tagsName = tagIds.Contains(id);
        if (tagIds.Count > 0 && !tagsName)
            return Conflict($"its tags name another video ({tagIds.First()})");

        var idEvidence = tagsName || infoId != null;
        if (expected.RecordedByThisRun)
        {
            // The run named the file. A file it did not write itself ("has already been downloaded") must also carry
            // the ID, so a stale file of another attempt is never taken on the run's word alone
            var writtenThisRun = expected.RunStartedUtc is { } started && info.LastWriteTimeUtc >= started.AddSeconds(-2);
            if (writtenThisRun || idEvidence)
                return null;
            return new CompletionCheck(CompletionVerdict.Inconclusive,
                "The file was not written by this run and does not carry the video's ID.", path);
        }

        return idEvidence
            ? null
            : new CompletionCheck(CompletionVerdict.Inconclusive,
                "Nothing in the file or its info file names this video, so it is not taken as its download.", path);

        CompletionCheck Conflict(string what) =>
            new(CompletionVerdict.Inconclusive, $"The file may not be this video's: {what}.", path);
    }

    private static CompletionCheck? CheckStreams(CompletionExpectation expected, MediaProbeDetail probe)
    {
        var path = expected.CandidatePath;
        var length = expected.DurationSeconds!.Value;
        var tolerance = ToleranceSeconds(length);
        var video = probe.Streams.Where(s => s.Kind == "video" && !s.IsCoverArt).ToList();
        var audio = probe.Streams.Where(s => s.Kind == "audio").ToList();

        if (expected.ExpectsVideo && video.Count == 0)
            return new CompletionCheck(CompletionVerdict.Incomplete,
                audio.Count > 0 ? "The file has sound only; the video was expected." : "The file has no picture.", path);
        if (expected.ExpectsAudio && audio.Count == 0)
            return new CompletionCheck(CompletionVerdict.Incomplete, "The file has no sound.", path);

        var expectedStreams = (expected.ExpectsVideo ? video : Enumerable.Empty<ProbedStream>())
            .Concat(expected.ExpectsAudio ? audio : Enumerable.Empty<ProbedStream>())
            .ToList();
        if (expectedStreams.Count == 0)
            return new CompletionCheck(CompletionVerdict.Incomplete, "The file has no audio or video stream.", path);

        foreach (var stream in expectedStreams)
        {
            if (stream.DurationSeconds is not { } seconds)
                return new CompletionCheck(CompletionVerdict.Inconclusive,
                    $"The file does not say how long its {stream.Kind} stream is.", path);

            if (Math.Abs(seconds - length) > tolerance)
                return new CompletionCheck(CompletionVerdict.Incomplete,
                    $"Its {stream.Kind} stream runs {seconds:0.#} s; the video runs {length:0.#} s.", path);
        }

        return null;
    }

    /// <summary>The <c>id</c> in a yt-dlp info file, or null.</summary>
    internal static string? ReadInfoJsonId(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                ? id.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Video IDs named in tag text: the web address yt-dlp embeds (purl, comment) or a bare ID tag.</summary>
    internal static HashSet<string> IdsInTags(IEnumerable<string> tagValues)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in tagValues)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;
            var found = false;
            foreach (Match match in UrlIdPattern().Matches(value))
            {
                ids.Add(match.Groups["id"].Value);
                found = true;
            }

            // Other sites: the tag is the video's web address
            var text = value.Trim();
            if (!found && Uri.IsWellFormedUriString(text, UriKind.Absolute) && DuplicateDetectionService.VideoIdOf(text) is { } otherId)
                ids.Add(otherId);
        }

        return ids;
    }

    /// <summary>
    /// Which streams the chosen format should give, from the formats yt-dlp picked. Unknown formats expect both,
    /// unless the options ask for sound only or picture only.
    /// </summary>
    public static (bool Video, bool Audio) ExpectedStreams(VideoData? data, string? formatSelector, bool extractAudio)
    {
        if (extractAudio)
            return (false, true);

        var selector = (formatSelector ?? string.Empty).Trim().ToLowerInvariant();
        bool? video = null, audio = null;
        if (data?.FormatID is { Length: > 0 } formatId && data.Formats is { Length: > 0 } formats)
        {
            var picked = formatId.Split('+')
                .Select(id => formats.FirstOrDefault(f => string.Equals(f.FormatId, id, StringComparison.Ordinal)))
                .ToList();
            if (picked.All(f => f != null))
            {
                video = picked.Any(f => HasCodec(f!.VideoCodec));
                audio = picked.Any(f => HasCodec(f!.AudioCodec));
            }
        }

        if (video == null && audio == null)
        {
            var single = !selector.Contains('+') && !selector.Contains('/');
            var audioOnly = single && (selector.StartsWith("bestaudio") || selector.StartsWith("ba") || selector.StartsWith("worstaudio") || selector.StartsWith("wa"));
            var videoOnly = single && (selector.StartsWith("bestvideo") || selector.StartsWith("bv") || selector.StartsWith("worstvideo") || selector.StartsWith("wv"));
            return (!audioOnly, !videoOnly);
        }

        return (video ?? true, audio ?? true);

        static bool HasCodec(string? codec) => !string.IsNullOrWhiteSpace(codec) && !codec.Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    // A media extension only: subtitles such as Talk.fr.vtt are not format pieces
    [GeneratedRegex(@"^f[\w-]+\.(mp4|webm|m4a|mkv|mov|flv|3gp|ts|mp3|opus|ogg|aac|weba|mka)(\.(part|ytdl)\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex FormatPiecePattern();

    [GeneratedRegex(@"(?:[?&]v=|youtu\.be/|/shorts/|/live/|/embed/)(?<id>[\w-]{11})(?![\w-])")]
    private static partial Regex UrlIdPattern();
}

/// <summary>Reads streams, their lengths and the tags of a file with ffprobe.</summary>
public sealed class FfprobeMediaDetailProbe : IMediaDetailProbe
{
    private static readonly HashSet<string> IdentityTags = new(StringComparer.OrdinalIgnoreCase) { "purl", "comment" };
    private readonly Func<string?> _resolveFfprobe;
    private readonly ILoggerService _logger;

    public FfprobeMediaDetailProbe(Func<string?> resolveFfprobe, ILoggerService? logger = null)
    {
        _resolveFfprobe = resolveFfprobe;
        _logger = logger ?? LoggerService.ForContext<FfprobeMediaDetailProbe>();
    }

    /// <summary>Uses the ffprobe beside the configured FFmpeg, or the one on PATH.</summary>
    public static FfprobeMediaDetailProbe ForSettings(Func<string?> configuredFFmpegPath, ILoggerService? logger = null)
    {
        var tool = new FfmpegSplitMediaTool(logger);
        return new FfprobeMediaDetailProbe(() => tool.ResolveFFprobeExecutable(configuredFFmpegPath()), logger);
    }

    public async Task<MediaProbeDetail?> ProbeAsync(string filePath, CancellationToken cancellationToken)
    {
        var ffprobe = _resolveFfprobe();
        if (ffprobe == null)
            return null;

        var psi = new ProcessStartInfo(ffprobe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", filePath })
            psi.ArgumentList.Add(arg);

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process == null)
                return null;

            using var reg = cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }
            });
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                _logger.LogDebug("ffprobe returned {ExitCode} for {FilePath}: {Stderr}", process.ExitCode, filePath, stderr.Trim());
                return null;
            }

            return Parse(stdout);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug("ffprobe failed for {FilePath}: {Error}", filePath, ex.Message);
            return null;
        }
        finally
        {
            process?.Dispose();
        }
    }

    /// <summary>Reads ffprobe's <c>-show_streams -show_format -of json</c> output.</summary>
    public static MediaProbeDetail? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var streams = new List<ProbedStream>();
            var tags = new List<string>();
            if (root.TryGetProperty("streams", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in list.EnumerateArray())
                {
                    var kind = stream.TryGetProperty("codec_type", out var type) ? type.GetString() ?? string.Empty : string.Empty;
                    var cover = stream.TryGetProperty("disposition", out var disposition) &&
                                disposition.TryGetProperty("attached_pic", out var pic) &&
                                pic.ValueKind == JsonValueKind.Number && pic.GetInt32() == 1;
                    double? seconds = ReadSeconds(stream, "duration");
                    if (stream.TryGetProperty("tags", out var streamTags) && streamTags.ValueKind == JsonValueKind.Object)
                    {
                        // Matroska and WebM keep each stream's length in a DURATION tag
                        foreach (var tag in streamTags.EnumerateObject())
                        {
                            if (seconds == null && tag.Name.Equals("DURATION", StringComparison.OrdinalIgnoreCase))
                                seconds = ParseClock(tag.Value.GetString());
                        }
                    }

                    streams.Add(new ProbedStream(kind, cover, seconds));
                }
            }

            double? formatSeconds = null;
            if (root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.Object)
            {
                formatSeconds = ReadSeconds(format, "duration");
                if (format.TryGetProperty("tags", out var formatTags) && formatTags.ValueKind == JsonValueKind.Object)
                {
                    foreach (var tag in formatTags.EnumerateObject())
                    {
                        if (IdentityTags.Contains(tag.Name) && tag.Value.ValueKind == JsonValueKind.String &&
                            tag.Value.GetString() is { } text)
                            tags.Add(text);
                    }
                }
            }

            return new MediaProbeDetail(streams, formatSeconds, tags);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static double? ReadSeconds(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
            return null;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? seconds
            : null;
    }

    /// <summary>Reads <c>01:02:03.500000000</c> as seconds.</summary>
    internal static double? ParseClock(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var parts = text.Trim().Split(':');
        if (parts.Length != 3 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) ||
            !double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            return null;
        var total = hours * 3600 + minutes * 60 + seconds;
        return total > 0 ? total : null;
    }
}
