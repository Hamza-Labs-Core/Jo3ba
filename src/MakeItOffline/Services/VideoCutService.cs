using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>How an FFmpeg run ended: its exit code and what it wrote to the error output.</summary>
public sealed record FfmpegRunResult(int ExitCode, string Error)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>Runs FFmpeg with a list of arguments. Tests replace it.</summary>
public interface IFfmpegProcessRunner
{
    Task<FfmpegRunResult> RunAsync(string ffmpeg, IReadOnlyList<string> arguments, CancellationToken cancellationToken);
}

/// <summary>Starts FFmpeg with <see cref="ProcessStartInfo.ArgumentList"/>, so spaces and other scripts in paths are safe.</summary>
public sealed class FfmpegProcessRunner : IFfmpegProcessRunner
{
    public async Task<FfmpegRunResult> RunAsync(string ffmpeg, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start) ?? throw new InvalidOperationException("FFmpeg could not be started.");
        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception)
            {
                // Already gone
            }
        });

        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        _ = await output.ConfigureAwait(false);
        var errorText = (await error.ConfigureAwait(false)).Trim();
        cancellationToken.ThrowIfCancellationRequested();
        return new FfmpegRunResult(process.ExitCode, errorText);
    }
}

/// <summary>A clip that was made: its library entry and file.</summary>
public sealed record MadeClip(int VideoId, string Title, string FilePath, TimeRange Range);

/// <summary>A clip or slice that could not be cut, and why.</summary>
public sealed record CutProblem(string Title, string Message);

/// <summary>What Create clips did.</summary>
public sealed record ClipsResult(IReadOnlyList<MadeClip> Made, IReadOnlyList<CutProblem> Problems, string? Folder)
{
    public static ClipsResult Failed(string message) => new([], [new CutProblem(string.Empty, message)], null);
}

/// <summary>What Remove slices did: how much was removed and how long the video is now.</summary>
public sealed record SlicesResult(bool Succeeded, string? Message, TimeSpan Removed, TimeSpan? NewDuration)
{
    public static SlicesResult Failed(string message) => new(false, message, TimeSpan.Zero, null);
}

/// <summary>
/// Cuts videos that are already downloaded, with FFmpeg (Tartube: Create video clips and Remove video slices,
/// <c>process.ProcessManager</c>). Clips are new files beside the video and new library entries in the Video clips
/// view; removing slices writes a new file and only then swaps it in, so the video is never lost.
/// </summary>
public interface IVideoCutService
{
    /// <summary>Whether FFmpeg was found (Settings → External tools, or the system's).</summary>
    bool IsFFmpegAvailable();

    /// <summary>Saves a video's timestamps (null forgets them, so they are read from the chapters or description again).</summary>
    Task SaveTimestampsAsync(int videoId, IReadOnlyList<VideoTimestamp>? timestamps);

    /// <summary>Saves the slices to cut out of a video later (null or none forgets them).</summary>
    Task SaveSlicesAsync(int videoId, IReadOnlyList<VideoTimestamp>? slices);

    /// <summary>How the cutting windows start: exact cuts or not (Settings → Library &amp; storage → Clips).</summary>
    bool ExactCuts { get; }

    /// <summary>The video's length: the library's, else from ffprobe.</summary>
    Task<TimeSpan?> GetDurationAsync(Video video, CancellationToken cancellationToken = default);

