using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository implementation for Channel entity operations.
/// Uses DbContextFactory to create short-lived DbContext instances per operation
/// for thread-safe concurrent access.
/// </summary>
public class ChannelRepository : IChannelRepository
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;

    public ChannelRepository(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task<Channel?> GetByIdAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Channels
            .AsNoTracking()
            // Without its videos: a check reads the channel several times, and it can have thousands of them.
            // A check reads the profile's playlist range when the channel has none
            .Include(c => c.DownloadProfile)
            .FirstOrDefaultAsync(c => c.Id == id);
    }

    public async Task<Channel?> GetByUrlAsync(string url)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Channels
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Url == url);
    }

    public async Task<Channel?> GetByChannelIdAsync(string channelId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Channels
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.ChannelId == channelId);
    }

    public async Task<Channel?> FindExistingAsync(string? channelId, string url)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        if (!string.IsNullOrWhiteSpace(channelId))
        {
            var byId = await context.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.ChannelId == channelId);
            if (byId != null)
                return byId;
        }

        // Addresses are compared in their plain form, which SQL cannot do; only the addresses are read
        var key = Services.SubscriptionUrls.Key(url);
        var addresses = await context.Channels.AsNoTracking()
            .Select(c => new { c.Id, c.Url, c.ExtraUrls })
            .ToListAsync();
        var match = addresses.FirstOrDefault(c =>
            Channel.ParseUrls(c.Url + "\n" + c.ExtraUrls).Any(u => Services.SubscriptionUrls.Key(u) == key));
        return match == null ? null : await context.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == match.Id);
    }

    public async Task SaveManyAsync(IReadOnlyCollection<Channel> added, IReadOnlyCollection<Channel> changed)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        context.Channels.AddRange(added);
        foreach (var channel in changed)
            context.Entry(channel).State = EntityState.Modified;
        await context.SaveChangesAsync();
    }

    public async Task<IEnumerable<Channel>> GetAllAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Channels
            .AsNoTracking()
            .OrderBy(c => c.Name)
            .ToListAsync();
    }

    public async Task<IEnumerable<Channel>> GetSubscribedAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Channels
            .AsNoTracking()
            .Include(c => c.DownloadProfile)
            .Where(c => c.IsSubscribed)
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync();
    }

    public async Task SetDownloadProfileAsync(int channelId, int? profileId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        if (profileId is int id && !await context.DownloadProfiles.AnyAsync(profile => profile.Id == id))
            throw new ArgumentException($"The download profile {id} does not exist; it may have been deleted.", nameof(profileId));

        // Only this column: the folder, addresses and route are never touched
        var changed = await context.Channels
            .Where(item => item.Id == channelId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.DownloadProfileId, profileId));
        if (changed == 0)
            throw new InvalidOperationException($"Channel not found: ID {channelId}");
    }

    public async Task SetFileNamesAsync(int channelId, Models.FileNameRules? rules)
    {
        var json = rules?.ToJson();
        await using var context = await _contextFactory.CreateDbContextAsync();
        // Only this column
        var changed = await context.Channels
            .Where(item => item.Id == channelId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.FileNames, json));
        if (changed == 0)
            throw new InvalidOperationException($"Channel not found: ID {channelId}");
    }

    public async Task SetDownloadFolderAsync(int channelId, string? downloadFolder)
    {
        var normalized = string.IsNullOrWhiteSpace(downloadFolder) ? null : downloadFolder.Trim();
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Channels
            .Where(item => item.Id == channelId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.DownloadFolder, normalized));
        if (changed == 0)
            throw new InvalidOperationException($"Channel not found: ID {channelId}");
    }

    public async Task SetSwitchesAsync(int channelId, bool dontCheck, bool dontDownload)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Channels
            .Where(item => item.Id == channelId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.DontCheck, dontCheck)
                .SetProperty(item => item.DontDownload, dontDownload)
                .SetProperty(item => item.DontAddVideos, item => item.DontAddVideos && !dontCheck && !dontDownload));
        if (changed == 0)
            throw new InvalidOperationException($"Channel not found: ID {channelId}");
    }

    public async Task SetDontAddVideosAsync(int channelId, bool dontAddVideos)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Channels
            .Where(item => item.Id == channelId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.DontAddVideos, dontAddVideos)
                .SetProperty(item => item.DontCheck, item => item.DontCheck && !dontAddVideos)
                .SetProperty(item => item.DontDownload, item => item.DontDownload && !dontAddVideos)
                .SetProperty(item => item.AlwaysSimulate, item => item.AlwaysSimulate && !dontAddVideos));
        if (changed == 0)
            throw new InvalidOperationException($"Channel not found: ID {channelId}");
    }

    public async Task SetAlwaysSimulateAsync(int channelId, bool alwaysSimulate)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Channels
            .Where(item => item.Id == channelId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.AlwaysSimulate, alwaysSimulate)
                .SetProperty(item => item.DontAddVideos, item => item.DontAddVideos && !alwaysSimulate));
        if (changed == 0)
            throw new InvalidOperationException($"Channel not found: ID {channelId}");
    }

    public async Task SetPlaylistRangeAsync(int channelId, Models.PlaylistRange range)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Channels
            .Where(item => item.Id == channelId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.PlaylistStart, range.Start)
                .SetProperty(item => item.PlaylistEnd, range.End)
                .SetProperty(item => item.MaxNewDownloads, range.MaxNew)
                .SetProperty(item => item.PlaylistItems, range.Items));
        if (changed == 0)
            throw new InvalidOperationException($"Channel not found: ID {channelId}");
    }

    public async Task SetVpnRouteAsync(int channelId, string? vpnRoute)
    {
        var normalized = string.IsNullOrWhiteSpace(vpnRoute) ? null : vpnRoute.Trim();
        var clearRemote = !string.IsNullOrWhiteSpace(normalized) && !Services.VpnRoutes.IsDirect(normalized);
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = clearRemote
            ? await context.Channels
                .Where(item => item.Id == channelId)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(item => item.VpnRoute, normalized)
                    .SetProperty(item => item.ThumbnailUrl, (string?)null)
                    .SetProperty(item => item.BannerUrl, (string?)null))
            : await context.Channels
                .Where(item => item.Id == channelId)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.VpnRoute, normalized));
        if (changed == 0)
            throw new InvalidOperationException($"Channel not found: ID {channelId}");
    }

    public async Task UpdateMediaPathsAsync(int channelId, string? thumbnailFilePath, string? bannerFilePath)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var channel = await context.Channels.FirstOrDefaultAsync(c => c.Id == channelId);
        if (channel == null)
            return;

        var modified = false;
        if (!string.IsNullOrWhiteSpace(thumbnailFilePath) && channel.ThumbnailFilePath != thumbnailFilePath)
        {
            channel.ThumbnailFilePath = thumbnailFilePath;
            modified = true;
        }

        if (!string.IsNullOrWhiteSpace(bannerFilePath) && channel.BannerFilePath != bannerFilePath)
        {
            channel.BannerFilePath = bannerFilePath;
            modified = true;
        }

        if (modified)
            await context.SaveChangesAsync();
    }

    public async Task<Models.ChannelStatistics> GetChannelStatisticsAsync(int channelId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        var channelInfo = await context.Channels
            .AsNoTracking()
            .Where(c => c.Id == channelId)
            .Select(c => new { c.SubscriberCount, c.LastChecked })
            .FirstOrDefaultAsync();

        var stats = new Models.ChannelStatistics
        {
            ChannelId = channelId,
            SubscriberCount = channelInfo?.SubscriberCount,
            LastChecked = channelInfo?.LastChecked
        };

        // Single server-side SQLite aggregation query (no client-side video materialization).
        var connection = context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT
                COUNT(*),
                COALESCE(SUM(CASE WHEN v."Status" = @complete THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN v."Status" <> @complete THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN v."IsMissing" <> 0 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN v."IsFavorite" <> 0 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN w."IsWatched" = 1 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN v."FileSizeBytes" > 0 THEN v."FileSizeBytes" ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN v."DurationSeconds" > 0 THEN v."DurationSeconds" ELSE 0 END), 0)
            FROM "Videos" v
            LEFT JOIN (
                SELECT "VideoId", MAX(CASE WHEN "IsWatched" <> 0 THEN 1 ELSE 0 END) AS "IsWatched"
                FROM "WatchHistories"
                GROUP BY "VideoId"
            ) w ON w."VideoId" = v."Id"
            WHERE v."ChannelId" = @channelId
            """;

        var pChannel = cmd.CreateParameter();
        pChannel.ParameterName = "@channelId";
        pChannel.Value = channelId;
        cmd.Parameters.Add(pChannel);

        var pComplete = cmd.CreateParameter();
        pComplete.ParameterName = "@complete";
        pComplete.Value = (int)Models.Data.DownloadStatus.Complete;
        cmd.Parameters.Add(pComplete);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (await reader.ReadAsync())
        {
            stats.TotalVideos = reader.GetInt32(0);
            stats.DownloadedCount = reader.GetInt32(1);
            stats.PendingCount = reader.GetInt32(2);
            stats.MissingCount = reader.GetInt32(3);
            stats.FavoritesCount = reader.GetInt32(4);
            stats.WatchedCount = reader.GetInt32(5);
            stats.TotalSizeBytes = reader.GetInt64(6);
            stats.TotalDurationSeconds = reader.GetInt64(7);
        }

        return stats;
    }

    public async Task<IEnumerable<Channel>> GetDueForCheckAsync(int maxIntervalMinutes)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var cutoffTime = DateTime.UtcNow.AddMinutes(-maxIntervalMinutes);

        return await context.Channels
            .AsNoTracking()
            .Where(c => c.IsSubscribed &&
                       (c.LastChecked == null || c.LastChecked < cutoffTime))
            .OrderBy(c => c.LastChecked)
            .ToListAsync();
    }

    public async Task<Channel> AddAsync(Channel channel)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        context.Channels.Add(channel);
        await context.SaveChangesAsync();
        return channel;
    }

    public async Task<Channel> UpdateAsync(Channel channel)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        context.Entry(channel).State = EntityState.Modified;
        // The profile is changed only by SetDownloadProfileAsync: a channel read before it was chosen (e.g. by the
        // background fetch of its name) must not put the old one back
        context.Entry(channel).Property(item => item.DownloadProfileId).IsModified = false;
        // The playlist range too: only SetPlaylistRangeAsync changes it
        context.Entry(channel).Property(item => item.PlaylistStart).IsModified = false;
        context.Entry(channel).Property(item => item.PlaylistEnd).IsModified = false;
        context.Entry(channel).Property(item => item.MaxNewDownloads).IsModified = false;
        context.Entry(channel).Property(item => item.PlaylistItems).IsModified = false;
        // Only SetWholeListReadAsync changes it
        context.Entry(channel).Property(item => item.WholeListRead).IsModified = false;
        // Only SetReadListAsync changes it
        context.Entry(channel).Property(item => item.ReadList).IsModified = false;
        // Only SetFeedAsync changes it
        context.Entry(channel).Property(item => item.FeedUrl).IsModified = false;
        await context.SaveChangesAsync();
        return channel;
    }

    public async Task RecordCheckAsync(int id, DateTime checkedAt, string? error, string? warnings = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Channels.Where(channel => channel.Id == id).ExecuteUpdateAsync(update => update
            .SetProperty(channel => channel.LastChecked, checkedAt)
            .SetProperty(channel => channel.LastCheckError, error)
            .SetProperty(channel => channel.LastCheckWarnings, warnings));
    }

    public async Task AddCheckWarningAsync(int id, string warning)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Channels.Where(channel => channel.Id == id).ExecuteUpdateAsync(update => update.SetProperty(channel => channel.LastCheckWarnings,
            channel => string.IsNullOrEmpty(channel.LastCheckWarnings) ? warning : channel.LastCheckWarnings + "\n" + warning));
    }

    public async Task SetWholeListReadAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Channels.Where(channel => channel.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(channel => channel.WholeListRead, true));
    }

    public async Task SetReadListAsync(int id, string list)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Channels.Where(channel => channel.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(channel => channel.ReadList, list));
    }

    public async Task SetFeedAsync(int id, string? feedUrl)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Channels.Where(channel => channel.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(channel => channel.FeedUrl, feedUrl));
    }

    public async Task DeleteAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var channel = await context.Channels.FindAsync(id);
        if (channel != null)
        {
            context.Channels.Remove(channel);
            await context.SaveChangesAsync();
        }
    }

    public async Task<bool> ExistsAsync(string url)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Channels.AnyAsync(c => c.Url == url);
    }

    public async Task<int> GetTotalCountAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Channels.CountAsync();
    }

    public async Task<int> GetSubscribedCountAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Channels.CountAsync(c => c.IsSubscribed);
    }

    public async Task<IReadOnlyDictionary<int, int>> GetVideoCountsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .Where(v => v.ChannelId != null)
            .GroupBy(v => v.ChannelId!.Value)
            .Select(g => new { ChannelId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.ChannelId, g => g.Count);
    }
}
