using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A piece left beside the finished file of its video, and why it was kept (null: it was deleted).</summary>
public sealed record LeftoverPiece(string Path, string FinishedPath, long SizeBytes, string? Problem);

/// <summary>
/// The pieces yt-dlp left beside a finished video ("Talk.f251.mp4" next to "Talk.mp4"), for example of a download that was
/// interrupted and started again with other formats. A name and a length prove nothing (another video can have the same
/// title), so a piece is deleted after a check only when its sound is heard in the finished video.
/// </summary>
public sealed partial class SplitDownloadRepairService
{
    /// <summary>How much the length of the finished file and of a piece of it may differ.</summary>
    private static readonly TimeSpan LengthTolerance = TimeSpan.FromSeconds(2);

    /// <summary>The parts of the sound that are compared, and how much earlier or later they may be.</summary>
    private static readonly TimeSpan ComparedPart = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ComparedShift = TimeSpan.FromMilliseconds(250);
    private const int ComparedPartsNeeded = 3;

    /// <summary>A younger piece may be of a download that runs. Tests shorten it.</summary>
    internal TimeSpan LeftoverAge { get; init; } = TimeSpan.FromHours(1);

    /// <summary>A program that hangs on a file must not hold up everything after it.</summary>
    internal TimeSpan ToolTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Whether a file waits to be converted or is being converted.</summary>
    internal Func<string, Task<bool>>? IsConverted { get; set; }

    // The folders without any piece, by when they last changed: a folder can have 20,000 files on a slow disk
    private readonly ConcurrentDictionary<string, DateTime> _withoutPieces = new();

    // What was found out about a pair of files; both are looked at again when one changes
    private readonly ConcurrentDictionary<string, (string Files, string Problem)> _compared = new();

