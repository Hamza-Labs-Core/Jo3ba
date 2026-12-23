using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A snapshot for one operation. Inherited switches are never written to children.</summary>
internal sealed class FolderSwitches
{
    internal HashSet<int> NoChecks { get; }
    internal HashSet<int> NoDownloads { get; }

    /// <summary>Folders whose channels and playlists add no videos to the library.</summary>
    internal HashSet<int> NoAdds { get; }

    /// <summary>Folders with "Always simulate" on, for downloads without a library row to look it up from.</summary>
    internal HashSet<int> Simulated { get; }

    internal FolderSwitches(IEnumerable<Folder> folders)
    {
        var rows = folders.ToList();
        var tree = rows.Select(f => (f.Id, f.ParentFolderId)).ToList();
        NoChecks = LibraryFolderTree.SubtreeIds(tree, rows.Where(f => f.DontCheck).Select(f => f.Id));
        NoDownloads = LibraryFolderTree.SubtreeIds(tree, rows.Where(f => f.DontDownload).Select(f => f.Id));
        NoAdds = LibraryFolderTree.SubtreeIds(tree, rows.Where(f => f.DontAddVideos).Select(f => f.Id));
        Simulated = LibraryFolderTree.SubtreeIds(tree, rows.Where(f => f.AlwaysSimulate).Select(f => f.Id));
    }

    internal static async Task<FolderSwitches> LoadAsync(IFolderRepository? repository) =>
        new(repository == null ? [] : await repository.GetAllAsync());

    internal static async Task<FolderSwitches> LoadAsync(MakeItOfflineDbContext db) =>
        new(await db.Folders.AsNoTracking().ToListAsync());

    internal bool SkipCheck(int? folder) => folder is int id && NoChecks.Contains(id);
    internal bool SkipDownload(int? folder) => folder is int id && NoDownloads.Contains(id);
    internal bool AddsNoVideos(Channel channel) => channel.DontAddVideos || channel.LibraryFolderId is int id && NoAdds.Contains(id);
    internal bool AddsNoVideos(Playlist playlist) => playlist.DontAddVideos || playlist.LibraryFolderId is int id && NoAdds.Contains(id);

    internal Video ForQueue(Video video, int? sourceFolder)
    {
        video.FolderBlocksDownload = SkipDownload(sourceFolder) || SkipDownload(video.FolderId);
        return video;
    }
}