    Task<ClipsResult> CreateClipsAsync(Video video, IReadOnlyList<VideoTimestamp> clips, bool reEncode,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cuts a video that was just downloaded into clips at its timestamps: the saved ones, else
    /// <paramref name="chapters"/> of the site, else those of the .info.json or the description. Null when it has
    /// none, or was already cut into clips that are still there (a video downloaded again).
    /// </summary>
    Task<ClipsResult?> SplitDownloadAsync(Video video, IReadOnlyList<VideoTimestamp> chapters, CancellationToken cancellationToken = default);

    Task<SlicesResult> RemoveSlicesAsync(Video video, IReadOnlyList<VideoTimestamp> slices, bool reEncode,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cuts one part out of a media file into <paramref name="output"/>, as yt-dlp's --download-sections leaves it: with the
    /// file's details, cover pictures, attachments and chapters. Returns why it could not, or null.
    /// </summary>
    Task<string?> CutPartAsync(string source, TimeSpan start, TimeSpan? end, string output, bool reEncode, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IVideoCutService"/>
public sealed class VideoCutService : IVideoCutService
{
    /// <summary>The name part of the folder a slice removal works in, beside the video.</summary>
    public const string WorkFolderMarker = ".jo3ba-cut";

    /// <summary>The name part of the original while the new file is swapped in.</summary>
    public const string BackupMarker = ".jo3ba-original";

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly AppSettings _settings;
    private readonly ISplitMediaTool _mediaTool;
    private readonly IFfmpegProcessRunner _runner;
    private readonly ILoggerService _logger;

    public VideoCutService(IDbContextFactory<MakeItOfflineDbContext> contextFactory, AppSettings settings,
        ISplitMediaTool mediaTool, IFfmpegProcessRunner? runner = null, ILoggerService? logger = null)
    {
        _contextFactory = contextFactory;
        _settings = settings;
        _mediaTool = mediaTool;
        _runner = runner ?? new FfmpegProcessRunner();
        _logger = logger ?? LoggerService.ForContext<VideoCutService>();
    }

    /// <summary>Moves a file; tests replace it to make the swap fail.</summary>
    internal Action<string, string> MoveFile { get; set; } = (from, to) => File.Move(from, to);

    public bool IsFFmpegAvailable() => _mediaTool.ResolveFFmpegExecutable(_settings.FFmpegPath) != null;

    public async Task SaveTimestampsAsync(int videoId, IReadOnlyList<VideoTimestamp>? timestamps)
    {
        var json = timestamps == null ? null : VideoTimestamps.Serialize(timestamps);
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var changed = await context.Videos.Where(v => v.Id == videoId)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.Timestamps, json)).ConfigureAwait(false);
        _logger.LogInformation("Saved {Count} timestamps of video {VideoId} ({Changed} row)", timestamps?.Count ?? 0, videoId, changed);
    }

    public bool ExactCuts => _settings.Clips?.ExactCuts == true;

    /// <summary>Shows the clips' folder; tests replace it.</summary>
    internal Action<string> ShowFile { get; set; } = file => SystemShell.RevealFile(file);

    public async Task SaveSlicesAsync(int videoId, IReadOnlyList<VideoTimestamp>? slices)
    {
        var json = slices is { Count: > 0 } ? VideoTimestamps.Serialize(slices) : null;
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var changed = await context.Videos.Where(v => v.Id == videoId)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.Slices, json)).ConfigureAwait(false);
        _logger.LogInformation("Saved {Count} slices of video {VideoId} ({Changed} row)", slices?.Count ?? 0, videoId, changed);
    }

