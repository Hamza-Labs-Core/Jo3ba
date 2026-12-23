using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>Downloads that are saved to disk only, see <see cref="Services.UnlistedDownloads"/>.</summary>
public partial class VideoRepository
{
    public async Task<UnlistedSourceDetails?> GetUnlistedSourceAsync(UnlistedSource source)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var playlist = source.PlaylistId is int playlistId
            ? await context.Playlists.AsNoTracking().Include(p => p.DownloadProfile).FirstOrDefaultAsync(p => p.Id == playlistId)
            : null;
        // A playlist's videos belong to the playlist's channel, as they would in the library
        var channel = (source.ChannelId ?? playlist?.ChannelId) is int channelId
            ? await context.Channels.AsNoTracking().Include(c => c.DownloadProfile).FirstOrDefaultAsync(c => c.Id == channelId)
            : null;
        if (channel == null && playlist == null)
            return null;

        var defaults = await WithFolderDefaultsAsync(context, [channel?.LibraryFolderId, playlist?.LibraryFolderId],
            DescribeSource(channel?.Name, playlist == null ? [] : [playlist.Name]),
            channel?.VpnRoute ?? playlist?.VpnRoute,
            channel?.DownloadProfile?.Name ?? playlist?.DownloadProfile?.Name);
        return new UnlistedSourceDetails(channel, playlist, defaults);
    }

    public async Task<IReadOnlySet<string>> GetUnlistedDownloadsAsync(int? channelId, int? playlistId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return (await context.UnlistedDownloads.AsNoTracking()
            .Where(d => d.ChannelId == channelId && d.PlaylistId == playlistId)
            .Select(d => d.Url)
            .ToListAsync()).ToHashSet(StringComparer.Ordinal);
    }

    public async Task AddUnlistedDownloadAsync(string url, UnlistedSource source)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        if (await context.UnlistedDownloads.AnyAsync(d => d.Url == url && d.ChannelId == source.ChannelId && d.PlaylistId == source.PlaylistId))
            return;
        context.UnlistedDownloads.Add(new UnlistedDownload
        {
            Url = url,
            ChannelId = source.ChannelId,
            PlaylistId = source.PlaylistId,
            DownloadedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
    }
}
