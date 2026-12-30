using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using PendingDownload = MakeItOffline.Avalonia.Models.PendingDownload;

namespace MakeItOffline.Avalonia.Data.Repositories;

public partial class VideoRepository
{
    private const string UnavailablePrefix = "[VideoUnavailable]";

    private static Task<int> MarkUnavailableAsync(IQueryable<Video> videos)
    {
        var now = DateTime.UtcNow;
        return videos.Where(v => !v.IsMissing && PendingStatuses.Contains(v.Status) &&
                v.Status != DownloadStatus.Downloading && string.IsNullOrEmpty(v.FilePath))
            .ExecuteUpdateAsync(set => set
                .SetProperty(v => v.IsMissing, true)
                .SetProperty(v => v.MissingDetectedAt, now)
                .SetProperty(v => v.MissingReason, MissingVideoDetector.UnavailableOnlineReason));
    }

    public async Task<(int Removed, int Back)> CompareWithListAsync(
        int? channelId, int? playlistId, IReadOnlySet<string> listedKeys, bool markRemoved, DateTime? uploadedSince)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        const string reason = MissingVideoDetector.RemovedFromListReason;
        var videos = context.Videos.AsNoTracking().Where(v =>
            v.Url != "" && v.Status == DownloadStatus.Complete && v.FileRemovedAt == null &&
            v.LiveStatus != VideoLiveStatus.Upcoming && v.LiveStatus != VideoLiveStatus.Live &&
            (!v.IsMissing || v.MissingReason == reason));
        // A file a scan added without an address is in no list. Only a video this list held before can be gone from it: a channel gives the videos in its list a rank. A
        // playlist decides only about videos that are in no channel's list and in no other playlist, so that two
        // lists never disagree about one video.
        videos = channelId is { } channel
            ? videos.Where(v => v.ChannelId == channel && v.ListRank != null)
            : videos.Where(v => v.ListRank == null && v.PlaylistVideos.Count(p => !p.AddedByHand) == 1 &&
                                v.PlaylistVideos.Any(p => p.PlaylistId == playlistId && !p.AddedByHand));
        var known = await videos.Select(v => new { v.Id, v.Url, v.IsMissing, Date = (v.UploadDateFromFile ? null : v.UploadDate) ?? v.ListedDate }).ToListAsync();

        var removed = new List<int>();
        var back = new List<int>();
        foreach (var video in known)
        {
            if (listedKeys.Contains(SubscriptionEntries.KeyOf(video.Url)))
            {
                if (video.IsMissing)
                    back.Add(video.Id);
            }
            else if (markRemoved && !video.IsMissing && (uploadedSince == null || video.Date >= uploadedSince))
            {
                removed.Add(video.Id);
            }
        }

        var now = DateTime.UtcNow;
        foreach (var ids in removed.Chunk(500))
        {
            await context.Videos.Where(v => ids.Contains(v.Id) && !v.IsMissing).ExecuteUpdateAsync(set => set
                .SetProperty(v => v.IsMissing, true)
                .SetProperty(v => v.MissingDetectedAt, now)
                .SetProperty(v => v.MissingReason, reason));
        }

        foreach (var ids in back.Chunk(500))
        {
            await context.Videos.Where(v => ids.Contains(v.Id) && v.MissingReason == reason).ExecuteUpdateAsync(set => set
                .SetProperty(v => v.IsMissing, false)
                .SetProperty(v => v.MissingDetectedAt, (DateTime?)null)
                .SetProperty(v => v.MissingReason, (string?)null));
        }

