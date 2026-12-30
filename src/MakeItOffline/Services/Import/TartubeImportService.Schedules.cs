using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Tartube's scheduled downloads become schedules that are switched off, so that nothing starts by itself after an import
/// or runs twice while Tartube is still used.
/// </summary>
public partial class TartubeImportService
{
    private const int MaxIntervalMinutes = 10 * 366 * 1440;

    private async Task ImportSchedulesAsync(IReadOnlyList<TartubeSchedule> schedules, ImportStatistics stats, TartubeIdMapping idMapping)
    {
        stats.TotalSchedules += schedules.Count;
        foreach (var source in schedules)
        {
            var name = string.IsNullOrWhiteSpace(source.Name) ? "Tartube" : source.Name.Trim();
            try
            {
                var targets = TargetsOf(source, idMapping);
                string? customDownload = null;
                var runsCustom = source.DlMode?.StartsWith("custom", StringComparison.Ordinal) == true;
                var knowsCustom = runsCustom && idMapping.TryGetCustomDownload(source.CustomDownloadUid, out customDownload);
                if (source.AllFlag != true && targets.Count == 0)
                {
                    stats.SkippedSchedules++;
                    stats.Warnings.Add($"Schedule {name} was not imported: nothing it checks is in the library");
                    continue;
                }

                foreach (var schedule in ToSchedules(source, name, DateTime.UtcNow))
                {
                    // One with this name was imported before, or is the user's own: it stays as it is
                    var lower = schedule.Name.ToLowerInvariant();
                    if (await _dbContext.ScheduledDownloads.AnyAsync(s => s.Name.ToLower() == lower))
                    {
                        stats.SkippedSchedules++;
                        continue;
                    }

                    schedule.TargetKind = source.AllFlag == true ? ScheduleTargetKind.All : ScheduleTargetKind.Chosen;
                    if (source.AllFlag != true)
                        schedule.Targets = targets.Select(t => new ScheduledDownloadTarget { ChannelId = t.ChannelId, PlaylistId = t.PlaylistId, FolderId = t.FolderId }).ToList();
                    if (customDownload != null)
                        (schedule.Mode, schedule.CustomDownloadId) = (ScheduleMode.CustomDownload, customDownload);
                    _dbContext.ScheduledDownloads.Add(schedule);
                    await _dbContext.SaveChangesAsync();
                    stats.ImportedSchedules++;
                    _logger?.LogInformation("Imported Tartube schedule {Name} as {Type}, {Targets} targets", schedule.Name, schedule.ScheduleType, schedule.Targets.Count);
                }

                if (runsCustom && !knowsCustom)
                    stats.Warnings.Add($"Schedule {name} ran a custom download in Tartube, which is not imported: it checks and downloads as usual");
            }
            catch (Exception ex)
            {
                _dbContext.ChangeTracker.Clear();
                stats.Errors.Add($"Failed to import schedule {name}: {ex.Message}");
                _logger?.LogError(ex, "Failed to import Tartube schedule {Name}", name);
            }
        }
    }

    private static List<(int? ChannelId, int? PlaylistId, int? FolderId)> TargetsOf(TartubeSchedule source, TartubeIdMapping idMapping) =>
        (source.MediaList ?? []).Select(id => idMapping.GetChannelId(id) is { } channel ? (channel, null, null)
                : idMapping.GetPlaylistId(id) is { } playlist ? (null, playlist, null)
                : ((int?)null, (int?)null, idMapping.GetFolderId(id)))
            .Where(t => t != (null, null, null)).Distinct().ToList();

    /// <summary>
    /// The schedule in Jo3ba's terms. A timetable may name several times: a schedule has one time, so each time gets a
    /// schedule of its own, for all the days that have it.
    /// </summary>
    internal static IReadOnlyList<ScheduledDownload> ToSchedules(TartubeSchedule source, string name, DateTime nowUtc)
    {
        if (source.StartMode == "timetable" && Timetable(source) is { Count: > 0 } times)
        {
            return times.Select(t =>
            {
                var every = t.Days == (ScheduleWeekdays)127;
                var schedule = Make(source, times.Count == 1 ? name : $"{Cut(name, 190)} ({t.Time:hh\\:mm})");
                schedule.ScheduleType = every ? ScheduleType.Daily : ScheduleType.Weekly;
                schedule.Weekdays = every ? ScheduleWeekdays.None : t.Days;
                schedule.NextRunTime = DateTime.SpecifyKind(nowUtc.ToLocalTime().Date + t.Time, DateTimeKind.Local).ToUniversalTime();
                schedule.NextRunTime = SchedulerService.NextRunAfter(schedule, nowUtc);
                return schedule;
            }).ToList();
        }

        var made = Make(source, name);
        var wait = Minutes(source.WaitValue, source.WaitUnit) ?? 120;
        if (source.StartMode is "start" or "start_after")
        {
            made.ScheduleType = ScheduleType.AtStartup;
            made.StartDelayMinutes = source.StartMode == "start" ? 0 : Math.Min(wait, 1440);
            made.NextRunTime = ScheduledDownload.NotByTheClock;
        }
        else
        {
            made.ScheduleType = ScheduleType.Interval;
            made.IntervalMinutes = wait;
            made.NextRunTime = nowUtc.AddMinutes(wait);
        }

        return [made];
    }

