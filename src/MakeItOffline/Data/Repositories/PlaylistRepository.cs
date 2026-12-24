using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository implementation for Playlist entity operations.
/// Uses DbContextFactory to create short-lived DbContext instances per operation
/// for thread-safe concurrent access.
/// </summary>
public class PlaylistRepository : IPlaylistRepository
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;

    public PlaylistRepository(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task<Playlist?> GetByIdAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Playlists
            .AsNoTracking()
            .Include(p => p.Channel)
            // Without its videos: a check reads the playlist several times, and it can have thousands of them.
            // A check reads the profile's playlist range when the playlist has none
            .Include(p => p.DownloadProfile)
            .FirstOrDefaultAsync(p => p.Id == id);
    }

    public async Task SaveManyAsync(IReadOnlyCollection<Playlist> added, IReadOnlyCollection<Playlist> changed)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        context.Playlists.AddRange(added);
        foreach (var playlist in changed)
            context.Entry(playlist).State = EntityState.Modified;
        await context.SaveChangesAsync();
    }

    public async Task SetUrlAsync(int id, string url, string? externalId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var playlist = await context.Playlists.SingleOrDefaultAsync(p => p.Id == id)
            ?? throw new InvalidOperationException(Loc.T("Rename.PlaylistGone"));
        if (playlist.Url == url && playlist.PlaylistId == externalId)
            return;

        var key = SubscriptionUrls.Key(url);
        var others = await context.Playlists.AsNoTracking().Where(p => p.Id != id)
            .Select(p => new { p.Url, p.PlaylistId }).ToListAsync();
        if (others.Any(p => SubscriptionUrls.Key(p.Url) == key ||
            (externalId != null && (p.PlaylistId == externalId || SubscriptionUrls.PlaylistIdOf(p.Url) == externalId))))
            throw new ArgumentException(Loc.T("Subscriptions.PlaylistUrlInUse"));

        playlist.Url = url;
        playlist.PlaylistId = externalId;
        await context.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    public async Task<Playlist?> GetByUrlAsync(string url)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Playlists
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Url == url);
    }

    public async Task<Playlist?> GetByPlaylistIdAsync(string playlistId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Playlists
            .AsNoTracking()
            .Include(p => p.Channel)
            .Include(p => p.PlaylistVideos)
                .ThenInclude(pv => pv.Video)
            .FirstOrDefaultAsync(p => p.PlaylistId == playlistId);
    }

    public async Task<IEnumerable<Playlist>> GetAllAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Playlists
            .AsNoTracking()
            .OrderBy(p => p.Name)
            .ToListAsync();
    }

    public async Task<IEnumerable<Playlist>> GetSubscribedAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Playlists
            .AsNoTracking()
            .Include(p => p.DownloadProfile)
            .Where(p => p.IsSubscribed)
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync();
    }

    public async Task SetDownloadProfileAsync(int playlistId, int? profileId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        if (profileId is int id && !await context.DownloadProfiles.AnyAsync(profile => profile.Id == id))
            throw new ArgumentException($"The download profile {id} does not exist; it may have been deleted.", nameof(profileId));

        // Only this column: the folder, addresses and route are never touched
        var changed = await context.Playlists
            .Where(item => item.Id == playlistId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.DownloadProfileId, profileId));
        if (changed == 0)
            throw new InvalidOperationException($"Playlist not found: ID {playlistId}");
    }

    public async Task SetFileNamesAsync(int playlistId, Models.FileNameRules? rules)
    {
        var json = rules?.ToJson();
        await using var context = await _contextFactory.CreateDbContextAsync();
        // Only this column
        var changed = await context.Playlists
            .Where(item => item.Id == playlistId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.FileNames, json));
        if (changed == 0)
            throw new InvalidOperationException($"Playlist not found: ID {playlistId}");
    }

    public async Task SetDownloadFolderAsync(int playlistId, string? downloadFolder)
    {
        var normalized = string.IsNullOrWhiteSpace(downloadFolder) ? null : downloadFolder.Trim();
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Playlists
            .Where(item => item.Id == playlistId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.DownloadFolder, normalized));
        if (changed == 0)
            throw new InvalidOperationException($"Playlist not found: ID {playlistId}");
    }

    public async Task SetSwitchesAsync(int playlistId, bool dontCheck, bool dontDownload)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Playlists
            .Where(item => item.Id == playlistId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.DontCheck, dontCheck)
                .SetProperty(item => item.DontDownload, dontDownload)
                .SetProperty(item => item.DontAddVideos, item => item.DontAddVideos && !dontCheck && !dontDownload));
        if (changed == 0)
            throw new InvalidOperationException($"Playlist not found: ID {playlistId}");
    }

    public async Task SetDontAddVideosAsync(int playlistId, bool dontAddVideos)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Playlists
            .Where(item => item.Id == playlistId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.DontAddVideos, dontAddVideos)
                .SetProperty(item => item.DontCheck, item => item.DontCheck && !dontAddVideos)
                .SetProperty(item => item.DontDownload, item => item.DontDownload && !dontAddVideos)
                .SetProperty(item => item.AlwaysSimulate, item => item.AlwaysSimulate && !dontAddVideos));
        if (changed == 0)
            throw new InvalidOperationException($"Playlist not found: ID {playlistId}");
    }

    public async Task SetAlwaysSimulateAsync(int playlistId, bool alwaysSimulate)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Playlists
            .Where(item => item.Id == playlistId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.AlwaysSimulate, alwaysSimulate)
                .SetProperty(item => item.DontAddVideos, item => item.DontAddVideos && !alwaysSimulate));
        if (changed == 0)
            throw new InvalidOperationException($"Playlist not found: ID {playlistId}");
    }

    public async Task SetPlaylistRangeAsync(int playlistId, Models.PlaylistRange range)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Playlists
            .Where(item => item.Id == playlistId)
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.PlaylistStart, range.Start)
                .SetProperty(item => item.PlaylistEnd, range.End)
                .SetProperty(item => item.MaxNewDownloads, range.MaxNew)
                .SetProperty(item => item.PlaylistItems, range.Items));
        if (changed == 0)
            throw new InvalidOperationException($"Playlist not found: ID {playlistId}");
    }

    public async Task SetVpnRouteAsync(int playlistId, string? vpnRoute)
    {
        var normalized = string.IsNullOrWhiteSpace(vpnRoute) ? null : vpnRoute.Trim();
        var clearRemote = !string.IsNullOrWhiteSpace(normalized) && !Services.VpnRoutes.IsDirect(normalized);
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = clearRemote
            ? await context.Playlists
                .Where(item => item.Id == playlistId)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(item => item.VpnRoute, normalized)
                    .SetProperty(item => item.ThumbnailUrl, (string?)null))
            : await context.Playlists
                .Where(item => item.Id == playlistId)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.VpnRoute, normalized));
        if (changed == 0)
            throw new InvalidOperationException($"Playlist not found: ID {playlistId}");
    }

    public async Task<IEnumerable<Playlist>> GetDueForCheckAsync(int maxIntervalMinutes)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var cutoffTime = DateTime.UtcNow.AddMinutes(-maxIntervalMinutes);

        return await context.Playlists
            .AsNoTracking()
            .Where(p => p.IsSubscribed &&
                       (p.LastChecked == null || p.LastChecked < cutoffTime))
            .OrderBy(p => p.LastChecked)
            .ToListAsync();
    }

    public async Task<IEnumerable<Playlist>> GetByChannelIdAsync(int channelId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Playlists
            .AsNoTracking()
            .Include(p => p.Channel)
            .Where(p => p.ChannelId == channelId)
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync();
    }

    public async Task<Playlist> AddAsync(Playlist playlist)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        context.Playlists.Add(playlist);
        await context.SaveChangesAsync();
        return playlist;
    }

    public async Task<Playlist> UpdateAsync(Playlist playlist)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        context.Entry(playlist).State = EntityState.Modified;
        // The profile is changed only by SetDownloadProfileAsync: a playlist read before it was chosen (e.g. by the
        // background fetch of its name) must not put the old one back
        context.Entry(playlist).Property(item => item.DownloadProfileId).IsModified = false;
        // The playlist range too: only SetPlaylistRangeAsync changes it
        context.Entry(playlist).Property(item => item.PlaylistStart).IsModified = false;
        context.Entry(playlist).Property(item => item.PlaylistEnd).IsModified = false;
        context.Entry(playlist).Property(item => item.MaxNewDownloads).IsModified = false;
        context.Entry(playlist).Property(item => item.PlaylistItems).IsModified = false;
        // Only SetWholeListReadAsync changes it
        context.Entry(playlist).Property(item => item.WholeListRead).IsModified = false;
        // Only SetReadListAsync changes it
        context.Entry(playlist).Property(item => item.ReadList).IsModified = false;
        // Only SetFeedAsync changes it
        context.Entry(playlist).Property(item => item.FeedUrl).IsModified = false;
        await context.SaveChangesAsync();
        return playlist;
    }

    public async Task RecordCheckAsync(int id, DateTime checkedAt, string? error, string? warnings = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Playlists.Where(playlist => playlist.Id == id).ExecuteUpdateAsync(update => update
            .SetProperty(playlist => playlist.LastChecked, checkedAt)
            .SetProperty(playlist => playlist.LastCheckError, error)
            .SetProperty(playlist => playlist.LastCheckWarnings, warnings));
    }

    public async Task AddCheckWarningAsync(int id, string warning)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Playlists.Where(playlist => playlist.Id == id).ExecuteUpdateAsync(update => update.SetProperty(playlist => playlist.LastCheckWarnings,
            playlist => string.IsNullOrEmpty(playlist.LastCheckWarnings) ? warning : playlist.LastCheckWarnings + "\n" + warning));
    }

    public async Task SetWholeListReadAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Playlists.Where(playlist => playlist.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(playlist => playlist.WholeListRead, true));
    }

    public async Task SetReadListAsync(int id, string list)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Playlists.Where(playlist => playlist.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(playlist => playlist.ReadList, list));
    }

    public async Task SetFeedAsync(int id, string? feedUrl)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Playlists.Where(playlist => playlist.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(playlist => playlist.FeedUrl, feedUrl));
    }

    public async Task DeleteAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var playlist = await context.Playlists.FindAsync(id);
        if (playlist != null)
        {
            context.Playlists.Remove(playlist);
            await context.SaveChangesAsync();
        }
    }

    public async Task<bool> ExistsAsync(string url)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Playlists.AnyAsync(p => p.Url == url);
    }

    public async Task<int> GetTotalCountAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Playlists.CountAsync();
    }

    public async Task<int> GetSubscribedCountAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Playlists.CountAsync(p => p.IsSubscribed);
    }

    public async Task<Playlist?> GetAutoDownloadPlaylistForVideoAsync(int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var candidates = await context.PlaylistVideos.AsNoTracking()
            .Where(link => link.VideoId == videoId && !link.Video.DontDownload &&
                link.Playlist.IsSubscribed && link.Playlist.AutoDownload && !link.Playlist.DontDownload)
            .OrderBy(link => link.PlaylistId)
            .Select(link => new { link.Playlist, link.Video.FolderId })
            .ToListAsync();
        if (candidates.Count == 0)
            return null;
        if (candidates[0].FolderId == null && candidates[0].Playlist.LibraryFolderId == null)
            return candidates[0].Playlist;
        var switches = await FolderSwitches.LoadAsync(context);
        return candidates.FirstOrDefault(c => !switches.SkipDownload(c.FolderId) && !switches.SkipDownload(c.Playlist.LibraryFolderId))?.Playlist;
    }

    public async Task<IReadOnlyDictionary<int, IReadOnlyCollection<int>>> GetPlaylistIdsOfVideosAsync(IReadOnlyCollection<int> videoIds)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var links = new List<(int VideoId, int PlaylistId)>();
        foreach (var ids in videoIds.Distinct().Chunk(500))
        {
            var found = await context.PlaylistVideos.AsNoTracking()
                .Where(link => ids.Contains(link.VideoId))
                .Select(link => new { link.VideoId, link.PlaylistId })
                .ToListAsync();
            links.AddRange(found.Select(l => (l.VideoId, l.PlaylistId)));
        }

        return links.GroupBy(l => l.VideoId)
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<int>)g.Select(l => l.PlaylistId).ToList());
    }

    public async Task<IReadOnlyDictionary<int, int>> GetVideoCountsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.PlaylistVideos
            .GroupBy(pv => pv.PlaylistId)
            .Select(g => new { PlaylistId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.PlaylistId, g => g.Count);
    }

    public async Task<int> AddVideosAsync(int playlistId, IEnumerable<int> videoIds)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var linked = await context.PlaylistVideos
            .Where(pv => pv.PlaylistId == playlistId)
            .Select(pv => new { pv.VideoId, pv.Position })
            .ToListAsync();

        // Positions continue after the existing links, so that the playlist keeps its order. They may have gaps, where a
        // video was removed from the library
        var position = linked.Count == 0 ? 0 : linked.Max(pv => pv.Position) + 1;
        var missing = videoIds.Distinct().Except(linked.Select(pv => pv.VideoId)).ToList();
        foreach (var videoId in missing)
        {
            context.PlaylistVideos.Add(new PlaylistVideo
            {
                PlaylistId = playlistId,
                Playlist = null!,
                VideoId = videoId,
                Video = null!,
                Position = position++,
                AddedAt = DateTime.UtcNow
            });
        }

        await context.SaveChangesAsync();
        return missing.Count;
    }

    public async Task SetVideoOrderAsync(int playlistId, IReadOnlyList<int> videoIds)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var links = await context.PlaylistVideos
            .Where(pv => pv.PlaylistId == playlistId)
            .OrderBy(pv => pv.Position).ThenBy(pv => pv.AddedAt).ThenBy(pv => pv.VideoId)
            .ToListAsync();
        var places = new Dictionary<int, int>();
        foreach (var videoId in videoIds)
            places.TryAdd(videoId, places.Count);

        // OrderBy is stable, so the rest keeps its order
        var position = 0;
        foreach (var link in links.OrderBy(pv => places.GetValueOrDefault(pv.VideoId, int.MaxValue)))
            link.Position = position++;
        await context.SaveChangesAsync();
    }
}
