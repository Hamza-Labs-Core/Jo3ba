using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Result of converting a channel subscription into a playlist or vice versa. The message also says what could not be kept.
/// </summary>
public sealed record SubscriptionConversionResult(
    bool Success,
    int TargetId,
    string Name,
    int MovedVideoCount,
    string Message);

/// <summary>
/// Converts a subscribed Channel into a Playlist and back inside a single database transaction, without touching any
/// files on disk. Every setting both kinds have is kept, and schedules, download rules, saved searches and check sets that
/// named the old one name the new one.
/// </summary>
public sealed class SubscriptionConversionService
{
    /// <summary>
    /// Columns both kinds have by name but that are not copied: the row's own ID, and ChannelId, which is the site's
    /// ID of a channel but the parent channel of a playlist.
    /// </summary>
    internal static readonly IReadOnlyCollection<string> NotShared = [nameof(Channel.Id), nameof(Channel.ChannelId)];

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly AppSettings? _settings;
    private readonly ISettingsService? _settingsService;
    private readonly ILoggerService _logger;

    public SubscriptionConversionService(
        IDbContextFactory<MakeItOfflineDbContext> contextFactory,
        ILoggerService? logger = null,
        AppSettings? settings = null,
        ISettingsService? settingsService = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _logger = logger ?? LoggerService.ForContext<SubscriptionConversionService>();
        _settings = settings;
        _settingsService = settingsService;
    }

    internal LibraryActivityTracker ActivityTracker { get; init; } = LibraryActivityTracker.Global;

    /// <summary>
    /// Converts a <see cref="Channel"/> into a <see cref="Playlist"/> and moves its videos into <see cref="PlaylistVideo"/>
    /// links. Not while checks or downloads run.
    /// </summary>
    public async Task<SubscriptionConversionResult> ConvertChannelToPlaylistAsync(int channelId)
    {
        var result = await WhileNothingRunsAsync(() => ChannelToPlaylistAsync(channelId));
        if (result.Success)
            await MoveCheckSetsAsync(channelId, result.TargetId, toPlaylist: true);
        return result;
    }

    /// <summary>
    /// A check or download that began before the conversion still has the old row: it would add videos to it, or write its
    /// number back to videos that have moved. So the conversion waits for neither and is refused, as switching databases is.
    /// </summary>
    private async Task<SubscriptionConversionResult> WhileNothingRunsAsync(Func<Task<SubscriptionConversionResult>> convert)
    {
        SubscriptionConversionResult? result = null;
        if (await Task.Run(() => ActivityTracker.TryWhileIdle(() => result = convert().GetAwaiter().GetResult())))
            return result!;
        _logger.LogInformation("Conversion refused: checks or downloads are running");
        return new SubscriptionConversionResult(false, 0, string.Empty, 0, Loc.T("Subscriptions.ConvertBusy"));
    }

