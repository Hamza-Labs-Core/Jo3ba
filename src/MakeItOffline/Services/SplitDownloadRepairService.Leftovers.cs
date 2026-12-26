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

/// <summary>A piece left beside the finished file of its video, and why it was kept (null: it was deleted). <paramref name="TryAgain"/>: that may pass.</summary>
public sealed record LeftoverPiece(string Path, string FinishedPath, long SizeBytes, string? Problem, bool TryAgain = false);

/// <summary>
/// The pieces yt-dlp left beside a finished video ("Talk.f251.mp4" next to "Talk.mp4"), for example of a download that was
/// interrupted and started again with other formats. They are deleted after a check; the finished file is looked at first.
/// </summary>
public sealed partial class SplitDownloadRepairService
{
    /// <summary>How much the length of the finished file and of a piece of it may differ.</summary>
    private static readonly TimeSpan LengthTolerance = TimeSpan.FromSeconds(5);

    /// <summary>A younger piece may be of a download that runs. Tests shorten it.</summary>
    internal TimeSpan LeftoverAge { get; init; } = TimeSpan.FromHours(1);

    // The folders in which a source had nothing more to do, by when they last changed: a folder can have 20,000 files
    private readonly ConcurrentDictionary<(int? Channel, int? Playlist, string Folder), DateTime> _lookedAt = new();

