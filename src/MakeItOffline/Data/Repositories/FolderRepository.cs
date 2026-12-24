using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository implementation for Folder entity operations.
/// Uses DbContextFactory to create short-lived DbContext instances per operation
/// for thread-safe concurrent access.
/// </summary>
public class FolderRepository : IFolderRepository
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;

    public FolderRepository(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task<Folder?> GetByIdAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Folders
            .AsNoTracking()
            .Include(f => f.ParentFolder)
            .FirstOrDefaultAsync(f => f.Id == id);
    }

    public async Task<Folder?> GetByIdWithChildrenAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var folder = await context.Folders
            .AsNoTracking()
            .Include(f => f.ParentFolder)
            .Include(f => f.ChildFolders)
            .FirstOrDefaultAsync(f => f.Id == id);

        if (folder != null)
        {
            await LoadChildrenRecursivelyAsync(folder);
        }

        return folder;
    }

    public async Task<IEnumerable<Folder>> GetAllAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Folders
            .AsNoTracking()
            .OrderBy(f => f.Name)
            .ToListAsync();
    }

    public async Task<IEnumerable<Folder>> GetRootFoldersAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Folders
            .AsNoTracking()
            .Where(f => f.ParentFolderId == null)
            .OrderBy(f => f.SortOrder)
            .ThenBy(f => f.Name)
            .ToListAsync();
    }

    public async Task<IEnumerable<Folder>> GetRootFoldersWithChildrenAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Folders
            .AsNoTracking()
            .Include(f => f.ChildFolders.OrderBy(c => c.SortOrder).ThenBy(c => c.Name))
            .Where(f => f.ParentFolderId == null)
            .OrderBy(f => f.SortOrder)
            .ThenBy(f => f.Name)
            .ToListAsync();
    }

    public async Task<IEnumerable<Folder>> GetFolderTreeAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var rootFolders = await context.Folders
            .AsNoTracking()
            .Where(f => f.ParentFolderId == null)
            .OrderBy(f => f.SortOrder)
            .ThenBy(f => f.Name)
            .ToListAsync();

        foreach (var folder in rootFolders)
        {
            await LoadChildrenRecursivelyAsync(folder);
        }

        return rootFolders;
    }

    public async Task<IEnumerable<Folder>> GetChildFoldersAsync(int parentFolderId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Folders
            .AsNoTracking()
            .Where(f => f.ParentFolderId == parentFolderId)
            .OrderBy(f => f.SortOrder)
            .ThenBy(f => f.Name)
            .ToListAsync();
    }

    public async Task<Folder?> GetByNameAsync(string name, int? parentFolderId = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var lower = name.ToLowerInvariant();
        return await context.Folders
            .AsNoTracking()
            .Where(f => f.Name.ToLower() == lower && f.ParentFolderId == parentFolderId)
            .FirstOrDefaultAsync();
    }

    public async Task<List<Folder>> GetFolderPathAsync(int folderId)
    {
        var path = new List<Folder>();
        var folder = await GetByIdAsync(folderId);

        while (folder != null)
        {
            path.Insert(0, folder);
            folder = folder.ParentFolderId.HasValue
                ? await GetByIdAsync(folder.ParentFolderId.Value)
                : null;
        }

        return path;
    }

    public async Task<IEnumerable<Folder>> GetAllDescendantsAsync(int folderId)
    {
        var descendants = new List<Folder>();
        var children = await GetChildFoldersAsync(folderId);

        foreach (var child in children)
        {
            descendants.Add(child);
            var childDescendants = await GetAllDescendantsAsync(child.Id);
            descendants.AddRange(childDescendants);
        }

        return descendants;
    }

    public async Task<Folder> AddAsync(Folder folder)
    {
        folder.CreatedAt = DateTime.UtcNow;

        if (folder.ParentFolderId.HasValue)
        {
            var children = await GetChildFoldersAsync(folder.ParentFolderId.Value);
            folder.SortOrder = children.Any() ? children.Max(f => f.SortOrder) + 1 : 0;
        }
        else
        {
            var rootFolders = await GetRootFoldersAsync();
            folder.SortOrder = rootFolders.Any() ? rootFolders.Max(f => f.SortOrder) + 1 : 0;
        }

        await using var context = await _contextFactory.CreateDbContextAsync();
        context.Folders.Add(folder);
        await context.SaveChangesAsync();

        return folder;
    }

    public async Task<Folder> UpdateAsync(Folder folder)
    {
        folder.ModifiedAt = DateTime.UtcNow;
        await using var context = await _contextFactory.CreateDbContextAsync();
        context.Folders.Update(folder);
        await context.SaveChangesAsync();

        return folder;
    }

    public async Task DeleteAsync(int id, int? moveVideosToFolderId = null, bool deleteChildren = false)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var folder = await context.Folders
            .Include(f => f.ChildFolders)
            .Include(f => f.Videos)
            .FirstOrDefaultAsync(f => f.Id == id);

        if (folder == null)
            return;

        if (deleteChildren)
        {
            var descendants = await GetAllDescendantsAsync(id);
            foreach (var descendant in descendants)
            {
                var childFolder = await context.Folders
                    .Include(f => f.Videos)
                    .FirstOrDefaultAsync(f => f.Id == descendant.Id);

                if (childFolder != null)
                {
                    foreach (var video in childFolder.Videos)
                    {
                        video.FolderId = moveVideosToFolderId;
                    }
                    await MoveSourcesAsync(context, childFolder.Id, moveVideosToFolderId);
                    context.Folders.Remove(childFolder);
                }
            }
        }
        else
        {
            foreach (var childFolder in folder.ChildFolders)
            {
                childFolder.ParentFolderId = folder.ParentFolderId;
            }
        }

        foreach (var video in folder.Videos)
        {
            video.FolderId = moveVideosToFolderId;
        }

        // Channels and playlists go where the videos go; they stay in the library
        await MoveSourcesAsync(context, folder.Id, moveVideosToFolderId);

        context.Folders.Remove(folder);
        await context.SaveChangesAsync();
    }

    public async Task<Folder> MoveAsync(int folderId, int? newParentFolderId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var folder = await context.Folders.FindAsync(folderId);
        if (folder == null)
            throw new InvalidOperationException($"Folder with ID {folderId} not found");

        if (newParentFolderId.HasValue)
        {
            var descendants = await GetAllDescendantsAsync(folderId);
            if (descendants.Any(d => d.Id == newParentFolderId.Value))
            {
                throw new InvalidOperationException("Cannot move a folder into one of its descendants");
            }

            var newParent = await GetByIdAsync(newParentFolderId.Value);
            if (newParent == null)
                throw new InvalidOperationException($"Parent folder with ID {newParentFolderId} not found");
        }

        folder.ParentFolderId = newParentFolderId;
        folder.ModifiedAt = DateTime.UtcNow;

        var siblings = newParentFolderId.HasValue
            ? await GetChildFoldersAsync(newParentFolderId.Value)
            : await GetRootFoldersAsync();

        folder.SortOrder = siblings.Any() ? siblings.Max(f => f.SortOrder) + 1 : 0;

        context.Folders.Update(folder);
        await context.SaveChangesAsync();

        return folder;
    }

    public async Task<bool> ExistsAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Folders.AnyAsync(f => f.Id == id);
    }

    public async Task<bool> NameExistsAsync(string name, int? parentFolderId = null, int? excludeFolderId = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var lower = name.ToLowerInvariant();
        var query = context.Folders
            .Where(f => f.Name.ToLower() == lower && f.ParentFolderId == parentFolderId);

        if (excludeFolderId.HasValue)
        {
            query = query.Where(f => f.Id != excludeFolderId.Value);
        }

        return await query.AnyAsync();
    }

    public async Task<int> GetVideoCountAsync(int folderId, bool includeSubfolders = false)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        if (!includeSubfolders)
        {
            return await context.Videos.CountAsync(v => v.FolderId == folderId);
        }

        var folderIds = new List<int> { folderId };
        var descendants = await GetAllDescendantsAsync(folderId);
        folderIds.AddRange(descendants.Select(d => d.Id));

        return await context.Videos.CountAsync(v => v.FolderId != null && folderIds.Contains(v.FolderId.Value));
    }

    public async Task<long> GetTotalSizeAsync(int folderId, bool includeSubfolders = false)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        if (!includeSubfolders)
        {
            return await context.Videos
                .Where(v => v.FolderId == folderId && v.FileSizeBytes != null)
                .SumAsync(v => v.FileSizeBytes ?? 0);
        }

        var folderIds = new List<int> { folderId };
        var descendants = await GetAllDescendantsAsync(folderId);
        folderIds.AddRange(descendants.Select(d => d.Id));

        return await context.Videos
            .Where(v => v.FolderId != null && folderIds.Contains(v.FolderId.Value) && v.FileSizeBytes != null)
            .SumAsync(v => v.FileSizeBytes ?? 0);
    }

    public async Task<IEnumerable<Folder>> SearchAsync(string searchQuery)
    {
        if (string.IsNullOrWhiteSpace(searchQuery))
            return await GetAllAsync();

        await using var context = await _contextFactory.CreateDbContextAsync();
        var lowerQuery = searchQuery.ToLowerInvariant();
        return await context.Folders
            .AsNoTracking()
            .Where(f => f.Name.ToLower().Contains(lowerQuery) ||
                       (f.Description != null && f.Description.ToLower().Contains(lowerQuery)))
            .OrderBy(f => f.Name)
            .ToListAsync();
    }

    public async Task UpdateSortOrdersAsync(Dictionary<int, int> folderSortOrders)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        foreach (var kvp in folderSortOrders)
        {
            var folder = await context.Folders.FindAsync(kvp.Key);
            if (folder != null)
            {
                folder.SortOrder = kvp.Value;
                folder.ModifiedAt = DateTime.UtcNow;
            }
        }

        await context.SaveChangesAsync();
    }

    public async Task<Dictionary<int, int>> GetDirectVideoCountsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Videos
            .Where(v => v.FolderId != null)
            .GroupBy(v => v.FolderId!.Value)
            .Select(g => new { FolderId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.FolderId, g => g.Count);
    }

    public async Task SetExpandedAsync(int folderId, bool isExpanded)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Folders
            .Where(f => f.Id == folderId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.IsExpanded, isExpanded));
    }

    public async Task SetHiddenAsync(int folderId, bool isHidden)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.Folders
            .Where(f => f.Id == folderId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.IsHidden, isHidden));
    }

    public async Task<int> ShowAllHiddenAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.Folders
            .Where(f => f.IsHidden)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.IsHidden, false));
    }

    public async Task<Dictionary<int, HashSet<int>>> GetDirectVideoIdsAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var result = new Dictionary<int, HashSet<int>>();

        void Add(int folderId, int videoId)
        {
            if (!result.TryGetValue(folderId, out var ids))
            {
                ids = new HashSet<int>();
                result[folderId] = ids;
            }

            ids.Add(videoId);
        }

        var own = await context.Videos.AsNoTracking()
            .Where(v => v.FolderId != null)
            .Select(v => new { FolderId = v.FolderId!.Value, v.Id })
            .ToListAsync();
        foreach (var video in own)
        {
            Add(video.FolderId, video.Id);
        }

        var ofChannels = await context.Videos.AsNoTracking()
            .Join(context.Channels.Where(c => c.LibraryFolderId != null), v => v.ChannelId, c => (int?)c.Id,
                (v, c) => new { FolderId = c.LibraryFolderId!.Value, v.Id })
            .ToListAsync();
        foreach (var video in ofChannels)
        {
            Add(video.FolderId, video.Id);
        }

        var ofPlaylists = await context.PlaylistVideos.AsNoTracking()
            .Join(context.Playlists.Where(p => p.LibraryFolderId != null), pv => pv.PlaylistId, p => p.Id,
                (pv, p) => new { FolderId = p.LibraryFolderId!.Value, Id = pv.VideoId })
            .ToListAsync();
        foreach (var video in ofPlaylists)
        {
            Add(video.FolderId, video.Id);
        }

        return result;
    }

    public async Task<IReadOnlyList<LibraryFolderSource>> GetSourcesAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var channels = await context.Channels.AsNoTracking()
            .Where(c => c.LibraryFolderId != null)
            .Select(c => new LibraryFolderSource(LibraryFolderSourceKind.Channel, c.Id, c.Name, c.LibraryFolderId!.Value))
            .ToListAsync();
        var playlists = await context.Playlists.AsNoTracking()
            .Where(p => p.LibraryFolderId != null)
            .Select(p => new LibraryFolderSource(LibraryFolderSourceKind.Playlist, p.Id, p.Name, p.LibraryFolderId!.Value))
            .ToListAsync();
        return channels.Concat(playlists)
            .OrderBy(s => s.Kind)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task SetChannelLibraryFolderAsync(int channelId, int? folderId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await EnsureFolderExistsAsync(context, folderId);
        await context.Channels
            .Where(c => c.Id == channelId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.LibraryFolderId, folderId));
    }

    public async Task SetPlaylistLibraryFolderAsync(int playlistId, int? folderId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await EnsureFolderExistsAsync(context, folderId);
        await context.Playlists
            .Where(p => p.Id == playlistId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.LibraryFolderId, folderId));
    }

    private static async Task EnsureFolderExistsAsync(MakeItOfflineDbContext context, int? folderId)
    {
        if (folderId is { } id && !await context.Folders.AnyAsync(f => f.Id == id))
            throw new InvalidOperationException($"Library folder with ID {id} not found");
    }

    /// <summary>The channels and playlists of a library folder that is being deleted go to another folder, or to none.</summary>
    private static async Task MoveSourcesAsync(MakeItOfflineDbContext context, int folderId, int? moveToFolderId)
    {
        foreach (var channel in await context.Channels.Where(c => c.LibraryFolderId == folderId).ToListAsync())
        {
            channel.LibraryFolderId = moveToFolderId;
        }

        foreach (var playlist in await context.Playlists.Where(p => p.LibraryFolderId == folderId).ToListAsync())
        {
            playlist.LibraryFolderId = moveToFolderId;
        }
    }

    private async Task LoadChildrenRecursivelyAsync(Folder folder)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var children = await context.Folders
            .AsNoTracking()
            .Where(f => f.ParentFolderId == folder.Id)
            .OrderBy(f => f.SortOrder)
            .ThenBy(f => f.Name)
            .ToListAsync();

        folder.ChildFolders = children;

        foreach (var child in children)
        {
            await LoadChildrenRecursivelyAsync(child);
        }
    }
}
