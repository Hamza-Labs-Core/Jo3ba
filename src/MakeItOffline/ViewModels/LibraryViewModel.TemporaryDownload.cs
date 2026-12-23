using System;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>"Download temporarily" (LI25): a listed video into the Temporary folder, its entry stays when that is emptied.</summary>
public partial class LibraryViewModel
{
    /// <summary>One video (from its menu) or the selected ones: those not downloaded yet join the queue.</summary>
    [RelayCommand]
    private async Task DownloadTemporarilyAsync(Video? video)
    {
        var chosen = ChosenVideos(video);
        if (chosen.Count == 0)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "DownloadTemporarily", Count = chosen.Count, FromMenu = video != null });
        var videos = chosen.Where(v => v.CanDownloadTemporarily).ToList();
        if (videos.Count == 0)
        {
            ShowResult(Loc.T("Library.NothingToDownloadTemporarily"));
            return;
        }

        if (WatchQueue() is not { } queue)
        {
            _logger.LogError("Cannot queue {Count} videos: the download queue is not available", videos.Count);
            ShowResult(Loc.T("DownloadAndWatch.NoQueue"), isError: true);
            return;
        }

        var queued = 0;
        foreach (var item in videos)
        {
            try
            {
                await queue.RemoveEndedAsync(item.Url);
                await AddTemporaryAsync(queue, item, DownloadPriority.Normal);
                queued++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not queue video {VideoId} for the Temporary folder", item.Id);
            }
        }

        if (video == null)
            SelectedVideos.Clear();
        ShowResult(Loc.F("Library.QueuedTemporarily", queued, chosen.Count), isError: queued == 0);
    }

    private Task AddTemporaryAsync(IDownloadQueueManager queue, Video video, DownloadPriority priority) =>
        queue.AddToQueueAsync(video.Url, priority, null, null, null, false, TemporaryVideos.Folder, new DownloadChoices(IsTemporary: true));
}
