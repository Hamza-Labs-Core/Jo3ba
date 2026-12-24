using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// A file found before its video was known is in the library as an entry without an address. Once a check lists the
/// video, the scan gives it that file and everything the entry had, and the entry goes.
/// </summary>
public partial class FileScannerService
{
    /// <summary>Entries merged in one statement: each looks its video up in the list of them.</summary>
    private const int TakeOverBatchSize = 300;

    /// <summary>Links files whose names a file-name format makes of exactly one waiting video, and no other file has.</summary>
    private void LinkByFormat(
        DiskFiles disk, List<Video> waiting, NameFormats formats, LeftOutFolders leaveOut, HashSet<string> claimed,
        ChannelFileFolders channelFolders, FileScanResult result)
    {
        if (waiting.Count == 0)
            return;
        var titles = new TitleIndex<Video>();
        foreach (var video in waiting)
            titles.Add(video.OriginalTitle ?? video.Title, video);

        var found = new List<(Video Video, string File)>();
        foreach (var file in disk.Videos)
        {
            if (claimed.Contains(file.Path) || leaveOut.Contains(file.Path))
                continue;
            var fits = titles.In(Path.GetFileNameWithoutExtension(file.Path), formats.CutsTitles).Select(t => t.Item).Distinct()
                .Where(v => MayHave(v, file, channelFolders) && formats.Names(v, file.Path)).Take(2).ToList();
            if (fits.Count == 1)
                found.Add((fits[0], file.Path));
        }

        if (formats.AnyWithoutTitle)
        {
            // Nothing in such a name leads to the video: every waiting video's name is made instead
            var files = disk.Videos.Where(f => !claimed.Contains(f.Path) && !leaveOut.Contains(f.Path))
                .GroupBy(f => Path.GetFileName(f.Path), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var extensions = files.Values.Select(f => Path.GetExtension(f.Path).TrimStart('.')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            found.AddRange(from video in waiting
                           from extension in extensions
                           from name in formats.NamesOf(video, extension, withoutTitleOnly: true)
                           where files.TryGetValue(name, out var file) && MayHave(video, file, channelFolders)
                           select (video, files[name].Path));
        }

        found = found.Distinct().ToList();
        var files2 = found.GroupBy(f => f.File, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var match in found.GroupBy(f => f.Video).Where(g => g.Count() == 1).Select(g => g.Single()).Where(m => files2.Contains(m.File)))
        {
            LinkFound(match.Video, match.File, disk, claimed, result);
            result.MatchedByTitle++;
            waiting.Remove(match.Video);
        }
    }

    private void LinkFound(Video video, string file, DiskFiles disk, HashSet<string> claimed, FileScanResult result)
    {
        Link(video, file, disk);
        claimed.Add(file);
        result.MatchedVideos++;
        _logger?.LogInformation("File matched by its name or address | VideoId={VideoId} | Title=\"{Title}\" | FilePath=\"{Path}\"", video.Id, video.Title, file);
    }

    /// <summary>Whether nothing says that the file is another video's: its ID, or another channel's folder.</summary>
    private static bool MayHave(Video video, DiskVideo file, ChannelFileFolders channelFolders) =>
        (file.Id == null || DuplicateDetectionService.ExtractId(video.Url) is not { } id || id == file.Id) &&
        (video.ChannelId == null || !channelFolders.BelongsToAnotherChannel(file.Path, video.ChannelId.Value));

    /// <summary>
    /// The entries without an address whose file is that of a video with one: a waiting video with the file's address,
    /// ID, title or name, or a video that has the same file. Only when one entry and one video fit each other.
    /// </summary>
    private async Task<List<(Video Entry, Video Video)>> EntriesToTakeOverAsync(
        DiskFiles disk, IReadOnlyList<Video> videos, List<Video> waiting, NameFormats formats, ChannelFileFolders channelFolders,
        Func<string?, string?> fullPath, CancellationToken cancellationToken)
    {
        var entries = await _context.Videos
            .Where(v => v.Url == "" && v.ClipOfVideoId == null && !v.IsTemporary && v.FilePath != null && v.FilePath != "")
            .ToListAsync(cancellationToken);
        if (entries.Count == 0)
            return [];

        var byFile = new Dictionary<string, Video>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (fullPath(entry.FilePath) is { } path)
                byFile.TryAdd(path, entry);
        }

        var pairs = new List<(Video Entry, Video Video)>();
        foreach (var video in videos)
        {
            if (video.Url.Length > 0 && video.ClipOfVideoId == null && !video.IsTemporary && fullPath(video.FilePath) is { } path &&
                byFile.TryGetValue(path, out var entry))
                pairs.Add((entry, video));
        }

        var candidates = waiting.Where(v => v.Url.Length > 0 && v.ClipOfVideoId == null && !v.IsTemporary).ToList();
        if (candidates.Count > 0)
        {
            var byTitle = candidates.ToLookup(v => NormalizeForMatching(v.OriginalTitle ?? v.Title), StringComparer.OrdinalIgnoreCase);
            var byKey = candidates.ToLookup(v => SubscriptionEntries.KeyOf(v.Url), StringComparer.Ordinal);
            var titles = new TitleIndex<Video>();
            foreach (var video in candidates)
                titles.Add(video.OriginalTitle ?? video.Title, video);

            foreach (var file in disk.Videos)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!byFile.TryGetValue(file.Path, out var entry))
                    continue;
                var stem = Path.GetFileNameWithoutExtension(file.Path);
                var names = new[] { file.Name, NormalizeForMatching(NameEndsInBrackets.Replace(stem, string.Empty)), NormalizeForMatching(entry.OriginalTitle ?? entry.Title) };
                var fits = names.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(n => byTitle[n])
                    .Concat(titles.In(stem, formats.CutsTitles).Select(t => t.Item).Where(v => formats.Names(v, file.Path)))
                    .Where(v => MayHave(v, file, channelFolders) && (entry.ChannelId == null || v.ChannelId == null || entry.ChannelId == v.ChannelId));
                if (file.Id != null && ClearYouTubeId($"[{file.Id}]") is { } id)
                    fits = byKey[id].Concat(fits);
                pairs.AddRange(fits.Distinct().Select(v => (entry, v)));
            }
        }

