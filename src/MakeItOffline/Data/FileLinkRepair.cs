using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>Reuses the channel directory map for one channel or playlist check.</summary>
public sealed class SubscriptionFileCheck
{
    internal FolderSwitches Switches { get; init; } = new([]);

    internal bool SkipCheck(Video video) => video.DontCheck || Switches.SkipCheck(video.FolderId);

    /// <summary>The videos the user removed with their files (<see cref="Models.Data.DeletedVideo"/>).</summary>
    internal IReadOnlySet<string> DeletedKeys { get; init; } = new HashSet<string>();

    internal ChannelFileFolders? Folders { get; set; }

    /// <summary>The channel that is checked, when it has an address on another site than YouTube.</summary>
    internal int? OtherSiteChannelId { get; init; }

    /// <summary>The playlist that is checked, when it is not on YouTube.</summary>
    internal int? OtherSitePlaylistId { get; init; }

    /// <summary>
    /// The videos of that channel or playlist, by video ID, that an earlier version stored with a YouTube address and
    /// that were never downloaded. Read once per check.
    /// </summary>
    internal IReadOnlyDictionary<string, int>? WrongAddresses { get; set; }

    /// <summary>The addresses waiting or downloading in the queue, which finds a video by the address it was added with.</summary>
    internal IReadOnlySet<string>? QueuedAddresses { get; set; }

    /// <summary>The old addresses of the videos this check gave another one, until their ended downloads are gone.</summary>
    internal List<string> ReplacedAddresses { get; } = [];

    /// <summary>The addresses the check goes through, in their order; empty when it looks each one up by itself.</summary>
    internal IReadOnlyList<string> Listed { get; init; } = [];

    /// <summary>The downloaded videos of the addresses that come next, read together. See <see cref="KnownDownloads"/>.</summary>
    internal KnownDownloads Known => _known ??= new KnownDownloads(Listed);

    private KnownDownloads? _known;

    private readonly HashSet<int> _found = [];

    /// <summary>Whether the check finds this video for the first time: several lists can have it.</summary>
    internal bool FoundFirst(int videoId) => _found.Add(videoId);

    /// <summary>The downloaded videos the check read.</summary>
    internal List<Video> Downloaded { get; } = [];

    /// <summary>The downloaded videos whose files are named after their ID although the title is known.</summary>
    internal List<Video> NamedAfterId { get; } = [];

    /// <summary>Which of the videos' files are there.</summary>
    internal KnownFiles Present { get; } = new();

    /// <summary>The folders read to rename those files.</summary>
    internal FolderListings Listings { get; } = new();

    /// <summary>
    /// The library rows, by <see cref="SubscriptionEntries.KeyOf"/>, whose address is not the usual watch address (other
    /// sites, short links, extra parameters).
    /// Read once per check: looking for them again for every video would scan the library thousands of times.
    /// </summary>
    internal ILookup<string, int>? OtherLinks { get; set; }

    internal bool IsUnverified(Video video) =>
        video.ChannelId is int channel && !string.IsNullOrEmpty(video.FilePath) &&
        string.IsNullOrEmpty(video.InfoJsonPath) &&
        Folders?.HasConflictingLink(video.FilePath, channel, video.Url) == true;

    /// <summary>
    /// Whether only the video's ID in the file's name shows that the file is this video's: it is in the folder of
    /// another channel, or of any channel while the video has none (a check can give it one). It must keep that name,
    /// or a later check could take the file for another video's and offer this one for download again.
    /// </summary>
    internal bool NameIsProof(Video video) =>
        !string.IsNullOrEmpty(video.FilePath) && string.IsNullOrEmpty(video.InfoJsonPath) &&
        Folders?.HasConflictingLink(video.FilePath, video.ChannelId ?? 0, video.Url) != false;
}

internal static class FileLinkRepair
{
    // Ignore punctuation substituted by the downloader, but keep digits and non-Latin letters.
    private static string Key(string title) => new(title.Where(char.IsLetterOrDigit).ToArray());