    private async Task<SubscriptionConversionResult> ChannelToPlaylistAsync(int channelId)
    {
        _logger.LogInformation("Converting channel {ChannelId} to playlist", channelId);
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var channel = await context.Channels
            .Include(c => c.Videos)
            .FirstOrDefaultAsync(c => c.Id == channelId);

        if (channel == null)
        {
            _logger.LogWarning("Channel {ChannelId} not found for conversion", channelId);
            return new SubscriptionConversionResult(false, 0, string.Empty, 0, Loc.T("Subscriptions.ConvertGone"));
        }

        // Reuse an existing playlist with the same URL if present, otherwise create a new one
        var playlist = await context.Playlists
            .Include(p => p.PlaylistVideos)
            .FirstOrDefaultAsync(p => p.Url == channel.Url);
        var merged = playlist != null;

        if (playlist == null)
        {
            playlist = new Playlist { Url = channel.Url, Name = channel.Name, PlaylistId = channel.ChannelId };
            context.Playlists.Add(playlist);
            CopyShared(context.Entry(channel), context.Entry(playlist));
            await context.SaveChangesAsync();
        }
        else
        {
            MergeShared(context.Entry(channel), context.Entry(playlist));
        }

        var existingVideoIds = playlist.PlaylistVideos.Select(pv => pv.VideoId).ToHashSet();
        var nextPosition = playlist.PlaylistVideos.Count > 0
            ? playlist.PlaylistVideos.Max(pv => pv.Position) + 1
            : 1;

        var orderedVideos = channel.Videos
            .OrderBy(v => v.UploadDate ?? v.CreatedAt)
            .ThenBy(v => v.Id)
            .ToList();

        var movedCount = 0;
        foreach (var video in orderedVideos)
        {
            if (existingVideoIds.Add(video.Id))
            {
                context.PlaylistVideos.Add(new PlaylistVideo
                {
                    PlaylistId = playlist.Id,
                    Playlist = playlist,
                    VideoId = video.Id,
                    Video = video,
                    Position = nextPosition++,
                    AddedAt = DateTime.UtcNow
                });
                movedCount++;
            }

            video.ChannelId = null;
        }

        // Detach any other playlists that pointed to this channel as parent
        var childPlaylists = await context.Playlists.Where(p => p.ChannelId == channel.Id).ToListAsync();
        foreach (var child in childPlaylists)
            child.ChannelId = null;

        await MoveReferencesAsync(context, channelId, playlist.Id, toPlaylist: true);

        await MoveUnlistedDownloadsAsync(context, new UnlistedSource(channel.Id, null), new UnlistedSource(null, playlist.Id));
        context.Channels.Remove(channel);
        await context.SaveChangesAsync();
        await transaction.CommitAsync();

        var message = new List<string> { Loc.F("Subscriptions.ConvertedToPlaylistVideos", channel.DisplayName, movedCount) };
        if (merged)
            message.Add(Loc.F("Subscriptions.ConvertMerged", playlist.DisplayName));
        // A playlist has one address
        var lostUrls = channel.AllUrls.Skip(1).ToList();
        if (lostUrls.Count > 0)
            message.Add(Loc.F("Subscriptions.ConvertLostAddresses", string.Join("\n", lostUrls)));

        _logger.LogInformation("Converted channel {ChannelId} -> playlist {PlaylistId} ({Name}), Videos={Count}, Merged={Merged}, LostAddresses={LostAddresses}",
            channelId, playlist.Id, playlist.Name, movedCount, merged, string.Join(" | ", lostUrls));
        return new SubscriptionConversionResult(true, playlist.Id, playlist.DisplayName, movedCount, string.Join("\n", message));
    }

    /// <summary>
    /// Converts a <see cref="Playlist"/> into a <see cref="Channel"/> and gives it the videos that belong to no channel
    /// yet. Tartube moves the playlist's own videos only; a video has one channel, so one that another channel has
    /// stays there.
    /// </summary>
    public async Task<SubscriptionConversionResult> ConvertPlaylistToChannelAsync(int playlistId)
    {
        var result = await WhileNothingRunsAsync(() => PlaylistToChannelAsync(playlistId));
        if (result.Success)
            await MoveCheckSetsAsync(playlistId, result.TargetId, toPlaylist: false);
        return result;
    }

    private async Task<SubscriptionConversionResult> PlaylistToChannelAsync(int playlistId)
    {
        _logger.LogInformation("Converting playlist {PlaylistId} to channel", playlistId);
        await using var context = await _contextFactory.CreateDbContextAsync();
        await using var transaction = await context.Database.BeginTransactionAsync();

        var playlist = await context.Playlists
            .Include(p => p.PlaylistVideos)
                .ThenInclude(pv => pv.Video)
            .FirstOrDefaultAsync(p => p.Id == playlistId);

        if (playlist == null)
        {
            _logger.LogWarning("Playlist {PlaylistId} not found for conversion", playlistId);
            return new SubscriptionConversionResult(false, 0, string.Empty, 0, Loc.T("Subscriptions.ConvertGone"));
        }

        var channel = await context.Channels.FirstOrDefaultAsync(c => c.Url == playlist.Url);
        var merged = channel != null;
        if (channel == null)
        {
            channel = new Channel { Url = playlist.Url, Name = playlist.Name, ChannelId = playlist.PlaylistId };
            context.Channels.Add(channel);
            CopyShared(context.Entry(playlist), context.Entry(channel));
            await context.SaveChangesAsync();
        }
        else
        {
            MergeShared(context.Entry(playlist), context.Entry(channel));
        }

        var movedCount = 0;
        var stayedCount = 0;
        foreach (var video in playlist.PlaylistVideos.OrderBy(x => x.Position).Select(pv => pv.Video))
        {
            if (video.ChannelId == null)
            {
                video.ChannelId = channel.Id;
                movedCount++;
            }
            else if (video.ChannelId != channel.Id)
            {
                stayedCount++;
            }
        }

        await MoveReferencesAsync(context, playlistId, channel.Id, toPlaylist: false);

        await MoveUnlistedDownloadsAsync(context, new UnlistedSource(null, playlist.Id), new UnlistedSource(channel.Id, null));
        context.PlaylistVideos.RemoveRange(playlist.PlaylistVideos);
        context.Playlists.Remove(playlist);
        await context.SaveChangesAsync();
        await transaction.CommitAsync();

        var message = new List<string> { Loc.F("Subscriptions.ConvertedToChannelVideos", playlist.DisplayName, movedCount) };
        if (merged)
            message.Add(Loc.F("Subscriptions.ConvertMerged", channel.DisplayName));
        if (stayedCount > 0)
            message.Add(Loc.F("Subscriptions.ConvertVideosStay", stayedCount));

        _logger.LogInformation("Converted playlist {PlaylistId} -> channel {ChannelId} ({Name}), Videos={Count}, StayedWithTheirChannel={Stayed}, Merged={Merged}",
            playlistId, channel.Id, channel.Name, movedCount, stayedCount, merged);
        return new SubscriptionConversionResult(true, channel.Id, channel.DisplayName, movedCount, string.Join("\n", message));
    }

