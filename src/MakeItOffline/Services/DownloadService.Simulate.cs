using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// A download of a video with "Always simulate" on (<see cref="AlwaysSimulate"/>), or one that only puts the video in the
/// library (<see cref="DownloadItem.CheckOnly"/>): only its details are fetched.
/// </summary>
public partial class DownloadService
{
    /// <summary>
    /// Fetches the video's details on the download's route, with its login and profile, and saves them in the library.
    /// The video keeps its file and its status. Returns true with <see cref="DownloadItem.CheckedOnly"/> set, or false
    /// with the error when the details could not be fetched.
    /// </summary>
    private async Task<bool> CheckInsteadAsync(
        DownloadItem item,
        SimulatedDownload simulated,
        DownloadProfile? profile,
        TerminalInstance terminal,
        string? activeRoute,
        CancellationToken cancellationToken)
    {
        SyncRunnerSettings();
        SyncThrottleCapacity();
        terminal.AppendLine(AttemptHeader(item, item.LatestAttempt, activeRoute));
        terminal.AppendLine($"URL: {item.Url}");
        terminal.AppendLine(simulated.AddsToLibrary
            ? "Added to the library without downloading: only the details are fetched, no file is downloaded."
            : "Always simulate is on: only the details are fetched, no file is downloaded.");
        _logger.LogInformation("Checking instead of downloading: VideoId={VideoId}, URL={Url}, SwitchOf={Parent}, VpnRoute={VpnRoute}",
            simulated.VideoId, item.Url, simulated.AddsToLibrary ? "(added to the library only)" : simulated.Parent ?? "(the video)", activeRoute ?? VpnRoutes.Direct);

        AppliedLogin? login = null;
        var throttled = false;
        try
        {
            await _throttle.WaitAsync(cancellationToken);
            throttled = true;
            item.ErrorType = YtDlpErrorType.Unknown;
            item.Status = Models.DownloadStatus.Downloading;
            item.ProgressInfo = Loc.T("MainWindow.FetchingInfo");

            profile ??= await FindChosenProfileAsync(item);
            if (profile == null && await _videoRepository.GetByUrlAsync(item.Url) is { } video)
                (profile, _) = await FindLibraryProfileAsync(item, video);
            item.SkipListAfterErrors = ProfileAdvancedOptions.ErrorsBeforeSkipping(profile);
            var options = BuildFetchOptions(profile);
            if (simulated.AddsToLibrary)
            {
                // A video opened from a playlist is that video; a stream that has not started has details but no formats yet
                options.NoPlaylist = true;
                options.AddCustomOption("--ignore-no-formats-error", true);
            }

            login = profile?.OnlyCustomArguments == true ? null : await ApplyAuthenticationOptions(item.Url, options);
            ApplyListProxy(options, item);
            VpnRoutes.Apply(options, _settings.VpnGateways, activeRoute);

            // As in Tartube, a check reads comments only for a video that has none yet
            var withComments = CommentThreads.WantedByChecks(_settings) && !await _videoRepository.AreCommentsReadAsync(simulated.VideoId);
            if (withComments)
                VideoComments.AddFetchOptions(options, _settings.Download.MaxComments);

            var fetched = await FetchMetadataAsync(item.Url, options, activeRoute, cancellationToken, withComments);
            cancellationToken.ThrowIfCancellationRequested();
            if (fetched is not { Success: true, Data: { } data })
            {
                var error = YtDlpDiagnostics.FatalLine(fetched?.ErrorOutput) ?? "The video's details could not be fetched";
                FailCheck(item, terminal, ParseYtDlpError(fetched?.ErrorOutput, item.Url), LoginConfigFiles.Redact(error, login?.Secret));
                return false;
            }

            if (simulated is { AddsToLibrary: true, VideoId: 0 })
            {
                if (data.ResultType == MetadataType.Playlist)
                {
                    FailCheck(item, terminal, YtDlpErrorType.ExtractorError, Loc.Saved("Queue.CannotAddAList"));
                    return false;
                }

                simulated = simulated with { VideoId = await AddCheckedVideoAsync(item, data) };
            }

            if (withComments)
                await StoreCommentsAsync(simulated.VideoId, VideoComments.FromFetched(data.Comments));
            await SaveCheckedDetailsAsync(item, simulated, data, activeRoute);
            if (profile?.ForceWriteArchive == true)
                await ListInArchiveAsync(item.Url, data, terminal);
            terminal.AppendLine(new string('-', 50));
            terminal.AppendLine(item.ProgressInfo);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Pausing, and closing the application, set their own status first
            if (item.Status == Models.DownloadStatus.Downloading)
            {
                item.Status = Models.DownloadStatus.Cancelled;
                item.ProgressInfo = "Cancelled";
            }

            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Checking instead of downloading failed: VideoId={VideoId}, URL={Url}", simulated.VideoId, item.Url);
            FailCheck(item, terminal, ParseYtDlpError([ex.Message], item.Url), LoginConfigFiles.Redact(ex.Message, login?.Secret));
            return false;
        }
        finally
        {
            LoginConfigFiles.Delete(login?.ConfigFile);
            LoginConfigFiles.Delete(login?.OtherConfigFile);
            if (throttled)
                _throttle.Release();
        }
    }