    private static bool PartialTitle(string path, string title, string videoId)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        if (stem.Contains(videoId, StringComparison.Ordinal))
            return false;
        var name = Key(stem);
        var wanted = Key(title);
        return name.Length > 0 && wanted.Length > 0 && name.Length != wanted.Length &&
            (name.Contains(wanted, StringComparison.OrdinalIgnoreCase) ||
             wanted.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    private static IQueryable<Video> Candidates(MakeItOfflineDbContext db) =>
        db.Videos.AsNoTracking().Where(v => v.Status == DownloadStatus.Complete &&
            !v.IsArchived && !v.IsMissing && v.FileRemovedAt == null && !string.IsNullOrEmpty(v.FilePath) &&
            string.IsNullOrEmpty(v.InfoJsonPath) && string.IsNullOrEmpty(v.FileHash) &&
            string.IsNullOrEmpty(v.Format) && string.IsNullOrEmpty(v.Quality));

    // The backup table doubles as the upgrade marker. Creation, backup and correction commit together.
    // No filesystem probes: an offline disk is never evidence of a bad match.
    internal static async Task<int> RunOnceAsync(MakeItOfflineDbContext db)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.Database.SqlQueryRaw<int>(
            "SELECT 1 AS Value FROM sqlite_master WHERE type='table' AND name='RepairedFileLinks'").AnyAsync())
            return 0;

        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE RepairedFileLinks AS SELECT Id, Url, FilePath, ThumbnailFilePath, FileSizeBytes,
                DownloadedAt, Status, CURRENT_TIMESTAMP AS RepairedAt FROM Videos WHERE 0
            """);
        var folders = await ChannelFileFolders.LoadAsync(db);
        var shared = await db.Videos.Where(v => !string.IsNullOrEmpty(v.FilePath))
            .GroupBy(v => EF.Functions.Collate(v.FilePath!, "NOCASE"))
            .Where(g => g.Select(v => v.Url).Distinct().Count() > 1)
            .Select(g => g.Key).ToListAsync();
        var sharedPaths = shared.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var uncertain = new List<(int Id, string Path, string VideoId)>();
        var repair = new List<int>();
        var rows = Candidates(db).Select(v => new { v.Id, v.Url, v.ChannelId, Path = v.FilePath!, v.Title });
        await foreach (var row in rows.AsAsyncEnumerable())
        {
            var repeated = sharedPaths.Contains(row.Path);
            var foreign = row.ChannelId is int channel && folders.BelongsToAnotherChannel(row.Path, channel);
            if ((!repeated && !foreign) || ChannelFileFolders.IdFromFileName(row.Path) != null ||
                DuplicateDetectionService.ExtractId(row.Url) is not { } videoId)
                continue;

            if (PartialTitle(row.Path, row.Title, videoId))
            {
                if (foreign)
                    repair.Add(row.Id);
                else
                    uncertain.Add((row.Id, row.Path, videoId));
            }
            else if (repeated && Key(Path.GetFileNameWithoutExtension(row.Path)).Equals(Key(row.Title), StringComparison.OrdinalIgnoreCase))
                owners.TryAdd(row.Path, videoId);
        }

        // Within one channel, require a different video with an exact title before releasing a shared path.
        foreach (var row in uncertain)
            if (owners.TryGetValue(row.Path, out var owner) && owner != row.VideoId)
                repair.Add(row.Id);

        await RepairAsync(db, repair, folders);
        await transaction.CommitAsync();
        return repair.Count;
    }

    // Also handle links imported after the upgrade. Recheck the candidate under the write lock.
    internal static async Task<Video?> CheckAsync(MakeItOfflineDbContext db, Video? video, SubscriptionFileCheck check)
    {
        if (video is not { IsDownloaded: true } || string.IsNullOrEmpty(video.FilePath))
            return video;
        check.Folders ??= await ChannelFileFolders.LoadAsync(db);
        if (video.ChannelId == null)
            return video;
        if (!check.IsUnverified(video) || ChannelFileFolders.IdFromFileName(video.FilePath) != null ||
            DuplicateDetectionService.ExtractId(video.Url) is not { } id || !PartialTitle(video.FilePath, video.Title, id))
            return video;

        await RunOnceAsync(db);
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await IsUnchangedAsync(db, video, OperatingSystem.IsWindows()))
            await RepairAsync(db, [video.Id], check.Folders);
        await transaction.CommitAsync();
        return await db.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == video.Id);
    }

    /// <summary>
    /// Is the row of <paramref name="video"/> still a candidate with the same file? The path is compared in memory
    /// (<see cref="AppPaths.SameStoredPath(string?, string?)"/>): the row may store it in its Make-It-Offline form
    /// (read back mapped), and on Windows in other casing or with other slashes, which SQL would take for another path.
    /// </summary>
    internal static async Task<bool> IsUnchangedAsync(MakeItOfflineDbContext db, Video video, bool windows)
    {
        var filePath = video.FilePath;
        var stored = await Candidates(db).Where(v => v.Id == video.Id && v.Url == video.Url &&
            v.Title == video.Title && v.ChannelId == video.ChannelId &&
            v.DownloadedAt == video.DownloadedAt && v.FileSizeBytes == video.FileSizeBytes)
            .Select(v => v.FilePath).ToListAsync();
        return stored.Any(path => AppPaths.SameStoredPath(path, filePath, windows));
    }

    private static async Task RepairAsync(MakeItOfflineDbContext db, List<int> ids, ChannelFileFolders folders)
    {
        if (ids.Count == 0)
            return;
        var json = JsonSerializer.Serialize(ids);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO RepairedFileLinks SELECT Id, Url, FilePath, ThumbnailFilePath, FileSizeBytes,
                DownloadedAt, Status, CURRENT_TIMESTAMP FROM Videos WHERE Id IN (SELECT value FROM json_each({json}));
            UPDATE Videos SET FilePath = NULL, ThumbnailFilePath = NULL, FileSizeBytes = NULL,
                DownloadedAt = NULL, Status = {(int)DownloadStatus.Queued} WHERE Id IN (SELECT value FROM json_each({json}));
            """);

        // Imports can contain duplicate rows for a URL. Reuse a surviving exact match in the same
        // channel instead of offering another download. Preserve the row and its playlist memberships.
        var repaired = db.Database.SqlQuery<int>($"SELECT value AS Value FROM json_each({json})");
        var copies = await (from target in db.Videos
                            join copy in db.Videos on target.Url equals copy.Url
                            where repaired.Contains(target.Id) && target.ChannelId == copy.ChannelId &&
                                copy.Status == DownloadStatus.Complete && !copy.IsMissing && !copy.IsArchived &&
                                copy.FileRemovedAt == null && !string.IsNullOrEmpty(copy.FilePath)
                            orderby copy.Id
                            select new { target.Id, Source = copy.Id, copy.Title, copy.ChannelId, Path = copy.FilePath!, copy.Url })
            .ToListAsync();
        var replacements = new Dictionary<int, int>();
        foreach (var copy in copies)
        {
            var id = ChannelFileFolders.IdFromFileName(copy.Path);
            if (id != null ? id != DuplicateDetectionService.ExtractId(copy.Url) :
                (copy.ChannelId is int channel && folders.BelongsToAnotherChannel(copy.Path, channel)) ||
                !Key(Path.GetFileNameWithoutExtension(copy.Path)).Equals(Key(copy.Title), StringComparison.OrdinalIgnoreCase))
                continue;
            replacements.TryAdd(copy.Id, copy.Source);
        }
        if (replacements.Count > 0)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE Videos AS target SET FilePath = source.FilePath, ThumbnailFilePath = source.ThumbnailFilePath,
                    FileSizeBytes = source.FileSizeBytes, DownloadedAt = source.DownloadedAt, FileAddedAt = source.FileAddedAt, Status = source.Status
                FROM json_each({JsonSerializer.Serialize(replacements)}) AS pair JOIN Videos AS source ON source.Id = pair.value
                WHERE target.Id = CAST(pair.key AS INTEGER)
                """);
    }
}
