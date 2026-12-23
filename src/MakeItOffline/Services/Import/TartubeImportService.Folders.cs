using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Tartube folders become library folders, and their channels, playlists and loose videos go in them. Library folders
/// group things inside the app: download folders and files are not touched here.
/// </summary>
public partial class TartubeImportService
{
    private const int FolderBatchSize = 500;

    /// <summary>
    /// Makes a library folder for every Tartube folder, keeping nesting and order. A folder with the same name and
    /// parent as one made before is used again, so importing twice adds nothing twice.
    /// </summary>
    private async Task ImportFoldersAsync(TartubeFolderTree tree, ImportStatistics stats, TartubeIdMapping idMapping)
    {
        stats.TotalFolders += tree.Folders.Count;
        if (tree.SkippedFolders.Count > 0)
        {
            _logger?.LogInformation("Tartube system folders not imported: {Folders}", string.Join(", ", tree.SkippedFolders));
        }

        if (tree.FlaggedFolders.Count > 0)
        {
            _logger?.LogInformation("Tartube folders marked fixed or private, imported as ordinary library folders: {Folders}",
                string.Join(", ", tree.FlaggedFolders));
        }

        foreach (var node in tree.Folders)
        {
            try
            {
                int? parentId = node.ParentDbId is { } parentDbId ? idMapping.GetFolderId(parentDbId) : null;
                if (node.ParentDbId != null && parentId == null)
                {
                    _logger?.LogWarning("Tartube folder {Name} goes to the top: its parent folder could not be imported", node.Name);
                }

                var name = node.Name.Length > 200 ? node.Name[..200] : node.Name;
                var lower = name.ToLower();
                var existing = await _dbContext.Folders
                    .FirstOrDefaultAsync(f => f.ParentFolderId == parentId && f.Name.ToLower() == lower);
                if (existing != null)
                {
                    idMapping.AddFolderMapping(node.DbId, existing.Id);
                    stats.SkippedFolders++;
                    _logger?.LogDebug("Tartube folder {Name} matches library folder {FolderId}", name, existing.Id);
                    continue;
                }

                var folder = new Folder
                {
                    Name = name,
                    ParentFolderId = parentId,
                    SortOrder = node.SortOrder,
                    DontCheck = node.DontCheck,
                    DontDownload = node.DontDownload,
                    AlwaysSimulate = node.AlwaysSimulate,
                    DontAddVideos = node.DontAddVideos,
                    CreatedAt = DateTime.UtcNow
                };
                _dbContext.Folders.Add(folder);
                await _dbContext.SaveChangesAsync();
                idMapping.AddFolderMapping(node.DbId, folder.Id);
                stats.ImportedFolders++;
                _logger?.LogInformation("Imported Tartube folder {Name} as library folder {FolderId} (parent {ParentId})",
                    name, folder.Id, parentId?.ToString() ?? "none");
            }
            catch (Exception ex)
            {
                stats.FailedFolders++;
                stats.Errors.Add($"Failed to import folder {node.Name}: {ex.Message}");
                _logger?.LogError(ex, "Failed to import Tartube folder {Name}", node.Name);
            }
        }
    }

    /// <summary>
    /// Puts the imported channels, playlists and loose videos in the library folders of their Tartube folders.
    /// Only empty values are filled: a library folder the user chose since the last import is kept.
    /// </summary>
    private async Task PutInLibraryFoldersAsync(
        TartubeFolderTree tree,
        IReadOnlyList<TartubeMediaObject> channels,
        IReadOnlyList<TartubeMediaObject> playlists,
        IReadOnlyList<(TartubeMediaObject Video, TartubeMediaObject? Parent)> videos,
        ImportOptions options,
        ImportStatistics stats,
        TartubeIdMapping idMapping)
    {
        try
        {
            var channelFolders = Pairs(channels, tree.FolderOf, c => idMapping.GetChannelId(c.DbId), idMapping);
            var put = 0;
            foreach (var batch in channelFolders.Chunk(FolderBatchSize))
            {
                var byId = batch.ToDictionary(p => p.Id, p => p.FolderId);
                var ids = byId.Keys.ToList();
                foreach (var channel in await _dbContext.Channels.Where(c => ids.Contains(c.Id) && c.LibraryFolderId == null).ToListAsync())
                {
                    channel.LibraryFolderId = byId[channel.Id];
                    put++;
                }
            }

            if (options.ImportPlaylists)
            {
                var playlistFolders = Pairs(playlists, tree.FolderOf, p => idMapping.GetPlaylistId(p.DbId), idMapping);
                foreach (var batch in playlistFolders.Chunk(FolderBatchSize))
                {
                    var byId = batch.ToDictionary(p => p.Id, p => p.FolderId);
                    var ids = byId.Keys.ToList();
                    foreach (var playlist in await _dbContext.Playlists.Where(p => ids.Contains(p.Id) && p.LibraryFolderId == null).ToListAsync())
                    {
                        playlist.LibraryFolderId = byId[playlist.Id];
                        put++;
                    }
                }
            }

            if (options.ImportVideos)
            {
                var videoFolders = videos
                    .Where(v => !string.IsNullOrWhiteSpace(v.Video.Source))
                    .Select(v => (Url: v.Video.Source!, FolderId: tree.FolderOfVideo(v.Video) is { } dbId ? idMapping.GetFolderId(dbId) : null))
                    .Where(v => v.FolderId != null)
                    .GroupBy(v => v.Url)
                    .Select(g => g.First())
                    .ToList();
                foreach (var batch in videoFolders.Chunk(FolderBatchSize))
                {
                    var byUrl = batch.ToDictionary(v => v.Url, v => v.FolderId!.Value);
                    var urls = byUrl.Keys.ToList();
                    foreach (var video in await _dbContext.Videos.Where(v => urls.Contains(v.Url) && v.FolderId == null).ToListAsync())
                    {
                        video.FolderId = byUrl[video.Url];
                        put++;
                    }
                }
            }

            await _dbContext.SaveChangesAsync();
            stats.ItemsPutInFolders += put;
            _logger?.LogInformation("Put {Count} channels, playlists and videos in library folders from Tartube folders", put);
        }
        catch (Exception ex)
        {
            stats.Errors.Add($"Failed to put items in library folders: {ex.Message}");
            _logger?.LogError(ex, "Failed to put imported items in library folders");
        }
    }

    private static List<(int Id, int FolderId)> Pairs(
        IEnumerable<TartubeMediaObject> containers,
        Func<TartubeMediaObject, int?> folderOf,
        Func<TartubeMediaObject, int?> idOf,
        TartubeIdMapping idMapping)
    {
        var pairs = new List<(int Id, int FolderId)>();
        foreach (var container in containers)
        {
            if (folderOf(container) is { } folderDbId && idMapping.GetFolderId(folderDbId) is { } folderId && idOf(container) is { } id)
            {
                pairs.Add((id, folderId));
            }
        }

        return pairs.GroupBy(p => p.Id).Select(g => g.First()).ToList();
    }
}
