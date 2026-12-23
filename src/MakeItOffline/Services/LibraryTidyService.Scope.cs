using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

public enum TidyScopeKind
{
    Channel,
    Playlist,

    /// <summary>A library folder with its subfolders, and the channels and playlists in them.</summary>
    Folder
}

/// <summary>The one channel, playlist or library folder Tidy files works on, instead of the whole library.</summary>
public sealed record TidyScope(TidyScopeKind Kind, int Id, string Name);

public sealed partial class LibraryTidyService
{
    /// <summary>
    /// What the library's other videos have on disk while one channel, playlist or library folder is tidied: sources
    /// can share a folder, and a file that is (also) another video's is left alone.
    /// </summary>
    private sealed class OtherVideos
    {
        private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The other videos' files without their extension: the files saved with them have the same name.</summary>
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string? videoFile, params string?[] saved)
        {
            if (FullPath(videoFile) is { } video)
            {
                _files.Add(video);
                _names.Add(WithoutExtension(video));
            }

            foreach (var file in saved)
            {
                if (FullPath(file) is { } full)
                    _files.Add(full);
            }
        }

        /// <summary>Whether what is saved with this video file can be another video's as well.</summary>
        public bool ShareNameWith(string videoFile) => FullPath(videoFile) is not { } full || _names.Contains(WithoutExtension(full));

        public bool Use(string file) => FullPath(file) is not { } full || _files.Contains(full);

        /// <summary>The names of the other videos of a folder, also of those whose file is gone.</summary>
        public IEnumerable<string> NamesIn(string folder) => _names
            .Where(n => string.Equals(Path.GetDirectoryName(n), folder, StringComparison.OrdinalIgnoreCase))
            .Select(n => Path.GetFileName(n));

        private static string WithoutExtension(string path) =>
            Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, Path.GetFileNameWithoutExtension(path));

        private static string? FullPath(string? path)
        {
            try
            {
                return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }
    }

    /// <summary>The videos of the channel, playlist or library folder; every video without a scope.</summary>
    private static async Task<IQueryable<Video>> VideosOfAsync(MakeItOfflineDbContext context, TidyScope? scope, CancellationToken cancellationToken)
    {
        var videos = context.Videos.AsNoTracking();
        switch (scope?.Kind)
        {
            case null:
                return videos;
            case TidyScopeKind.Channel:
                return videos.Where(v => v.ChannelId == scope.Id);
            case TidyScopeKind.Playlist:
                return videos.Where(v => v.PlaylistVideos.Any(p => p.PlaylistId == scope.Id));
            default:
                var tree = await context.Folders.AsNoTracking().Select(f => new { f.Id, f.ParentFolderId })
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                var folders = LibraryFolderTree.SubtreeIds(tree.Select(f => (f.Id, f.ParentFolderId)).ToList(), [scope.Id]);
                return videos.Where(v => (v.FolderId != null && folders.Contains(v.FolderId.Value)) ||
                    (v.Channel != null && v.Channel.LibraryFolderId != null && folders.Contains(v.Channel.LibraryFolderId.Value)) ||
                    v.PlaylistVideos.Any(p => p.Playlist.LibraryFolderId != null && folders.Contains(p.Playlist.LibraryFolderId.Value)));
        }
    }

    /// <summary>What the videos outside the scope have on disk; null without a scope, when there are no others.</summary>
    private static async Task<OtherVideos?> LoadOthersAsync(MakeItOfflineDbContext context, TidyScope? scope, CancellationToken cancellationToken)
    {
        if (scope == null)
            return null;

        var own = (await (await VideosOfAsync(context, scope, cancellationToken).ConfigureAwait(false)).Select(v => v.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var others = new OtherVideos();
        var files = await context.Videos.AsNoTracking()
            .Where(v => v.FilePath != null || v.ThumbnailFilePath != null || v.InfoJsonPath != null || v.PartialFilePath != null)
            .Select(v => new { v.Id, v.FilePath, v.ThumbnailFilePath, v.InfoJsonPath, v.PartialFilePath })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var video in files.Where(v => !own.Contains(v.Id)))
        {
            others.Add(video.FilePath, video.ThumbnailFilePath, video.InfoJsonPath);
            others.Add(video.PartialFilePath);
        }

        return others;
    }

    /// <summary>The videos without a web address: nothing to check or download them by. Tartube's "Remove no-URL videos".</summary>
    private static async Task<List<TidyItem>> WithoutAddressAsync(IQueryable<Video> videos, CancellationToken cancellationToken) =>
        (await videos.Where(v => v.Url.Trim() == "" || v.Url.StartsWith("#"))
            .OrderBy(v => v.Id)
            .Select(v => new { v.Id, v.Title, v.FilePath })
            .ToListAsync(cancellationToken).ConfigureAwait(false))
        .Select(v => new TidyItem(TidyItemKind.RemoveVideo, v.Id, v.Title, v.FilePath ?? string.Empty))
        .ToList();

    /// <summary>
    /// Takes the chosen videos out of the library, their files stay. Only those that are still in the scope and still
    /// have no web address.
    /// </summary>
    private async Task<int> RemoveWithoutAddressAsync(IReadOnlyCollection<TidyItem> items, TidyScope? scope, List<string> problems,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            return 0;

        List<TidyItem> still;
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            still = await WithoutAddressAsync(await VideosOfAsync(context, scope, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        var ids = items.Select(i => i.VideoId).Intersect(still.Select(i => i.VideoId)).ToList();
        var result = await new LibraryVideoRemover(_contextFactory, _trash, _logger)
            .RemoveAsync(ids, deleteFiles: false, cancellationToken: cancellationToken).ConfigureAwait(false);
        problems.AddRange(result.Problems);
        return result.RemovedIds.Count;
    }
}