    /// <summary>Puts a video that was only checked in the library, not downloaded, with the profile chosen for it.</summary>
    private async Task<int> AddCheckedVideoAsync(DownloadItem item, VideoData data)
    {
        var video = new Video
        {
            Url = item.Url,
            Title = string.IsNullOrWhiteSpace(data.Title) ? item.Url : data.Title,
            Status = Models.Data.DownloadStatus.Queued,
            DownloadProfileId = item.ProfileId,
            FolderId = await ChosenFolderAsync(item),
            CreatedAt = DateTime.UtcNow
        };
        KeepLiveStatus(video, data, LiveStatusText.FromVideoData(data));
        await MarkFavoriteOfFolderAsync(item, video);
        var added = await _videoRepository.AddAsync(video);
        _logger.LogInformation("Added to the library without downloading: VideoId={VideoId}, URL={Url}, LiveStatus={LiveStatus}", added.Id, item.Url, video.LiveStatus);
        return added.Id;
    }

    private async Task SaveCheckedDetailsAsync(DownloadItem item, SimulatedDownload simulated, VideoData data, string? activeRoute)
    {
        await _videoRepository.UpdateMetadataAsync(simulated.VideoId, MetadataRefreshService.UpdateFrom(data, activeRoute == null));
        if (!string.IsNullOrWhiteSpace(data.Title))
            item.Title = data.Title;
        item.ErrorMessage = string.Empty;
        item.Warnings = string.Empty;
        item.ProgressInfo = Loc.InEnglish(simulated.Reason);
        item.CompletedDate = DateTime.Now;
        // Before the status: whoever sees the status change knows that nothing was cancelled
        item.CheckedOnly = true;
        item.Status = Models.DownloadStatus.Cancelled;
        _logger.LogInformation("Checked only, no file downloaded: VideoId={VideoId}, Title={Title}, URL={Url}",
            simulated.VideoId, data.Title ?? item.Title, item.Url);
    }

    /// <summary>
    /// The profile's --force-write-archive: the checked video is listed in the download archive (when Settings use one)
    /// as if it had been downloaded, so later downloads skip it. A file that cannot be written does not fail the check.
    /// </summary>
    private async Task ListInArchiveAsync(string url, VideoData data, TerminalInstance terminal)
    {
        if (_settings.Download is not { UseDownloadArchive: true } settings ||
            string.IsNullOrWhiteSpace(data.ID) || string.IsNullOrWhiteSpace(data.ExtractorKey))
            return;

        try
        {
            var path = settings.ResolveDownloadArchivePath() ?? DownloadArchive.PathBeside(await OutputOfAsync(url));
            if (path == null)
                return;
            var added = DownloadArchive.Add(path, data.ExtractorKey, data.ID);
            _logger.LogInformation("Checked video {Outcome} the download archive (profile): VideoId={VideoId}, Archive={Archive}",
                added ? "listed in" : "was already in", data.ID, path);
            terminal.AppendLine(added ? $"Listed in the download archive: {path}" : $"Already in the download archive: {path}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Checked video not listed in the download archive: VideoId={VideoId}, Error={Error}", data.ID, ex.Message);
            terminal.AppendLine($"Not listed in the download archive: {ex.Message}");
        }
    }

    /// <summary>Where a download of the library's video would be saved.</summary>
    private async Task<string> OutputOfAsync(string url)
    {
        var video = await _videoRepository.GetByUrlAsync(url);
        var channelFolder = video?.Channel?.DownloadFolder;
        if (string.IsNullOrWhiteSpace(channelFolder) && video?.ChannelId is int channelId)
            channelFolder = await _videoRepository.GetChannelFolderAsync(channelId, DownloadFolder, TartubeLibraryFolder());
        var playlistFolder = video != null && string.IsNullOrWhiteSpace(channelFolder)
            ? await _videoRepository.GetPlaylistDownloadFolderAsync(video.Id)
            : null;
        return OrganizeOutputPath(Path.Combine(DownloadFolder, "%(title)s.%(ext)s"), DownloadFolder, video?.Channel?.Name, channelFolder, playlistFolder);
    }

    private void FailCheck(DownloadItem item, TerminalInstance terminal, YtDlpErrorType errorType, string error)
    {
        item.Status = Models.DownloadStatus.Failed;
        item.ErrorType = errorType;
        item.ErrorMessage = ErrorMessageProvider.DescribeYtDlpFailure(errorType, error);
        item.ProgressInfo = "Failed";
        terminal.AppendLine($"Check FAILED [{errorType}]: {error}");
        _logger.LogWarning("Checking instead of downloading failed: URL={Url}, ErrorType={ErrorType}, Error={Error}", item.Url, errorType, error);
    }

    /// <summary>The profile the library gives the video: its own, its channel's, a playlist's, then a library folder's.</summary>
    private async Task<(DownloadProfile? Profile, string? From)> FindLibraryProfileAsync(DownloadItem item, Video video)
    {
        if (video.DownloadProfile != null)
            return (video.DownloadProfile, "video");
        if (video.Channel?.DownloadProfile != null)
            return (video.Channel.DownloadProfile, "channel");
        if (video.Id > 0 && await _videoRepository.GetPlaylistProfileAsync(video.Id) is { } playlist)
            return (playlist.Profile, $"playlist '{playlist.PlaylistName}'");
        if (item.UnlistedPlaylist is { DownloadProfile: { } unlisted } from)
            return (unlisted, $"playlist '{from.Name}'");
        return item.LibraryDefaults?.FolderProfile is { } folder ? (folder, "library folder") : (null, null);
    }
}
