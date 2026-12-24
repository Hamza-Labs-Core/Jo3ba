using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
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
/// <param name="DriveUnresponsive">The file's drive did not answer in time during this check.</param>
public sealed record CompletionCheck(CompletionVerdict Verdict, string Reason, string? FilePath = null, long? SizeBytes = null,
    DateTime? LastWriteUtc = null, bool DriveUnresponsive = false)
{
    public bool IsComplete => Verdict == CompletionVerdict.Complete;
}

/// <summary>What is known about the video a file should hold.</summary>
public sealed record CompletionExpectation
{
    /// <summary>The file to check.</summary>
    public required string CandidatePath { get; init; }

    /// <summary>
    /// The site's ID of the video. Required: the file's own embedded tags must name it, and nothing else.
    /// </summary>
    public string? VideoId { get; init; }

    /// <summary>The video's length from the site, in seconds. Without it nothing is accepted.</summary>
    public double? DurationSeconds { get; init; }

    /// <summary>The file must have a picture stream (not just cover art).</summary>
    public bool ExpectsVideo { get; init; } = true;

    /// <summary>The file must have a sound stream.</summary>
    public bool ExpectsAudio { get; init; } = true;

    /// <summary>The picture size of the chosen format, when known. A smaller or other rendition is not accepted.</summary>
    public int? ExpectedWidth { get; init; }

    /// <summary>The picture height of the chosen format, when known.</summary>
    public int? ExpectedHeight { get; init; }

    /// <summary>A clip (download sections): its length is not the video's length, so it is never accepted.</summary>
    public bool IsClip { get; init; }

    /// <summary>Unfinished files this run named (its own <c>Destination:</c> lines).</summary>
    public IReadOnlyList<string> UnfinishedFiles { get; init; } = [];
}

/// <summary>One audio or video stream as ffprobe reports it.</summary>
/// <param name="Kind"><c>video</c> or <c>audio</c>.</param>
/// <param name="IsCoverArt">An attached picture, not a moving picture.</param>
/// <param name="DurationSeconds">The length the stream's own header states.</param>
/// <param name="EndSeconds">
/// Where the stream's last packet really ends, read from the end of the file. Header lengths can survive a cut-short
/// file; the last packets cannot.
/// </param>
/// <param name="Width">The picture width.</param>
/// <param name="Height">The picture height.</param>
/// <param name="Index">ffprobe's stream index.</param>
public sealed record ProbedStream(string Kind, bool IsCoverArt, double? DurationSeconds, double? EndSeconds = null,
    int? Width = null, int? Height = null, int Index = -1);

/// <summary>
/// What ffprobe says about a file: its streams, its length and its identity tags (<c>purl</c> and <c>comment</c>, where
/// yt-dlp's --embed-metadata writes the video's web address). The description is left out: it often links other videos.
/// </summary>
public sealed record MediaProbeDetail(IReadOnlyList<ProbedStream> Streams, double? FormatDurationSeconds, IReadOnlyList<string> TagValues);

/// <summary>Reads a file's streams, tags and last packets. Returns null when the file cannot be read or no prober exists.</summary>
public interface IMediaDetailProbe
{
    /// <param name="filePath">The file.</param>
    /// <param name="tailFromSeconds">Where to start reading packets, so each stream's real end is seen.</param>
    /// <param name="cancellationToken">Stops the probe.</param>
    Task<MediaProbeDetail?> ProbeAsync(string filePath, double tailFromSeconds, CancellationToken cancellationToken);
}

/// <summary>
/// File checks that give up after a time limit, so a disconnected network drive or a sleeping disk cannot hang a
/// download. A location that timed out once is skipped for the rest of the work this instance is used for (usually one
/// check). Nothing else is remembered: every folder listing is read fresh.
/// </summary>
public class BoundedFileSystem
{
    /// <summary>A folder with more names than this is not read: the check is inconclusive instead.</summary>
    public const int MaxListing = 50_000;

    private readonly ConcurrentDictionary<string, byte> _deadRoots = new(StringComparer.OrdinalIgnoreCase);

    public BoundedFileSystem(TimeSpan? timeout = null)
    {
        Timeout = timeout ?? TimeSpan.FromSeconds(5);
    }

    public TimeSpan Timeout { get; }

    /// <summary>True when a location stopped answering during this instance's work.</summary>
    public bool IsDead(string path) => RootOf(path) is { } root && _deadRoots.ContainsKey(root);

