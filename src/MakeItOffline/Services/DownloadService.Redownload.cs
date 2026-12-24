using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Re-downloads: what a download does with the video's old copy (<see cref="RedownloadKeeper"/>).</summary>
public partial class DownloadService
{
    /// <summary>Keeps the old copy of a video during its re-download; null in tests that need none.</summary>
    internal RedownloadKeeper? OldCopies { get; init; }

    /// <summary>Remembers the library entry before this download changes it.</summary>
    private async Task BeginRedownloadAsync(DownloadItem item, Video video, CancellationToken cancellationToken)
    {
        if (!item.IsRedownload || OldCopies == null)
            return;
        await OldCopies.BeginAsync(video, item.QueueId, cancellationToken);
        item.RedownloadedVideoId = video.Id;
    }

    /// <summary>The transfer starts: the old files make room for the new ones.</summary>
    private Task SetOldCopyAsideAsync(DownloadItem item, Video video) =>
        item.IsRedownload && OldCopies != null ? OldCopies.SetAsideAsync(video) : Task.CompletedTask;

    /// <summary>
    /// A re-download leaves yt-dlp's archive out, which lists the video already, and so does the download of a video
    /// that was marked as not downloaded. Not that of a video whose file was deleted: only a re-download gets it again.
    /// Called once every archive is added.
    /// </summary>
    private static void ApplyRedownload(OptionSet options, DownloadItem item, Video video)
    {
        if (item.IsRedownload ||
            (video.FileRemovedAt == null && (video.MarkedNotDownloadedAt != null || !string.IsNullOrEmpty(video.UnlinkedFilePath))))
            RedownloadKeeper.LeaveOutArchive(options);
    }

    /// <summary>Whether what yt-dlp reported is a new file; throws when not, so that the old copy goes back.</summary>
    private Task EnsureNewFileAsync(DownloadItem item, string? path, bool reused) =>
        item.RedownloadedVideoId is { } videoId && OldCopies != null
            ? OldCopies.EnsureNewFileAsync(videoId, path, reused)
            : Task.CompletedTask;

    /// <summary>The finished file yt-dlp wrote down, whose name is right in every alphabet.</summary>
    private void NoteMadeFile(DownloadItem item, string? path)
    {
        if (item.RedownloadedVideoId is { } videoId)
            OldCopies?.NoteMade(videoId, path);
    }

    /// <summary>Passes yt-dlp's lines on, and has the files it makes for a re-download written down.</summary>
    private IProgress<string> NoteMadeFiles(DownloadItem item, IProgress<string> output) =>
        item.RedownloadedVideoId is { } videoId && OldCopies is { } keeper ? new MadeFiles(output, path => keeper.NoteMade(videoId, path)) : output;

    private sealed partial class MadeFiles(IProgress<string> inner, Action<string> note) : IProgress<string>
    {
        public void Report(string value)
        {
            // Not a format of its own ("Talk.f140.m4a"), which becomes part of the finished file
            if (value != null && Made().Match(value) is { Success: true } match && match.Groups["path"].Value.Trim() is var path && !Piece().IsMatch(path))
                note(path);
            inner.Report(value!);
        }

        [GeneratedRegex(@"^\[(?:Merger|ffmpeg)\] Merging formats into ""(?<path>.+)""$|^\[\w+\] (?:Converting video from \S+ to \S+, )?Destination: (?<path>.+)$|^\[MoveFiles\] Moving file "".+"" to ""(?<path>.+)""$")]
        private static partial Regex Made();

        [GeneratedRegex(@"\.f[\w-]+\.\w+$")]
        private static partial Regex Piece();
    }

    /// <summary>
    /// The queue is done with a download, finished or not. Deletes the old copy of a re-download that worked, and puts
    /// it back after any other.
    /// </summary>
    internal async Task FinishRedownloadAsync(DownloadItem item, TerminalInstance terminal)
    {
        if (item.RedownloadedVideoId is not { } videoId || OldCopies == null)
            return;
        item.RedownloadedVideoId = null;
        var outcome = await OldCopies.FinishAsync(videoId, item.QueueId);
        if (outcome == RedownloadOutcome.PutBack)
            terminal.AppendLine(Loc.Saved("Redownload.OldFileBack"));
        else if (outcome == RedownloadOutcome.Waiting)
            terminal.AppendLine(Loc.Saved("Redownload.OldCopyLater"));
        _logger.LogInformation("Re-download ended: VideoId={VideoId}, Status={Status}, OldCopy={Outcome}", videoId, item.Status, outcome);
    }

    /// <summary>Puts back what a re-download had set aside when the app ended.</summary>
    internal Task RecoverRedownloadsAsync() => OldCopies?.RecoverAsync() ?? Task.CompletedTask;
}
