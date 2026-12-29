using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using AppSettings = MakeItOffline.Avalonia.Models.AppSettings;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;
using WatchStateFilter = MakeItOffline.Avalonia.Models.WatchStateFilter;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository implementation for Video entity operations.
/// Uses DbContextFactory to create short-lived DbContext instances per operation
/// for thread-safe concurrent access during parallel downloads.
/// </summary>
public partial class VideoRepository : IVideoRepository
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;

    public VideoRepository(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task<Video?> GetByIdAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .AsNoTracking()
            .Include(v => v.Channel)
            .Include(v => v.Tags)
            .Include(v => v.SubtitleFiles)
            .FirstOrDefaultAsync(v => v.Id == id);
    }

    /// <summary>
    /// Get video by ID with change tracking enabled for editing operations.
    /// Use this when you need to modify navigation collections (Tags, Collections).
    /// </summary>
    public async Task<Video?> GetByIdForEditAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .Include(v => v.Channel)
            .Include(v => v.Tags)
            .Include(v => v.SubtitleFiles)
            .FirstOrDefaultAsync(v => v.Id == id);
    }

    public async Task<Video?> GetByUrlAsync(string url)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .AsNoTracking()
            .Include(v => v.DownloadProfile)
            .Include(v => v.Channel)
                .ThenInclude(c => c!.DownloadProfile)
            .Include(v => v.Tags)
            .Include(v => v.SubtitleFiles)
            .FirstOrDefaultAsync(v => v.Url == url);
    }

    public async Task<string?> GetPlaylistDownloadFolderAsync(int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.PlaylistVideos
            .AsNoTracking()
            .Where(pv => pv.VideoId == videoId && pv.Playlist.DownloadFolder != null && pv.Playlist.DownloadFolder != "")
            .OrderBy(pv => pv.Playlist.Name)
            .Select(pv => pv.Playlist.DownloadFolder)
            .FirstOrDefaultAsync();
    }

    public async Task<PlaylistProfile?> GetPlaylistProfileAsync(int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var found = await context.PlaylistVideos
            .AsNoTracking()
            .Where(pv => pv.VideoId == videoId && pv.Playlist.DownloadProfileId != null)
            .OrderBy(pv => pv.Playlist.Name)
            .Select(pv => new { pv.Playlist.Name, pv.Playlist.DownloadProfile })
            .FirstOrDefaultAsync();
        return found?.DownloadProfile == null ? null : new PlaylistProfile(found.Name, found.DownloadProfile);
    }

    public async Task<Services.PlaylistPlace?> GetPlaylistPlaceAsync(int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var playlists = await context.PlaylistVideos
            .AsNoTracking()
            .Where(pv => pv.VideoId == videoId)
            .Select(pv => new { pv.PlaylistId, pv.Playlist.Name, pv.Playlist.FileNames })
            .ToListAsync();
        var chosen = playlists
            .OrderBy(p => Models.FileNameRules.FromJson(p.FileNames) == null)
            .ThenBy(p => p.Name, StringComparer.CurrentCulture)
            .FirstOrDefault();
        if (chosen == null)
            return null;

        // Its place in the playlist's order (positions may start at 0 or 1, and have gaps)
        var order = await context.PlaylistVideos
            .AsNoTracking()
            .Where(pv => pv.PlaylistId == chosen.PlaylistId)
            .OrderBy(pv => pv.Position).ThenBy(pv => pv.AddedAt).ThenBy(pv => pv.VideoId)
            .Select(pv => pv.VideoId)
            .ToListAsync();
        return new Services.PlaylistPlace(chosen.PlaylistId, chosen.Name, order.IndexOf(videoId) + 1,
            Models.FileNameRules.FromJson(chosen.FileNames));
    }

    public async Task<string?> GetChannelFolderAsync(int channelId, string? appDownloadFolder, string? fallbackLibraryFolder = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var channel = await context.Channels.FirstOrDefaultAsync(c => c.Id == channelId);
        if (channel == null)
            return null;
        if (!string.IsNullOrWhiteSpace(channel.DownloadFolder))
            return channel.DownloadFolder;

        // Where its videos already are, else a folder named after it next to the other channels' folders
        var paths = await context.Videos
            .AsNoTracking()
            .Where(v => v.ChannelId == channelId && v.FilePath != null && v.FilePath != "")
            .Select(v => v.FilePath!)
            .ToListAsync();
        var folder = LibraryFolderRepair.PickFolder(paths, appDownloadFolder);
        if (folder == null)
        {
            var channelFolders = await context.Channels
                .AsNoTracking()
                .Where(c => c.DownloadFolder != null && c.DownloadFolder != "")
                .Select(c => c.DownloadFolder!)
                .ToListAsync();
            var libraryRoot = LibraryFolderRepair.PickLibraryRoot(channelFolders) ?? fallbackLibraryFolder;
            if (libraryRoot != null)
                folder = LibraryFolderRepair.ChannelFolderInLibrary(libraryRoot, channel.Name);
        }

        if (folder == null)
            return null;

        // Saved, so the channel keeps one folder and it shows in the channel's settings
        channel.DownloadFolder = folder;
        await context.SaveChangesAsync();
        return folder;
    }

    public async Task<LibraryDownloadDefaults?> GetDownloadDefaultsAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        await using var context = await _contextFactory.CreateDbContextAsync();
        var source = await context.Videos.AsNoTracking().Where(v => v.Url == url)
            .Select(v => new
            {
                v.FolderId,
                v.VpnRoute,
                v.ChannelId,
                ProfileName = v.DownloadProfile != null ? v.DownloadProfile.Name : null,
                Channel = v.Channel == null ? null : v.Channel.Name,
                ChannelFolder = v.Channel == null ? null : v.Channel.LibraryFolderId,
                ChannelRoute = v.Channel == null ? null : v.Channel.VpnRoute,
                ChannelProfile = v.Channel == null || v.Channel.DownloadProfile == null ? null : v.Channel.DownloadProfile.Name,
                Playlists = v.PlaylistVideos.OrderBy(pv => pv.Playlist.Name).ThenBy(pv => pv.PlaylistId)
                    .Select(pv => new
                    {
                        pv.PlaylistId,
                        pv.Playlist.Name,
                        pv.Playlist.LibraryFolderId,
                        pv.Playlist.VpnRoute,
                        Profile = pv.Playlist.DownloadProfile == null ? null : pv.Playlist.DownloadProfile.Name
                    }).ToList()
            }).FirstOrDefaultAsync();
        if (source == null)
            return null;

        var route = source.VpnRoute ?? source.ChannelRoute ?? source.Playlists.Select(p => p.VpnRoute).FirstOrDefault(r => r != null);
        var profile = source.ProfileName ?? source.ChannelProfile ?? source.Playlists.Select(p => p.Profile).FirstOrDefault(p => p != null);
        // A video can be in a folder itself and also belong to filed subscriptions.
        // Resolve the two options independently, walking up each branch at most once.
        var roots = new[] { source.FolderId, source.ChannelFolder }.Concat(source.Playlists.Select(p => p.LibraryFolderId));
        var defaults = await WithFolderDefaultsAsync(context, roots,
            DescribeSource(source.Channel, source.Playlists.Select(p => p.Name).ToList()), route, profile);
        return defaults with
        {
            SourceKey = source.ChannelId is int channelId && (source.ChannelProfile != null || source.Playlists.All(p => p.Profile == null))
                ? $"channel:{channelId}"
                : (source.Playlists.FirstOrDefault(p => p.Profile != null) ?? source.Playlists.FirstOrDefault()) is { } playlist
                    ? $"playlist:{playlist.PlaylistId}"
                    : null
        };
    }

    public async Task<SourceDownloadDefaults?> GetSourceDefaultsAsync(bool isChannel, int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var source = isChannel
            ? await context.Channels.AsNoTracking().Where(c => c.Id == id)
                .Select(c => new { c.Name, c.Url, c.DownloadFolder, c.FileNames, c.LibraryFolderId, c.VpnRoute, c.DownloadProfile }).FirstOrDefaultAsync()
            : await context.Playlists.AsNoTracking().Where(p => p.Id == id)
                .Select(p => new { p.Name, p.Url, p.DownloadFolder, p.FileNames, p.LibraryFolderId, p.VpnRoute, p.DownloadProfile }).FirstOrDefaultAsync();
        if (source == null)
            return null;

        var defaults = await WithFolderDefaultsAsync(context, [source.LibraryFolderId], null, source.VpnRoute, source.DownloadProfile?.Name);
        return new SourceDownloadDefaults(source.Name, source.Url, source.DownloadFolder, Models.FileNameRules.FromJson(source.FileNames),
            source.DownloadProfile ?? defaults.FolderProfile, defaults.Route);
    }

    /// <summary>Fills in the route and profile that are not set from the nearest folder that has them.</summary>
    private static async Task<LibraryDownloadDefaults> WithFolderDefaultsAsync(
        MakeItOfflineDbContext context, IEnumerable<int?> roots, string? source, string? route, string? profile)
    {
        DownloadProfile? folderProfile = null;
        var seen = new HashSet<int>();
        foreach (var root in roots)
        {
            var current = root;
            while ((profile == null || route == null) && current is int id && seen.Add(id))
            {
                var folder = await context.Folders.AsNoTracking().Where(f => f.Id == id)
                    .Select(f => new { f.ParentFolderId, f.VpnRoute, f.DownloadProfile }).SingleOrDefaultAsync();
                if (folder == null)
                    break;
                route ??= folder.VpnRoute;
                if (profile == null && folder.DownloadProfile != null)
                {
                    folderProfile = folder.DownloadProfile;
                    profile = folderProfile.Name;
                }
                current = folder.ParentFolderId;
            }
        }
        return new LibraryDownloadDefaults(source, route, profile, folderProfile);
    }

    public async Task<LibraryDownloadDefaults?> GetFolderDefaultsAsync(int folderId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var folders = await context.Folders.AsNoTracking()
            .Select(f => new { f.Id, f.ParentFolderId, f.Name, f.AlwaysSimulate })
            .ToDictionaryAsync(f => f.Id, f => (f.ParentFolderId, f.Name, f.AlwaysSimulate));
        if (!folders.ContainsKey(folderId))
            return null;
        var defaults = await WithFolderDefaultsAsync(context, [folderId], null, null, null);
        return defaults with { SimulatingFolder = AlwaysSimulate.FolderAbove(folders, [folderId]) };
    }

    public async Task<SimulatedDownload?> FindAlwaysSimulateAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        await using var context = await _contextFactory.CreateDbContextAsync();
        var video = await context.Videos.AsNoTracking().Where(v => v.Url == url)
            .Select(v => new
            {
                v.Id,
                v.AlwaysSimulate,
                v.FolderId,
                Channel = v.Channel == null ? null : new { v.Channel.Name, v.Channel.CustomName, v.Channel.AlwaysSimulate, v.Channel.LibraryFolderId },
                Playlists = v.PlaylistVideos.OrderBy(pv => pv.Playlist.Name).ThenBy(pv => pv.PlaylistId)
                    .Select(pv => new { pv.Playlist.Name, pv.Playlist.CustomName, pv.Playlist.AlwaysSimulate, pv.Playlist.LibraryFolderId })
                    .ToList(),
                // The channels whose tabs or playlists these are
                PlaylistChannels = v.PlaylistVideos.Where(pv => pv.Playlist.Channel != null)
                    .Select(pv => new { pv.Playlist.Channel!.Name, pv.Playlist.Channel.CustomName, pv.Playlist.Channel.AlwaysSimulate, pv.Playlist.Channel.LibraryFolderId })
                    .ToList()
            }).FirstOrDefaultAsync();
        if (video == null)
            return null;
        if (video.AlwaysSimulate)
            return new SimulatedDownload(video.Id, null);

        var parents = video.Playlists.Concat(video.PlaylistChannels).ToList();
        if (video.Channel != null)
            parents.Insert(0, video.Channel);
        if (parents.FirstOrDefault(p => p.AlwaysSimulate) is { } on)
            return new SimulatedDownload(video.Id, string.IsNullOrWhiteSpace(on.CustomName) ? on.Name : on.CustomName);

        var starts = parents.Select(p => p.LibraryFolderId).Prepend(video.FolderId).Where(id => id != null).ToList();
        if (starts.Count == 0)
            return null;
        var folders = await context.Folders.AsNoTracking()
            .Select(f => new { f.Id, f.ParentFolderId, f.Name, f.AlwaysSimulate })
            .ToDictionaryAsync(f => f.Id, f => (f.ParentFolderId, f.Name, f.AlwaysSimulate));
        return AlwaysSimulate.FolderAbove(folders, starts) is { } folder ? new SimulatedDownload(video.Id, folder) : null;
    }

    public async Task<string?> GetSourceAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;

        await using var context = await _contextFactory.CreateDbContextAsync();
        var source = await context.Videos
            .AsNoTracking()
            .Where(v => v.Url == url)
            .Select(v => new
            {
                Channel = v.Channel != null ? v.Channel.Name : null,
                Playlists = v.PlaylistVideos.Select(pv => pv.Playlist.Name).ToList()
            })
            .FirstOrDefaultAsync();
        return source == null ? null : DescribeSource(source.Channel, source.Playlists);
    }

    public async Task<IReadOnlyList<VideoSource>> GetSourcesOfUrlsAsync(
        IReadOnlyCollection<string> urls, IReadOnlyCollection<Models.UnlistedSource> unlisted)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var ofChannels = new List<(int Id, string Url)>();
        var ofPlaylists = new List<(int Id, string Url)>();
        foreach (var some in urls.Chunk(500))
        {
            ofChannels.AddRange((await context.Videos.AsNoTracking().Where(v => some.Contains(v.Url) && v.ChannelId != null)
                .Select(v => new { Id = v.ChannelId!.Value, v.Url }).ToListAsync()).Select(v => (v.Id, v.Url)));
            ofPlaylists.AddRange((await context.PlaylistVideos.AsNoTracking().Where(pv => some.Contains(pv.Video.Url))
                .Select(pv => new { Id = pv.PlaylistId, pv.Video.Url }).ToListAsync()).Select(v => (v.Id, v.Url)));
        }

        var channels = ofChannels.ToLookup(v => v.Id, v => v.Url);
        var playlists = ofPlaylists.ToLookup(v => v.Id, v => v.Url);
        var channelIds = channels.Select(g => g.Key).Concat(unlisted.Select(u => u.ChannelId).OfType<int>()).Distinct().ToList();
        var playlistIds = playlists.Select(g => g.Key).Concat(unlisted.Select(u => u.PlaylistId).OfType<int>()).Distinct().ToList();
        var channelNames = await context.Channels.AsNoTracking().Where(c => channelIds.Contains(c.Id)).Select(c => new { c.Id, c.Name }).ToListAsync();
        var playlistNames = await context.Playlists.AsNoTracking().Where(p => playlistIds.Contains(p.Id)).Select(p => new { p.Id, p.Name }).ToListAsync();
        return channelNames.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new VideoSource(true, c.Id, c.Name, channels[c.Id].ToHashSet(StringComparer.Ordinal)))
            .Concat(playlistNames.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => new VideoSource(false, p.Id, p.Name, playlists[p.Id].ToHashSet(StringComparer.Ordinal))))
            .ToList();
    }

    public async Task<IReadOnlyList<LibraryMatch>> FindByVideoIdAsync(string videoId)
    {
        if (string.IsNullOrWhiteSpace(videoId))
            return [];

        await using var context = await _contextFactory.CreateDbContextAsync();
        var rows = await context.Videos
            .AsNoTracking()
            .Where(v => v.Url.Contains(videoId))
            .Select(v => new
            {
                v.Id,
                v.Title,
                v.Url,
                v.FilePath,
                v.Status,
                Channel = v.Channel != null ? v.Channel.Name : null,
                Playlists = v.PlaylistVideos.Select(pv => pv.Playlist.Name).ToList()
            })
            .Take(50)
            .ToListAsync();
        return rows.Select(r => new LibraryMatch(r.Id, r.Title, r.Url, r.FilePath, DescribeSource(r.Channel, r.Playlists), r.Status)).ToList();
    }

    /// <summary>"Channel: X · Playlist: Y, Z" (at most two playlists named), or null when there is neither.</summary>
    public static string? DescribeSource(string? channel, IReadOnlyCollection<string> playlists)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(channel))
            parts.Add($"Channel: {channel}");
        var names = playlists.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (names.Count > 0)
        {
            var shown = string.Join(", ", names.Take(2));
            parts.Add((names.Count == 1 ? "Playlist: " : "Playlists: ") + shown + (names.Count > 2 ? $" +{names.Count - 2} more" : ""));
        }

        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    public async Task<bool> IsDownloadedByVideoIdAsync(string videoId)
    {
        if (string.IsNullOrEmpty(videoId))
            return false;

        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .AsNoTracking()
            .AnyAsync(v => v.Url != null &&
                          v.Url.Contains(videoId) &&
                          v.Status == DownloadStatus.Complete);
    }

    public async Task<IEnumerable<Video>> GetAllAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .AsNoTracking()
            .Include(v => v.Channel)
            .Include(v => v.Tags)
            .OrderByDescending(v => v.CreatedAt)
            .ToListAsync();
    }

    public async Task<IEnumerable<Video>> GetByStatusAsync(DownloadStatus status)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .AsNoTracking()
            .Include(v => v.Channel)
            .Include(v => v.Tags)
            .Where(v => v.Status == status)
            .OrderByDescending(v => v.CreatedAt)
            .ToListAsync();
    }

    public async Task<IEnumerable<Video>> GetByChannelIdAsync(int channelId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .AsNoTracking()
            .Include(v => v.Channel)
            .Include(v => v.Tags)
            .Where(v => v.ChannelId == channelId)
            .OrderByDescending(v => v.CreatedAt)
            .ToListAsync();
    }

    public async Task<Video> AddAsync(Video video)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();

        if (video.Channel != null && video.Channel.Id > 0)
        {
            context.Entry(video.Channel).State = EntityState.Unchanged;
        }

        if (video.Tags != null && video.Tags.Count > 0)
        {
            foreach (var tag in video.Tags)
            {
                if (tag.Id > 0)
                {
                    context.Entry(tag).State = EntityState.Unchanged;
                }
            }
        }

        context.Videos.Add(video);
        await ForgetDeletedAsync(context, [video]);
        await context.SaveChangesAsync();

        return video;
    }

    /// <summary>
    /// Adds multiple videos in a single transaction for better performance.
    /// </summary>
    public async Task<int> AddBatchAsync(IEnumerable<Video> videos)
    {
        var videoList = videos.ToList();
        if (videoList.Count == 0) return 0;

        await using var context = await _contextFactory.CreateDbContextAsync();

        var attachedChannels = new HashSet<int>();
        var attachedTags = new HashSet<int>();
        foreach (var video in videoList)
        {
            if (video.Channel != null && video.Channel.Id > 0 && attachedChannels.Add(video.Channel.Id))
            {
                context.Entry(video.Channel).State = EntityState.Unchanged;
            }

            if (video.Tags != null && video.Tags.Count > 0)
            {
                foreach (var tag in video.Tags)
                {
                    if (tag.Id > 0 && attachedTags.Add(tag.Id))
                    {
                        context.Entry(tag).State = EntityState.Unchanged;
                    }
                }
            }
        }

        context.Videos.AddRange(videoList);
        await ForgetDeletedAsync(context, videoList);
        var count = await context.SaveChangesAsync();

        return count;
    }

    /// <summary>
    /// Updates multiple videos in a single transaction for better performance.
    /// Used for bulk re-scanning file paths or metadata updates.
    /// </summary>
    public async Task<int> UpdateBatchAsync(IEnumerable<Video> videos)
    {
        var videoList = videos.ToList();
        if (videoList.Count == 0) return 0;

        await using var context = await _contextFactory.CreateDbContextAsync();

        foreach (var video in videoList)
        {
            context.Entry(video).State = EntityState.Modified;
        }

        var count = await context.SaveChangesAsync();

        return count;
    }

    /// <summary>
    /// Gets a set of existing URLs for faster duplicate checking during bulk imports.
    /// </summary>
    public async Task<HashSet<string>> GetExistingUrlsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var urls = await context.Videos
            .Select(v => v.Url)
            .ToListAsync();
        return new HashSet<string>(urls, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<string[]> GetUrlsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos.Select(v => v.Url).ToArrayAsync();
    }

    public async Task<Video> UpdateAsync(Video video)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        context.Entry(video).State = EntityState.Modified;
        // A check or metadata update may have loaded this video before the alarm was changed.
        context.Entry(video).Property(v => v.LiveAlarmOverride).IsModified = false;
        context.Entry(video).Property(v => v.LiveNotifyOverride).IsModified = false;
        context.Entry(video).Property(v => v.LiveOpenOverride).IsModified = false;
        context.Entry(video).Property(v => v.LiveRecordOverride).IsModified = false;
        context.Entry(video).Property(v => v.LiveDownloadOverride).IsModified = false;
        context.Entry(video).Property(v => v.IsLiveStatusCorrected).IsModified = false;
        // Only HoldOlderVideosAsync changes it
        context.Entry(video).Property(v => v.IsHeldOlderVideo).IsModified = false;
        // Only SaveListOrderAsync and SetListedDatesIfMissingAsync change these
        context.Entry(video).Property(v => v.ListedDate).IsModified = false;
        context.Entry(video).Property(v => v.ListRank).IsModified = false;
        // Only SaveCommentsAsync and clearing the comments change it
        context.Entry(video).Property(v => v.CommentsReadAt).IsModified = false;
        // Only a scan stores the date of the file: a copy loaded before has none, or one that a real date replaced since
        if (video.KnownUploadDate == null)
        {
            context.Entry(video).Property(v => v.UploadDate).IsModified = false;
            context.Entry(video).Property(v => v.UploadDateFromFile).IsModified = false;
        }

        if (video.SubtitleFiles != null && video.SubtitleFiles.Count > 0)
        {
            foreach (var subtitle in video.SubtitleFiles)
            {
                subtitle.VideoId = video.Id;
                context.Entry(subtitle).State = subtitle.Id == 0
                    ? EntityState.Added
                    : EntityState.Modified;
            }
        }

        await context.SaveChangesAsync();

        return video;
    }

    public async Task DeleteAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var video = await context.Videos.FindAsync(id);
        if (video != null)
        {
            context.Videos.Remove(video);
            await context.SaveChangesAsync();
        }
    }

    public async Task<bool> IsInFavoriteFolderAsync(int? folderId)
    {
        if (folderId is not int id)
            return false;

        await using var context = await _contextFactory.CreateDbContextAsync();
        var folders = await context.Folders.AsNoTracking()
            .Select(f => new { f.Id, f.ParentFolderId, f.IsFavorite })
            .ToDictionaryAsync(f => f.Id);
        var seen = new HashSet<int>();
        int? current = id;
        while (current is int c && seen.Add(c) && folders.TryGetValue(c, out var folder))
        {
            if (folder.IsFavorite)
                return true;
            current = folder.ParentFolderId;
        }

        return false;
    }

    public async Task<bool> ExistsAsync(string url)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos.AnyAsync(v => v.Url == url);
    }

    public async Task<IEnumerable<Video>> GetPagedAsync(
        int skip,
        int take,
        VideoSortBy sortBy = VideoSortBy.DateDownloaded,
        bool descending = true,
        DownloadStatus? statusFilter = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var query = context.Videos
            .AsNoTracking()
            .Include(v => v.Channel)
            .Include(v => v.Tags)
            .AsQueryable();

        // Apply status filter if provided
        if (statusFilter.HasValue)
        {
            query = query.Where(v => v.Status == statusFilter.Value);
        }

        // Apply sorting
        query = ApplySorting(query, sortBy, descending);

        // Apply pagination
        return await query
            .Skip(skip)
            .Take(take)
            .ToListAsync();
    }

    public async Task<IEnumerable<Video>> SearchPagedAsync(
        string searchQuery,
        int skip,
        int take,
        VideoSortBy sortBy = VideoSortBy.DateDownloaded,
        bool descending = true,
        DownloadStatus? statusFilter = null)
    {
        // The same search as the Library's
        return await GetPageAsync(SearchFilter(searchQuery, statusFilter), sortBy, descending, skip, take);
    }

    public async Task<IReadOnlyList<Video>> GetPageAsync(LibraryFilter filter, VideoSortBy sortBy, bool descending, int skip, int take, CancellationToken cancellationToken = default)
    {
        try
        {
            return await GetPageAsync(filter, sortBy, descending, skip, take, useSearchIndex: true, cancellationToken);
        }
        catch (SqliteException ex) when (!string.IsNullOrWhiteSpace(filter.SearchText))
        {
            LogSearchIndexFailure(ex, filter.SearchText);
            return await GetPageAsync(filter, sortBy, descending, skip, take, useSearchIndex: false, cancellationToken);
        }
    }

    private async Task<IReadOnlyList<Video>> GetPageAsync(
        MakeItOfflineDbContext context, LibraryFilter filter, VideoSortBy sortBy, bool descending, int skip, int take, bool useSearchIndex, CancellationToken cancellationToken = default)
    {
        var (query, relevance, stopped) = await BuildQueryAsync(context, filter, useSearchIndex, PatternScanLimit);
        RememberStopped(filter.SearchText, stopped);

        IQueryable<Video> ordered;
        if (filter.PlaylistId is { } playlistId && sortBy == VideoSortBy.PlaylistOrder)
        {
            System.Linq.Expressions.Expression<Func<Video, int?>> position = v => context.PlaylistVideos
                .Where(pv => pv.PlaylistId == playlistId && pv.VideoId == v.Id)
                .Min(pv => (int?)pv.Position);
            ordered = descending
                ? query.OrderByDescending(position).ThenByDescending(v => v.Id)
                : query.OrderBy(position).ThenBy(v => v.Id);
        }
        else if (filter.WatchLaterOnly)
        {
            // Watch later is a queue: the oldest added first
            ordered = query.OrderBy(v => v.WatchLaterSince).ThenBy(v => v.Id);
        }
        else if (filter.WatchState == WatchStateFilter.ContinueWatching)
        {
            ordered = query
                .OrderByDescending(v => context.WatchHistories
                    .Where(w => w.VideoId == v.Id)
                    .Select(w => (DateTime?)w.LastWatchedAt)
                    .Max())
                .ThenBy(v => v.Id);
        }
        else if (sortBy == VideoSortBy.Relevance && relevance != null)
        {
            return await GetRankedPageAsync(context, relevance(query), skip, take);
        }
        else
        {
            ordered = ApplySorting(query, sortBy, descending);
        }

        var page = await ordered
            .Include(v => v.Channel)
            .Include(v => v.Tags)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken);

        await AddWatchStatesAsync(context, page);
        return page;
    }

    private async Task<IReadOnlyList<Video>> GetPageAsync(
        LibraryFilter filter, VideoSortBy sortBy, bool descending, int skip, int take, bool useSearchIndex, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await GetPageAsync(context, filter, sortBy, descending, skip, take, useSearchIndex, cancellationToken);
    }

    public async Task<int> CountAsync(LibraryFilter filter)
    {
        try
        {
            return await CountAsync(filter, useSearchIndex: true);
        }
        catch (SqliteException ex) when (!string.IsNullOrWhiteSpace(filter.SearchText))
        {
            LogSearchIndexFailure(ex, filter.SearchText);
            return await CountAsync(filter, useSearchIndex: false);
        }
    }

    private async Task<int> CountAsync(LibraryFilter filter, bool useSearchIndex)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var (query, _, _) = await BuildQueryAsync(context, filter, useSearchIndex, PatternScanLimit);
        return await query.CountAsync();
    }

    /// <summary>
    /// The videos that match every part of <paramref name="filter"/> that is set, not ordered.
    /// </summary>
    public static async Task<IQueryable<Video>> QueryAsync(MakeItOfflineDbContext context, LibraryFilter filter)
    {
        return (await BuildQueryAsync(context, filter, useSearchIndex: true)).Query;
    }

    /// <summary>
    /// The videos that match <paramref name="filter"/>, and how to order them by relevance when the search can rank them.
    /// </summary>
    /// <returns>Also whether a regex search ran out of time (<paramref name="patternLimit"/>), so that videos are left out.</returns>
    private static async Task<(IQueryable<Video> Query, Func<IQueryable<Video>, IQueryable<Video>>? Relevance, bool Stopped)> BuildQueryAsync(
        MakeItOfflineDbContext context, LibraryFilter filter, bool useSearchIndex, TimeSpan? patternLimit = null)
    {
        IQueryable<Video> query = context.Videos.AsNoTracking();

        if (filter.PlaylistId is { } playlistId)
        {
            query = query.Where(v => context.PlaylistVideos.Any(pv => pv.PlaylistId == playlistId && pv.VideoId == v.Id));
        }

        if (filter.ChannelId is { } channelId)
        {
            query = query.Where(v => v.ChannelId == channelId);
        }

        if (filter is { LibraryFolderId: { } ownFolderId, OnlyFolderVideos: true })
        {
            query = query.Where(v => v.FolderId == ownFolderId);
        }
        else if (filter.LibraryFolderId is { } folderId)
        {
            // Library folders group videos in the database only; nothing on disk is read
            var folderIds = filter.IncludeSubfolders
                ? await GetFolderAndSubfolderIdsAsync(context, folderId)
                : [folderId];
            query = await FilterByLibraryFoldersAsync(context, query, folderIds);
        }

        if (filter.TagId is { } tagId)
        {
            query = query.Where(v => v.Tags.Any(t => t.Id == tagId));
        }

        if (filter.CollectionId is { } collectionId)
        {
            query = query.Where(v => v.Collections.Any(c => c.Id == collectionId));
        }

        if (filter.FavoritesOnly)
        {
            query = query.Where(v => v.IsFavorite);
        }

        if (filter.ArchivedOnly)
        {
            query = query.Where(v => v.IsArchived);
        }

        if (filter.Downloaded is { } downloaded)
        {
            query = downloaded ? query.Where(v => !string.IsNullOrEmpty(v.FilePath))
                // A video whose file was deleted (auto-delete, or "Delete video file only") is not downloaded either
                : query.Where(v => (v.Status != DownloadStatus.Complete && string.IsNullOrEmpty(v.FilePath)) || v.FileRemovedAt != null);
        }

        if (filter.LivestreamsOnly)
        {
            query = query.Where(v => v.LiveStatus == VideoLiveStatus.Upcoming || v.LiveStatus == VideoLiveStatus.Live);
        }

        if (filter.Status is { } status)
        {
            query = query.Where(v => v.Status == status);
        }

        query = ApplyAdvancedFilters(query, filter);
        var (searched, relevance) = await ApplySearchAsync(context, query, filter.SearchText, useSearchIndex, filter.SearchIn);
        query = searched;

        if (filter.NewOnly)
        {
            query = query.Where(v => v.IsNew);
        }

        if (filter.WatchLaterOnly)
        {
            query = query.Where(v => v.IsWatchLater);
        }

        if (filter.BookmarksOnly)
        {
            query = query.Where(v => v.IsBookmarked);
        }

        if (filter.RecentSince is { } since)
        {
            query = query.Where(v => v.DownloadedAt >= since || v.FoundAt >= since);
        }

        if (filter.UnsortedOnly)
        {
            query = query.Where(v => v.ChannelId == null && v.FolderId == null && !v.PlaylistVideos.Any());
        }

        if (filter.MissingOnly)
        {
            query = query.Where(v => v.IsMissing);
        }

        if (filter.ClipsOnly)
        {
            query = query.Where(v => v.ClipOfVideoId != null);
        }

        if (filter.TemporaryOnly)
        {
            query = query.Where(v => v.IsTemporary);
        }

        query = filter.WatchState switch
        {
            WatchStateFilter.Watched => query.Where(v => context.WatchHistories.Any(w => w.VideoId == v.Id && w.IsWatched)),
            WatchStateFilter.Unwatched => query.Where(v => !context.WatchHistories.Any(w => w.VideoId == v.Id && w.IsWatched)),
            WatchStateFilter.ContinueWatching => query.Where(v => context.WatchHistories.Any(w =>
                w.VideoId == v.Id && !w.IsWatched && w.PercentComplete > 0 && w.PercentComplete < 90)),
            _ => query
        };

        (query, var stopped) = await ApplyPatternsAsync(context, query, filter.SearchText, filter.SearchIn, patternLimit ?? DefaultPatternScanLimit);

        if (!string.IsNullOrWhiteSpace(filter.SearchText) &&
            (filter.ChannelId != null || filter.PlaylistId != null || filter.LibraryFolderId != null || filter.CollectionId != null))
            query = await ExcludeForeignFilesAsync(context, query);

        return (query, relevance, stopped);
    }

    /// <summary>
    /// The counts of the system views in one pass over the videos. The conditions match
    /// <see cref="Models.LibraryShowFilter"/> and <see cref="QueryAsync"/>; a test checks that they agree.
    /// </summary>
    /// <summary>The not downloaded videos of the view counts, as <c>IX_Videos_SystemViews</c> holds it: SQLite only uses the same text.</summary>
    internal const string NotDownloadedSql = "(\"Status\" <> 2 AND (\"FilePath\" IS NULL OR \"FilePath\" = '')) OR \"FileRemovedAt\" IS NOT NULL";

    private const string SystemViewCountsSql = """
        SELECT
            COUNT(*) AS "All",
            COALESCE(SUM((v."Status" <> 2 AND (v."FilePath" IS NULL OR v."FilePath" = '')) OR v."FileRemovedAt" IS NOT NULL), 0) AS "NotDownloaded",
            COALESCE(SUM(v."IsNew"), 0) AS "New",
            COALESCE(SUM(COALESCE(w."Started", 0)), 0) AS "ContinueWatching",
            COALESCE(SUM(v."IsWatchLater"), 0) AS "WatchLater",
            COALESCE(SUM(v."IsBookmarked"), 0) AS "Bookmarks",
            COALESCE(SUM(v."IsFavorite"), 0) AS "Favorites",
            COALESCE(SUM(CASE WHEN COALESCE(w."Watched", 0) = 0 THEN 1 ELSE 0 END), 0) AS "Unwatched",
            COALESCE(SUM(CASE WHEN v."DownloadedAt" >= @recentSince OR v."FoundAt" >= @recentSince THEN 1 ELSE 0 END), 0) AS "Recent",
            COALESCE(SUM(CASE WHEN v."ChannelId" IS NULL AND v."FolderId" IS NULL
                AND NOT EXISTS (SELECT 1 FROM "PlaylistVideos" AS pv WHERE pv."VideoId" = v."Id") THEN 1 ELSE 0 END), 0) AS "Unsorted",
            COALESCE(SUM(v."IsMissing"), 0) AS "Missing",
            COALESCE(SUM(v."IsArchived"), 0) AS "Archived",
            COALESCE(SUM(CASE WHEN v."LiveStatus" IN (@upcoming, @live) THEN 1 ELSE 0 END), 0) AS "Livestreams",
            COALESCE(SUM(CASE WHEN v."ClipOfVideoId" IS NOT NULL THEN 1 ELSE 0 END), 0) AS "VideoClips",
            COALESCE(SUM(v."IsTemporary"), 0) AS "Temporary"
        FROM "Videos" AS v
        LEFT JOIN (
            SELECT h."VideoId",
                   MAX(CASE WHEN h."IsWatched" THEN 1 ELSE 0 END) AS "Watched",
                   MAX(CASE WHEN NOT h."IsWatched" AND h."PercentComplete" > 0 AND h."PercentComplete" < 90 THEN 1 ELSE 0 END) AS "Started"
            FROM "WatchHistories" AS h
            GROUP BY h."VideoId"
        ) AS w ON w."VideoId" = v."Id"
        """;

    public async Task<Models.SystemViewCounts> GetSystemViewCountsAsync(LibraryFilter? scope = null, DateTime? recentSince = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var since = recentSince ?? Models.LibraryShowFilter.RecentSince(DateTime.UtcNow);
        if (scope is { IsEmpty: false })
        {
            // Use the same source, search and advanced predicates as paging, in one aggregate query.
            var videos = await QueryAsync(context, scope);
            return await videos.GroupBy(v => 1).Select(g => new Models.SystemViewCounts(
                g.Count(),
                g.Count(v => v.IsNew),
                g.Count(v => context.WatchHistories.Any(w => w.VideoId == v.Id && !w.IsWatched && w.PercentComplete > 0 && w.PercentComplete < 90)),
                g.Count(v => v.IsWatchLater),
                g.Count(v => v.IsBookmarked),
                g.Count(v => v.IsFavorite),
                g.Count(v => !context.WatchHistories.Any(w => w.VideoId == v.Id && w.IsWatched)),
                g.Count(v => v.DownloadedAt >= since || v.FoundAt >= since),
                g.Count(v => v.ChannelId == null && v.FolderId == null && !context.PlaylistVideos.Any(pv => pv.VideoId == v.Id)),
                g.Count(v => v.IsMissing),
                g.Count(v => (v.Status != DownloadStatus.Complete && string.IsNullOrEmpty(v.FilePath)) || v.FileRemovedAt != null),
                g.Count(v => v.IsArchived),
                g.Count(v => v.LiveStatus == VideoLiveStatus.Upcoming || v.LiveStatus == VideoLiveStatus.Live),
                g.Count(v => v.ClipOfVideoId != null),
                g.Count(v => v.IsTemporary)
            )).SingleOrDefaultAsync() ?? Models.SystemViewCounts.Empty;
        }

        var recentSinceParameter = new SqliteParameter("@recentSince", since);
        var upcoming = new SqliteParameter("@upcoming", (int)VideoLiveStatus.Upcoming);
        var live = new SqliteParameter("@live", (int)VideoLiveStatus.Live);
        var rows = await context.Database
            .SqlQueryRaw<SystemViewCountsRow>(SystemViewCountsSql, recentSinceParameter, upcoming, live)
            .ToListAsync();
        var row = rows.Single();
        return new Models.SystemViewCounts(row.All, row.New, row.ContinueWatching, row.WatchLater, row.Bookmarks,
            row.Favorites, row.Unwatched, row.Recent, row.Unsorted, row.Missing, row.NotDownloaded, row.Archived, row.Livestreams,
            row.VideoClips, row.Temporary);
    }

    /// <summary>One row of <see cref="SystemViewCountsSql"/>.</summary>
    private sealed class SystemViewCountsRow
    {
        public int All { get; set; }
        public int NotDownloaded { get; set; }
        public int New { get; set; }
        public int ContinueWatching { get; set; }
        public int WatchLater { get; set; }
        public int Bookmarks { get; set; }
        public int Favorites { get; set; }
        public int Unwatched { get; set; }
        public int Recent { get; set; }
        public int Unsorted { get; set; }
        public int Missing { get; set; }
        public int Archived { get; set; }
        public int Livestreams { get; set; }
        public int VideoClips { get; set; }
        public int Temporary { get; set; }
    }

    public async Task<IReadOnlyDictionary<int, int>> GetNewCountsByChannelAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .AsNoTracking()
            .Where(v => v.IsNew && v.ChannelId != null)
            .GroupBy(v => v.ChannelId!.Value)
            .Select(g => new { ChannelId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.ChannelId, g => g.Count);
    }

    /// <summary>
    /// The videos in the library folders: those put in them, and every video of the channels and playlists in them,
    /// so that new downloads of those channels show without any action.
    /// </summary>
    private static async Task<IQueryable<Video>> FilterByLibraryFoldersAsync(
        MakeItOfflineDbContext context, IQueryable<Video> query, List<int> folderIds)
    {
        var channelIds = await context.Channels.AsNoTracking()
            .Where(c => c.LibraryFolderId != null && folderIds.Contains(c.LibraryFolderId.Value))
            .Select(c => c.Id)
            .ToListAsync();
        var playlistIds = await context.Playlists.AsNoTracking()
            .Where(p => p.LibraryFolderId != null && folderIds.Contains(p.LibraryFolderId.Value))
            .Select(p => p.Id)
            .ToListAsync();

        // Each part only when needed, so the common case stays a plain lookup on the FolderId index
        return (channelIds.Count, playlistIds.Count) switch
        {
            (0, 0) => query.Where(v => v.FolderId != null && folderIds.Contains(v.FolderId.Value)),
            (_, 0) => query.Where(v => (v.FolderId != null && folderIds.Contains(v.FolderId.Value))
                                       || (v.ChannelId != null && channelIds.Contains(v.ChannelId.Value))),
            (0, _) => query.Where(v => (v.FolderId != null && folderIds.Contains(v.FolderId.Value))
                                       || context.PlaylistVideos.Any(pv => pv.VideoId == v.Id && playlistIds.Contains(pv.PlaylistId))),
            _ => query.Where(v => (v.FolderId != null && folderIds.Contains(v.FolderId.Value))
                                  || (v.ChannelId != null && channelIds.Contains(v.ChannelId.Value))
                                  || context.PlaylistVideos.Any(pv => pv.VideoId == v.Id && playlistIds.Contains(pv.PlaylistId)))
        };
    }

    /// <summary>The library folder and all folders inside it, at any depth.</summary>
    private static async Task<List<int>> GetFolderAndSubfolderIdsAsync(MakeItOfflineDbContext context, int folderId)
    {
        var parents = await context.Folders
            .AsNoTracking()
            .Select(f => new { f.Id, f.ParentFolderId })
            .ToListAsync();
        var children = parents
            .Where(f => f.ParentFolderId != null)
            .ToLookup(f => f.ParentFolderId!.Value, f => f.Id);

        var ids = new List<int> { folderId };
        for (var i = 0; i < ids.Count; i++)
        {
            ids.AddRange(children[ids[i]].Where(id => !ids.Contains(id)));
        }

        return ids;
    }

    /// <summary>Fills in whether each video was watched, and how far, from the player's history.</summary>
    private static async Task AddWatchStatesAsync(MakeItOfflineDbContext context, IReadOnlyCollection<Video> videos)
    {
        if (videos.Count == 0)
            return;

        var ids = videos.Select(v => v.Id).ToList();
        var states = await context.WatchHistories
            .AsNoTracking()
            .Where(w => ids.Contains(w.VideoId))
            .Select(w => new { w.VideoId, w.IsWatched, w.PercentComplete })
            .ToDictionaryAsync(w => w.VideoId);

        foreach (var video in videos)
        {
            if (states.TryGetValue(video.Id, out var state))
            {
                video.IsWatched = state.IsWatched;
                video.WatchPercent = state.PercentComplete;
            }
        }
    }

    public async Task<int> GetTotalCountAsync(DownloadStatus? statusFilter = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var query = context.Videos.AsQueryable();

        if (statusFilter.HasValue)
        {
            query = query.Where(v => v.Status == statusFilter.Value);
        }

        return await query.CountAsync();
    }

    public async Task<int> GetSearchCountAsync(string searchQuery, DownloadStatus? statusFilter = null)
    {
        // The same search as the Library's; not cached, so that the count is always right
        return await CountAsync(SearchFilter(searchQuery, statusFilter));
    }

    public async Task<IEnumerable<Video>> GetByIdsAsync(IEnumerable<int> ids)
    {
        var idList = ids.ToList();
        if (!idList.Any())
        {
            return Enumerable.Empty<Video>();
        }

        await using var context = await _contextFactory.CreateDbContextAsync();
        var videos = await context.Videos
            .AsNoTracking()
            .Include(v => v.Channel)
            .Include(v => v.Tags)
            .Where(v => idList.Contains(v.Id))
            .ToListAsync();
        await AddWatchStatesAsync(context, videos);
        return videos;
    }

    public async Task UpdateTagsAsync(int videoId, IEnumerable<int> tagIds)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var video = await context.Videos
            .Include(v => v.Tags)
            .FirstOrDefaultAsync(v => v.Id == videoId);

        if (video == null)
        {
            throw new ArgumentException($"Video with ID {videoId} not found", nameof(videoId));
        }

        var tagIdList = tagIds.ToList();
        var tags = await context.Tags
            .Where(t => tagIdList.Contains(t.Id))
            .ToListAsync();

        video.Tags.Clear();
        foreach (var tag in tags)
        {
            video.Tags.Add(tag);
        }

        await context.SaveChangesAsync();
    }

    public async Task<IEnumerable<Video>> GetFavoritesAsync(int skip, int take)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .AsNoTracking()
            .Include(v => v.Channel)
            .Include(v => v.Tags)
            .Where(v => v.IsFavorite)
            .OrderByDescending(v => v.FavoriteChangedAt.HasValue)
            .ThenByDescending(v => v.FavoriteChangedAt)
            .Skip(skip)
            .Take(take)
            .ToListAsync();
    }

    public async Task<int> GetFavoritesCountAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .Where(v => v.IsFavorite)
            .CountAsync();
    }

    public async Task ToggleFavoriteAsync(int videoId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var video = await context.Videos.FindAsync(videoId);
        if (video == null)
        {
            throw new InvalidOperationException($"Video with ID {videoId} not found");
        }

        video.IsFavorite = !video.IsFavorite;
        video.FavoriteChangedAt = DateTime.UtcNow;

        await context.SaveChangesAsync();

    }

    public async Task<bool> SetLivestreamActionsAsync(int videoId, LivestreamActions actions) =>
        await SaveLivestreamActionsAsync(v => v.Id == videoId, actions) > 0;

    public Task<int> CancelLivestreamActionsAsync() => SaveLivestreamActionsAsync(v => true, LivestreamActions.Off);

    private async Task<int> SaveLivestreamActionsAsync(Expression<Func<Video, bool>> which, LivestreamActions actions)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Videos
            .Where(which)
            .Where(v => v.LiveStatus == VideoLiveStatus.Upcoming || v.LiveStatus == VideoLiveStatus.Live || v.LiveStatus == VideoLiveStatus.PostLive)
            .ExecuteUpdateAsync(s => s
                .SetProperty(v => v.LiveNotifyOverride, actions.Notify)
                .SetProperty(v => v.LiveAlarmOverride, actions.Alarm)
                .SetProperty(v => v.LiveOpenOverride, actions.OpenInBrowser)
                .SetProperty(v => v.LiveRecordOverride, actions.Record)
                .SetProperty(v => v.LiveDownloadOverride, actions.DownloadWhenEnded));
        return changed;
    }

    public async Task<bool> CorrectLiveStatusAsync(int videoId, bool isStream)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var status = isStream ? VideoLiveStatus.Upcoming : VideoLiveStatus.NotLive;
        var changed = await context.Videos.Where(v => v.Id == videoId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(v => v.IsLiveStatusCorrected, !isStream)
                .SetProperty(v => v.LiveStatus, status)
                .SetProperty(v => v.LiveStatusChangedAt, (DateTime?)DateTime.UtcNow));

        return changed > 0;
    }

    public async Task<(bool Changed, LivestreamActions Actions)> UpdateLiveStatusAsync(int videoId, VideoLiveStatus status, DateTime? startsAt)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var video = await context.Videos.FirstOrDefaultAsync(v => v.Id == videoId);
        if (video == null)
            return (false, LivestreamActions.Default);

        // "Not a livestream" was chosen, perhaps while the caller was looking at the site
        if (video.IsLiveStatusCorrected)
            return (false, video.LiveActions);

        var changed = video.LiveStatus != status;
        var start = startsAt ?? video.LiveStartsAt;
        if (!changed && video.LiveStartsAt == start)
            return (false, video.LiveActions);

        video.LiveStatus = status;
        video.LiveStartsAt = start;
        if (changed)
            video.LiveStatusChangedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();

        return (changed, video.LiveActions);
    }

    public async Task<bool> SetUploadDateIfMissingAsync(int videoId, DateTime uploadDate)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var changed = await context.Videos
            .Where(v => v.Id == videoId && (v.UploadDate == null || v.UploadDateFromFile))
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.UploadDate, (DateTime?)uploadDate).SetProperty(v => v.UploadDateFromFile, false));
        return changed > 0;
    }

    public async Task<int> SetThumbnailsIfMissingAsync(IReadOnlyCollection<(int VideoId, string? Url, string? FilePath)> thumbnails)
    {
        if (thumbnails.Count == 0)
            return 0;

        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var changed = 0;
        foreach (var (videoId, url, filePath) in thumbnails)
        {
            if (!string.IsNullOrEmpty(url))
                changed += await context.Videos
                    .Where(v => v.Id == videoId && (v.ThumbnailUrl == null || v.ThumbnailUrl == ""))
                    .ExecuteUpdateAsync(s => s.SetProperty(v => v.ThumbnailUrl, url));
            if (!string.IsNullOrEmpty(filePath))
                changed += await context.Videos
                    .Where(v => v.Id == videoId && (v.ThumbnailFilePath == null || v.ThumbnailFilePath == ""))
                    .ExecuteUpdateAsync(s => s.SetProperty(v => v.ThumbnailFilePath, filePath));
        }

        await transaction.CommitAsync();
        return changed;
    }

    public async Task HoldOlderVideosAsync(IReadOnlyCollection<int> videoIds)
    {
        if (videoIds.Count == 0)
            return;
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Videos.Where(v => videoIds.Contains(v.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsHeldOlderVideo, true));
    }

    public async Task<int> SaveListOrderAsync(IReadOnlyList<IReadOnlyList<Services.ListedVideo>> lists)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var changed = 0;
        foreach (var list in lists)
        {
            var ids = list.Select(v => v.VideoId).ToList();
            var stored = await context.Videos.Where(v => ids.Contains(v.Id))
                .Select(v => new Services.ListPlace(v.Id, v.UploadDateFromFile ? null : v.UploadDate, v.ListedDate, v.ListRank, v.CreatedAt))
                .ToDictionaryAsync(v => v.VideoId);
            var present = list.Where(v => stored.ContainsKey(v.VideoId)).ToList();
            var before = present.Select(v => stored[v.VideoId]).ToList();
            var after = Services.ChannelListOrder.Arrange(before, present.Select(v => v.Date).ToList(), DateTime.UtcNow.Ticks);
            // One statement for many videos: other saves wait until the transaction ends
            foreach (var places in before.Zip(after).Where(pair => pair.First != pair.Second).Select(pair => pair.Second).Chunk(200))
                changed += await SavePlacesAsync(context, places);
        }

        await transaction.CommitAsync();
        return changed;
    }

    private static async Task<int> SavePlacesAsync(MakeItOfflineDbContext context, Services.ListPlace[] places)
    {
        var rows = string.Join(", ", places.Select((_, i) => $"(@id{i}, @listed{i}, @rank{i}, @created{i})"));
        var parameters = places.SelectMany((place, i) => new object[]
        {
            new SqliteParameter($"@id{i}", place.VideoId),
            new SqliteParameter($"@listed{i}", (object?)place.ListedDate ?? DBNull.Value),
            new SqliteParameter($"@rank{i}", (object?)place.ListRank ?? DBNull.Value),
            new SqliteParameter($"@created{i}", place.CreatedAt)
        });
        // The list knows better than the date of the file. column1 to column4 are SQLite's names for the VALUES.
        var sql = "UPDATE \"Videos\" SET " +
            "\"UploadDate\" = CASE WHEN \"UploadDateFromFile\" AND place.column2 IS NOT NULL THEN NULL ELSE \"UploadDate\" END, " +
            "\"UploadDateFromFile\" = \"UploadDateFromFile\" AND place.column2 IS NULL, " +
            "\"ListedDate\" = place.column2, \"ListRank\" = place.column3, \"CreatedAt\" = place.column4 " +
            "FROM (VALUES " + rows + ") AS place WHERE \"Videos\".\"Id\" = place.column1";
        return await context.Database.ExecuteSqlRawAsync(sql, parameters);
    }

    public async Task<int> SetListedDatesIfMissingAsync(IReadOnlyCollection<Services.ListedVideo> videos)
    {
        var dates = videos.Where(v => v.Date != null).DistinctBy(v => v.VideoId).ToDictionary(v => v.VideoId, v => v.Date);
        if (dates.Count == 0)
            return 0;

        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        var ids = dates.Keys.ToList();
        var missing = await context.Videos
            .Where(v => ids.Contains(v.Id) && (v.UploadDate == null || v.UploadDateFromFile) && v.ListedDate == null)
            .Select(v => v.Id)
            .ToListAsync();
        foreach (var id in missing)
        {
            var date = dates[id];
            await context.Videos.Where(v => v.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(v => v.ListedDate, date).SetProperty(v => v.UploadDate, (DateTime?)null).SetProperty(v => v.UploadDateFromFile, false));
        }

        await transaction.CommitAsync();
        return missing.Count;
    }

    public async Task SetLiveRecordingAsync(int videoId, LiveRecordingState state)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var video = await context.Videos.FirstOrDefaultAsync(v => v.Id == videoId);
        if (video == null || video.LiveRecording == state)
            return;

        video.LiveRecording = state;
        await context.SaveChangesAsync();
    }

    public Task<IReadOnlyList<Video>> GetWatchedLivestreamsAsync(int limit) => FindLivestreamsAsync(limit,
        v => v.LiveStatus == VideoLiveStatus.Upcoming || v.LiveStatus == VideoLiveStatus.Live || v.LiveStatus == VideoLiveStatus.PostLive);

    public async Task<Video?> GetLivestreamAsync(int videoId) =>
        (await FindLivestreamsAsync(1, v => v.Id == videoId)).FirstOrDefault();

    private async Task<IReadOnlyList<Video>> FindLivestreamsAsync(int limit, Expression<Func<Video, bool>> which)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var switches = await FolderSwitches.LoadAsync(context);
        var blocked = switches.NoChecks;
        // A stream that is on, or has just ended, without a known start counts as starting now: behind the ones still to
        // come it would never be looked at once there are more than the limit
        var now = DateTime.UtcNow;
        var watched = await context.Videos
            .AsNoTracking()
            .Include(v => v.Channel)
            .Where(v => !v.DontCheck && (v.FolderId == null || !blocked.Contains(v.FolderId.Value)) &&
                (v.Channel == null || v.Channel.LibraryFolderId == null || !blocked.Contains(v.Channel.LibraryFolderId.Value)) &&
                !v.PlaylistVideos.Any(link => link.Playlist.LibraryFolderId != null && blocked.Contains(link.Playlist.LibraryFolderId.Value)))
            .Where(which)
            .OrderBy(v => v.LiveStartsAt == null && v.LiveStatus == VideoLiveStatus.Upcoming)
            .ThenBy(v => v.LiveStartsAt ?? now)
            .ThenBy(v => v.Id)
            .Take(limit)
            .ToListAsync();
        foreach (var video in watched)
            switches.ForQueue(video, video.Channel?.LibraryFolderId);
        if (watched.Count > 0 && switches.NoDownloads.Count > 0)
        {
            var ids = watched.Select(v => v.Id).ToArray();
            var held = await context.PlaylistVideos.Where(link => ids.Contains(link.VideoId) && link.Playlist.LibraryFolderId != null &&
                    switches.NoDownloads.Contains(link.Playlist.LibraryFolderId.Value))
                .Select(link => link.VideoId).ToHashSetAsync();
            foreach (var video in watched.Where(v => held.Contains(v.Id)))
                video.FolderBlocksDownload = true;
        }
        return watched;
    }

    public async Task SetOtherTitleAsync(int videoId, string? title)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Videos.Where(v => v.Id == videoId).ExecuteUpdateAsync(s => s.SetProperty(v => v.OtherTitle, title));
    }

    public async Task<Video?> UpdateMetadataAsync(int videoId, VideoMetadataUpdate update)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var video = await context.Videos.Include(v => v.SubtitleFiles).FirstOrDefaultAsync(v => v.Id == videoId);
        if (video == null)
            return null;

        video.SetTitleFromSite(update.Title);
        video.Description = update.Description ?? video.Description;
        video.Uploader = update.Uploader ?? video.Uploader;
        if (update.UploadDate is { } uploadDate)
            video.UploadDate = uploadDate;
        video.Duration = update.Duration ?? video.Duration;
        video.ViewCount = update.ViewCount ?? video.ViewCount;
        video.LikeCount = update.LikeCount ?? video.LikeCount;
        video.AgeLimit = update.AgeLimit ?? video.AgeLimit;
        video.Format = update.Format ?? video.Format;
        video.Quality = update.Quality ?? video.Quality;
        video.ExpectedFileSizeBytes = update.ExpectedFileSizeBytes ?? video.ExpectedFileSizeBytes;
        video.FileSizeBytes = update.FileSizeBytes ?? video.FileSizeBytes;
        video.ThumbnailUrl = update.ThumbnailUrl ?? video.ThumbnailUrl;
        video.ThumbnailFilePath = update.ThumbnailFilePath ?? video.ThumbnailFilePath;
        if (update.Note != null)
            video.ErrorMessage = update.Note.Length == 0 ? null : update.Note;
        if (!string.IsNullOrEmpty(video.FilePath) && update.CompanionFiles.Count > 0)
            SeparateFiles.Record(video, video.FilePath, update.CompanionFiles);
        CompanionFiles.Record(video, update.CompanionFiles, replace: true);

        await context.SaveChangesAsync();
        return video;
    }

    public Task<NamedAfterIdResult?> RenameFilesNamedAfterIdAsync(Video video, AppSettings settings, SubscriptionFileCheck files,
        CancellationToken cancellationToken = default)
    {
        var refresh = new FileNameRefresh(_contextFactory, LoggerService.ForContext<VideoRepository>(), () => settings);
        return refresh.RenameNamedAfterIdAsync(video, files, cancellationToken);
    }

    public async Task<int> SetArchivedAsync(IReadOnlyCollection<int> videoIds, bool archived)
    {
        if (videoIds.Count == 0)
            return 0;

        await using var context = await _contextFactory.CreateDbContextAsync();
        var ids = videoIds.Distinct().ToList();
        var videos = await context.Videos.Where(v => ids.Contains(v.Id) && v.IsArchived != archived).ToListAsync();
        foreach (var video in videos)
        {
            video.IsArchived = archived;
            video.ArchivedAt = archived ? DateTime.UtcNow : null;
        }

        await context.SaveChangesAsync();
        return videos.Count;
    }

    internal static IQueryable<Video> ApplySorting(IQueryable<Video> query, VideoSortBy sortBy, bool descending)
    {
        // Note: SQLite sorts NULLs lowest (NULLs last in DESC, first in ASC), which matches HasValue ordering
        // while allowing SQLite to use B-tree indexes (IX_Videos_DownloadedOrder, IX_Videos_FileSizeBytes, etc.)
        // without a full 100k+ row table scan and temp B-tree sort.
        // Videos that are equal (all that are not downloaded, for one) follow the site's order, see ThenByListOrder.
        return sortBy switch
        {
            VideoSortBy.DateCreated => (descending ? query.OrderByDescending(v => v.CreatedAt) : query.OrderBy(v => v.CreatedAt))
                .ThenByListOrder(descending),

            VideoSortBy.Title => (descending ? query.OrderByDescending(v => v.Title) : query.OrderBy(v => v.Title))
                .ThenByListOrder(descending),

            VideoSortBy.FileSize => (descending ? query.OrderByDescending(v => v.FileSizeBytes) : query.OrderBy(v => v.FileSizeBytes))
                .ThenByListOrder(descending),

            VideoSortBy.Duration => (descending ? query.OrderByDescending(v => v.DurationSeconds) : query.OrderBy(v => v.DurationSeconds))
                .ThenByListOrder(descending),

            VideoSortBy.Uploader => (descending ? query.OrderByDescending(v => v.Uploader) : query.OrderBy(v => v.Uploader))
                .ThenByListOrder(descending),

            // Newest first: SQLite puts NULLs last in DESC, so IX_Videos_DateOrder serves it. Oldest first: undated
            // videos still last, served by the expression index IX_Videos_DateOrder_NullsLast.
            VideoSortBy.UploadDate => descending
                ? query.OrderByDescending(v => v.UploadDate ?? v.ListedDate).ThenByDescending(v => v.ListRank).ThenByDescending(v => v.Id)
                : query.OrderBy(v => (v.UploadDate ?? v.ListedDate) == null).ThenByListOrder(false),

            VideoSortBy.HasThumbnail => descending
                ? query.OrderByDescending(v => v.ThumbnailUrl != null && v.ThumbnailUrl != "")
                      .ThenByDescending(v => v.DownloadedAt).ThenByListOrder(true)
                : query.OrderBy(v => v.ThumbnailUrl != null && v.ThumbnailUrl != "")
                      .ThenBy(v => v.DownloadedAt).ThenByListOrder(false),

            // The database's own order: the primary key, so no sort of every video is needed
            VideoSortBy.DatabaseOrder => descending ? query.OrderByDescending(v => v.Id) : query.OrderBy(v => v.Id),

            _ => (descending ? query.OrderByDescending(v => v.DownloadedAt) : query.OrderBy(v => v.DownloadedAt))
                .ThenByListOrder(descending)
        };
    }
}

internal static class VideoOrdering
{
    /// <summary>By upload date (or about when, from a check's list), then by place in the channel's list.</summary>
    public static IOrderedQueryable<Video> ThenByListOrder(this IOrderedQueryable<Video> query, bool descending) => descending
        ? query.ThenByDescending(v => v.UploadDate ?? v.ListedDate).ThenByDescending(v => v.ListRank).ThenByDescending(v => v.Id)
        : query.ThenBy(v => v.UploadDate ?? v.ListedDate).ThenBy(v => v.ListRank).ThenBy(v => v.Id);
}
