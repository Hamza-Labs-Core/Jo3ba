using System;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Downloads of a channel or playlist that adds no videos to the library (<see cref="UnlistedDownloads"/>).</summary>
public partial class DownloadService
{
    /// <summary>
    /// Gives the unsaved video its channel and playlist, so the download uses their folder, profile and file names.
    /// </summary>
    private async Task UseUnlistedSourceAsync(DownloadItem item, Video video)
    {
        if (item.Unlisted is not { } source)
            return;

        var found = await _videoRepository.GetUnlistedSourceAsync(source);
        item.UnlistedPlaylist = found?.Playlist;
        video.Channel = found?.Channel;
        video.ChannelId = found?.Channel?.Id;
        _logger.LogInformation("Saved to disk only, the source adds no videos to the library: Url={Url}, Source={Source}",
            item.Url, found?.Defaults.Source ?? "(removed)");
    }

    private static PlaylistPlace? UnlistedPlace(DownloadItem item) => item.UnlistedPlaylist is { } playlist
        ? new PlaylistPlace(playlist.Id, playlist.Name, item.Unlisted!.Position, playlist.FileNameRules)
        : null;

    /// <summary>Remembers a finished unlisted download. The file is saved already: a failure only means it can be listed again.</summary>
    private async Task RememberUnlistedAsync(DownloadItem item)
    {
        if (item.Unlisted is not { } source)
            return;

        try
        {
            await _videoRepository.AddUnlistedDownloadAsync(item.Url, source);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not remember the download of {Url}; the next check lists it again", item.Url);
        }
    }
}
