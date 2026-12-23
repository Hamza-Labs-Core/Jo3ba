using System;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Result of converting a channel subscription into a playlist or vice versa.
/// </summary>
public sealed record SubscriptionConversionResult(
    bool Success,
    int TargetId,
    string Name,
    int MovedVideoCount,
    string Message);

/// <summary>
/// Converts a subscribed Channel into a Playlist and back inside a single database transaction,
/// preserving settings (download folder, profile, VPN route, auto-download, auto-delete, library folder)
/// and video associations without touching any files on disk.
/// </summary>
public sealed class SubscriptionConversionService
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    public SubscriptionConversionService(
        IDbContextFactory<MakeItOfflineDbContext> contextFactory,
        ILoggerService? logger = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _logger = logger ?? LoggerService.ForContext<SubscriptionConversionService>();
    }

    /// <summary>Converts a <see cref="Channel"/> into a <see cref="Playlist"/> and moves its videos into <see cref="PlaylistVideo"/> links.</summary>
    public async Task<SubscriptionConversionResult> ConvertChannelToPlaylistAsync(int channelId)
    {
        _logger.LogInformation("Converting channel {ChannelId} to playlist", channelId);
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var channel = await context.Channels
            .Include(c => c.Videos)
            .FirstOrDefaultAsync(c => c.Id == channelId);

        if (channel == null)
        {
            _logger.LogWarning("Channel {ChannelId} not found for conversion", channelId);
            return new SubscriptionConversionResult(false, 0, string.Empty, 0, "Channel not found.");
        }

        // Reuse an existing playlist with the same URL if present, otherwise create a new one
        var playlist = await context.Playlists
            .Include(p => p.PlaylistVideos)
            .FirstOrDefaultAsync(p => p.Url == channel.Url);

        if (playlist == null)
        {
            playlist = new Playlist
            {
                Url = channel.Url,
                Name = channel.Name,
                PlaylistId = channel.ChannelId,
                Description = channel.Description,
                ThumbnailUrl = channel.ThumbnailUrl,
                DownloadFolder = channel.DownloadFolder,
                LibraryFolderId = channel.LibraryFolderId,
                AutoDelete = channel.AutoDelete,
                AutoDeleteOlderThanDays = channel.AutoDeleteOlderThanDays,
                IsSubscribed = channel.IsSubscribed,
                AutoDownload = channel.AutoDownload,
                AlwaysSimulate = channel.AlwaysSimulate,
                DontAddVideos = channel.DontAddVideos,
                LastChecked = channel.LastChecked,
                WholeListRead = channel.WholeListRead,
                LastCheckError = channel.LastCheckError,
                LastCheckWarnings = channel.LastCheckWarnings,
                VpnRoute = channel.VpnRoute,
                DownloadProfileId = channel.DownloadProfileId,
                CreatedAt = channel.CreatedAt
            };
            context.Playlists.Add(playlist);
            await context.SaveChangesAsync();
        }
        else
        {
            playlist.IsSubscribed = playlist.IsSubscribed || channel.IsSubscribed;
            playlist.AutoDownload = playlist.AutoDownload || channel.AutoDownload;
            playlist.AlwaysSimulate = playlist.AlwaysSimulate || channel.AlwaysSimulate;
            playlist.DontAddVideos = playlist.DontAddVideos || channel.DontAddVideos;
            playlist.DownloadFolder ??= channel.DownloadFolder;
            playlist.DownloadProfileId ??= channel.DownloadProfileId;
            playlist.LibraryFolderId ??= channel.LibraryFolderId;
            playlist.VpnRoute ??= channel.VpnRoute;
        }

        var existingVideoIds = playlist.PlaylistVideos.Select(pv => pv.VideoId).ToHashSet();
        var nextPosition = playlist.PlaylistVideos.Count > 0
            ? playlist.PlaylistVideos.Max(pv => pv.Position) + 1
            : 1;

        var orderedVideos = channel.Videos
            .OrderBy(v => v.UploadDate ?? v.CreatedAt)
            .ThenBy(v => v.Id)
            .ToList();

        var movedCount = 0;
        foreach (var video in orderedVideos)
        {
            if (existingVideoIds.Add(video.Id))
            {
                context.PlaylistVideos.Add(new PlaylistVideo
                {
                    PlaylistId = playlist.Id,
                    Playlist = playlist,
                    VideoId = video.Id,
                    Video = video,
                    Position = nextPosition++,
                    AddedAt = DateTime.UtcNow
                });
                movedCount++;
            }

            video.ChannelId = null;
        }

        // Detach any other playlists that pointed to this channel as parent
        var childPlaylists = await context.Playlists.Where(p => p.ChannelId == channel.Id).ToListAsync();
        foreach (var child in childPlaylists)
            child.ChannelId = null;

        await MoveUnlistedDownloadsAsync(context, new UnlistedSource(channel.Id, null), new UnlistedSource(null, playlist.Id));
        context.Channels.Remove(channel);
        await context.SaveChangesAsync();
        await transaction.CommitAsync();

        var message = $"Converted channel \"{playlist.Name}\" to playlist ({movedCount} video(s) preserved).";
        _logger.LogInformation("Converted channel {ChannelId} -> playlist {PlaylistId} ({Name}), Videos={Count}",
            channelId, playlist.Id, playlist.Name, movedCount);
        return new SubscriptionConversionResult(true, playlist.Id, playlist.Name, movedCount, message);
    }

    /// <summary>Converts a <see cref="Playlist"/> into a <see cref="Channel"/> and assigns its videos to the channel.</summary>
    public async Task<SubscriptionConversionResult> ConvertPlaylistToChannelAsync(int playlistId)
    {
        _logger.LogInformation("Converting playlist {PlaylistId} to channel", playlistId);
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var playlist = await context.Playlists
            .Include(p => p.PlaylistVideos)
                .ThenInclude(pv => pv.Video)
            .FirstOrDefaultAsync(p => p.Id == playlistId);

        if (playlist == null)
        {
            _logger.LogWarning("Playlist {PlaylistId} not found for conversion", playlistId);
            return new SubscriptionConversionResult(false, 0, string.Empty, 0, "Playlist not found.");
        }

        var channel = await context.Channels.FirstOrDefaultAsync(c => c.Url == playlist.Url);
        if (channel == null)
        {
            channel = new Channel
            {
                Url = playlist.Url,
                Name = playlist.Name,
                ChannelId = playlist.PlaylistId,
                Description = playlist.Description,
                ThumbnailUrl = playlist.ThumbnailUrl,
                DownloadFolder = playlist.DownloadFolder,
                LibraryFolderId = playlist.LibraryFolderId,
                AutoDelete = playlist.AutoDelete,
                AutoDeleteOlderThanDays = playlist.AutoDeleteOlderThanDays,
                IsSubscribed = playlist.IsSubscribed,
                AutoDownload = playlist.AutoDownload,
                AlwaysSimulate = playlist.AlwaysSimulate,
                DontAddVideos = playlist.DontAddVideos,
                LastChecked = playlist.LastChecked,
                WholeListRead = playlist.WholeListRead,
                LastCheckError = playlist.LastCheckError,
                LastCheckWarnings = playlist.LastCheckWarnings,
                VpnRoute = playlist.VpnRoute,
                DownloadProfileId = playlist.DownloadProfileId,
                CreatedAt = playlist.CreatedAt
            };
            context.Channels.Add(channel);
            await context.SaveChangesAsync();
        }
        else
        {
            channel.IsSubscribed = channel.IsSubscribed || playlist.IsSubscribed;
            channel.AutoDownload = channel.AutoDownload || playlist.AutoDownload;
            channel.AlwaysSimulate = channel.AlwaysSimulate || playlist.AlwaysSimulate;
            channel.DontAddVideos = channel.DontAddVideos || playlist.DontAddVideos;
            channel.DownloadFolder ??= playlist.DownloadFolder;
            channel.DownloadProfileId ??= playlist.DownloadProfileId;
            channel.LibraryFolderId ??= playlist.LibraryFolderId;
            channel.VpnRoute ??= playlist.VpnRoute;
        }

        var movedCount = 0;
        foreach (var pv in playlist.PlaylistVideos.OrderBy(x => x.Position))
        {
            if (pv.Video != null)
            {
                pv.Video.ChannelId = channel.Id;
                movedCount++;
            }
        }

        await MoveUnlistedDownloadsAsync(context, new UnlistedSource(null, playlist.Id), new UnlistedSource(channel.Id, null));
        context.PlaylistVideos.RemoveRange(playlist.PlaylistVideos);
        context.Playlists.Remove(playlist);
        await context.SaveChangesAsync();
        await transaction.CommitAsync();

        var message = $"Converted playlist \"{channel.Name}\" to channel ({movedCount} video(s) preserved).";
        _logger.LogInformation("Converted playlist {PlaylistId} -> channel {ChannelId} ({Name}), Videos={Count}",
            playlistId, channel.Id, channel.Name, movedCount);
        return new SubscriptionConversionResult(true, channel.Id, channel.Name, movedCount, message);
    }

    /// <summary>
    /// What was downloaded without a library row stays downloaded: its records move from the one source to the other,
    /// saved here, before the old source is deleted and takes the rest along.
    /// </summary>
    private async Task MoveUnlistedDownloadsAsync(MakeItOfflineDbContext context, UnlistedSource from, UnlistedSource to)
    {
        var known = (await context.UnlistedDownloads.Where(d => d.ChannelId == to.ChannelId && d.PlaylistId == to.PlaylistId)
            .Select(d => d.Url).ToListAsync()).ToHashSet(StringComparer.Ordinal);
        var moved = (await context.UnlistedDownloads.Where(d => d.ChannelId == from.ChannelId && d.PlaylistId == from.PlaylistId).ToListAsync())
            .Where(d => known.Add(d.Url)).ToList();
        foreach (var download in moved)
            (download.ChannelId, download.PlaylistId) = (to.ChannelId, to.PlaylistId);
        await context.SaveChangesAsync();
        if (moved.Count > 0)
            _logger.LogInformation("Moved {Count} downloads without a library row from {From} to {To}", moved.Count, from, to);
    }
}