    /// <summary>The columns a channel and a playlist both have, also ones added later.</summary>
    private static IEnumerable<(PropertyEntry From, PropertyEntry To)> Shared(EntityEntry from, EntityEntry to) =>
        to.Metadata.GetProperties()
            .Where(property => !NotShared.Contains(property.Name) && from.Metadata.FindProperty(property.Name) != null)
            .Select(property => (from.Property(property.Name), to.Property(property.Name)));

    private static void CopyShared(EntityEntry from, EntityEntry to)
    {
        foreach (var (source, target) in Shared(from, to))
            target.CurrentValue = source.CurrentValue;
    }

    /// <summary>
    /// Adds the settings of <paramref name="from"/> to an existing row with the same address: a switch that is on for
    /// either (such as Don't check) stays on, and settings the row does not have are filled in. Its own choices and what
    /// its last check found stay.
    /// </summary>
    private void MergeShared(EntityEntry from, EntityEntry to)
    {
        string[] range = [nameof(Channel.PlaylistStart), nameof(Channel.PlaylistEnd), nameof(Channel.PlaylistItems), nameof(Channel.MaxNewDownloads)];
        // The numbers of a list range belong together
        var hasRange = range.Any(name => to.Property(name).CurrentValue != null);

        // Files are deleted by themselves only when both allowed it, and then after the longer time; none set is that of Settings
        var days = nameof(Channel.AutoDeleteOlderThanDays);
        if (Days(from) > Days(to))
            to.Property(days).CurrentValue = from.Property(days).CurrentValue;
        int Days(EntityEntry row) => row.Property(days).CurrentValue as int? ?? (_settings ?? new AppSettings()).AutoDeleteOlderThanDays;
        var autoDelete = nameof(Channel.AutoDelete);
        to.Property(autoDelete).CurrentValue = (bool)from.Property(autoDelete).CurrentValue! && (bool)to.Property(autoDelete).CurrentValue!;

        foreach (var (source, target) in Shared(from, to))
        {
            var name = target.Metadata.Name;
            if (name is nameof(Channel.AutoDelete) or nameof(Channel.AutoDeleteOlderThanDays) or nameof(Channel.WholeListRead)
                    or nameof(Channel.ReadList) or nameof(Channel.LastChecked) or nameof(Channel.LastCheckError)
                    or nameof(Channel.LastCheckWarnings) ||
                (hasRange && range.Contains(name)))
                continue;

            if (source.CurrentValue is true)
                target.CurrentValue = true;
            else if (target.CurrentValue is null or "")
                target.CurrentValue = source.CurrentValue;
        }
    }