    /// <summary>
    /// Deletes the pieces beside the finished videos of a channel or playlist, and tells of each one deleted or kept. A piece
    /// that may still be needed is passed over: see <see cref="MayBeNeededAsync"/>; so are all of them when a download
    /// profile keeps the pieces.
    /// </summary>
    internal async Task DeleteLeftoversAsync(int? channelId, int? playlistId, Action<LeftoverPiece> tell, CancellationToken cancellationToken = default)
    {
        if (_mediaTool.ResolveFFprobeExecutable(_settings.FFmpegPath) == null || !IsFFmpegAvailable())
        {
            _logger.LogDebug("Leftover pieces not looked for: FFmpeg was not found");
            return;
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await KeepingProfileAsync(context, cancellationToken).ConfigureAwait(false) is { } keeping)
        {
            _logger.LogDebug("Leftover pieces not looked for: the profile {Profile} keeps them", keeping);
            return;
        }

        var ofSource = channelId is { } channel
            ? context.Videos.Where(v => v.ChannelId == channel)
            : context.PlaylistVideos.Where(p => p.PlaylistId == playlistId).Select(p => p.Video);
        var videos = await ofSource.AsNoTracking().Where(v => v.Status == DownloadStatus.Complete && v.FilePath != null && v.FilePath != "")
            .Select(v => new { v.Id, v.Url, v.FilePath }).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var folder in videos.Where(v => Path.IsPathFullyQualified(v.FilePath!)).GroupBy(v => Path.GetDirectoryName(v.FilePath!)!, PathComparer))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (PiecesIn(folder.Key) is not { Pieces.Count: > 0 } found)
                continue;
            var finished = folder.GroupBy(v => Path.GetFileName(v.FilePath!), PathComparer).ToDictionary(g => g.Key, g => g.First(), PathComparer);
            foreach (var (piece, stem) in found.Pieces)
            {
                var names = MergedCandidateExtensions.Select(extension => stem + extension).Where(finished.ContainsKey).ToList();
                // With two finished videos of that name it is not known whose piece it is
                if (names.Count != 1 || found.Unfinished.Any(name => name.StartsWith(stem + ".", PathComparison)))
                    continue;
                var video = finished[names[0]];
                if (await DeleteLeftoverAsync(piece, Path.Combine(folder.Key, names[0]), new Owner(video.Id, video.Url), pictureToo: false, cancellationToken)
                        .ConfigureAwait(false) is { } result)
                    tell(result);
            }
        }
    }

    private sealed record Owner(int Id, string Url);

    /// <summary>The pieces in a folder with the name of their video, and the names of the unfinished files. Null when there is nothing to see.</summary>
    private (List<(string File, string Stem)> Pieces, List<string> Unfinished)? PiecesIn(string folder)
    {
        try
        {
            var changed = Directory.GetLastWriteTimeUtc(folder);
            if (!Directory.Exists(folder) || (_withoutPieces.TryGetValue(folder, out var before) && before == changed))
                return null;
            var files = Directory.GetFiles(folder);
            var pieces = files.Select(file => (File: file, Stem: StemOfPiece(file)!)).Where(piece => piece.Stem != null).ToList();
            if (pieces.Count == 0)
                _withoutPieces[folder] = changed;
            return (pieces, files.Select(file => Path.GetFileName(file)).Where(IsTemporaryOrPartial).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Leftover pieces not looked for in {Folder}: {Error}", folder, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Deletes a piece when the finished file can take its place. Null when the piece is gone, or may still be needed.
    /// </summary>
    private async Task<LeftoverPiece?> DeleteLeftoverAsync(string piece, string finished, Owner? owner, bool pictureToo, CancellationToken cancellationToken)
    {
        if (await MayBeNeededAsync(piece, owner, cancellationToken).ConfigureAwait(false))
            return null;
        var before = StateOf(piece, finished);
        var size = SafeFileLength(piece);
        var known = _compared.TryGetValue(piece, out var last) && last.Files == before + pictureToo;
        var (problem, lasting) = known ? (last.Problem, true) : await WhyKeepAsync(piece, finished, pictureToo, cancellationToken).ConfigureAwait(false);
        if (problem != null && lasting)
            _compared[piece] = (before + pictureToo, problem);
        if (problem == null)
        {
            // A scan can give the piece to a video, and a download can start: neither from here on
            using var turn = await LibraryFileMoves.InBackgroundAsync().ConfigureAwait(false);
            // Looking at the files takes time: they have to be the ones that were looked at
            if (!File.Exists(piece) || StateOf(piece, finished) != before || await MayBeNeededAsync(piece, owner, cancellationToken).ConfigureAwait(false))
                return null;
            if (!TryDeleteFile(piece))
                problem = "The piece could not be deleted; it may be in use.";
        }

        if (problem == null)
            _logger.LogInformation("Deleted the leftover piece {File} ({Size}); the finished video is {Finished}", piece, DiskSpace.Format(size), finished);
        else if (!known)
            _logger.LogInformation("Leftover piece kept: {File}: {Problem}", piece, problem);
        return new LeftoverPiece(piece, finished, size, problem);
    }

    private static string StateOf(string piece, string finished) =>
        $"{SafeFileLength(piece)} {File.GetLastWriteTimeUtc(piece).Ticks} {finished} {SafeFileLength(finished)} {File.GetLastWriteTimeUtc(finished).Ticks} ";

    /// <summary>
    /// Why a piece has to stay beside the finished file, or null when it is not needed; and whether that stays so while the
    /// files do. A piece that is only picture cannot be compared: it is judged by its length and size, and only
    /// <paramref name="pictureToo"/> when the user asked for it.
    /// </summary>
    private async Task<(string? Problem, bool Lasting)> WhyKeepAsync(string piece, string finished, bool pictureToo, CancellationToken cancellationToken)
    {
        if (!File.Exists(finished))
            return ("Merged file does not exist on disk; split files were kept.", false);
        if (await InTimeAsync(token => _mediaTool.ProbeAsync(piece, _settings.FFmpegPath, token), cancellationToken).ConfigureAwait(false) is not { Duration: { } pieceLength } part)
            return ("The piece cannot be read; it was kept.", false);
        if (part.HasBoth)
            return ("The piece is a video with sound of its own; it was kept.", true);
        if (!part.HasAudio && !pictureToo)
            return ("The piece is a picture without sound; it was kept. Repair Split can delete it.", true);
        if (await InTimeAsync(token => _mediaTool.ProbeAsync(finished, _settings.FFmpegPath, token), cancellationToken).ConfigureAwait(false) is not { Duration: { } length } whole)
            return ("Merged file failed ffprobe check (corrupt or unreadable); split files were kept.", false);
        if (!whole.HasVideo)
            return ("Merged file has no video stream; split files were kept.", true);
        if (!whole.HasAudio)
            return ("Merged file has no audio stream; split files were kept.", true);
        if ((length - pieceLength).Duration() > LengthTolerance)
            return ($"The merged file and the piece differ in length ({length:hh\\:mm\\:ss} and {pieceLength:hh\\:mm\\:ss}); the piece was kept.", true);
        if (!part.HasAudio)
            return (part.Height > (whole.Height ?? 0) ? "The piece has a higher resolution than the merged file; it was kept." : null, true);
        return await HasSoundOfAsync(finished, piece, length < pieceLength ? length : pieceLength, cancellationToken).ConfigureAwait(false) switch
        {
            true => (null, true),
            false => ("The merged file does not have the sound of the piece; the piece was kept.", true),
            null => ("The sound of the piece could not be compared; it was kept.", false)
        };
    }

    /// <summary>
    /// Compares short parts from the beginning to the last seconds. Null when they cannot be read or too few of them have
    /// any sound.
    /// </summary>
    private async Task<bool?> HasSoundOfAsync(string finished, string piece, TimeSpan length, CancellationToken cancellationToken)
    {
        var last = length - ComparedPart - TimeSpan.FromSeconds(1);
        if (last < ComparedPart * ComparedPartsNeeded)
            return null;
        var compared = 0;
        for (var i = 0; i <= 5; i++)
        {
            var start = ComparedShift + (last - ComparedShift) * (i / 5.0);
            var part = await InTimeAsync(token => _mediaTool.ReadSoundAsync(piece, start, ComparedPart, _settings.FFmpegPath, token), cancellationToken).ConfigureAwait(false);
            var within = await InTimeAsync(token => _mediaTool.ReadSoundAsync(finished, start - ComparedShift, ComparedPart + ComparedShift * 2, _settings.FFmpegPath, token),
                cancellationToken).ConfigureAwait(false);
            if (part == null || within == null || part.Length < SoundMatch.Rate)
                return null;
            if (SoundMatch.IsQuiet(part) && within.Length >= part.Length && SoundMatch.IsQuiet(within))
                continue;
            if (SoundMatch.Likeness(within, part) < SoundMatch.Same)
                return false;
            compared++;
        }

        return compared >= ComparedPartsNeeded ? true : null;
    }

    /// <summary>What a program found, or null when it took too long.</summary>
    private async Task<T?> InTimeAsync<T>(Func<CancellationToken, Task<T?>> run, CancellationToken cancellationToken) where T : class
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ToolTimeout);
        try
        {
            return await run(limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Looking at a leftover piece took longer than {Seconds} s", (int)ToolTimeout.TotalSeconds);
            return null;
        }
    }

    /// <summary>
    /// Whether a piece is new, waits to be converted, is recorded by the library (as a file of a video, also of one marked as
    /// not downloaded, or for a re-download), or its video waits in the download queue under any of its addresses.
    /// </summary>
    private async Task<bool> MayBeNeededAsync(string piece, Owner? owner, CancellationToken cancellationToken)
    {
        if (IsNew(piece) || (IsConverted != null && await IsConverted(piece).ConfigureAwait(false)))
            return true;
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var pattern = AppPaths.FileNameLikePattern(Path.GetFileName(piece)) + "%";
        var rows = await context.Videos.AsNoTracking()
            .Where(v => EF.Functions.Like(v.FilePath!, pattern, AppPaths.LikeEscape) || EF.Functions.Like(v.PartialFilePath!, pattern, AppPaths.LikeEscape) ||
                        EF.Functions.Like(v.UnlinkedFilePath!, pattern, AppPaths.LikeEscape) || EF.Functions.Like(v.SeparateFiles!, pattern, AppPaths.LikeEscape))
            .Select(v => new { v.Id, v.FilePath, v.PartialFilePath, v.UnlinkedFilePath, v.SeparateFiles }).ToListAsync(cancellationToken).ConfigureAwait(false);
        bool Same(string? stored) => AppPaths.SameStoredPath(stored, piece);
        if (rows.Any(v => Same(v.FilePath) || Same(v.UnlinkedFilePath) || (v.Id != owner?.Id && Same(v.PartialFilePath)) || SeparateFiles.Read(v.SeparateFiles).Any(Same)))
            return true;

        // Only while a re-download runs or was interrupted
        var copies = await context.RedownloadCopies.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        if (copies.Any(c => c.VideoId == owner?.Id || Same(c.FilePath) || SeparateFiles.Read(c.UnsavedFiles).Any(Same) ||
                            c.SetAside.Any(f => Same(f.From) || Same(f.Aside) || Same(f.BackAt))))
            return true;
        if (owner == null)
            return false;
        var id = DuplicateDetectionService.ExtractId(owner.Url);
        var queued = await context.DownloadQueue.AsNoTracking()
            .Where(q => q.Status == DownloadStatus.Queued || q.Status == DownloadStatus.Downloading || q.Status == DownloadStatus.Paused)
            .Select(q => q.Url).ToListAsync(cancellationToken).ConfigureAwait(false);
        return queued.Any(url => url == owner.Url || (id != null && DuplicateDetectionService.ExtractId(url) == id));
    }

    private static async Task<string?> KeepingProfileAsync(MakeItOfflineDbContext context, CancellationToken cancellationToken) =>
        (await context.DownloadProfiles.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(KeepsPieces)?.Name;

    internal static bool KeepsPieces(DownloadProfile profile) =>
        profile.KeepVideo || (profile.CustomArguments ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Any(a => a is "-k" or "--keep-video");

    /// <summary>"Talk" of "Talk.f251.mp4", null for a file that is no piece.</summary>
    private static string? StemOfPiece(string file)
    {
        var extension = Path.GetExtension(file);
        if ((!VideoExtensions.Contains(extension) && !AudioExtensions.Contains(extension)) || IsTemporaryOrPartial(Path.GetFileName(file)))
            return null;
        return FormatSuffixRegex().Match(Path.GetFileNameWithoutExtension(file)) is { Success: true } match ? match.Groups["stem"].Value : null;
    }

    /// <summary>yt-dlp can give a file the date of the video, so when it was made counts too.</summary>
    private bool IsNew(string file)
    {
        var newest = File.GetLastWriteTimeUtc(file) is var written && File.GetCreationTimeUtc(file) is var made && made > written ? made : written;
        return newest > DateTime.UtcNow - LeftoverAge;
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>The pieces in a folder that have no counterpart, but a finished file beside them, for the window Repair Split.</summary>
    private static IEnumerable<SplitDownloadPair> LeftoverRows(string folder, string stem, string finished, IEnumerable<ClassifiedPiece> pieces) =>
        pieces.Where(p => p.Role != StreamRole.Other).Select(p =>
        {
            var isVideo = p.Role == StreamRole.Video;
            return new SplitDownloadPair(folder, stem,
                VideoPath: isVideo ? p.Piece.Path : string.Empty,
                AudioPath: isVideo ? string.Empty : p.Piece.Path,
                VideoSizeBytes: isVideo ? p.Piece.SizeBytes : 0,
                AudioSizeBytes: isVideo ? 0 : p.Piece.SizeBytes,
                OutputPath: finished,
                OutputExtension: Path.GetExtension(finished),
                SplitPairSourceKind.Leftover,
                MergedFileAlreadyExists: true,
                ExistingMergedPath: finished,
                VideoProbe: isVideo ? p.Probe : null,
                AudioProbe: isVideo ? null : p.Probe,
                ExtraPiecePaths: []);
        });

    /// <summary>"Check &amp; Delete Splits" for a piece without a counterpart, with the same care as after a check.</summary>
    private async Task<SplitOriginalsCleanupResult> VerifyAndDeleteLeftoverAsync(SplitDownloadPair pair, CancellationToken cancellationToken)
    {
        SplitOriginalsCleanupResult Result(string? problem, long bytes = 0) =>
            new(pair, problem == null, problem == null, bytes > 0 ? 1 : 0, bytes, MergedProbe: null, ErrorMessage: problem);

        var piece = pair.VideoPath.Length > 0 ? pair.VideoPath : pair.AudioPath;
        var finished = pair.ExistingMergedPath!;
        if (!File.Exists(piece))
            return Result(null);
        Owner? owner;
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            var pattern = AppPaths.FileNameLikePattern(Path.GetFileName(finished));
            owner = (await context.Videos.AsNoTracking().Where(v => EF.Functions.Like(v.FilePath!, pattern, AppPaths.LikeEscape))
                    .Select(v => new { v.Id, v.Url, v.FilePath }).ToListAsync(cancellationToken))
                .Where(v => AppPaths.SameStoredPath(v.FilePath, finished)).Select(v => new Owner(v.Id, v.Url)).FirstOrDefault();
        }

        var unfinished = PiecesIn(pair.Folder)?.Unfinished.Any(name => name.StartsWith(pair.BaseStem + ".", PathComparison)) == true;
        var result = unfinished ? null : await DeleteLeftoverAsync(piece, finished, owner, pictureToo: true, cancellationToken);
        return result == null
            ? Result("The piece may still be needed by a download, a conversion or the library; it was kept.")
            : Result(result.Problem, result.Problem == null ? result.SizeBytes : 0);
    }
}
