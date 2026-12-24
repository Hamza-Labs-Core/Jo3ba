using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A downloaded video auto-delete would remove, and the channel, playlist or library folder that decided it.</summary>
public sealed record AutoDeleteCandidate(int VideoId, string Title, string FilePath, long Bytes, DateTime DownloadedAt,
    string ItemLabel = "", int Days = 0) : ShownRecord
{
    public string Text => Loc.F("AutoDelete.DownloadedOn", DiskSpace.Format(Bytes), Title,
        Loc.Text($"{DownloadedAt.ToLocalTime():yyyy-MM-dd}"));
}

/// <summary>What auto-delete would remove of one channel, playlist or library folder.</summary>
public sealed record AutoDeleteGroup(string ItemLabel, int Days, IReadOnlyList<AutoDeleteCandidate> Videos)
{
    public long Bytes => Videos.Sum(v => v.Bytes);

    /// <summary>"Channel Speaker (older than 30 days): 3 videos, 1.2 GB"</summary>
    public string Text => Loc.F("AutoDelete.OlderThanDays", ItemLabel, Days, AutoDeleteCounts.Describe(Videos.Count, Bytes));

    /// <summary>The candidates by the item that decided them, the biggest first.</summary>
    public static IReadOnlyList<AutoDeleteGroup> Of(IEnumerable<AutoDeleteCandidate> candidates) => candidates
        .GroupBy(c => (c.ItemLabel, c.Days))
        .Select(g => new AutoDeleteGroup(g.Key.ItemLabel, g.Key.Days, g.ToList()))
        .OrderByDescending(g => g.Bytes)
        .ThenBy(g => g.ItemLabel, StringComparer.CurrentCultureIgnoreCase)
        .ToList();
}

/// <summary>Counts as auto-delete says them.</summary>
public static class AutoDeleteCounts
{
    /// <summary>"3 videos, 1.2 GB"</summary>
    public static string Describe(int videos, long bytes) =>
        Loc.F(videos == 1 ? "AutoDelete.OneVideoSize" : "AutoDelete.VideosSize", videos, DiskSpace.Format(bytes));
}

/// <summary>Whether a channel, playlist or library folder has auto-delete on, and its own days.</summary>
public sealed record AutoDeleteItemState(AutoDeleteItem Item, bool IsOn) : ShownRecord;

/// <summary>What a run of auto-delete did.</summary>
/// <param name="RemovedFromLibrary">The videos were removed from the library and their files kept.</param>
public sealed record AutoDeleteResult(int Deleted, long FreedBytes, int Skipped, IReadOnlyList<string> Lines, bool RemovedFromLibrary = false)
{
    /// <summary>"Auto-delete: 12 videos, 8.4 GB (1 skipped)", or "Auto-remove: 12 videos from the library, files kept"</summary>
    public string Summary => Loc.Together(
        RemovedFromLibrary
            ? Loc.F(Deleted == 1 ? "AutoDelete.RemovedSummaryOne" : "AutoDelete.RemovedSummaryMany", Deleted)
            : Loc.F(Deleted == 1 ? "AutoDelete.OneVideoFreed" : "AutoDelete.VideosFreed", Deleted, DiskSpace.Format(FreedBytes)),
        Skipped > 0 ? Loc.F("AutoDelete.NSkipped", Skipped) : null);

    public string Report => string.Join(Environment.NewLine, new[] { Summary }.Concat(Lines));
}