    /// <summary>
    /// Deletes the pieces beside the finished videos of a channel or playlist, and tells of each one deleted or kept. A piece
    /// that may still be needed is passed over: one the library uses, one of a video in the download queue, a new one, and
    /// all of them when a download profile keeps the pieces.
    /// </summary>
    internal async Task DeleteLeftoversAsync(int? channelId, int? playlistId, Action<LeftoverPiece> tell, CancellationToken cancellationToken = default)
    {
        if (_mediaTool.ResolveFFprobeExecutable(_settings.FFmpegPath) == null)
        {
            _logger.LogDebug("Leftover pieces not looked for: ffprobe was not found");
            return;
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if ((await context.DownloadProfiles.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(KeepsPieces) is { } keeping)
        {
            _logger.LogDebug("Leftover pieces not looked for: the profile {Profile} keeps them", keeping.Name);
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
            var key = (channelId, playlistId, folder.Key);
            DateTime changed;
            string[] files;
            try
            {
                changed = Directory.GetLastWriteTimeUtc(folder.Key);
                if (!Directory.Exists(folder.Key) || (_lookedAt.TryGetValue(key, out var before) && before == changed))
                    continue;
                files = Directory.GetFiles(folder.Key);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Leftover pieces not looked for in {Folder}: {Error}", folder.Key, ex.Message);
                continue;
            }

            var again = false;
            var pieces = files.Select(file => (File: file, Stem: StemOfPiece(file))).Where(piece => piece.Stem != null).ToList();
            if (pieces.Count > 0)
            {
                var finished = folder.GroupBy(v => Path.GetFileName(v.FilePath!), PathComparer).ToDictionary(g => g.Key, g => g.First(), PathComparer);
                foreach (var (piece, stem) in pieces)
                {
                    var name = MergedCandidateExtensions.Select(extension => stem + extension).FirstOrDefault(finished.ContainsKey);
                    if (name == null)
                        continue;
                    var video = finished[name];
                    var path = Path.Combine(folder.Key, name);
                    if (IsNew(piece) || files.Any(file => IsUnfinishedOf(file, stem!)) ||
                        await context.DownloadQueue.AnyAsync(q => q.Url == video.Url &&
                            (q.Status == DownloadStatus.Queued || q.Status == DownloadStatus.Downloading || q.Status == DownloadStatus.Paused), cancellationToken).ConfigureAwait(false))
                    {
                        again = true;
                        continue;
                    }

                    if (await IsUsedAsync(context, piece, video.Id, cancellationToken).ConfigureAwait(false))
                        continue;
                    var result = await DeleteLeftoverAsync(piece, path, cancellationToken).ConfigureAwait(false);
                    if (result == null)
                        continue;
                    again |= result.TryAgain;
                    tell(result);
                }
            }

            if (again)
                _lookedAt.TryRemove(key, out _);
            else
                _lookedAt[key] = changed;
        }
    }

    /// <summary>
    /// Deletes a piece when the finished file can take its place. Null when the piece is gone already.
    /// </summary>
    private async Task<LeftoverPiece?> DeleteLeftoverAsync(string piece, string finished, CancellationToken cancellationToken)
    {
        var size = SafeFileLength(piece);
        var finishedSize = SafeFileLength(finished);
        var problem = await WhyKeepAsync(piece, finished, cancellationToken).ConfigureAwait(false);
        var fits = problem == null;
        if (fits)
        {
            // A scan compares the files it read at its start with the library
            using var turn = await LibraryFileMoves.InBackgroundAsync().ConfigureAwait(false);
            if (!File.Exists(piece))
                return null;
            // Looking at the files takes time: they have to be the ones that were looked at
            if (finishedSize <= 0 || SafeFileLength(finished) != finishedSize || SafeFileLength(piece) != size)
                problem = "Merged file does not exist on disk; split files were kept.";
            else if (!TryDeleteFile(piece))
                problem = "The piece could not be deleted; it may be in use.";
        }

        if (problem == null)
            _logger.LogInformation("Deleted the leftover piece {File} ({Size}); the finished video is {Finished}", piece, DiskSpace.Format(size), finished);
        else
            _logger.LogInformation("Leftover piece kept: {File}: {Problem}", piece, problem);
        return new LeftoverPiece(piece, finished, size, problem, TryAgain: fits && problem != null);
    }

    /// <summary>Why a piece has to stay beside the finished file, or null when it is not needed.</summary>
    private async Task<string?> WhyKeepAsync(string piece, string finished, CancellationToken cancellationToken)
    {
        if (!File.Exists(finished))
            return "Merged file does not exist on disk; split files were kept.";
        if (await _mediaTool.ProbeAsync(finished, _settings.FFmpegPath, cancellationToken).ConfigureAwait(false) is not { Duration: { } length } whole)
            return "Merged file failed ffprobe check (corrupt or unreadable); split files were kept.";
        if (!whole.HasVideo)
            return "Merged file has no video stream; split files were kept.";
        if (!whole.HasAudio)
            return "Merged file has no audio stream; split files were kept.";
        if (await _mediaTool.ProbeAsync(piece, _settings.FFmpegPath, cancellationToken).ConfigureAwait(false) is not { Duration: { } pieceLength } part)
            return "The piece cannot be read; it was kept.";
        if (part.HasBoth)
            return "The piece is a video with sound of its own; it was kept.";
        // Another video can have the same title
        if ((length - pieceLength).Duration() > LengthTolerance)
            return $"The merged file and the piece differ in length ({length:hh\\:mm\\:ss} and {pieceLength:hh\\:mm\\:ss}); the piece was kept.";
        return part.Height > (whole.Height ?? 0) ? "The piece has a higher resolution than the merged file; it was kept." : null;
    }

    /// <summary>Whether the library has the piece as the file of a video, or as the unfinished file of another one.</summary>
    private static async Task<bool> IsUsedAsync(MakeItOfflineDbContext context, string piece, int owner, CancellationToken cancellationToken)
    {
        var pattern = AppPaths.FileNameLikePattern(Path.GetFileName(piece));
        var rows = await context.Videos.AsNoTracking()
            .Where(v => EF.Functions.Like(v.FilePath!, pattern, AppPaths.LikeEscape) || EF.Functions.Like(v.PartialFilePath!, pattern, AppPaths.LikeEscape))
            .Select(v => new { v.Id, v.FilePath, v.PartialFilePath }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Any(v => AppPaths.SameStoredPath(v.FilePath, piece) || (v.Id != owner && AppPaths.SameStoredPath(v.PartialFilePath, piece)));
    }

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

    private static bool IsUnfinishedOf(string file, string stem) =>
        Path.GetFileName(file) is var name && name.StartsWith(stem + ".", PathComparison) && IsTemporaryOrPartial(name);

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

    /// <summary>"Check &amp; Delete Splits" for a piece without a counterpart. The library already has the finished file, or does not know it.</summary>
    private async Task<SplitOriginalsCleanupResult> VerifyAndDeleteLeftoverAsync(SplitDownloadPair pair, CancellationToken cancellationToken)
    {
        var piece = pair.VideoPath.Length > 0 ? pair.VideoPath : pair.AudioPath;
        bool used;
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken))
            used = await IsUsedAsync(context, piece, owner: 0, cancellationToken);
        var problem = used ? "A video of the library uses the piece; it was kept." : null;
        var result = used ? null : await DeleteLeftoverAsync(piece, pair.ExistingMergedPath!, cancellationToken);
        problem ??= result?.Problem;
        return new SplitOriginalsCleanupResult(pair, problem == null, problem == null, problem == null && result != null ? 1 : 0,
            problem == null ? result?.SizeBytes ?? 0 : 0, MergedProbe: null, ErrorMessage: problem);
    }
}
