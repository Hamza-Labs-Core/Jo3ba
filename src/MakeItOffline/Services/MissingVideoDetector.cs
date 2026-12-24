using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Result of auditing the library for missing local files and uploader-removed/unavailable videos.
/// </summary>
/// <param name="RelinkedFiles">
/// Videos whose recorded file is gone but whose file was found under another name: with another extension (remuxed or
/// converted) or with the video's ID in its name. The library then points at that file.
/// </param>
public sealed record MissingVideoAuditResult(
    IReadOnlyList<int> MissingOnDiskIds,
    IReadOnlyList<int> UnavailableOnlineIds,
    IReadOnlyList<int> RestoredOnDiskIds,
    int CheckedLocalFiles,
    IReadOnlyList<RelinkedVideoFile>? RelinkedFiles = null)
{
    public int NewlyMarkedCount => MissingOnDiskIds.Count + UnavailableOnlineIds.Count;

    public IReadOnlyList<RelinkedVideoFile> Relinked => RelinkedFiles ?? [];
}

/// <summary>A video whose file is now <paramref name="NewPath"/> instead of <paramref name="OldPath"/>.</summary>
public sealed record RelinkedVideoFile(int VideoId, string OldPath, string NewPath);

/// <summary>
/// Detects videos that were removed/made private online by their uploader or whose downloaded file is missing on disk.
/// </summary>
public static class MissingVideoDetector
{
    public const string MissingOnDiskReason = "File not found on disk";
    public const string UnavailableOnlineReason = "Removed or unavailable online";

    /// <summary>Downloaded, but its channel or playlist no longer lists it.</summary>
    public const string RemovedFromListReason = "No longer listed by its channel or playlist";

    private static readonly string[] UnavailableErrorNeedles =
    [
        "video unavailable",
        "private video",
        "this video has been removed",
        "this video is no longer available",
        "account associated with this video has been terminated",
        "deleted video",
        "this video is private",
        "video is not available",
        "removed by the uploader",
        "copyright claim",
        "blocked it in your country",
        "marked as missing in tartube",
        "blocked or unavailable in tartube"
    ];

