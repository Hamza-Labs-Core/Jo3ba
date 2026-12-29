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
    internal sealed class OtherVideos
    {
        private readonly IReadOnlySet<string> _files;

        /// <summary>The other videos' names without their extension, by folder: the files saved with them have the same name.</summary>
        private readonly Dictionary<string, HashSet<string>> _names = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="files">Every file they have, with its full path.</param>
        /// <param name="videoFiles">Those that are the video itself, finished or not.</param>
        public OtherVideos(IReadOnlySet<string> files, IEnumerable<string> videoFiles)
        {
            _files = files;
            foreach (var file in videoFiles)
            {
                var folder = Path.GetDirectoryName(file) ?? string.Empty;
                if (!_names.TryGetValue(folder, out var names))
                    _names[folder] = names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                names.Add(Path.GetFileNameWithoutExtension(file));
            }
        }

        /// <summary>Whether what is saved with this video file can be another video's as well.</summary>
        public bool ShareNameWith(string videoFile) => NamesIn(Path.GetDirectoryName(videoFile)).Contains(Path.GetFileNameWithoutExtension(videoFile));

        public bool Use(string file) => _files.Contains(file);

        /// <summary>The names of the other videos of a folder, also of those whose file is gone.</summary>
        public IReadOnlySet<string> NamesIn(string? folder) => _names.TryGetValue(folder ?? string.Empty, out var names) ? names : NoNames;

        private static readonly HashSet<string> NoNames = [];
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
    private async Task<OtherVideos?> LoadOthersAsync(MakeItOfflineDbContext context, TidyScope? scope, CancellationToken cancellationToken)
    {
        if (scope == null)
            return null;

        var own = (await (await VideosOfAsync(context, scope, cancellationToken).ConfigureAwait(false)).Select(v => v.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var used = await LibraryVideoRemover.UsedElsewhereAsync(context, own, _downloadFolder(), cancellationToken).ConfigureAwait(false);
        var videoFiles = await context.Videos.AsNoTracking()
            .Where(v => v.FilePath != null || v.UnlinkedFilePath != null || v.PartialFilePath != null)
            .Select(v => new { v.Id, v.FilePath, v.UnlinkedFilePath, v.PartialFilePath })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new OtherVideos(used, videoFiles.Where(v => !own.Contains(v.Id))
            .SelectMany(v => new[] { FullPath(v.FilePath), FullPath(v.UnlinkedFilePath), FullPath(v.PartialFilePath) }).OfType<string>());
    }

    /// <summary>A path of the library: one that is not a full path is in the download folder.</summary>
    private string? FullPath(string? stored) => LibraryVideoRemover.FullPath(stored, _downloadFolder());

    /// <summary>
    /// The files with a name or folder of their own (<see cref="SeparateFiles"/>) that only one video of the library has:
    /// "cover.%(ext)s" as the thumbnail's name is the same file for every video in the folder.
    /// </summary>
    private async Task<HashSet<string>> SeparateFilesOfOneVideoAsync(MakeItOfflineDbContext context, IEnumerable<TidyVideo> videos,
        CancellationToken cancellationToken)
    {
        var separate = videos.SelectMany(v => SeparateFiles.Read(v.SeparateFiles)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (separate.Count == 0)
            return separate;

        var saved = await context.Videos.AsNoTracking()
            .Where(v => v.ThumbnailFilePath != null || v.InfoJsonPath != null || v.SeparateFiles != null)
            .Select(v => new { v.Id, v.ThumbnailFilePath, v.InfoJsonPath, v.SeparateFiles })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var subtitles = await context.SubtitleFiles.AsNoTracking().Select(s => new { s.VideoId, s.FilePath })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var firstVideo = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, stored) in saved
                     .SelectMany(v => SeparateFiles.Read(v.SeparateFiles).Append(v.ThumbnailFilePath).Append(v.InfoJsonPath).Select(file => (v.Id, file)))
                     .Concat(subtitles.Select(s => (s.VideoId, (string?)s.FilePath))))
        {
            if (FullPath(stored) is { } file && separate.Contains(file) && !firstVideo.TryAdd(file, id) && firstVideo[file] != id)
                separate.Remove(file);
        }

        return separate;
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
    /// Deletes the video files that cannot be played and shows the videos as not downloaded, as Tartube does. Nothing goes on
    /// the scan's word: ffprobe must first read a sound file made for the purpose (a broken ffprobe reads nothing), and
    /// each file must be readable at both ends, inside the library's folders, still this video's file and
    /// still not playable.
    /// </summary>
    private async Task<int> DeleteUnplayableAsync(IReadOnlyCollection<TidyItem> items, TidyScope? scope, IReadOnlyList<string> folders,
        List<string> problems, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            return 0;

        var probe = CanCheckPlayable && await ProbeWorksAsync(_probe!, cancellationToken).ConfigureAwait(false) ? _probe : null;
        if (probe == null)
            _logger.LogWarning("Tidy files: ffprobe does not work now, so no file that cannot be played is deleted");
        var delete = new List<int>();
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var others = await LoadOthersAsync(context, scope, cancellationToken).ConfigureAwait(false);
            var own = (await (await VideosOfAsync(context, scope, cancellationToken).ConfigureAwait(false))
                .Select(v => new { v.Id, v.FilePath, v.DurationSeconds }).ToListAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(v => v.Id);
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (probe != null && own.TryGetValue(item.VideoId, out var video) && AppPaths.SameStoredPath(FullPath(video.FilePath), item.Path) &&
                    IsInLibrary(item.Path, folders) && others?.Use(item.Path) != true && await Task.Run(() => CanRead(item.Path), cancellationToken).ConfigureAwait(false) &&
                    !await IsPlayableAsync(probe, item.Path, video.DurationSeconds, cancellationToken).ConfigureAwait(false))
                {
                    delete.Add(item.VideoId);
                    continue;
                }

                problems.Add(Loc.F("Tidy.ProblemUnplayable", item.Path));
                _logger.LogWarning("Tidy files: left {File} alone, a second check did not confirm that it cannot be played", item.Path);
            }
        }

        if (delete.Count == 0)
            return 0;
        var result = await new LibraryVideoRemover(_contextFactory, _trash, _logger, _downloadFolder)
            .DeleteVideoFilesAsync(delete, cancellationToken: cancellationToken).ConfigureAwait(false);
        problems.AddRange(result.Problems);
        return result.FilesTrashed + result.FilesDeleted;
    }

    /// <summary>Whether the file can be read: a drive or a program in the way is no reason to call it unplayable.</summary>
    private static bool CanRead(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length == 0)
                return true;
            _ = file.ReadByte();
            file.Seek(-1, SeekOrigin.End);
            return file.ReadByte() >= 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether ffprobe reads a tenth of a second of silence, made here.</summary>
    private async Task<bool> ProbeWorksAsync(IMediaDetailProbe probe, CancellationToken cancellationToken)
    {
        const int rate = 8000, bytes = rate / 10;
        var path = Path.Combine(Path.GetTempPath(), $"jo3ba-probe-{Guid.NewGuid():N}.wav");
        try
        {
            await using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write("RIFF"u8);
                writer.Write(36 + bytes);
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(rate);
                writer.Write(rate);
                writer.Write((short)1);
                writer.Write((short)8);
                writer.Write("data"u8);
                writer.Write(bytes);
                writer.Write(Enumerable.Repeat((byte)128, bytes).ToArray());
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            return IsPlayable(await probe.ProbeAsync(path, 0, limit.Token).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException ||
                                   (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            _logger.LogWarning("Tidy files: ffprobe could not be tried: {Error}", ex.Message);
            return false;
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug("Could not delete {File}: {Error}", path, ex.Message);
            }
        }
    }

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
