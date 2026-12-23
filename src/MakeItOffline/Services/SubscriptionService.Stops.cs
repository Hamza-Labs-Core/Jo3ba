using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Where a check stops reading a list, and the files it writes about the list itself.</summary>
public partial class SubscriptionService
{
    private readonly IDownloadRuleRepository? _rules;

    /// <summary>Tartube's data folder, where the videos of a channel without a folder of its own may go; tests set their own.</summary>
    internal Func<string?> TartubeLibraryFolder { get; set; } = Import.TartubeLocator.FindDataDirectory;

    private async Task<KnownVideoLimit> StartLimitAsync(Channel channel, int[] starts)
    {
        var limit = KnownVideoLimitFor(channel);
        return new KnownVideoLimit(limit, starts, await FindStopsAsync(channel.DownloadProfile, limit, channel.Id, null));
    }

    /// <summary>A playlist's check uses Settings' number when it is on for playlists too, else none.</summary>
    private async Task<KnownVideoLimit> StartLimitAsync(Playlist playlist)
    {
        var limit = _settings.StopPlaylistCheckAfterKnownVideos ? _settings.StopCheckAfterKnownVideos : 0;
        return new KnownVideoLimit(limit, null, await FindStopsAsync(playlist.DownloadProfile, limit, null, playlist.Id));
    }

    private async Task<CheckStops> FindStopsAsync(DownloadProfile? profile, int limit, int? channelId, int? playlistId)
    {
        var onDownloaded = profile?.BreakOnExisting == true;
        var onLeftOut = profile?.BreakOnReject == true;
        // The rules matter only to a check that counts videos or stops at one they leave out
        if (_rules == null || (limit <= 0 && !onLeftOut))
            return new CheckStops(onDownloaded);

        var leftOut = CheckStops.LeftOutBy(await _rules.GetEnabledAsync(), new RuleContext(channelId, playlistId, DateTime.UtcNow, FoundByCheck: true));
        return new CheckStops(onDownloaded, onLeftOut, _settings.CountFilteredVideosAsKnown, leftOut);
    }

    /// <summary>Counts the entry a playlist check just read: true when the check stops reading here.</summary>
    private bool StopsPlaylistCheck(KnownVideoLimit limit, Video video, bool downloaded, bool known, Playlist playlist, Action<string>? output)
    {
        if (!(downloaded ? limit.Downloaded() : limit.NotDownloaded(video, known)))
            return false;
        _logger.LogInformation("Check of playlist {PlaylistName} (ID: {PlaylistId}) does not read the rest: {Reason}",
            playlist.Name, playlist.Id, limit.StoppedMessage);
        output?.Invoke($"[{DateTime.Now:HH:mm:ss}] {limit.StoppedMessage}");
        return true;
    }

    /// <summary>The files a check writes about the channel itself; null when its profile does not ask for them.</summary>
    private async Task<PlaylistFiles?> PlaylistFilesAsync(Channel channel)
    {
        if (channel.DownloadProfile?.WritePlaylistMetafiles != true)
            return null;
        try
        {
            // The folder found is saved with the channel, as its first download does
            if (string.IsNullOrWhiteSpace(channel.DownloadFolder))
                channel.DownloadFolder = await _videoRepository.GetChannelFolderAsync(channel.Id, DownloadFolder, TartubeLibraryFolder());
        }
        catch (Exception ex)
        {
            _logger.LogWarning("The folder of channel {ChannelId} was not found for its own files: {Error}", channel.Id, ex.Message);
            return null;
        }

        return PlaylistFilesIn(channel.Name, channel.DownloadFolder, null);
    }

    private PlaylistFiles? PlaylistFilesOf(Playlist playlist) => playlist.DownloadProfile?.WritePlaylistMetafiles == true
        ? PlaylistFilesIn(playlist.Channel?.Name, playlist.Channel?.DownloadFolder, playlist.DownloadFolder)
        : null;

    /// <summary>
    /// The files in the folder downloads of the list go into. A folder that cannot be made (its drive is not connected)
    /// gives none: yt-dlp would end without the list.
    /// </summary>
    private PlaylistFiles? PlaylistFilesIn(string? channelName, string? channelFolder, string? playlistFolder)
    {
        var folder = Path.GetDirectoryName(DownloadService.OrganizeOutputPath(
            Path.Combine(DownloadFolder, "list"), DownloadFolder, channelName, channelFolder, playlistFolder));
        if (string.IsNullOrEmpty(folder) || PlaylistFiles.For(folder, _settings.Download) is not { } files)
            return null;
        try
        {
            Directory.CreateDirectory(folder);
            return files;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogWarning("The list's own files are not written, its folder is not available: {Folder}, Error={Error}", folder, ex.Message);
            return null;
        }
    }
}