public interface IAutoDeleteService
{
    /// <summary>
    /// The videos auto-delete would delete now, oldest first, whether or not the switch in Settings is on. Changes
    /// nothing. With <paramref name="alsoOn"/>, as if that item had auto-delete on too, and only its videos.
    /// </summary>
    Task<IReadOnlyList<AutoDeleteCandidate>> PreviewAsync(AutoDeleteItem? alsoOn = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the files of the videos <see cref="PreviewAsync"/> lists and keeps their library rows. Deletes nothing
    /// while auto-delete is off in Settings.
    /// </summary>
    Task<AutoDeleteResult> DeleteAsync(CancellationToken cancellationToken = default);

    /// <summary>Whether auto-delete is on and did not run by itself in the last day.</summary>
    bool IsDue();

    /// <summary>The channels, playlists and library folders that have auto-delete on.</summary>
    Task<IReadOnlyList<AutoDeleteItem>> GetItemsAsync(CancellationToken cancellationToken = default);

    /// <summary>Whether this channel, playlist or library folder has auto-delete on; null when it is gone.</summary>
    Task<AutoDeleteItemState?> GetItemAsync(AutoDeleteItemKind kind, int id, CancellationToken cancellationToken = default);

    /// <summary>Turns auto-delete on or off for a channel, playlist or library folder, with its own days (null: the default).</summary>
    Task SetItemAsync(AutoDeleteItemKind kind, int id, bool on, int? olderThanDays, CancellationToken cancellationToken = default);
}

/// <summary>Runs auto-delete as a History operation, by itself once a day or from Delete now.</summary>
public static class AutoDeleteRunner
{
    /// <summary>Runs auto-delete as a History operation ("Auto-delete: 12 videos, 8.4 GB") with its output.</summary>
    public static async Task<AutoDeleteResult> RecordAsync(IAutoDeleteService autoDelete, IOperationsHistoryService? history,
        CancellationToken cancellationToken = default)
    {
        var operation = history?.AddOperation(OperationType.Cleanup, Loc.T("Common.AutoDelete"), Loc.T("AutoDelete.DeletingOldDownloads"));
        try
        {
            var result = await autoDelete.DeleteAsync(cancellationToken);
            if (operation != null)
            {
                operation.Title = result.Summary;
                foreach (var line in result.Lines)
                    operation.AppendOutput(line);
                history!.Complete(operation,
                    result.Skipped > 0 && result.Deleted == 0 ? OperationStatus.Failed : OperationStatus.Completed,
                    result.Skipped > 0 ? Loc.F("AutoDelete.SkippedOutputSaysWhy", result.Skipped) : null);
            }

            return result;
        }
        catch (Exception ex)
        {
            if (operation != null)
                history!.Complete(operation, OperationStatus.Failed, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// Runs auto-delete now, remembers when it ran and saves the settings. An error is logged, not thrown.
    /// </summary>
    /// <param name="deleted">Told what the run deleted, when it deleted something (the OS notification).</param>
    public static async Task RunAsync(IAutoDeleteService autoDelete, Func<AppSettings> settings, IOperationsHistoryService? history,
        Func<AppSettings, Task> saveSettings, Func<DateTime>? utcNow = null, CancellationToken cancellationToken = default,
        Action<AutoDeleteResult>? deleted = null)
    {
        var logger = LoggerService.ForContext<AutoDeleteService>();
        try
        {
            var result = await RecordAsync(autoDelete, history, cancellationToken);
            var current = settings();
            current.AutoDeleteLastRunUtc = utcNow?.Invoke() ?? DateTime.UtcNow;
            await saveSettings(current);
            logger.LogInformation("Background {Summary}", result.Summary);
            if (result.Deleted > 0)
                deleted?.Invoke(result);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Background auto-delete failed");
        }
    }

    /// <summary>
    /// Waits <paramref name="firstDelay"/> (5 minutes after startup), then every <paramref name="interval"/> runs
    /// auto-delete when it is due, remembers when it ran and saves the settings.
    /// </summary>
    /// <param name="deleted">Told what a run deleted, when it deleted something (the OS notification).</param>
    public static async Task RunInBackgroundAsync(IAutoDeleteService autoDelete, Func<AppSettings> settings,
        IOperationsHistoryService? history, Func<AppSettings, Task> saveSettings, TimeSpan firstDelay, TimeSpan interval,
        Func<DateTime>? utcNow = null, CancellationToken cancellationToken = default, Action<AutoDeleteResult>? deleted = null)
    {
        var logger = LoggerService.ForContext<AutoDeleteService>();
        try
        {
            await Task.Delay(firstDelay, cancellationToken);
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    if (autoDelete.IsDue())
                    {
                        logger.LogInformation("Auto-delete is due: running in the background");
                        await RunAsync(autoDelete, settings, history, saveSettings, utcNow, cancellationToken, deleted);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Background auto-delete failed");
                }

                await Task.Delay(interval, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            logger.LogDebug("Background auto-delete stopped");
        }
    }
}

/// <summary>
/// Deletes downloaded videos of the channels, playlists and library folders that have auto-delete on, once they are
/// older than their days (Settings → Library &amp; storage holds the switch and the defaults). When several of them
/// contain a video, the longest days apply. Never archived videos, by default never favourites, optionally only
/// watched ones. The video file and its side files are deleted; the library row is kept with
/// <see cref="Video.FileRemovedAt"/>, so <see cref="Data.Repositories.IVideoRepository.IsDownloadedByVideoIdAsync"/>
/// still knows it and the next channel check does not offer it again. A video whose drive is not available, or whose
/// file another library video uses, is skipped.
/// </summary>
public sealed class AutoDeleteService : IAutoDeleteService
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly Func<AppSettings> _settings;
    private readonly Func<DateTime> _utcNow;
    private readonly ILoggerService _logger;
    private readonly SemaphoreSlim _running = new(1, 1);

    public AutoDeleteService(IDbContextFactory<MakeItOfflineDbContext> contextFactory, Func<AppSettings> settings, Func<DateTime>? utcNow = null)
    {
        _contextFactory = contextFactory;
        _settings = settings;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _logger = LoggerService.ForContext<AutoDeleteService>();
    }

    /// <summary>
    /// The videos to delete: downloaded, with a file, not removed already, never archived, in an item with auto-delete
    /// on and older than its days (strictly; the longest when several items contain it), not a favourite when
    /// favourites are kept, and watched when only watched ones go. Oldest first.
    /// </summary>
    public static IReadOnlyList<AutoDeleteMatch> SelectCandidates(IEnumerable<(Video Video, VideoPlace Place)> videos, ISet<int> watchedIds,
        AutoDeleteRules rules, DateTime nowUtc)
    {
        if (!rules.HasItems)
            return [];

        var matches = new List<AutoDeleteMatch>();
        foreach (var (video, place) in videos)
        {
            if (video.Status != DownloadStatus.Complete || string.IsNullOrWhiteSpace(video.FilePath) || video.FileRemovedAt != null
                || video.IsArchived || (rules.KeepFavorites && video.IsFavorite) || (rules.OnlyWatched && !watchedIds.Contains(video.Id)))
                continue;
            if (rules.Decide(place) is not { } item)
                continue;

            var days = rules.DaysOf(item);
            if (days > 0 && rules.AgeDateOf(video) is { } at && at < nowUtc.AddDays(-days))
                matches.Add(new AutoDeleteMatch(video, item, days));
        }

        return matches.OrderBy(m => rules.AgeDateOf(m.Video)).ToList();
    }

    public async Task<IReadOnlyList<AutoDeleteCandidate>> PreviewAsync(AutoDeleteItem? alsoOn = null, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var rules = AutoDeleteRules.From(_settings(), await ReadItemsAsync(context, cancellationToken));
        if (alsoOn != null)
            rules = rules.With(alsoOn);
        var matches = await LoadCandidatesAsync(context, rules, cancellationToken);
        if (alsoOn != null)
            matches = await OnlyOfAsync(context, matches, alsoOn, cancellationToken);
        _logger.LogInformation("Auto-delete preview{Scope}: {Count} videos, {Bytes}",
            alsoOn == null ? "" : $" of {alsoOn.Label}", matches.Count, DiskSpace.Format(matches.Sum(m => m.Video.FileSizeBytes ?? 0)));
        return matches.Select(ToCandidate).ToList();
    }

    public bool IsDue()
    {
        var settings = _settings();
        return settings.AutoDeleteEnabled &&
               (settings.AutoDeleteLastRunUtc is not { } last || _utcNow() - last >= TimeSpan.FromDays(1));
    }

    public async Task<IReadOnlyList<AutoDeleteItem>> GetItemsAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await ReadItemsAsync(context, cancellationToken);
    }

    public async Task<AutoDeleteItemState?> GetItemAsync(AutoDeleteItemKind kind, int id, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return kind switch
        {
            AutoDeleteItemKind.Channel => await context.Channels.AsNoTracking().Where(c => c.Id == id)
                .Select(c => new AutoDeleteItemState(new AutoDeleteItem(AutoDeleteItemKind.Channel, c.Id, c.Name, c.AutoDeleteOlderThanDays), c.AutoDelete))
                .FirstOrDefaultAsync(cancellationToken),
            AutoDeleteItemKind.Playlist => await context.Playlists.AsNoTracking().Where(p => p.Id == id)
                .Select(p => new AutoDeleteItemState(new AutoDeleteItem(AutoDeleteItemKind.Playlist, p.Id, p.Name, p.AutoDeleteOlderThanDays), p.AutoDelete))
                .FirstOrDefaultAsync(cancellationToken),
            _ => await context.Folders.AsNoTracking().Where(f => f.Id == id)
                .Select(f => new AutoDeleteItemState(new AutoDeleteItem(AutoDeleteItemKind.Folder, f.Id, f.Name, f.AutoDeleteOlderThanDays), f.AutoDelete))
                .FirstOrDefaultAsync(cancellationToken)
        };
    }

    public async Task SetItemAsync(AutoDeleteItemKind kind, int id, bool on, int? olderThanDays, CancellationToken cancellationToken = default)
    {
        var days = olderThanDays is > 0 ? olderThanDays : null;
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        string name;
        switch (kind)
        {
            case AutoDeleteItemKind.Channel when await context.Channels.FirstOrDefaultAsync(c => c.Id == id, cancellationToken) is { } channel:
                channel.AutoDelete = on;
                channel.AutoDeleteOlderThanDays = days;
                name = channel.Name;
                break;
            case AutoDeleteItemKind.Playlist when await context.Playlists.FirstOrDefaultAsync(p => p.Id == id, cancellationToken) is { } playlist:
                playlist.AutoDelete = on;
                playlist.AutoDeleteOlderThanDays = days;
                name = playlist.Name;
                break;
            case AutoDeleteItemKind.Folder when await context.Folders.FirstOrDefaultAsync(f => f.Id == id, cancellationToken) is { } folder:
                folder.AutoDelete = on;
                folder.AutoDeleteOlderThanDays = days;
                name = folder.Name;
                break;
            default:
                _logger.LogWarning("Auto-delete not changed: {Kind} {Id} is not in the library", kind, id);
                return;
        }

        await context.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Auto-delete {State} for {Kind} {Name} (Id={Id}), OlderThanDays={Days}",
            on ? "turned on" : "turned off", kind, name, id, days?.ToString() ?? "default");
    }

    public async Task<AutoDeleteResult> DeleteAsync(CancellationToken cancellationToken = default)
    {
        await _running.WaitAsync(cancellationToken);
        using var activity = new LibraryActivity();
        try
        {
            var settings = _settings();
            if (!settings.AutoDeleteEnabled)
            {
                _logger.LogInformation("Auto-delete not run: it is off in Settings");
                return new AutoDeleteResult(0, 0, 0, [Loc.T("AutoDelete.IsOffNothingDeleted")]);
            }

            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var rules = AutoDeleteRules.From(settings, await ReadItemsAsync(context, cancellationToken));
            _logger.LogInformation("Auto-delete started: Items={Items}, DefaultDays={Days}, OnlyWatched={OnlyWatched}, KeepFavorites={KeepFavorites}, FromUploadDate={FromUpload}, RemoveFromLibraryOnly={RemoveOnly}",
                string.Join(", ", rules.Items.Select(i => $"{i.Label} ({rules.DaysOf(i)} days)")), settings.AutoDeleteOlderThanDays,
                settings.AutoDeleteOnlyWatched, settings.AutoDeleteKeepFavorites, rules.CountFromUploadDate, rules.RemoveFromLibraryOnly);

            var candidates = await LoadCandidatesAsync(context, rules, cancellationToken, tracked: true);
            if (rules.RemoveFromLibraryOnly)
                return await RemoveFromLibraryAsync(context, candidates, cancellationToken);
            var candidateIds = candidates.Select(m => m.Video.Id).ToHashSet();

            // A file another library video still uses (the same download listed twice) is never deleted
            var usedElsewhere = (await context.Videos.AsNoTracking()
                    .Where(v => v.FileRemovedAt == null && !candidateIds.Contains(v.Id))
                    .Select(v => new { v.FilePath, v.ThumbnailFilePath, v.InfoJsonPath, v.SeparateFiles })
                    .ToListAsync(cancellationToken))
                .SelectMany(v => new[] { v.FilePath, v.ThumbnailFilePath, v.InfoJsonPath }.Concat(Data.SeparateFiles.Read(v.SeparateFiles)))
                .Where(p => !string.IsNullOrEmpty(p))
                .Select(p => Path.GetFullPath(p!))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var lines = new List<string>();
            var deleted = 0;
            var skipped = 0;
            long freed = 0;
            foreach (var (video, item, days) in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var outcome = DeleteFiles(video, usedElsewhere);
                if (outcome.Problem != null)
                {
                    skipped++;
                    lines.Add(Loc.F("AutoDelete.SkippedTitle", video.Title, outcome.Problem));
                    _logger.LogWarning("Auto-delete skipped VideoId={VideoId}, Path={Path}: {Reason}", video.Id, video.FilePath ?? "", outcome.Problem);
                    continue;
                }

                deleted++;
                freed += outcome.Bytes;
                lines.Add(Loc.F("AutoDelete.DeletedTitle", video.Title, DiskSpace.Format(outcome.Bytes), item.Label, days));
                video.FileRemovedAt = _utcNow();
                video.FilePath = null;
                video.PartialFilePath = null;
                if (outcome.Removed.Contains(video.ThumbnailFilePath ?? ""))
                    video.ThumbnailFilePath = null;
                if (outcome.Removed.Contains(video.InfoJsonPath ?? ""))
                    video.InfoJsonPath = null;
                video.SeparateFiles = Data.SeparateFiles.Map(video.SeparateFiles, path => outcome.Removed.Contains(path) ? null : path);
                foreach (var subtitle in video.SubtitleFiles.Where(s => outcome.Removed.Contains(s.FilePath ?? "")).ToList())
                    context.SubtitleFiles.Remove(subtitle);
                // Saved per video, so files already gone always match the library
                await context.SaveChangesAsync(cancellationToken);
            }

            var result = new AutoDeleteResult(deleted, freed, skipped, lines);
            _logger.LogInformation("{Summary}", result.Summary);
            return result;
        }
        finally
        {
            _running.Release();
        }
    }

    /// <summary>Removes the videos from the library and keeps every file of theirs on disk.</summary>
    private async Task<AutoDeleteResult> RemoveFromLibraryAsync(MakeItOfflineDbContext context, List<AutoDeleteMatch> candidates,
        CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        foreach (var (video, item, days) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            context.Videos.Remove(video);
            // Saved per video, so a stop part-way leaves the library as far as it went
            await context.SaveChangesAsync(cancellationToken);
            lines.Add(Loc.F("AutoDelete.RemovedLine", video.Title, item.Label, days));
            _logger.LogInformation("Auto-delete removed VideoId={VideoId} from the library and kept its file {Path} ({Item}, older than {Days} days)",
                video.Id, video.FilePath ?? "", item.Label, days);
        }

        var result = new AutoDeleteResult(candidates.Count, 0, 0, lines, RemovedFromLibrary: true);
        _logger.LogInformation("{Summary}", result.Summary);
        return result;
    }

    private static async Task<IReadOnlyList<AutoDeleteItem>> ReadItemsAsync(MakeItOfflineDbContext context, CancellationToken cancellationToken)
    {
        var channels = await context.Channels.AsNoTracking().Where(c => c.AutoDelete)
            .Select(c => new AutoDeleteItem(AutoDeleteItemKind.Channel, c.Id, c.Name, c.AutoDeleteOlderThanDays)).ToListAsync(cancellationToken);
        var playlists = await context.Playlists.AsNoTracking().Where(p => p.AutoDelete)
            .Select(p => new AutoDeleteItem(AutoDeleteItemKind.Playlist, p.Id, p.Name, p.AutoDeleteOlderThanDays)).ToListAsync(cancellationToken);
        var folders = await context.Folders.AsNoTracking().Where(f => f.AutoDelete)
            .Select(f => new AutoDeleteItem(AutoDeleteItemKind.Folder, f.Id, f.Name, f.AutoDeleteOlderThanDays)).ToListAsync(cancellationToken);
        return [.. channels, .. playlists, .. folders];
    }

    /// <summary>The videos that may go: of an item with auto-delete on, and old enough for the item with the fewest days.</summary>
    private async Task<List<AutoDeleteMatch>> LoadCandidatesAsync(MakeItOfflineDbContext context, AutoDeleteRules rules,
        CancellationToken cancellationToken, bool tracked = false)
    {
        if (!rules.HasItems || rules.ShortestDays <= 0)
            return [];

        var now = _utcNow();
        var cutoff = now.AddDays(-rules.ShortestDays);
        var channelIds = rules.IdsOf(AutoDeleteItemKind.Channel).ToList();
        var playlistIds = rules.IdsOf(AutoDeleteItemKind.Playlist).ToList();
        var folderIds = rules.IdsOf(AutoDeleteItemKind.Folder).ToList();

        var query = context.Videos
            .Where(v => v.Status == DownloadStatus.Complete && v.FilePath != null && v.FileRemovedAt == null && !v.IsArchived);
        query = rules.CountFromUploadDate
            ? query.Where(v => v.UploadDate != null ? v.UploadDate < cutoff : v.DownloadedAt != null && v.DownloadedAt < cutoff)
            : query.Where(v => v.DownloadedAt != null && v.DownloadedAt < cutoff);
        query = query
            .Where(v => (v.ChannelId != null && channelIds.Contains(v.ChannelId.Value))
                        || (v.FolderId != null && folderIds.Contains(v.FolderId.Value))
                        || (v.Channel != null && v.Channel.LibraryFolderId != null && folderIds.Contains(v.Channel.LibraryFolderId.Value))
                        || v.PlaylistVideos.Any(pv => playlistIds.Contains(pv.PlaylistId)
                                                      || (pv.Playlist.LibraryFolderId != null && folderIds.Contains(pv.Playlist.LibraryFolderId.Value))));
        if (rules.KeepFavorites)
            query = query.Where(v => !v.IsFavorite);
        var videos = tracked
            ? await query.Include(v => v.SubtitleFiles).ToListAsync(cancellationToken)
            : await query.AsNoTracking().ToListAsync(cancellationToken);
        var ids = videos.Select(v => v.Id).ToList();

        var places = await ReadPlacesAsync(context, ids, cancellationToken);
        var watched = rules.OnlyWatched
            ? (await context.WatchHistories.AsNoTracking().Where(w => w.IsWatched && ids.Contains(w.VideoId))
                .Select(w => w.VideoId).ToListAsync(cancellationToken)).ToHashSet()
            : [];
        return SelectCandidates(videos.Select(v => (v, places[v.Id])), watched, rules, now).ToList();
    }

    /// <summary>Where each video is: its channel, its playlists, and the library folders that contain it.</summary>
    private static async Task<Dictionary<int, VideoPlace>> ReadPlacesAsync(MakeItOfflineDbContext context, List<int> ids,
        CancellationToken cancellationToken)
    {
        var own = await context.Videos.AsNoTracking().Where(v => ids.Contains(v.Id))
            .Select(v => new { v.Id, v.ChannelId, v.FolderId, ChannelFolderId = v.Channel != null ? v.Channel.LibraryFolderId : null })
            .ToListAsync(cancellationToken);
        var playlists = (await context.Set<PlaylistVideo>().AsNoTracking().Where(pv => ids.Contains(pv.VideoId))
                .Select(pv => new { pv.VideoId, pv.PlaylistId, pv.Playlist.LibraryFolderId })
                .ToListAsync(cancellationToken))
            .ToLookup(pv => pv.VideoId);

        return own.ToDictionary(v => v.Id, v =>
        {
            var inPlaylists = playlists[v.Id].ToList();
            var folders = new[] { v.FolderId, v.ChannelFolderId }.Concat(inPlaylists.Select(p => p.LibraryFolderId))
                .OfType<int>().Distinct().ToList();
            return new VideoPlace(v.ChannelId, inPlaylists.Select(p => p.PlaylistId).Distinct().ToList(), folders);
        });
    }

    /// <summary>Only the videos <paramref name="item"/> contains (it may not be the item that decides their days).</summary>
    private static async Task<List<AutoDeleteMatch>> OnlyOfAsync(MakeItOfflineDbContext context, List<AutoDeleteMatch> matches,
        AutoDeleteItem item, CancellationToken cancellationToken)
    {
        var places = await ReadPlacesAsync(context, matches.Select(m => m.Video.Id).ToList(), cancellationToken);
        return matches.Where(m =>
        {
            var place = places[m.Video.Id];
            return item.Kind switch
            {
                AutoDeleteItemKind.Channel => place.ChannelId == item.Id,
                AutoDeleteItemKind.Playlist => place.PlaylistIds.Contains(item.Id),
                _ => place.FolderIds.Contains(item.Id)
            };
        }).ToList();
    }

    private sealed record FileOutcome(string? Problem, long Bytes, HashSet<string> Removed);

    /// <summary>
    /// Deletes the video file, the side files next to it that belong to it by name, and its recorded thumbnail, info
    /// file, subtitles and unfinished download. Nothing is deleted when the video's drive or folder is not available.
    /// </summary>
    private FileOutcome DeleteFiles(Video video, HashSet<string> usedElsewhere)
    {
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var path = video.FilePath!;
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new FileOutcome(Loc.F("AutoDelete.PathNotValid", ex.Message), 0, removed);
        }

        // A disconnected drive or share is not "missing files": leave the video alone
        var root = DiskSpace.RootOf(full);
        var folder = Path.GetDirectoryName(full);
        if (root == null || !Directory.Exists(root) || folder == null || !Directory.Exists(folder))
            return new FileOutcome($"{Data.MisplacedVideoMover.DriveUnavailable} ({folder ?? full})", 0, removed);
        if (usedElsewhere.Contains(full))
            return new FileOutcome(Loc.T("AutoDelete.AnotherVideoUsesTheFile"), 0, removed);

        var files = new List<string>();
        if (File.Exists(full))
            files.Add(full);
        files.AddRange(Data.MisplacedVideoMover.CompanionFiles(full));
        foreach (var recorded in new[] { video.ThumbnailFilePath, video.InfoJsonPath, video.PartialFilePath }
                     .Concat(video.SubtitleFiles.Select(s => s.FilePath))
                     .Concat(Data.SeparateFiles.Read(video.SeparateFiles)))
        {
            if (string.IsNullOrWhiteSpace(recorded))
                continue;
            try
            {
                var recordedFull = Path.GetFullPath(recorded);
                if (File.Exists(recordedFull) && Data.MisplacedVideoMover.IsCompanionExtension(recordedFull))
                    files.Add(recordedFull);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                _logger.LogDebug("Auto-delete ignores a bad recorded path {Path}: {Error}", recorded, ex.Message);
            }
        }

        long bytes = 0;
        var problems = new List<string>();
        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (usedElsewhere.Contains(file))
            {
                _logger.LogInformation("Auto-delete keeps {File}: another library video uses it", file);
                continue;
            }

            try
            {
                var size = new FileInfo(file).Length;
                File.Delete(file);
                bytes += size;
                removed.Add(file);
                _logger.LogInformation("Auto-delete deleted {File} ({Size}) of VideoId={VideoId}", file, DiskSpace.Format(size), video.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{Path.GetFileName(file)}: {ex.Message}");
                _logger.LogWarning("Auto-delete could not delete {File}: {Error}", file, ex.Message);
            }
        }

        // The video file is what matters: if it could not go, the row keeps its path and the next run tries again
        if (File.Exists(full))
            return new FileOutcome(Loc.F("AutoDelete.CouldNotDeleteTheFile", Loc.Join("; ", problems)), bytes, removed);

        // The recorded paths may be relative; compare in the form the row has
        foreach (var recorded in new[] { video.ThumbnailFilePath, video.InfoJsonPath }.Concat(video.SubtitleFiles.Select(s => s.FilePath))
                     .Concat(Data.SeparateFiles.Read(video.SeparateFiles)))
        {
            if (!string.IsNullOrWhiteSpace(recorded) && removed.Contains(Path.GetFullPath(recorded)))
                removed.Add(recorded);
        }

        return new FileOutcome(null, bytes, removed);
    }

    private static AutoDeleteCandidate ToCandidate(AutoDeleteMatch m) =>
        new(m.Video.Id, m.Video.Title, m.Video.FilePath!, m.Video.FileSizeBytes ?? 0, m.Video.DownloadedAt ?? DateTime.MinValue,
            m.Item.Label, m.Days);
}