        return (removed.Count, back.Count);
    }

    // Previous releases saved the classification in ErrorMessage without setting the missing flag.
    internal static Task<int> BackfillUnavailableAsync(MakeItOfflineDbContext context) =>
        MarkUnavailableAsync(context.Videos.Where(v =>
            (v.Status == DownloadStatus.Failed && v.ErrorMessage != null && v.ErrorMessage.StartsWith(UnavailablePrefix)) ||
            v.Title.Trim().ToLower() == "[deleted video]" || v.Title.Trim().ToLower() == "[private video]"));

    public async Task<Video?> CheckSubscriptionEntryAsync(string videoId, bool placeholder, SubscriptionFileCheck? check = null, string? url = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        const string watchUrl = SubscriptionEntries.YouTubeWatchUrl;
        url ??= watchUrl + videoId;
        var videos = context.Videos.AsNoTracking();
        check ??= new SubscriptionFileCheck();
        var primary = await check.Known.TakeAsync(videos, url) ?? await videos.Where(v => v.Url == url)
            .OrderByDescending(v => v.Status == DownloadStatus.Complete).ThenBy(v => v.Id).FirstOrDefaultAsync();
        if (SubscriptionEntries.IsOtherSite(url))
        {
            primary ??= await SmuggledCopyAsync(context, url, check);
            if (await WrongAddressAsync(context, videoId, check) is { } wrong)
            {
                var row = context.Videos.Where(v => v.Id == wrong && v.Url == watchUrl + videoId &&
                    v.Status != DownloadStatus.Complete && v.Status != DownloadStatus.Downloading);
                if (primary != null || (await OtherLinksAsync(context, check))[SubscriptionEntries.KeyOf(url)].Any())
                {
                    // The video is in the library with its own address too: this one can never be downloaded
                    await MarkUnavailableAsync(row);
                }
                else if ((await QueuedAddressesAsync(context, check)).Contains(watchUrl + videoId))
                {
                    return await videos.FirstOrDefaultAsync(v => v.Id == wrong);
                }
                else
                {
                    if (await CorrectAddressAsync(row, url) > 0)
                        await RemoveEndedDownloadsAsync(context, watchUrl + videoId, check);
                    primary = await videos.FirstOrDefaultAsync(v => v.Id == wrong && v.Url == url);
                }
            }
        }

        if (primary != null && check.SkipCheck(primary))
            return primary;
        var existing = await FileLinkRepair.CheckAsync(context, primary, check);
        // The repair can change other videos too
        if (!ReferenceEquals(existing, primary))
            check.Known.Clear();

        if (existing is { IsDownloaded: true } or { IsMissing: true })
            return existing;

        // Check short links and URLs with extra parameters. A playlist parameter can also
        // contain the ID, so verify the video itself before linking an alternate row.
        var primaryId = primary?.Id ?? 0;
        var alternateIds = (await OtherLinksAsync(context, check))[SubscriptionEntries.KeyOf(url)].Where(id => id != primaryId).ToList();
        // The same address more than once
        if (primary != null)
            alternateIds.AddRange(await videos.Where(v => v.Url == url && v.Id != primaryId).Select(v => v.Id).ToListAsync());
        if (alternateIds.Count > 0)
        {
            var alternates = await videos.Where(v => alternateIds.Contains(v.Id))
                .OrderByDescending(v => v.Status == DownloadStatus.Complete)
                .ThenByDescending(v => v.IsMissing)
                .ThenByDescending(v => v.Status == DownloadStatus.Failed && v.ErrorMessage != null && v.ErrorMessage.StartsWith(UnavailablePrefix))
                .ThenBy(v => v.Id)
                .ToListAsync();
            foreach (var candidate in alternates)
            {
                if (check.SkipCheck(candidate))
                    return candidate;
                var alternate = await FileLinkRepair.CheckAsync(context, candidate, check);
                if (alternate == null)
                    continue;
                if (existing == null || alternate.IsDownloaded || alternate.IsMissing || IsUnavailableFailure(alternate))
                    existing = alternate;
                if (existing.IsDownloaded || existing.IsMissing)
                    break;
            }
        }

        if (existing == null || existing.IsMissing || existing.IsDownloaded)
            return existing;

        if (placeholder || IsUnavailableFailure(existing))
        {
            // A download may finish during a check. Update only the missing fields on the same pending row.
            var changed = await MarkUnavailableAsync(context.Videos.Where(v => v.Id == existing.Id &&
                v.Status == existing.Status && v.ErrorMessage == existing.ErrorMessage));
            if (changed == 0)
                return await videos.FirstOrDefaultAsync(v => v.Id == existing.Id);
            existing.IsMissing = true;
        }
        return existing;
    }

    private static async Task<ILookup<string, int>> OtherLinksAsync(MakeItOfflineDbContext context, SubscriptionFileCheck check)
    {
        const string watchUrl = SubscriptionEntries.YouTubeWatchUrl;
        return check.OtherLinks ??= (await context.Videos.AsNoTracking()
                .Where(v => v.Url.Length != watchUrl.Length + 11 || !v.Url.StartsWith(watchUrl))
                .Select(v => new { v.Id, v.Url }).ToListAsync())
            .ToLookup(link => SubscriptionEntries.KeyOf(link.Url), link => link.Id, StringComparer.Ordinal);
    }

    /// <summary>
    /// The video of the checked channel or playlist that has a YouTube address although it is on another site: earlier
    /// versions gave every video one. Null for a video that was downloaded.
    /// </summary>
    private static async Task<int?> WrongAddressAsync(MakeItOfflineDbContext context, string videoId, SubscriptionFileCheck check)
    {
        if (check.OtherSiteChannelId == null && check.OtherSitePlaylistId == null)
            return null;

        const string watchUrl = SubscriptionEntries.YouTubeWatchUrl;
        if (check.WrongAddresses == null)
        {
            var videos = context.Videos.AsNoTracking();
            videos = check.OtherSiteChannelId is { } channel
                ? videos.Where(v => v.ChannelId == channel)
                : videos.Where(v => v.PlaylistVideos.Any(p => p.PlaylistId == check.OtherSitePlaylistId));
            check.WrongAddresses = (await videos
                .Where(v => v.Url.StartsWith(watchUrl) && v.Status != DownloadStatus.Complete && v.Status != DownloadStatus.Downloading &&
                    string.IsNullOrEmpty(v.FilePath) && v.DownloadedAt == null && v.FileRemovedAt == null)
                .OrderBy(v => v.Id)
                .Select(v => new { v.Id, v.Url })
                .ToListAsync())
                .DistinctBy(v => v.Url)
                .ToDictionary(v => v.Url[watchUrl.Length..], v => v.Id, StringComparer.Ordinal);
        }

        return check.WrongAddresses.TryGetValue(videoId, out var wrong) ? wrong : null;
    }

    private static async Task<IReadOnlySet<string>> QueuedAddressesAsync(MakeItOfflineDbContext context, SubscriptionFileCheck check) =>
        check.QueuedAddresses ??= (await context.DownloadQueue.AsNoTracking()
            .Where(q => q.Status == DownloadStatus.Queued || q.Status == DownloadStatus.Downloading || q.Status == DownloadStatus.Paused)
            .Select(q => q.Url).ToListAsync()).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The video stored with another value of what yt-dlp adds to the address (<see cref="SubscriptionEntries.SmuggledPart"/>).
    /// One that is still to be downloaded gets the new value. Reads a range of the index on Url, not the library.
    /// </summary>
    private static async Task<Video?> SmuggledCopyAsync(MakeItOfflineDbContext context, string url, SubscriptionFileCheck check)
    {
        var address = SubscriptionEntries.WithoutSmuggledPart(url);
        var first = address + SubscriptionEntries.SmuggledPart;
        var end = address + "#__youtubedl_smugglf";
        var videos = context.Videos.AsNoTracking();
        var stored = await videos.Where(v => v.Url == address || (string.Compare(v.Url, first) >= 0 && string.Compare(v.Url, end) < 0))
            .OrderByDescending(v => v.Status == DownloadStatus.Complete).ThenBy(v => v.Id).FirstOrDefaultAsync();
        if (stored == null || url == address || stored.Status is DownloadStatus.Complete or DownloadStatus.Downloading ||
            !string.IsNullOrEmpty(stored.FilePath) || (await QueuedAddressesAsync(context, check)).Contains(stored.Url))
            return stored;

        var changed = await context.Videos.Where(v => v.Id == stored.Id && v.Url == stored.Url &&
                v.Status != DownloadStatus.Complete && v.Status != DownloadStatus.Downloading)
            .ExecuteUpdateAsync(set => set.SetProperty(v => v.Url, url));
        if (changed > 0)
            await RemoveEndedDownloadsAsync(context, stored.Url, check);
        return await videos.FirstOrDefaultAsync(v => v.Id == stored.Id);
    }

    /// <summary>Trying an ended download again would add its old address to the library as another video.</summary>
    private static async Task RemoveEndedDownloadsAsync(MakeItOfflineDbContext context, string oldUrl, SubscriptionFileCheck check)
    {
        await context.DownloadQueue.Where(q => q.Url == oldUrl && (q.Status == DownloadStatus.Failed || q.Status == DownloadStatus.Cancelled))
            .ExecuteDeleteAsync();
        check.ReplacedAddresses.Add(oldUrl);
    }

    /// <summary>Gives a video its own address, and takes back the failure the wrong one caused.</summary>
    private static Task<int> CorrectAddressAsync(IQueryable<Video> video, string url) =>
        video.ExecuteUpdateAsync(set => set
            .SetProperty(v => v.Url, url)
            .SetProperty(v => v.Status, v => v.Status == DownloadStatus.Failed ? DownloadStatus.Queued : v.Status)
            .SetProperty(v => v.ErrorMessage, (string?)null)
            .SetProperty(v => v.IsMissing, false)
            .SetProperty(v => v.MissingDetectedAt, (DateTime?)null)
            .SetProperty(v => v.MissingReason, (string?)null));

    private static bool IsUnavailableFailure(Video video) =>
        video.Status == DownloadStatus.Failed &&
        video.ErrorMessage?.StartsWith(UnavailablePrefix, StringComparison.Ordinal) == true;

    // Explicit IN list so SQLite can B-tree seek IX_Videos_Status instead of scanning on Status <> Complete.
    private static readonly DownloadStatus[] PendingStatuses =
    [
        DownloadStatus.Queued,
        DownloadStatus.Downloading,
        DownloadStatus.Failed,
        DownloadStatus.Cancelled,
        DownloadStatus.Paused
    ];

    // Older imports stored channel listings as watch URLs. Match the whole channel ID so that
    // legitimate eleven-character video IDs starting with UC remain downloadable.
    private static readonly string ChannelListingPattern =
        "https://www.youtube.com/watch[?]v=UC" + string.Concat(Enumerable.Repeat("[A-Za-z0-9_-]", 22));

    private static IQueryable<Video> Pending(MakeItOfflineDbContext context, HashSet<int> blocked) =>
        NotDownloaded(context, blocked).Where(v => v.LiveStatus != VideoLiveStatus.Upcoming && v.LiveStatus != VideoLiveStatus.Live);

    private static IQueryable<Video> NotDownloaded(MakeItOfflineDbContext context, HashSet<int> blocked) =>
        context.Videos.Where(v => !v.DontDownload && (v.FolderId == null || !blocked.Contains(v.FolderId.Value)) &&
            PendingStatuses.Contains(v.Status) && !v.IsMissing &&
            string.IsNullOrEmpty(v.FilePath) && !string.IsNullOrEmpty(v.Url) &&
            !EF.Functions.Glob(v.Url, ChannelListingPattern) &&
            !context.Videos.Any(copy => copy.Url == v.Url && copy.Status == DownloadStatus.Complete &&
                !copy.IsMissing && !string.IsNullOrEmpty(copy.FilePath)));

    public async Task<IReadOnlyDictionary<int, int>> GetPendingCountsAsync(bool playlists)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var blocked = (await FolderSwitches.LoadAsync(context)).NoDownloads;
        var pending = Pending(context, blocked);
        // The pending videos are found first (IX_Videos_Pending); the other way around reads the row of every playlist entry
        var ids = playlists
            ? context.PlaylistVideos.Where(p => p.Playlist.IsSubscribed &&
                    (p.Playlist.LibraryFolderId == null || !blocked.Contains(p.Playlist.LibraryFolderId.Value)) &&
                    pending.Select(v => v.Id).Contains(p.VideoId))
                .Select(p => p.PlaylistId)
            : pending.Where(v => v.ChannelId != null && v.Channel != null && v.Channel.IsSubscribed &&
                    (v.Channel.LibraryFolderId == null || !blocked.Contains(v.Channel.LibraryFolderId.Value)))
                .Select(v => v.ChannelId!.Value);
        return await ids.GroupBy(id => id).Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Id, g => g.Count);
    }

    public async Task<(int Pending, int Today, int ThisWeek)> GetSubscriptionVideoStatsAsync(DateTime today)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var blocked = (await FolderSwitches.LoadAsync(context)).NoDownloads;
        var pending = await Pending(context, blocked).CountAsync(v =>
            (v.Channel != null && v.Channel.IsSubscribed &&
                (v.Channel.LibraryFolderId == null || !blocked.Contains(v.Channel.LibraryFolderId.Value))) ||
            v.PlaylistVideos.Any(p => p.Playlist.IsSubscribed &&
                (p.Playlist.LibraryFolderId == null || !blocked.Contains(p.Playlist.LibraryFolderId.Value))));
        var weekAgo = today.AddDays(-7);
        var recent = await context.Videos
            .Where(v => v.CreatedAt >= weekAgo)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                ThisWeek = g.Count(),
                Today = g.Count(v => v.CreatedAt >= today)
            })
            .FirstOrDefaultAsync();
        return (pending, recent?.Today ?? 0, recent?.ThisWeek ?? 0);
    }

    /// <summary>How long a custom download leaves a video alone whose reason to be left out can pass.</summary>
    private static readonly TimeSpan LookAgainAfter = TimeSpan.FromDays(1);

    public Task<IReadOnlyList<PendingDownload>> GetPendingDownloadsAsync(int? channelId, int? playlistId) =>
        GetPendingAsync(channelId, playlistId, null, DateTime.UtcNow);

    public Task<IReadOnlyList<PendingDownload>> GetPendingDownloadsAsync(int? channelId, int? playlistId, Models.CustomDownload set, DateTime utcNow) =>
        GetPendingAsync(channelId, playlistId, set, utcNow);

    public Task<IReadOnlyList<PendingDownload>> GetPendingOfFoldersAsync(IReadOnlyCollection<int>? folderIds) =>
        GetPendingOfFoldersAsync(folderIds, null, false, DateTime.UtcNow);

    public async Task<IReadOnlyList<PendingDownload>> GetPendingOfFoldersAsync(IReadOnlyCollection<int>? folderIds, Models.CustomDownload? set, bool automatic, DateTime utcNow)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var blocked = (await FolderSwitches.LoadAsync(context)).NoDownloads;
        set = set is { HasFilters: true } ? set : null;
        var setId = set?.Id;
        var filters = set == null ? null : CustomDownloads.FilterKey(set);
        var due = utcNow - LookAgainAfter;
        var pending = PendingFor(context, blocked, setId, utcNow);
        if (automatic)
            pending = pending.Where(v => v.Status != DownloadStatus.Cancelled &&
                !(v.Status == DownloadStatus.Failed && v.ErrorMessage != null && v.ErrorMessage.StartsWith(UnavailablePrefix)) &&
                !context.DownloadQueue.Any(q => q.Url == v.Url && (q.Status == DownloadStatus.Cancelled ||
                    (q.Status == DownloadStatus.Failed && (q.CompletedDate ?? q.StartedDate ?? q.QueuedDate) > due))));
        pending = folderIds == null
            ? pending.Where(v => v.ChannelId == null && !v.PlaylistVideos.Any())
            : pending.Where(v => v.FolderId != null && folderIds.Contains(v.FolderId.Value) && (v.Channel == null || !v.Channel.DontDownload));
        return (await pending.OrderByDescending(v => v.CreatedAt)
                .Select(v => new PendingDownload(v.Url, v.Channel == null ? null : v.Channel.VpnRoute,
                    v.Channel == null ? null : v.Channel.DownloadProfileId, null)
                {
                    LiveStatus = v.LiveStatus,
                    LeftOutBefore = setId != null && context.CustomDownloadLeftOuts.Any(m => m.CustomDownloadId == setId && m.VideoId == v.Id &&
                        m.Filters == filters && m.LiveStatus == v.LiveStatus && (!m.LookAgain || m.LeftOutAt > due))
                })
                .ToListAsync())
            .DistinctBy(item => item.Url).ToList();
    }

    /// <summary>
    /// The pending videos for a custom download with filters (null for none). A stream left out while it was live is no
    /// pending video until the livestream watcher sees its end. The watcher can be off, so the stream itself is looked at
    /// again when it is due.
    /// </summary>
    private static IQueryable<Video> PendingFor(MakeItOfflineDbContext context, HashSet<int> blocked, string? setId, DateTime utcNow)
    {
        var due = utcNow - LookAgainAfter;
        return setId == null
            ? Pending(context, blocked)
            : NotDownloaded(context, blocked).Where(v =>
                (v.LiveStatus != VideoLiveStatus.Upcoming && v.LiveStatus != VideoLiveStatus.Live) ||
                ((v.LiveStatus == VideoLiveStatus.Live || v.LiveStartsAt == null || v.LiveStartsAt <= utcNow) &&
                 context.CustomDownloadLeftOuts.Any(m => m.CustomDownloadId == setId && m.VideoId == v.Id && m.LeftOutAt <= due)));
    }

    private async Task<IReadOnlyList<PendingDownload>> GetPendingAsync(int? channelId, int? playlistId, Models.CustomDownload? set, DateTime utcNow)
    {
        if (channelId != null && playlistId != null)
            throw new ArgumentException("Specify either channelId or playlistId, not both.");

        await using var context = await _contextFactory.CreateDbContextAsync();
        var blocked = (await FolderSwitches.LoadAsync(context)).NoDownloads;
        var setId = set?.Id;
        var filters = set == null ? null : CustomDownloads.FilterKey(set);
        var due = utcNow - LookAgainAfter;
        var pending = PendingFor(context, blocked, setId, utcNow);
        var items = new List<PendingDownload>();
        // For a global run prefer the subscribed channel, then the first subscribed playlist by ID.
        // A global run leaves out channels and playlists with "Don't download" on.
        if (playlistId == null)
            items.AddRange(await pending.Where(v => v.Channel != null && v.Channel.IsSubscribed &&
                    (v.Channel.LibraryFolderId == null || !blocked.Contains(v.Channel.LibraryFolderId.Value)) &&
                    (channelId == null ? !v.Channel.DontDownload : v.ChannelId == channelId))
                .OrderByDescending(v => v.CreatedAt)
                .Select(v => new PendingDownload(v.Url, v.Channel!.VpnRoute, v.Channel.DownloadProfileId, null)
                {
                    LiveStatus = v.LiveStatus,
                    LeftOutBefore = setId != null && context.CustomDownloadLeftOuts.Any(m => m.CustomDownloadId == setId && m.VideoId == v.Id &&
                        m.Filters == filters && m.LiveStatus == v.LiveStatus && (!m.LookAgain || m.LeftOutAt > due))
                })
                .ToListAsync());
        if (channelId == null)
            items.AddRange(await pending.SelectMany(v => v.PlaylistVideos)
                .Where(p => p.Playlist.IsSubscribed &&
                    (p.Playlist.LibraryFolderId == null || !blocked.Contains(p.Playlist.LibraryFolderId.Value)) &&
                    (playlistId == null ? !p.Playlist.DontDownload : p.PlaylistId == playlistId))
                .OrderBy(p => p.PlaylistId).ThenBy(p => p.Position)
                .Select(p => new PendingDownload(p.Video.Url, p.Playlist.VpnRoute, p.Playlist.DownloadProfileId, null)
                {
                    LiveStatus = p.Video.LiveStatus,
                    LeftOutBefore = setId != null && context.CustomDownloadLeftOuts.Any(m => m.CustomDownloadId == setId && m.VideoId == p.VideoId &&
                        m.Filters == filters && m.LiveStatus == p.Video.LiveStatus && (!m.LookAgain || m.LeftOutAt > due))
                })
                .ToListAsync());
        return items.DistinctBy(item => item.Url).ToList();
    }

    public async Task SaveLeftOutAsync(int videoId, Models.CustomDownload set, bool lookAgain, DateTime utcNow)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var video = await context.Videos.AsNoTracking().Where(v => v.Id == videoId).Select(v => new { v.LiveStatus }).FirstOrDefaultAsync();
        if (video == null)
            return;

        var mark = await context.CustomDownloadLeftOuts.FindAsync(set.Id, videoId);
        if (mark == null)
            context.CustomDownloadLeftOuts.Add(mark = new CustomDownloadLeftOut { CustomDownloadId = set.Id, VideoId = videoId });
        mark.Filters = CustomDownloads.FilterKey(set);
        mark.LiveStatus = video.LiveStatus;
        mark.LookAgain = lookAgain;
        mark.LeftOutAt = utcNow;
        await context.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<Video>> GetLiveNowAsync(int? channelId, int? playlistId)
    {
        if (channelId == null == (playlistId == null))
            throw new ArgumentException("Specify either channelId or playlistId.");

        await using var context = await _contextFactory.CreateDbContextAsync();
        var blocked = (await FolderSwitches.LoadAsync(context)).NoDownloads;
        return await NotDownloaded(context, blocked).AsNoTracking().Include(v => v.Channel)
            .Where(v => v.LiveStatus == VideoLiveStatus.Live &&
                (channelId != null
                    ? v.ChannelId == channelId && v.Channel!.IsSubscribed
                    : v.PlaylistVideos.Any(p => p.PlaylistId == playlistId && p.Playlist.IsSubscribed)))
            .OrderByDescending(v => v.CreatedAt)
            .ToListAsync();
    }
}