        pairs = pairs.Distinct().ToList();
        var ofEntry = pairs.ToLookup(p => p.Entry);
        var ofVideo = pairs.ToLookup(p => p.Video);
        return pairs.Where(p => ofEntry[p.Entry].Count() == 1 && ofVideo[p.Video].Count() == 1).ToList();
    }

    /// <summary>Saves what the scan matched and merges the entries, all or nothing.</summary>
    private async Task SaveTakenOverAsync(IReadOnlyList<(Video Entry, Video Video)> pairs, DiskFiles disk, CancellationToken cancellationToken)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        foreach (var (entry, video) in pairs)
            TakeOver(entry, video, disk);
        await _context.SaveChangesAsync(cancellationToken);

        foreach (var batch in pairs.Chunk(TakeOverBatchSize))
        {
            var map = JsonSerializer.Serialize(batch.ToDictionary(p => p.Entry.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), p => p.Video.Id));
            var ids = batch.Select(p => p.Entry.Id).ToList();
            foreach (var sql in MoveStatements)
                await _context.Database.ExecuteSqlRawAsync(sql, [map], cancellationToken);
            await _context.Videos.Where(v => ids.Contains(v.Id)).ExecuteDeleteAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        foreach (var (entry, video) in pairs)
        {
            _context.Entry(entry).State = EntityState.Detached;
            _logger?.LogInformation("Video took over the entry without an address | VideoId={VideoId} | Entry={EntryId} | Title=\"{Title}\" | FilePath=\"{Path}\"",
                video.Id, entry.Id, video.Title, video.FilePath);
        }
    }

    private const string Entries = "(SELECT CAST(key AS INTEGER) FROM json_each({0}))";
    private const string NewId = "(SELECT value FROM json_each({0}) WHERE CAST(key AS INTEGER) = \"VideoId\")";

    /// <summary>
    /// Moves what other tables have for the entries to their videos. Where the video has its own, it stays and the
    /// entry's goes with the entry; only for the watch history the watched one wins.
    /// </summary>
    private static readonly string[] MoveStatements =
    [
        $"DELETE FROM \"WatchHistories\" WHERE NOT \"IsWatched\" AND \"VideoId\" IN (SELECT m.value FROM json_each({{0}}) m " +
        "JOIN \"WatchHistories\" h ON h.\"VideoId\" = CAST(m.key AS INTEGER))",
        .. new[]
        {
            "WatchHistories", "PlaylistVideos", "VideoTag", "CollectionVideo", "SubtitleFiles", "DownloadHistories", "ErrorLogs", "DownloadQueue",
            "CustomDownloadLeftOuts", "RedownloadCopies", "VideoCommentThreads"
        }.Select(table => $"UPDATE OR IGNORE \"{table}\" SET \"VideoId\" = {NewId} WHERE \"VideoId\" IN {Entries}"),
        // Copied, not moved: the search index of the comments follows added and deleted rows
        "INSERT OR IGNORE INTO \"VideoCommentTexts\" (\"VideoId\", \"Text\", \"CommentCount\", \"InfoFileWrittenAt\", \"IndexedAt\") " +
        $"SELECT {NewId}, \"Text\", \"CommentCount\", \"InfoFileWrittenAt\", \"IndexedAt\" FROM \"VideoCommentTexts\" WHERE \"VideoId\" IN {Entries}",
        "UPDATE \"Videos\" SET \"ClipOfVideoId\" = (SELECT value FROM json_each({0}) WHERE CAST(key AS INTEGER) = \"ClipOfVideoId\") " +
        $"WHERE \"ClipOfVideoId\" IN {Entries}"
    ];

    /// <summary>The file, the marks and the choices of the entry; details only where the video has none.</summary>
    private static void TakeOver(Video entry, Video video, DiskFiles disk)
    {
        var file = entry.FilePath!;
        if (File.Exists(file))
            Link(video, file, disk);
        else
            (video.FilePath, video.Status, video.FileRemovedAt) = (file, entry.Status, null);
        video.FileSizeBytes = entry.FileSizeBytes ?? video.FileSizeBytes;
        video.DownloadedAt = entry.DownloadedAt ?? video.DownloadedAt;
        video.FileAddedAt = entry.FileAddedAt ?? video.FileAddedAt;
        video.TartubeMarksAt ??= entry.TartubeMarksAt;
        video.ThumbnailFilePath = entry.ThumbnailFilePath ?? video.ThumbnailFilePath;
        video.InfoJsonPath = entry.InfoJsonPath ?? video.InfoJsonPath;
        video.FileHash = entry.FileHash ?? video.FileHash;
        video.Format = entry.Format ?? video.Format;
        video.Quality = entry.Quality ?? video.Quality;
        video.SeparateFiles = SeparateFiles.Write(SeparateFiles.Read(entry.SeparateFiles).Concat(SeparateFiles.Read(video.SeparateFiles)));

        video.Description ??= entry.Description;
        video.ThumbnailUrl ??= entry.ThumbnailUrl;
        video.Uploader ??= entry.Uploader;
        // The place in the channel's list says more than the date of the file
        if (video.KnownUploadDate == null && (entry.KnownUploadDate != null || (video.UploadDate == null && video.ListedDate == null)))
            (video.UploadDate, video.UploadDateFromFile) = (entry.UploadDate, entry.UploadDateFromFile);
        video.DurationSeconds ??= entry.DurationSeconds;
        video.ViewCount ??= entry.ViewCount;
        video.LikeCount ??= entry.LikeCount;
        video.AgeLimit ??= entry.AgeLimit;

        if (entry.OriginalTitle != null && video.OriginalTitle == null)
            (video.OriginalTitle, video.Title) = (video.Title, entry.Title);
        if (entry.IsFavorite && !video.IsFavorite)
            (video.IsFavorite, video.FavoriteChangedAt) = (true, entry.FavoriteChangedAt);
        if (entry.IsArchived && !video.IsArchived)
            (video.IsArchived, video.ArchivedAt, video.ArchivePath) = (true, entry.ArchivedAt, entry.ArchivePath);
        if (entry.IsWatchLater && !video.IsWatchLater)
            (video.IsWatchLater, video.WatchLaterSince) = (true, entry.WatchLaterSince);
        if (entry.IsBookmarked && !video.IsBookmarked)
            (video.IsBookmarked, video.BookmarkedAt) = (true, entry.BookmarkedAt);
        // Whether the file was played since it came is what the entry knows
        (video.IsNew, video.NewSince) = (entry.IsNew, entry.NewSince);

        video.Timestamps = entry.Timestamps ?? video.Timestamps;
        video.Slices = entry.Slices ?? video.Slices;
        video.VpnRoute ??= entry.VpnRoute;
        video.DownloadProfileId ??= entry.DownloadProfileId;
        video.FolderId ??= entry.FolderId;
        video.ChannelId ??= entry.ChannelId;
        video.DontCheck |= entry.DontCheck;
        video.DontDownload |= entry.DontDownload;
        video.AlwaysSimulate |= entry.AlwaysSimulate;
    }
}