    /// <summary>
    /// Treats a path's location as not answering for the rest of this instance's work, as when work on it ran out of
    /// time somewhere this instance could not see (a probe reading the file).
    /// </summary>
    public void MarkUnresponsive(string path)
    {
        if (RootOf(path) is { } root)
            _deadRoots[root] = 0;
    }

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

    /// <summary>The names of the files in a folder, or null when it cannot be read in time or is too large.</summary>
    public Task<string[]?> ListFolderAsync(string folder, CancellationToken ct) =>
        RunAsync(folder, () =>
        {
            if (!Directory.Exists(folder))
                return null;
            var names = new List<string>();
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                if (names.Count >= MaxListing)
                    return null;
                if (Path.GetFileName(file) is { Length: > 0 } name)
                    names.Add(name);
            }

            return names.ToArray();
        }, ct);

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
            // The operation keeps running on its own thread; observe its end so a late failure is not reported
            _ = work.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
            return default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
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
/// Only a positive answer changes anything. The file's own embedded tags must name this video and no other one; its
/// info file must not name another one; no unfinished parts may be beside it; and every expected stream must run the
/// video's known length, both by its header and by where its last packet ends. Anything unknown (no ffprobe, no known
/// length, no tags, a folder or drive that does not answer, a probe that does not answer in time) is
/// <see cref="CompletionVerdict.Inconclusive"/>, and the download stays failed with its part files kept. The verifier
/// keeps no state between checks.
/// </remarks>
public sealed partial class CompletedDownloadVerifier
{
    /// <summary>How many seconds before the end the packet read starts.</summary>
    public const double TailWindowSeconds = 20;

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".webm", ".m4v", ".mov", ".avi", ".flv", ".ts",
        ".m4a", ".mp3", ".opus", ".ogg", ".aac", ".flac", ".wav", ".mka", ".weba"
    };

    private readonly IMediaDetailProbe _probe;
    private readonly TimeSpan _probeTimeout;
    private readonly TimeSpan _totalTimeout;
    private readonly TimeSpan _fileTimeout;

    /// <param name="probe">Reads the file's streams.</param>
    /// <param name="probeTimeout">How long the probe may take (60 s).</param>
    /// <param name="totalTimeout">How long the whole check may take (the probe's limit and 60 s more).</param>
    /// <param name="fileTimeout">How long one file operation may take (5 s).</param>
    public CompletedDownloadVerifier(IMediaDetailProbe probe, TimeSpan? probeTimeout = null, TimeSpan? totalTimeout = null,
        TimeSpan? fileTimeout = null)
    {
        _probe = probe;
        _probeTimeout = probeTimeout ?? TimeSpan.FromSeconds(60);
        _totalTimeout = totalTimeout ?? _probeTimeout + TimeSpan.FromSeconds(60);
        _fileTimeout = fileTimeout ?? TimeSpan.FromSeconds(5);
    }

    /// <summary>Whether the file has a moving picture; null when the probe gives no answer.</summary>
    internal async Task<bool?> HasPictureAsync(string path, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_probeTimeout);
        try
        {
            var detail = await _probe.ProbeAsync(path, 0, limit.Token).ConfigureAwait(false);
            return detail?.Streams.Any(s => s.Kind == "video" && !s.IsCoverArt);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// How far a stream's length may be from the video's: 1%, at least 1 s (but never more than a tenth of a short
    /// video), at most 10 s.
    /// </summary>
    public static double ToleranceSeconds(double expectedSeconds) =>
        Math.Min(10, Math.Max(expectedSeconds * 0.01, Math.Min(1, expectedSeconds * 0.1)));

    /// <summary>Checks one file.</summary>
    /// <param name="expected">What the file should hold.</param>
    /// <param name="ct">Stops the check.</param>
    /// <param name="files">
    /// The file access to use. Several checks may share one, so a dead drive is given up on once; otherwise a fresh
    /// one is made for this check.
    /// </param>
    public async Task<CompletionCheck> VerifyAsync(CompletionExpectation expected, CancellationToken ct, BoundedFileSystem? files = null)
    {
        ct.ThrowIfCancellationRequested();
        files ??= new BoundedFileSystem(_fileTimeout);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_totalTimeout);

        // Nothing of the check runs on the caller's thread: resolving ffprobe and starting it are blocking calls
        var work = Task.Run(() => VerifyCoreAsync(expected, files, limit.Token), CancellationToken.None);
        try
        {
            return await work.WaitAsync(_totalTimeout, ct);
        }
        catch (TimeoutException)
        {
            limit.Cancel();
            _ = work.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
            return TimedOut();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return TimedOut();
        }

        // The file's drive may be what hung the check: whoever shares this file access does not touch it again
        CompletionCheck TimedOut()
        {
            if (!string.IsNullOrWhiteSpace(expected.CandidatePath))
                files.MarkUnresponsive(expected.CandidatePath);
            return new CompletionCheck(CompletionVerdict.Inconclusive, "The check did not finish in time.", expected.CandidatePath);
        }
    }

    private async Task<CompletionCheck> VerifyCoreAsync(CompletionExpectation expected, BoundedFileSystem files, CancellationToken ct)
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

        var info = await files.GetFileAsync(path, ct);
        if (info == null)
        {
            return files.IsDead(path)
                ? Dead()
                : new CompletionCheck(CompletionVerdict.Incomplete, "The finished file is not on disk.", path);
        }

        if (info.Length <= 0)
            return new CompletionCheck(CompletionVerdict.Incomplete, "The file is empty.", path);

        // Parts left beside the file mean a merge or a transfer did not finish. A folder that cannot be read proves nothing
        var leftover = await FindLeftoverAsync(files, path, expected.UnfinishedFiles, ct);
        if (files.IsDead(path))
            return Dead();
        if (leftover.Unreadable)
            return Inconclusive("The file's folder could not be read.");
        if (leftover.Path != null)
            return Inconclusive($"Unfinished parts are still there ({Path.GetFileName(leftover.Path)}).");

        // An info file naming another video is a conflict. It never proves identity: it may be newer than the media
        var infoJsonPath = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty,
            Path.GetFileNameWithoutExtension(path) + ".info.json");
        var infoId = ReadInfoJsonId(await files.ReadTextAsync(infoJsonPath, 64 * 1024 * 1024, ct));
        if (infoId != null && !infoId.Equals(expected.VideoId, StringComparison.Ordinal))
            return Inconclusive($"The file may not be this video's: its info file names another video ({infoId}).");
        if (files.IsDead(path))
            return Dead();

        var tailFrom = Math.Max(0, expected.DurationSeconds.Value - TailWindowSeconds);
        MediaProbeDetail? probe;
        using (var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            probeCts.CancelAfter(_probeTimeout);
            var probeTask = Task.Run(() => _probe.ProbeAsync(path, tailFrom, probeCts.Token), CancellationToken.None);
            try
            {
                // The time limit holds even for a probe that ignores its cancellation
                probe = await probeTask.WaitAsync(_probeTimeout, ct);
            }
            catch (TimeoutException)
            {
                probeCts.Cancel();
                _ = probeTask.ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
                return Inconclusive("ffprobe did not answer in time.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Inconclusive("ffprobe did not answer in time.");
            }
        }

        if (probe == null)
            return Inconclusive("ffprobe could not read the file, or it is not installed.");

        // Identity: the file's own embedded tags name this video and no other one. A name, a title, a write time or
        // an info file beside it is never enough
        var identity = CheckIdentity(expected, probe);
        if (identity != null)
            return identity;

        var streams = CheckStreams(expected, probe);
        if (streams != null)
            return streams;

        // The file must still be the one that was probed
        var after = await files.GetFileAsync(path, ct);
        if (after == null || after.Length != info.Length || after.LastWriteTimeUtc != info.LastWriteTimeUtc)
            return files.IsDead(path) ? Dead() : Inconclusive("The file changed while it was checked.");

        return new CompletionCheck(CompletionVerdict.Complete,
            FormattableString.Invariant($"Every stream runs the video's full length ({expected.DurationSeconds:0.#} s) and the file's tags name this video."),
            path, info.Length, info.LastWriteTimeUtc);

        CompletionCheck Inconclusive(string reason) => new(CompletionVerdict.Inconclusive, reason, path);
        CompletionCheck Dead() => new(CompletionVerdict.Inconclusive, "The drive did not answer in time.", path, DriveUnresponsive: true);
    }

    private static async Task<(string? Path, bool Unreadable)> FindLeftoverAsync(BoundedFileSystem files, string path,
        IReadOnlyList<string> unfinished, CancellationToken ct)
    {
        foreach (var file in unfinished)
        {
            if (await files.FileExistsAsync(file, ct))
                return (file, false);
        }

        var folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder))
            return (null, true);

        var names = await files.ListFolderAsync(folder, ct);
        if (names == null)
            return (null, true);

        var fileName = Path.GetFileName(path);
        var stem = Path.GetFileNameWithoutExtension(path);
        foreach (var name in names)
        {
            if (name.StartsWith(fileName + ".part", StringComparison.OrdinalIgnoreCase) ||
                name.Equals(fileName + ".ytdl", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(stem + ".temp.", StringComparison.OrdinalIgnoreCase))
                return (Path.Combine(folder, name), false);

            if (!name.StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase))
                continue;

            // yt-dlp's format pieces (Title.f137.mp4, Title.f140.m4a.part) are deleted once merged, and any other
            // unfinished transfer of the same name (Title.mp4.part beside Title.mkv) means the run did not finish
            var rest = name[(stem.Length + 1)..];
            if (FormatPiecePattern().IsMatch(rest) ||
                rest.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
                rest.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase) ||
                rest.Contains(".part-Frag", StringComparison.OrdinalIgnoreCase))
                return (Path.Combine(folder, name), false);
        }

        return (null, false);
    }

    private static CompletionCheck? CheckIdentity(CompletionExpectation expected, MediaProbeDetail probe)
    {
        var path = expected.CandidatePath;
        var id = expected.VideoId!;
        var tagIds = IdsInTags(probe.TagValues);
        if (tagIds.Count == 0)
            return new CompletionCheck(CompletionVerdict.Inconclusive,
                "The file's tags do not name the video, so it is not taken as this video's download.", path);

        var others = tagIds.Where(found => !found.Equals(id, StringComparison.Ordinal)).ToList();
        if (others.Count > 0)
            return new CompletionCheck(CompletionVerdict.Inconclusive,
                $"The file may not be this video's: its tags name another video ({others[0]}).", path);

        return null;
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
                    FormattableString.Invariant($"Its {stream.Kind} stream runs {seconds:0.#} s; the video runs {length:0.#} s."), path);

            // The header can keep the full length after the file was cut short: the last packet is the evidence
            if (stream.EndSeconds is not { } end)
                return new CompletionCheck(CompletionVerdict.Inconclusive,
                    $"The end of its {stream.Kind} stream could not be read.", path);

            if (Math.Abs(end - length) > tolerance)
                return new CompletionCheck(CompletionVerdict.Incomplete,
                    FormattableString.Invariant($"Its {stream.Kind} stream ends at {end:0.#} s; the video runs {length:0.#} s."), path);
        }

        if (expected.ExpectsVideo && (expected.ExpectedWidth is > 0 || expected.ExpectedHeight is > 0))
        {
            var picture = video.OrderByDescending(s => (s.Width ?? 0) * (s.Height ?? 0)).First();
            if (picture.Width is not > 0 || picture.Height is not > 0)
                return new CompletionCheck(CompletionVerdict.Inconclusive, "The file does not say how large its picture is.", path);
            if (!SameSize(picture.Width.Value, picture.Height.Value, expected.ExpectedWidth, expected.ExpectedHeight))
                return new CompletionCheck(CompletionVerdict.Incomplete,
                    $"Its picture is {picture.Width}x{picture.Height}; the chosen format is " +
                    $"{expected.ExpectedWidth?.ToString(CultureInfo.InvariantCulture) ?? "?"}x{expected.ExpectedHeight?.ToString(CultureInfo.InvariantCulture) ?? "?"}.",
                    path);
        }

        return null;
    }

    /// <summary>The same picture size, allowing for a picture stored on its side (rotation).</summary>
    private static bool SameSize(int width, int height, int? expectedWidth, int? expectedHeight)
    {
        if (expectedWidth is > 0 && expectedHeight is > 0)
            return (width == expectedWidth && height == expectedHeight) || (width == expectedHeight && height == expectedWidth);
        var side = expectedHeight is > 0 ? expectedHeight.Value : expectedWidth!.Value;
        return height == side || width == side;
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
    /// Which streams the file must have. A stream is left out only when yt-dlp says every chosen format lacks it
    /// (<c>vcodec</c> or <c>acodec</c> is <c>none</c>), or, when nothing is known about the formats, when a single
    /// format is asked for that clearly has no such stream (<c>bestvideo</c> has no sound, <c>bestaudio</c> no picture).
    /// A codec that is not stated is unknown, not absent: the stream is still required. A combined selection
    /// (<c>137+140</c>) always needs both streams unless every chosen format says it lacks one.
    /// </summary>
    public static (bool Video, bool Audio) ExpectedStreams(VideoData? data, string? formatSelector, bool extractAudio)
    {
        if (extractAudio)
            return (false, true);

        var selector = (formatSelector ?? string.Empty).Trim().ToLowerInvariant();
        var single = selector.Length > 0 && !selector.Contains('+') && !selector.Contains('/') && !selector.Contains(',');
        var selectorAudioOnly = single && (selector.StartsWith("bestaudio") || selector.StartsWith("ba") ||
                                           selector.StartsWith("worstaudio") || selector.StartsWith("wa") ||
                                           selector.Contains("[vcodec=none]"));
        var selectorVideoOnly = single && (selector.StartsWith("bestvideo") || selector.StartsWith("bv") ||
                                           selector.StartsWith("worstvideo") || selector.StartsWith("wv") ||
                                           selector.Contains("[acodec=none]"));

        var picked = PickedFormats(data);
        // A selection of several formats is merged into one file with both streams
        var combined = picked is { Count: > 1 } || (data?.FormatID?.Contains('+') ?? false);
        var video = Required(picked?.Select(f => f.VideoCodec), selectorAudioOnly && !combined);
        var audio = Required(picked?.Select(f => f.AudioCodec), selectorVideoOnly && !combined);
        return (video, audio);
    }

    /// <summary>
    /// Whether a stream is required, from the chosen formats' codecs: yes when one has it, no only when every one
    /// says <c>none</c>. Otherwise (no formats, or codecs not stated) it is required unless the selection excludes it.
    /// </summary>
    private static bool Required(IEnumerable<string?>? codecs, bool selectionExcludes)
    {
        if (codecs == null)
            return !selectionExcludes;
        var states = codecs.Select(Codec).ToList();
        if (states.Contains(CodecState.Present))
            return true;
        if (states.Count > 0 && states.All(state => state == CodecState.None))
            return false;
        return !selectionExcludes;
    }

    private enum CodecState
    {
        Unknown,
        None,
        Present
    }

    private static CodecState Codec(string? codec) =>
        string.IsNullOrWhiteSpace(codec) ? CodecState.Unknown
        : codec.Trim().Equals("none", StringComparison.OrdinalIgnoreCase) ? CodecState.None
        : CodecState.Present;

    /// <summary>The picture size of the format yt-dlp chose, when it says.</summary>
    public static (int? Width, int? Height) ExpectedPicture(VideoData? data, bool extractAudio)
    {
        if (extractAudio || PickedFormats(data) is not { } picked)
            return (null, null);
        var picture = picked.Where(f => HasCodec(f.VideoCodec)).ToList();
        if (picture.Count != 1)
            return (null, null);
        var width = (int?)picture[0].Width;
        var height = (int?)picture[0].Height;
        return (width is > 0 ? width : null, height is > 0 ? height : null);
    }

    private static List<FormatData>? PickedFormats(VideoData? data)
    {
        if (data?.FormatID is not { Length: > 0 } formatId || data.Formats is not { Length: > 0 } formats)
            return null;
        var picked = formatId.Split('+')
            .Select(id => formats.FirstOrDefault(f => string.Equals(f.FormatId, id, StringComparison.Ordinal)))
            .ToList();
        return picked.All(f => f != null) ? picked.Select(f => f!).ToList() : null;
    }

    private static bool HasCodec(string? codec) => Codec(codec) == CodecState.Present;

    // A media extension only: subtitles such as Talk.fr.vtt are not format pieces
    [GeneratedRegex(@"^f[\w-]+\.(mp4|webm|m4a|mkv|mov|flv|3gp|ts|mp3|opus|ogg|aac|weba|mka)(\.(part|ytdl)\S*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex FormatPiecePattern();

    [GeneratedRegex(@"(?:[?&]v=|youtu\.be/|/shorts/|/live/|/embed/)(?<id>[\w-]{11})(?![\w-])")]
    private static partial Regex UrlIdPattern();
}

/// <summary>Reads streams, their lengths, their last packets and the tags of a file with ffprobe.</summary>
public sealed class FfprobeMediaDetailProbe : IMediaDetailProbe
{
    private static readonly HashSet<string> IdentityTags = new(StringComparer.OrdinalIgnoreCase) { "purl", "comment" };

    /// <summary>ffprobe is stopped, and the probe gives no answer, when its output grows past this size.</summary>
    internal const int MaxOutputChars = 16 * 1024 * 1024;

    /// <summary>ffprobe is stopped when its error output grows past this size.</summary>
    internal const int MaxErrorChars = 1024 * 1024;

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

    public async Task<MediaProbeDetail?> ProbeAsync(string filePath, double tailFromSeconds, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var ffprobe = _resolveFfprobe();
        if (ffprobe == null)
            return null;

        var header = await RunAsync(ffprobe, ["-v", "error", "-show_streams", "-show_format", "-of", "json", filePath], filePath, cancellationToken);
        var detail = header == null ? null : Parse(header);
        if (detail == null)
            return null;

        // Where each stream really ends: read the packets from shortly before the expected end to the end of the file
        var from = tailFromSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        var tail = await RunAsync(ffprobe,
            ["-v", "error", "-read_intervals", from + "%", "-show_entries", "packet=stream_index,pts_time,duration_time:format=start_time",
             "-of", "json", filePath],
            filePath, cancellationToken);
        return tail == null ? detail : WithStreamEnds(detail, tail);
    }

    private async Task<string?> RunAsync(string ffprobe, string[] arguments, string filePath, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(ffprobe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        Process? process = null;
        try
        {
            process = new Process { StartInfo = psi };
            cancellationToken.ThrowIfCancellationRequested();
            if (!process.Start())
                return null;

            // Registered right after the start: a cancellation from now on ends the process
            var started = process;
            using var reg = cancellationToken.Register(() => Kill(started));
            // The limits hold while the output is read: a probe that writes too much is stopped, not read to its end
            var stdoutTask = ReadCappedAsync(process.StandardOutput, MaxOutputChars, () => Kill(started), cancellationToken);
            var stderrTask = ReadCappedAsync(process.StandardError, MaxErrorChars, () => Kill(started), cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (stdout == null || stderr == null)
            {
                _logger.LogDebug("ffprobe wrote more than allowed for {FilePath} and was stopped", filePath);
                return null;
            }

            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                _logger.LogDebug("ffprobe returned {ExitCode} for {FilePath}: {Stderr}", process.ExitCode, filePath, stderr.Trim());
                return null;
            }

            return stdout;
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

    /// <summary>
    /// Reads a stream to its end, or until it holds more than <paramref name="maxChars"/> characters: then
    /// <paramref name="exceeded"/> runs (it stops the process) and the answer is null.
    /// </summary>
    internal static async Task<string?> ReadCappedAsync(TextReader reader, int maxChars, Action exceeded, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var buffer = new char[81920];
        while (true)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0)
                return text.ToString();
            if (text.Length + read > maxChars)
            {
                exceeded();
                return null;
            }

            text.Append(buffer, 0, read);
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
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
                var position = 0;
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
                            if (seconds == null && tag.Name.Equals("DURATION", StringComparison.OrdinalIgnoreCase) &&
                                tag.Value.ValueKind == JsonValueKind.String)
                                seconds = ParseClock(tag.Value.GetString());
                        }
                    }

                    var index = ReadInt(stream, "index") ?? position;
                    streams.Add(new ProbedStream(kind, cover, seconds, null, ReadInt(stream, "width"), ReadInt(stream, "height"), index));
                    position++;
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

    /// <summary>
    /// Adds where each stream's last packet ends, from ffprobe's
    /// <c>-read_intervals X% -show_entries packet=stream_index,pts_time,duration_time:format=start_time</c> output.
    /// Times count from the file's start. A stream without packets in the output keeps no end.
    /// </summary>
    public static MediaProbeDetail WithStreamEnds(MediaProbeDetail detail, string json)
    {
        var ends = new Dictionary<int, double>();
        double start = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.Object &&
                ReadNumber(format, "start_time") is { } formatStart)
                start = formatStart;

            if (root.TryGetProperty("packets", out var packets) && packets.ValueKind == JsonValueKind.Array)
            {
                foreach (var packet in packets.EnumerateArray())
                {
                    if (ReadInt(packet, "stream_index") is not { } index || ReadNumber(packet, "pts_time") is not { } pts)
                        continue;
                    var end = pts + (ReadNumber(packet, "duration_time") is { } length and > 0 ? length : 0);
                    if (!ends.TryGetValue(index, out var known) || end > known)
                        ends[index] = end;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return detail;
        }

        var streams = detail.Streams
            .Select(s => ends.TryGetValue(s.Index, out var end) ? s with { EndSeconds = end - start } : s)
            .ToList();
        return detail with { Streams = streams };
    }

    private static double? ReadSeconds(JsonElement element, string name) =>
        ReadNumber(element, name) is { } seconds && seconds > 0 ? seconds : null;

    private static double? ReadNumber(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value))
            return null;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number
            : null;
    }

    private static int? ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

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