    /// <summary>
    /// Returns true when <paramref name="errorMessage"/> indicates the video was removed, deleted, made private,
    /// or otherwise became unavailable from its source.
    /// </summary>
    public static bool IsUnavailableError(string? errorMessage)
    {
        if (string.IsNullOrWhiteSpace(errorMessage))
            return false;

        foreach (var needle in UnavailableErrorNeedles)
        {
            if (errorMessage.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>Files a video can be saved as, or remuxed or converted to (audio files too, for audio downloads).</summary>
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mkv", ".mov", ".avi", ".flv", ".m4v", ".wmv", ".3gp", ".ogv", ".ts",
        ".m4a", ".mp3", ".opus", ".ogg", ".oga", ".wav", ".aac", ".flac", ".alac"
    };

    /// <summary>A piece yt-dlp downloads before joining video and audio: "title.f313.webm", "title.f137-1.mp4".</summary>
    private static readonly Regex FormatPiece = new(@"\.f\d+(-\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// The file a video went to when its recorded file is gone: in the same folder, the file of the same name with
    /// another media extension (remuxed, re-encoded or converted after the download: Tartube #714), else the one file
    /// with the video's ID in brackets in its name ("Title [abc123].mkv", renamed: Tartube #774). Unfinished pieces,
    /// files another library video uses (<paramref name="isTaken"/>) and choices of more than one file are never taken.
    /// Null when there is no such file, or the folder cannot be read.
    /// </summary>
    public static string? FindRenamedFile(string recordedPath, string? videoId,
        Func<string, IReadOnlyList<string>?> listFolder, Func<string, bool>? isTaken = null)
    {
        string? folder;
        try
        {
            folder = Path.GetDirectoryName(recordedPath);
        }
        catch (ArgumentException)
        {
            return null;
        }

        if (string.IsNullOrEmpty(folder) || listFolder(folder) is not { } files)
            return null;

        var stem = Path.GetFileNameWithoutExtension(recordedPath);
        var candidates = files
            .Where(f => MediaExtensions.Contains(Path.GetExtension(f)) && !FormatPiece.IsMatch(Path.GetFileNameWithoutExtension(f)))
            .Where(f => !string.Equals(f, recordedPath, StringComparison.OrdinalIgnoreCase))
            .Where(f => isTaken?.Invoke(f) != true)
            .ToList();

        var sameName = candidates
            .Where(f => string.Equals(Path.GetFileNameWithoutExtension(f), stem, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (sameName.Count == 1)
            return sameName[0];
        if (sameName.Count > 1 || string.IsNullOrEmpty(videoId))
            return null;

        var withId = candidates.Where(f => Data.ChannelFileFolders.IdFromFileName(f) == videoId).ToList();
        return withId.Count == 1 ? withId[0] : null;
    }

    /// <summary>The files directly in <paramref name="folder"/>, or null when it is not there or cannot be read.</summary>
    public static IReadOnlyList<string>? ListFolder(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetFiles(folder) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Audits a set of library videos in parallel to find:
    /// 1. Downloaded videos (not auto-deleted) whose <see cref="Video.FilePath"/> no longer exists on disk.
    /// 2. Failed videos whose <see cref="Video.ErrorMessage"/> indicates uploader removal / unavailability.
    /// 3. Videos previously marked missing on disk whose file has reappeared.
    /// 4. Downloaded videos whose file is gone but was found under another name (<paramref name="findRenamed"/>);
    ///    those are not missing.
    /// </summary>
    public static MissingVideoAuditResult Audit(
        IEnumerable<Video> videos,
        Func<string, bool>? fileExists = null,
        Func<Video, string?>? findRenamed = null)
    {
        var checkExists = fileExists ?? File.Exists;
        var list = videos as IList<Video> ?? videos.ToList();

        var relinked = new ConcurrentBag<RelinkedVideoFile>();
        var missingOnDisk = new ConcurrentBag<int>();
        var unavailableOnline = new ConcurrentBag<int>();
        var restoredOnDisk = new ConcurrentBag<int>();
        var checkedLocalFiles = 0;

        Parallel.ForEach(list, video =>
        {
            if (video.Status == DownloadStatus.Complete
                && video.FileRemovedAt == null
                && !string.IsNullOrWhiteSpace(video.FilePath))
            {
                System.Threading.Interlocked.Increment(ref checkedLocalFiles);
                bool exists;
                try
                {
                    exists = checkExists(video.FilePath);
                }
                catch
                {
                    exists = false;
                }

                string? renamed = null;
                if (!exists)
                {
                    try
                    {
                        renamed = findRenamed?.Invoke(video);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        renamed = null;
                    }
                }

                if (renamed != null)
                {
                    relinked.Add(new RelinkedVideoFile(video.Id, video.FilePath, renamed));
                }
                else if (!exists)
                {
                    if (!video.IsMissing)
                        missingOnDisk.Add(video.Id);
                }
                else if (video.IsMissing
                    && string.Equals(video.MissingReason, MissingOnDiskReason, StringComparison.OrdinalIgnoreCase))
                {
                    restoredOnDisk.Add(video.Id);
                }
            }
            else if (video.Status == DownloadStatus.Failed
                && !video.IsMissing
                && IsUnavailableError(video.ErrorMessage))
            {
                unavailableOnline.Add(video.Id);
            }
        });

        return new MissingVideoAuditResult(
            missingOnDisk.OrderBy(id => id).ToList(),
            unavailableOnline.OrderBy(id => id).ToList(),
            restoredOnDisk.OrderBy(id => id).ToList(),
            checkedLocalFiles,
            relinked.OrderBy(r => r.VideoId).ToList());
    }
}
