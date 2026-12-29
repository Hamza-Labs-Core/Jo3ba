using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository implementation for ScheduledDownload entity operations.
/// Uses DbContextFactory to create short-lived DbContext instances per operation
/// for thread-safe concurrent access during background timer operations.
/// </summary>
public class ScheduledDownloadRepository : IScheduledDownloadRepository
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;

    public ScheduledDownloadRepository(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task<ScheduledDownload?> GetByIdAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var schedule = await context.ScheduledDownloads
            .AsNoTracking()
            .Include(s => s.Channel)
            .Include(s => s.DownloadProfile)
            .Include(s => s.Targets).ThenInclude(t => t.Channel)
            .Include(s => s.Targets).ThenInclude(t => t.Playlist)
            .FirstOrDefaultAsync(s => s.Id == id);
        if (schedule != null)
            await FillFolderNamesAsync(context, [schedule]);
        return schedule;
    }

    public async Task<IEnumerable<ScheduledDownload>> GetAllAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var schedules = await context.ScheduledDownloads
            .AsNoTracking()
            .Include(s => s.Channel)
            .Include(s => s.DownloadProfile)
            .Include(s => s.Targets).ThenInclude(t => t.Channel)
            .Include(s => s.Targets).ThenInclude(t => t.Playlist)
            .OrderBy(s => s.NextRunTime)
            .ToListAsync();
        return await FillFolderNamesAsync(context, schedules);
    }

    public async Task<IEnumerable<ScheduledDownload>> GetEnabledAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var schedules = await context.ScheduledDownloads
            .AsNoTracking()
            .Include(s => s.Channel)
            .Include(s => s.DownloadProfile)
            .Include(s => s.Targets).ThenInclude(t => t.Channel)
            .Include(s => s.Targets).ThenInclude(t => t.Playlist)
            .Where(s => s.IsEnabled)
            .OrderBy(s => s.NextRunTime)
            .ToListAsync();
        return await FillFolderNamesAsync(context, schedules);
    }

    public async Task<IEnumerable<ScheduledDownload>> GetDueSchedulesAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        var schedules = await context.ScheduledDownloads
            .AsNoTracking()
            .Include(s => s.Channel)
            .Include(s => s.DownloadProfile)
            .Include(s => s.Targets).ThenInclude(t => t.Channel)
            .Include(s => s.Targets).ThenInclude(t => t.Playlist)
            .Where(s => s.IsEnabled && s.ScheduleType != ScheduleType.AtStartup && s.NextRunTime <= now)
            .OrderBy(s => s.NextRunTime)
            .ToListAsync();
        return await FillFolderNamesAsync(context, schedules);
    }

    public async Task<IEnumerable<ScheduledDownload>> GetByChannelIdAsync(int channelId)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var schedules = await context.ScheduledDownloads
            .AsNoTracking()
            .Include(s => s.Channel)
            .Include(s => s.DownloadProfile)
            .Include(s => s.Targets).ThenInclude(t => t.Channel)
            .Include(s => s.Targets).ThenInclude(t => t.Playlist)
            .Where(s => s.ChannelId == channelId)
            .OrderBy(s => s.NextRunTime)
            .ToListAsync();
        return await FillFolderNamesAsync(context, schedules);
    }

    public async Task<ScheduledDownload> AddAsync(ScheduledDownload schedule)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        // Targets are saved by their ids: the channels and playlists loaded for display are not added again
        var targets = TakeTargets(schedule);
        context.ScheduledDownloads.Add(schedule);
        await context.SaveChangesAsync();
        await SaveTargetsAsync(context, schedule, targets);
        return schedule;
    }

    /// <summary>Gives each library folder target its folder's name; a removed folder keeps none.</summary>
    private static async Task<List<ScheduledDownload>> FillFolderNamesAsync(MakeItOfflineDbContext context, List<ScheduledDownload> schedules)
    {
        var ids = schedules.SelectMany(s => s.Targets).Where(t => t.FolderId != null).Select(t => t.FolderId!.Value).Distinct().ToList();
        if (ids.Count == 0)
            return schedules;

        var names = await context.Folders.AsNoTracking().Where(f => ids.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.Name);
        foreach (var target in schedules.SelectMany(s => s.Targets).Where(t => t.FolderId != null))
            target.FolderName = names.GetValueOrDefault(target.FolderId!.Value);
        return schedules;
    }

    private static List<ScheduledDownloadTarget> TakeTargets(ScheduledDownload schedule)
    {
        var targets = schedule.Targets
            .Where(t => t.ChannelId.HasValue || t.PlaylistId.HasValue || t.FolderId.HasValue)
            .GroupBy(t => (t.ChannelId, t.PlaylistId, t.FolderId))
            .Select(g => g.First())
            .ToList();
        schedule.Targets = new List<ScheduledDownloadTarget>();
        return targets;
    }

    /// <summary>Replaces the schedule's targets with these, and gives them back to it for display.</summary>
    private static async Task SaveTargetsAsync(MakeItOfflineDbContext context, ScheduledDownload schedule, List<ScheduledDownloadTarget> targets)
    {
        await context.ScheduledDownloadTargets.Where(t => t.ScheduledDownloadId == schedule.Id).ExecuteDeleteAsync();
        var rows = targets.Select(t => new ScheduledDownloadTarget
        {
            ScheduledDownloadId = schedule.Id,
            ChannelId = t.ChannelId,
            PlaylistId = t.PlaylistId,
            FolderId = t.FolderId
        }).ToList();
        context.ScheduledDownloadTargets.AddRange(rows);
        await context.SaveChangesAsync();
        for (var i = 0; i < rows.Count; i++)
        {
            targets[i].Id = rows[i].Id;
            targets[i].ScheduledDownloadId = schedule.Id;
        }

        schedule.Targets = targets;
    }

    public async Task<ScheduledDownload> UpdateAsync(ScheduledDownload schedule)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        schedule.UpdatedAt = DateTime.UtcNow;

        // Only the schedule: its channel and profile, loaded for display, must not overwrite their newer data
        var channel = schedule.Channel;
        var profile = schedule.DownloadProfile;
        var targets = TakeTargets(schedule);
        schedule.Channel = null;
        schedule.DownloadProfile = null;
        try
        {
            context.Entry(schedule).State = EntityState.Modified;
            await context.SaveChangesAsync();
            await SaveTargetsAsync(context, schedule, targets);
        }
        finally
        {
            schedule.Channel = channel?.Id == schedule.ChannelId ? channel : null;
            schedule.DownloadProfile = profile?.Id == schedule.DownloadProfileId ? profile : null;
            schedule.Targets = targets;
        }

        return schedule;
    }

    public async Task<bool> AddTargetAsync(int scheduleId, ScheduledDownloadTarget target)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var schedule = await context.ScheduledDownloads.Include(s => s.Targets).FirstOrDefaultAsync(s => s.Id == scheduleId);
        if (schedule?.EffectiveTargetKind != ScheduleTargetKind.Chosen)
            return false;

        // A schedule made before schedules had several targets keeps its channel as the first of them
        if (schedule.Targets.Count == 0 && schedule.ChannelId is int only)
            schedule.Targets.Add(new ScheduledDownloadTarget { ChannelId = only });
        schedule.ChannelId = null;
        if (!schedule.Targets.Any(t => t.ChannelId == target.ChannelId && t.PlaylistId == target.PlaylistId && t.FolderId == target.FolderId))
            schedule.Targets.Add(new ScheduledDownloadTarget { ChannelId = target.ChannelId, PlaylistId = target.PlaylistId, FolderId = target.FolderId });
        schedule.UpdatedAt = DateTime.UtcNow;
        await context.SaveChangesAsync();
        return true;
    }

    public async Task UpdateNextRunTimeAsync(int id, DateTime nextRunTime)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var schedule = await context.ScheduledDownloads.FindAsync(id);
        if (schedule != null)
        {
            schedule.NextRunTime = nextRunTime;
            schedule.UpdatedAt = DateTime.UtcNow;
            await context.SaveChangesAsync();
        }
    }

    public async Task DeleteAsync(int id)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var schedule = await context.ScheduledDownloads.FindAsync(id);
        if (schedule != null)
        {
            context.ScheduledDownloads.Remove(schedule);
            await context.SaveChangesAsync();
        }
    }

    public async Task<bool> ExistsByNameAsync(string name)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.ScheduledDownloads.AnyAsync(s => s.Name == name);
    }

    public async Task<int> GetTotalCountAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.ScheduledDownloads.CountAsync();
    }

    public async Task UpdateLastResultAsync(int id, string lastResult)
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        await context.ScheduledDownloads.Where(s => s.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastResult, lastResult));
    }

    public async Task<int> MigrateOldSchedulesAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        var schedules = await context.ScheduledDownloads.Include(s => s.Targets)
            .Where(s => (s.ChannelId != null && s.TargetKind == ScheduleTargetKind.Chosen) ||
                        (s.Url != null && s.Url != "" && s.TargetKind != ScheduleTargetKind.Url))
            .ToListAsync();
        var changed = 0;
        foreach (var schedule in schedules)
        {
            if (!string.IsNullOrWhiteSpace(schedule.Url))
            {
                schedule.TargetKind = ScheduleTargetKind.Url;
            }
            else if (schedule.ChannelId is int channelId)
            {
                if (schedule.Targets.All(t => t.ChannelId != channelId))
                    schedule.Targets.Add(new ScheduledDownloadTarget { ChannelId = channelId });
                schedule.ChannelId = null;
            }

            changed++;
        }

        await context.SaveChangesAsync();
        return changed;
    }

    public async Task<int> GetEnabledCountAsync()
    {
        await using var context = await _contextFactory.CreateDbContextAsync();
        return await context.ScheduledDownloads.CountAsync(s => s.IsEnabled);
    }
}