    public async Task<ClipsResult?> SplitDownloadAsync(Video video, IReadOnlyList<VideoTimestamp> chapters, CancellationToken cancellationToken = default)
    {
        var (stamps, source) = VideoTimestamps.ForVideo(video);
        if (source != TimestampSource.Saved && chapters.Count > 0)
            stamps = chapters;
        if (stamps.Count == 0)
        {
            _logger.LogInformation("Video {VideoId} is not cut into clips: it has no timestamps", video.Id);
            return null;
        }

        List<string?> earlier;
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            earlier = (await context.Videos.AsNoTracking().Where(v => v.ClipOfVideoId == video.Id).ToListAsync(cancellationToken).ConfigureAwait(false))
                .Select(FileOf).ToList();
        if (earlier.Any(File.Exists))
        {
            _logger.LogInformation("Video {VideoId} is not cut into clips again: {Count} clips of it are in the library", video.Id, earlier.Count);
            return null;
        }

        return await CutClipsAsync(video, stamps, ExactCuts, null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TimeSpan?> GetDurationAsync(Video video, CancellationToken cancellationToken = default)
    {
        if (video.Duration is { } known && known > TimeSpan.Zero)
            return known;
        if (FileOf(video) is not { } file || !File.Exists(file))
            return null;

        var probe = await _mediaTool.ProbeAsync(file, _settings.FFmpegPath, cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("Probed the length of {Path}: {Duration}", file, (object?)probe?.Duration ?? "unknown");
        return probe?.Duration is { } probed && probed > TimeSpan.Zero ? probed : null;
    }

    public async Task<ClipsResult> CreateClipsAsync(Video video, IReadOnlyList<VideoTimestamp> clips, bool reEncode,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        var result = await CutClipsAsync(video, clips, reEncode, progress, cancellationToken).ConfigureAwait(false);
        if (result.Made.Count > 0 && _settings.Clips?.OpenFolder == true)
            ShowFile(result.Made[0].FilePath);
        return result;
    }

    private async Task<ClipsResult> CutClipsAsync(Video video, IReadOnlyList<VideoTimestamp> clips, bool reEncode,
        IProgress<string>? progress, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Create clips of video {VideoId} ({Path}): {Count} clips, ReEncode={ReEncode}",
            video.Id, video.FilePath ?? "", clips.Count, reEncode);
        if (Check(video) is { } problem)
            return ClipsResult.Failed(problem);
        if (clips.Count == 0)
            return ClipsResult.Failed(Loc.T("Clips.NoClipsChosen"));

        var ffmpeg = _mediaTool.ResolveFFmpegExecutable(_settings.FFmpegPath)!;
        var source = FileOf(video)!;
        var duration = await GetDurationAsync(video, cancellationToken).ConfigureAwait(false);
        var ranges = VideoTimestamps.WithEnds(clips, duration);
        var choices = _settings.Clips ?? new ClipSettings();
        var folder = VideoCutPlan.ClipsFolder(source, choices.Destination, DownloadService.AppDownloadFolder(_settings));
        var extension = Path.GetExtension(source);
        var made = new List<(VideoTimestamp Clip, TimeRange Range, string Path, string Title)>();
        var problems = new List<CutProblem>();

        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not make the clips folder {Folder}", folder);
            return ClipsResult.Failed(Loc.F("Clips.CouldNotMakeFolder", folder, ex.Message));
        }

        for (var i = 0; i < ranges.Count; i++)
        {
            // Stopped: the clips that are done stay, and go to the library like the others
            if (cancellationToken.IsCancellationRequested)
                break;
            var clip = ranges[i];
            if (string.IsNullOrWhiteSpace(clip.Title) && !string.IsNullOrWhiteSpace(choices.UntitledName))
                clip = clip with { Title = choices.UntitledName.Trim() };
            var end = clip.End ?? duration;
            var range = new TimeRange(clip.Start, end ?? clip.Start);
            var title = VideoCutPlan.ClipTitle(clip.Title, video.Title, range);
            if (end is { } e && e <= clip.Start)
            {
                problems.Add(new CutProblem(title, Loc.T("Clips.ClipIsEmpty")));
                continue;
            }

            progress?.Report(Loc.F("Clips.CuttingClip", i + 1, ranges.Count, title));
            var output = VideoCutPlan.UniquePath(Path.Combine(folder,
                VideoCutPlan.ClipFileName(i + 1, clip.Title, video.Title, range, extension, choices.NameFormat)));
            FfmpegRunResult run;
            try
            {
                run = await RunAsync(ffmpeg, VideoCutPlan.CutArguments(source, clip.Start, end, output, reEncode), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryDelete(output);
                break;
            }

            if (run.Succeeded && File.Exists(output) && new FileInfo(output).Length > 0)
            {
                made.Add((clip, end is null ? range : new TimeRange(clip.Start, end.Value), output, title));
                continue;
            }

            TryDelete(output);
            problems.Add(new CutProblem(title, FailureText(run)));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Create clips of video {VideoId} stopped after {Made} of {Count}", video.Id, made.Count, ranges.Count);
            problems.Add(new CutProblem(string.Empty, Loc.F("Clips.StoppedAfter", made.Count, ranges.Count)));
        }

        IReadOnlyList<MadeClip> entries = made.Count == 0 ? [] : await AddClipsToLibraryAsync(video, made).ConfigureAwait(false);
        _logger.LogInformation("Clips of video {VideoId}: {Made} made in {Folder}, {Failed} failed", video.Id, entries.Count, folder, problems.Count);
        return new ClipsResult(entries, problems, folder);
    }

    public async Task<SlicesResult> RemoveSlicesAsync(Video video, IReadOnlyList<VideoTimestamp> slices, bool reEncode,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Remove slices of video {VideoId} ({Path}): {Count} slices, ReEncode={ReEncode}",
            video.Id, video.FilePath ?? "", slices.Count, reEncode);
        if (Check(video) is { } problem)
            return SlicesResult.Failed(problem);

        var duration = await GetDurationAsync(video, cancellationToken).ConfigureAwait(false);
        if (duration is not { } length)
            return SlicesResult.Failed(Loc.T("Clips.LengthUnknown"));

        var removed = VideoCutPlan.Normalize(slices, length);
        if (removed.Count == 0)
            return SlicesResult.Failed(Loc.T("Clips.NoSlicesChosen"));
        var kept = VideoCutPlan.Kept(removed, length);
        if (kept.Count == 0)
            return SlicesResult.Failed(Loc.T("Clips.WholeVideoRemoved"));

        var ffmpeg = _mediaTool.ResolveFFmpegExecutable(_settings.FFmpegPath)!;
        var source = FileOf(video)!;
        var folder = Path.GetDirectoryName(source) ?? ".";
        var extension = Path.GetExtension(source);
        var work = VideoCutPlan.UniquePath(Path.Combine(folder, $".{Path.GetFileNameWithoutExtension(source)}{WorkFolderMarker}"));
        var newFile = Path.Combine(work, "result" + extension);

        try
        {
            Directory.CreateDirectory(work);
            var parts = new List<string>();
            for (var i = 0; i < kept.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(Loc.F("Clips.CuttingPart", i + 1, kept.Count));
                var part = kept.Count == 1 ? newFile : Path.Combine(work, $"part{i + 1:000}{extension}");
                var end = kept[i].End >= length ? (TimeSpan?)null : kept[i].End;
                var run = await RunAsync(ffmpeg, VideoCutPlan.CutArguments(source, kept[i].Start, end, part, reEncode), cancellationToken)
                    .ConfigureAwait(false);
                if (!run.Succeeded || !File.Exists(part))
                    return SlicesResult.Failed(FailureText(run));
                parts.Add(part);
            }

            if (parts.Count > 1)
            {
                progress?.Report(Loc.T("Clips.JoiningParts"));
                var list = Path.Combine(work, "parts.txt");
                await File.WriteAllTextAsync(list, VideoCutPlan.ConcatList(parts), cancellationToken).ConfigureAwait(false);
                var run = await RunAsync(ffmpeg, VideoCutPlan.ConcatArguments(list, newFile), cancellationToken).ConfigureAwait(false);
                if (!run.Succeeded)
                    return SlicesResult.Failed(FailureText(run));
            }

            if (!File.Exists(newFile) || new FileInfo(newFile).Length == 0)
                return SlicesResult.Failed(Loc.T("Clips.NoNewFile"));

            progress?.Report(Loc.T("Clips.ReplacingFile"));
            if (SwapIn(newFile, source) is { } swapProblem)
                return SlicesResult.Failed(swapProblem);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Remove slices of video {VideoId} cancelled; the video was not changed", video.Id);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            _logger.LogError(ex, "Could not remove slices of video {VideoId}; the video was not changed", video.Id);
            return SlicesResult.Failed(ex.Message);
        }
        finally
        {
            TryDeleteFolder(work);
        }

        var removedLength = removed.Aggregate(TimeSpan.Zero, (sum, r) => sum + r.Length);
        var newDuration = kept.Aggregate(TimeSpan.Zero, (sum, k) => sum + k.Length);
        await UpdateAfterSlicesAsync(video, removed, newDuration).ConfigureAwait(false);
        _logger.LogInformation("Removed {Count} slices ({Removed}) from video {VideoId}; it is now {Duration} long",
            removed.Count, removedLength, video.Id, newDuration);
        return new SlicesResult(true, null, removedLength, newDuration);
    }

    public async Task<string?> CutPartAsync(string source, TimeSpan start, TimeSpan? end, string output, bool reEncode,
        CancellationToken cancellationToken = default)
    {
        if (_mediaTool.ResolveFFmpegExecutable(_settings.FFmpegPath) is not { } ffmpeg)
            return Loc.T("Clips.NoFFmpeg");
        var length = (await _mediaTool.ProbeAsync(source, _settings.FFmpegPath, cancellationToken).ConfigureAwait(false))?.Duration;
        if (length > TimeSpan.Zero && start >= length)
            return $"it starts at {VideoTimestamps.FormatTime(start)}, and the video is only {VideoTimestamps.FormatTime(length.Value)} long";

        var pictures = new List<string>();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            // Without an output FFmpeg only lists the streams, and says so with an error
            var streams = MediaStreams.Read((await _runner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-i", source], cancellationToken).ConfigureAwait(false)).Error);
            string? picture = null;
            if (streams.Covers.Count > 0 && VideoCutPlan.NeedsPictureFile(output))
            {
                var image = output + ".cover";
                pictures.Add(image);
                if ((await RunAsync(ffmpeg, VideoCutPlan.PictureArguments(source, streams.Covers[0], image), cancellationToken).ConfigureAwait(false)).Succeeded)
                    picture = await PreparePictureAsync(image, output, pictures, cancellationToken).ConfigureAwait(false);
            }

            var run = await RunAsync(ffmpeg, VideoCutPlan.PartArguments(source, start, end, output, reEncode, streams, picture), cancellationToken).ConfigureAwait(false);
            if (run.Succeeded && File.Exists(output) && new FileInfo(output).Length > 0)
                return null;
            TryDelete(output);
            return FailureText(run);
        }
        catch (OperationCanceledException)
        {
            TryDelete(output);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogError(ex, "Could not cut a part out of {Source}", source);
            TryDelete(output);
            return ex.Message;
        }
        finally
        {
            pictures.ForEach(TryDelete);
        }
    }

    /// <summary>The cover as the new file needs it: a picture file to attach, or for Ogg one with the picture as a tag.</summary>
    private static async Task<string?> PreparePictureAsync(string image, string output, List<string> made, CancellationToken cancellationToken)
    {
        var data = await File.ReadAllBytesAsync(image, cancellationToken).ConfigureAwait(false);
        var isPng = data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']);
        var isJpeg = data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8]);
        if (!isPng && !isJpeg)
            return null;
        string file;
        if (VideoCutPlan.IsOgg(output))
        {
            file = output + ".ffmetadata";
            made.Add(file);
            await File.WriteAllTextAsync(file, VideoCutPlan.PictureTag(data, isPng ? "image/png" : "image/jpeg"), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            file = output + (isPng ? ".png" : ".jpg");
            made.Add(file);
            File.Move(image, file, overwrite: true);
        }

        return file;
    }

    /// <summary>
    /// Puts <paramref name="newFile"/> in place of <paramref name="original"/>: the original is renamed aside first and
    /// put back when the new file cannot take its place, then deleted. Returns why it failed, or null.
    /// </summary>
    internal string? SwapIn(string newFile, string original)
    {
        var backup = VideoCutPlan.UniquePath(original + BackupMarker);
        try
        {
            MoveFile(original, backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not move {Original} aside to replace it: {Error}", original, ex.Message);
            return Loc.F("Clips.FileInUse", ex.Message);
        }

        try
        {
            MoveFile(newFile, original);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not put the new file in place of {Original}; putting the original back", original);
            try
            {
                MoveFile(backup, original);
            }
            catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
            {
                _logger.LogError(restore, "Could not put the original back from {Backup}", backup);
                return Loc.F("Clips.OriginalKeptAt", backup, ex.Message);
            }

            return Loc.F("Clips.FileInUse", ex.Message);
        }

        try
        {
            File.Delete(backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("The new file is in place, but the original could not be deleted from {Backup}: {Error}", backup, ex.Message);
        }

        return null;
    }

    /// <summary>The video's file; a stored path that is not a full path is in the download folder.</summary>
    private string? FileOf(Video video) => LibraryVideoRemover.FullPath(video.FilePath, DownloadService.AppDownloadFolder(_settings));

    private string? Check(Video video)
    {
        if (!File.Exists(FileOf(video)))
            return Loc.T("Clips.NoFile");
        return IsFFmpegAvailable() ? null : Loc.T("Clips.NoFFmpeg");
    }

    private async Task<FfmpegRunResult> RunAsync(string ffmpeg, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        _logger.LogInformation("Running FFmpeg: {FFmpeg} {Arguments}", ffmpeg, string.Join(" ", arguments.Select(Quote)));
        var result = await _runner.RunAsync(ffmpeg, arguments, cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
            _logger.LogInformation("FFmpeg finished in {ElapsedMs} ms", watch.ElapsedMilliseconds);
        else
            _logger.LogWarning("FFmpeg failed in {ElapsedMs} ms (exit {ExitCode}): {Error}", watch.ElapsedMilliseconds, result.ExitCode, result.Error);
        return result;
    }

    private async Task<IReadOnlyList<MadeClip>> AddClipsToLibraryAsync(Video video,
        IReadOnlyList<(VideoTimestamp Clip, TimeRange Range, string Path, string Title)> made)
    {
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var now = DateTime.UtcNow;
        var entries = made.Select(m => (Made: m, Entry: new Video
        {
            Url = $"{video.Url}#clip={VideoCutPlan.Seconds(m.Range.Start)}-{VideoCutPlan.Seconds(m.Range.End)}",
            Title = m.Title.Length > 500 ? m.Title[..500] : m.Title,
            ThumbnailUrl = video.ThumbnailUrl,
            FilePath = m.Path,
            FileSizeBytes = new FileInfo(m.Path).Length,
            Duration = m.Range.Length > TimeSpan.Zero ? m.Range.Length : null,
            Format = video.Format,
            Quality = video.Quality,
            Uploader = video.Uploader,
            UploadDate = video.UploadDate,
            UploadDateFromFile = video.UploadDateFromFile,
            Status = Models.Data.DownloadStatus.Complete,
            CreatedAt = now,
            DownloadedAt = now,
            ChannelId = video.ChannelId,
            FolderId = video.FolderId,
            ClipOfVideoId = video.Id
        })).ToList();

        context.Videos.AddRange(entries.Select(e => e.Entry));
        await context.SaveChangesAsync().ConfigureAwait(false);
        return entries.Select(e => new MadeClip(e.Entry.Id, e.Entry.Title, e.Made.Path, e.Made.Range)).ToList();
    }

    private async Task UpdateAfterSlicesAsync(Video video, IReadOnlyList<TimeRange> removed, TimeSpan newDuration)
    {
        var (stamps, _) = VideoTimestamps.ForVideo(video);
        await using var context = await _contextFactory.CreateDbContextAsync().ConfigureAwait(false);
        var entry = await context.Videos.FirstOrDefaultAsync(v => v.Id == video.Id).ConfigureAwait(false);
        if (entry == null)
            return;

        entry.Duration = newDuration;
        entry.FileSizeBytes = FileOf(video) is { } file && File.Exists(file) ? new FileInfo(file).Length : entry.FileSizeBytes;
        entry.FileHash = null;
        // The saved slices are gone from the file, and their times would now cut something else
        entry.Slices = null;
        if (stamps.Count > 0)
            entry.Timestamps = VideoTimestamps.Serialize(VideoCutPlan.ShiftTimestamps(stamps, removed));
        await context.SaveChangesAsync().ConfigureAwait(false);

        video.Duration = entry.Duration;
        video.FileSizeBytes = entry.FileSizeBytes;
        video.FileHash = null;
        video.Timestamps = entry.Timestamps;
        video.Slices = null;
    }

    private static string FailureText(FfmpegRunResult run) =>
        string.IsNullOrWhiteSpace(run.Error) ? Loc.F("Clips.FFmpegExited", run.ExitCode) : run.Error;

    private static string Quote(string argument) => argument.Contains(' ') ? $"\"{argument}\"" : argument;

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not delete the unfinished clip {Path}: {Error}", path, ex.Message);
        }
    }

    private void TryDeleteFolder(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not delete the work folder {Path}: {Error}", path, ex.Message);
        }
    }
}