    /// <summary>Points schedules, download rules and saved searches at the new row; deleting the old one would drop it from them.</summary>
    private async Task MoveReferencesAsync(MakeItOfflineDbContext context, int oldId, int newId, bool toPlaylist)
    {
        var schedules = await context.ScheduledDownloads.Include(s => s.Targets)
            .Where(s => s.Targets.Any(t => toPlaylist ? t.ChannelId == oldId : t.PlaylistId == oldId) ||
                        (toPlaylist && s.ChannelId == oldId))
            .ToListAsync();
        foreach (var schedule in schedules)
        {
            // Schedules from before targets were kept name their channel themselves
            if (toPlaylist && schedule.ChannelId == oldId)
            {
                if (schedule.TargetKind == ScheduleTargetKind.Chosen && schedule.Targets.All(t => t.ChannelId != oldId))
                    schedule.Targets.Add(new ScheduledDownloadTarget { ChannelId = oldId });
                schedule.ChannelId = null;
            }

            var alreadyThere = schedule.Targets.Any(t => toPlaylist ? t.PlaylistId == newId : t.ChannelId == newId);
            foreach (var target in schedule.Targets.Where(t => toPlaylist ? t.ChannelId == oldId : t.PlaylistId == oldId).ToList())
            {
                if (alreadyThere)
                {
                    schedule.Targets.Remove(target);
                    context.Remove(target);
                    continue;
                }

                target.ChannelId = toPlaylist ? null : newId;
                target.PlaylistId = toPlaylist ? newId : null;
            }
        }

        var rules = 0;
        foreach (var rule in await context.DownloadRules.ToListAsync())
        {
            var conditions = rule.GetConditions();
            var changed = false;
            foreach (var condition in conditions.Where(c => c.Type == RuleConditionType.ChannelIs))
            {
                if (ReadScope(condition.Value) is not { } scope || !Move(scope.ChannelIds, scope.PlaylistIds, oldId, newId, toPlaylist))
                    continue;
                condition.Value = JsonSerializer.Serialize(scope);
                changed = true;
            }

            if (!changed)
                continue;
            rule.SetConditions(conditions);
            rules++;
        }

        var searches = 0;
        foreach (var search in await context.SavedSearches.Where(s => s.FiltersJson != null).ToListAsync())
        {
            var filter = SavedLibrarySearch.ToFilter(search);
            if ((toPlaylist ? filter.ChannelId : filter.PlaylistId) != oldId)
                continue;
            search.FiltersJson = SavedLibrarySearch.Serialize(toPlaylist
                ? filter with { ChannelId = null, PlaylistId = newId }
                : filter with { ChannelId = newId, PlaylistId = null });
            searches++;
        }

        // Paused and waiting downloads that go to disk only take the folder and profile of the row they come from
        await context.DownloadQueue.Where(q => toPlaylist ? q.UnlistedChannelId == oldId : q.UnlistedPlaylistId == oldId)
            .ExecuteUpdateAsync(u => u.SetProperty(q => q.UnlistedChannelId, toPlaylist ? null : newId)
                .SetProperty(q => q.UnlistedPlaylistId, toPlaylist ? newId : null));

        _logger.LogDebug("References moved from {OldId} to {NewId}: Schedules={Schedules}, Rules={Rules}, SavedSearches={Searches}",
            oldId, newId, schedules.Count, rules, searches);
    }

    private static RuleScope? ReadScope(string? json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<RuleScope>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Points the check sets of Subscriptions, which are kept in the settings, at the new row.</summary>
    private async Task MoveCheckSetsAsync(int oldId, int newId, bool toPlaylist)
    {
        if (_settings == null)
            return;

        var changed = false;
        var sets = new List<SubscriptionCheckProfile>();
        foreach (var set in _settings.SubscriptionCheckProfiles ?? [])
        {
            var moved = set with { ChannelIds = [.. set.ChannelIds ?? []], PlaylistIds = [.. set.PlaylistIds ?? []] };
            var moves = Move(moved.ChannelIds, moved.PlaylistIds, oldId, newId, toPlaylist);
            sets.Add(moves ? moved : set);
            changed |= moves;
        }

        if (!changed)
            return;
        _settings.SubscriptionCheckProfiles = sets;
        try
        {
            if (_settingsService != null)
                await _settingsService.SaveSettingsAsync(_settings);
        }
        catch (Exception ex)
        {
            // The conversion is done; the next save of the settings writes the sets
            _logger.LogError(ex, "Could not save the check sets after a conversion");
        }
    }

    private static bool Move(List<int> channelIds, List<int> playlistIds, int oldId, int newId, bool toPlaylist)
    {
        var (from, to) = toPlaylist ? (channelIds, playlistIds) : (playlistIds, channelIds);
        if (from.RemoveAll(id => id == oldId) == 0)
            return false;
        if (!to.Contains(newId))
            to.Add(newId);
        return true;
    }

    /// <summary>
    /// What was downloaded without a library row stays downloaded: its records move from the one source to the other,
    /// saved here, before the old source is deleted and takes the rest along.
    /// </summary>
    private async Task MoveUnlistedDownloadsAsync(MakeItOfflineDbContext context, UnlistedSource from, UnlistedSource to)
    {
        var known = (await context.UnlistedDownloads.Where(d => d.ChannelId == to.ChannelId && d.PlaylistId == to.PlaylistId)
            .Select(d => d.Url).ToListAsync()).ToHashSet(StringComparer.Ordinal);
        var moved = (await context.UnlistedDownloads.Where(d => d.ChannelId == from.ChannelId && d.PlaylistId == from.PlaylistId).ToListAsync())
            .Where(d => known.Add(d.Url)).ToList();
        foreach (var download in moved)
            (download.ChannelId, download.PlaylistId) = (to.ChannelId, to.PlaylistId);
        await context.SaveChangesAsync();
        if (moved.Count > 0)
            _logger.LogInformation("Moved {Count} downloads without a library row from {From} to {To}", moved.Count, from, to);
    }
}
