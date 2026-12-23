using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>What is in a library folder and its subfolders: what emptying it takes out of the library.</summary>
/// <param name="Subfolders">The folders inside it, at any depth.</param>
/// <param name="VideosInFolders">The videos put in the folders themselves.</param>
/// <param name="Videos">All videos that leave the library, those of the channels and playlists included.</param>
internal sealed record LibraryFolderContents(int FolderId, IReadOnlyList<int> Subfolders, IReadOnlyList<int> Channels,
    IReadOnlyList<int> Playlists, IReadOnlyList<int> VideosInFolders, int Videos)
{
    public bool IsEmpty => Subfolders.Count + Channels.Count + Playlists.Count + VideosInFolders.Count == 0;

    internal static async Task<LibraryFolderContents> ReadAsync(MakeItOfflineDbContext context, int folderId, CancellationToken cancellationToken = default)
    {
        var folders = await context.Folders.AsNoTracking().Select(f => new { f.Id, f.ParentFolderId }).ToListAsync(cancellationToken);
        var ids = LibraryFolderTree.SubtreeIds(folders.Select(f => (f.Id, f.ParentFolderId)), folderId).ToList();
        var channels = await context.Channels.Where(c => c.LibraryFolderId != null && ids.Contains(c.LibraryFolderId.Value)).Select(c => c.Id).ToListAsync(cancellationToken);
        var playlists = await context.Playlists.Where(p => p.LibraryFolderId != null && ids.Contains(p.LibraryFolderId.Value)).Select(p => p.Id).ToListAsync(cancellationToken);
        var direct = await context.Videos.Where(v => v.FolderId != null && ids.Contains(v.FolderId.Value)).Select(v => v.Id).ToListAsync(cancellationToken);
        // A playlist's videos stay while they belong to a channel or playlist outside the folder
        var videos = await context.Videos.CountAsync(v => (v.FolderId != null && ids.Contains(v.FolderId.Value))
            || (v.ChannelId != null && channels.Contains(v.ChannelId.Value))
            || (v.ChannelId == null && context.PlaylistVideos.Any(pv => pv.VideoId == v.Id)
                && !context.PlaylistVideos.Any(pv => pv.VideoId == v.Id && !playlists.Contains(pv.PlaylistId))), cancellationToken);
        return new LibraryFolderContents(folderId, ids.Where(id => id != folderId).ToList(), channels, playlists, direct, videos);
    }

    /// <summary>
    /// Takes everything in the folder out of the library (Tartube's Empty folder); the folder itself stays. With
    /// <paramref name="deleteFiles"/> the files go too. What could not be deleted stays, and so do the subfolders then.
    /// Returns what went wrong.
    /// </summary>
    internal async Task<IReadOnlyList<string>> RemoveAsync(IDbContextFactory<MakeItOfflineDbContext> factory, LibraryRemoval removal,
        LibraryVideoRemover remover, bool deleteFiles, string? downloadFolder)
    {
        var problems = new List<string>();
        foreach (var (isChannel, id) in Playlists.Select(id => (false, id)).Concat(Channels.Select(id => (true, id))))
        {
            if (deleteFiles)
            {
                if (await removal.PlanSourceAsync(isChannel, id, remover, default, downloadFolder) is { } plan)
                    problems.AddRange((await removal.RemoveSourceAsync(plan, remover, downloadFolder)).Files.Problems);
            }
            else if (isChannel)
            {
                await removal.RemoveChannelAsync(id);
            }
            else
            {
                await removal.RemovePlaylistAsync(id);
            }
        }

        problems.AddRange((await remover.RemoveAsync(VideosInFolders, deleteFiles)).Problems);
        if (problems.Count > 0)
            return problems;

        await using var context = await factory.CreateDbContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();
        await context.Folders.Where(f => Subfolders.Contains(f.Id)).ExecuteUpdateAsync(s => s.SetProperty(f => f.ParentFolderId, (int?)null));
        await context.Folders.Where(f => Subfolders.Contains(f.Id)).ExecuteDeleteAsync();
        await transaction.CommitAsync();
        return problems;
    }
}
