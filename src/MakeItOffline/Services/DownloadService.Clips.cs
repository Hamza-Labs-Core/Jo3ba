using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Cutting a finished download into clips, for custom downloads that ask for it (<see cref="CustomDownload.SplitIntoClips"/>).</summary>
public partial class DownloadService
{
    /// <summary>Cuts videos into clips; null (as in most tests) leaves them whole.</summary>
    public IVideoCutService? CutService { get; set; }

    /// <summary>
    /// Cuts the video that was just saved into clips at its timestamps. The download is complete whatever happens here:
    /// what went wrong is added to <paramref name="notes"/>.
    /// </summary>
    private async Task SplitIntoClipsAsync(CustomDownload? set, DownloadItem item, Video video, VideoData? data, OptionSet options,
        List<string> notes, TerminalInstance terminal, CancellationToken cancellationToken)
    {
        if (set is not { SplitIntoClips: true } || CutService is not { } cutter || item.SkipLibrary || video.Id <= 0)
            return;
        if (!string.IsNullOrWhiteSpace(item.DownloadSections) || item.IsLiveRecording)
        {
            _logger.LogInformation("Not cut into clips: only a part of the video was downloaded, VideoId={VideoId}", video.Id);
            return;
        }

        if (RemovesParts(options))
        {
            // The site's times no longer fit a file that parts were cut out of
            _logger.LogWarning("Not cut into clips: parts were removed while downloading, VideoId={VideoId}", video.Id);
            notes.Add(Loc.Saved("Clips.NotSplitPartsRemoved"));
            terminal.AppendLine(Loc.Saved("Clips.NotSplitPartsRemoved"));
            return;
        }

        item.ProgressInfo = Loc.Saved("Clips.Splitting");
        terminal.AppendLine(Loc.Saved("Clips.Splitting"));
        try
        {
            var result = await cutter.SplitDownloadAsync(video, ChaptersOf(data), cancellationToken);
            if (result == null)
            {
                terminal.AppendLine(Loc.Saved("Clips.NothingToSplit"));
                return;
            }

            terminal.AppendLine(Loc.Saved("Clips.SplitDone", result.Made.Count, result.Folder ?? string.Empty));
            foreach (var problem in result.Problems)
            {
                var text = Loc.InEnglish(string.IsNullOrEmpty(problem.Title) ? problem.Message : Loc.Together(problem.Title, ": ", problem.Message));
                notes.Add(Loc.Saved("Clips.SplitProblem", text));
                terminal.AppendLine(text);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Cutting video {VideoId} into clips was stopped", video.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not cut video {VideoId} into clips", video.Id);
            notes.Add(Loc.Saved("Clips.SplitProblem", ex.Message));
            terminal.AppendLine(ex.Message);
        }
    }

    /// <summary>Whether yt-dlp cut parts out of the file (SponsorBlock, or chapters left out).</summary>
    internal static bool RemovesParts(OptionSet options)
    {
        var text = options.ToString();
        return text.Contains("--sponsorblock-remove", StringComparison.Ordinal) || text.Contains("--remove-chapters", StringComparison.Ordinal);
    }

    private static IReadOnlyList<VideoTimestamp> ChaptersOf(VideoData? data) =>
        (data?.Chapters ?? []).Where(c => c.StartTime is >= 0)
        .Select(c => new VideoTimestamp(TimeSpan.FromSeconds(c.StartTime!.Value),
            c.EndTime > c.StartTime ? TimeSpan.FromSeconds(c.EndTime!.Value) : null, c.Title ?? string.Empty))
        .ToList();
}