    private static ScheduledDownload Make(TartubeSchedule source, string name) => new()
    {
        Name = Cut(name, 200),
        IsEnabled = false,
        Mode = source.DlMode == "sim" ? ScheduleMode.CheckOnly : ScheduleMode.CheckAndDownload,
        SkipWhenBusy = source.JoinMode == "skip",
        Priority = source.JoinMode == "priority" ? SchedulePriority.High : SchedulePriority.Normal,
        Exclusive = source.ExclusiveFlag == true,
        QuitWhenFinished = source.ShutdownFlag == true,
        ReadWholeList = source.IgnoreLimitsFlag == true,
        LimitMinutes = source.AutostopTimeFlag == true ? Minutes(source.AutostopTimeValue, source.AutostopTimeUnit) : null,
        LimitVideos = source.AutostopVideosFlag == true ? Positive(source.AutostopVideosValue) : null,
        LimitMegabytes = source.AutostopSizeFlag == true ? Megabytes(source.AutostopSizeValue, source.AutostopSizeUnit) : null,
        MaxDownloadsAtOnce = source.WorkersFlag == true ? Positive(source.Workers) : null,
        SpeedLimitKbps = source.BandwidthFlag == true ? Positive(source.Bandwidth) : null,
        CreatedAt = DateTime.UtcNow
    };

    private static List<(TimeSpan Time, ScheduleWeekdays Days)> Timetable(TartubeSchedule source) =>
        (source.Timetable ?? [])
            .Where(entry => entry is { Count: 2 })
            .Select(entry => (Days: DaysOf(entry[0]),
                Parsed: TimeSpan.TryParseExact(entry[1], ["hh\\:mm", "h\\:mm"], CultureInfo.InvariantCulture, out var time), Time: time))
            .Where(e => e.Parsed && e.Days != ScheduleWeekdays.None)
            .GroupBy(e => e.Time).OrderBy(g => g.Key)
            .Select(g => (g.Key, g.Aggregate(ScheduleWeekdays.None, (days, e) => days | e.Days)))
            .ToList();

    private static ScheduleWeekdays DaysOf(string? day)
    {
        const ScheduleWeekdays Weekend = ScheduleWeekdays.Saturday | ScheduleWeekdays.Sunday;
        return day switch
        {
            "every_day" => (ScheduleWeekdays)127,
            "weekdays" => (ScheduleWeekdays)127 & ~Weekend,
            "weekends" => Weekend,
            "monday" => ScheduleWeekdays.Monday,
            "tuesday" => ScheduleWeekdays.Tuesday,
            "wednesday" => ScheduleWeekdays.Wednesday,
            "thursday" => ScheduleWeekdays.Thursday,
            "friday" => ScheduleWeekdays.Friday,
            "saturday" => ScheduleWeekdays.Saturday,
            "sunday" => ScheduleWeekdays.Sunday,
            _ => ScheduleWeekdays.None
        };
    }

    private static int? Minutes(double? value, string? unit)
    {
        double? each = unit switch { "seconds" => 1 / 60d, "minutes" => 1, "hours" => 60, "days" => 1440, "weeks" => 7 * 1440, "years" => 365 * 1440, _ => null };
        return value > 0 && each != null ? (int)Math.Clamp(Math.Ceiling(value.Value * each.Value), 1, MaxIntervalMinutes) : null;
    }

    private static int? Megabytes(double? value, string? unit)
    {
        var power = Array.IndexOf(["B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB", "ZiB", "YiB"], unit);
        return value > 0 && power >= 0 ? (int)Math.Clamp(Math.Ceiling(value.Value * Math.Pow(1024, power - 2)), 1, 10_000_000) : null;
    }

    private static int? Positive(double? value) => value >= 1 ? (int)Math.Min(value.Value, 10_000_000) : null;

    private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;
}
