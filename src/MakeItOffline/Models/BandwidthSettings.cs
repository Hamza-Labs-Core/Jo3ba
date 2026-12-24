using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace MakeItOffline.Avalonia.Models;

/// <summary>The days the timed limits apply on, like Tartube's alt_day_string.</summary>
public enum TimedLimitDays
{
    EveryDay = 0,
    Weekdays = 1,
    Weekends = 2,
    Monday = 3,
    Tuesday = 4,
    Wednesday = 5,
    Thursday = 6,
    Friday = 7,
    Saturday = 8,
    Sunday = 9
}

/// <summary>
/// The speed limit of downloads, and other limits for set hours (Tartube's alternative limits: alt_bandwidth,
/// alt_num_worker, alt_start_time, alt_stop_time and alt_day_string).
/// <list type="bullet">
/// <item>Usually downloads are limited to <see cref="LimitKbps"/> when <see cref="LimitEnabled"/> is on, and run
/// as many at once as Settings → Downloads says.</item>
/// <item>With <see cref="TimedLimitsEnabled"/>, from <see cref="ScheduleStart"/> to <see cref="ScheduleEnd"/> on
/// <see cref="ScheduleDays"/> other limits apply: <see cref="TimedLimitKbps"/> when <see cref="TimedLimitSpeed"/> is
/// on (else no speed limit), and <see cref="TimedMaxConcurrentDownloads"/> downloads at once when it is set.</item>
/// </list>
/// A period whose end comes before its start runs past midnight and belongs to the day it starts on. The same start
/// and end is the whole day. The speed limit is read when a download starts; the number of downloads at once each
/// time the queue starts the next download.
/// </summary>
public partial class BandwidthSettings : ObservableObject
{
    /// <summary>Lowest and highest speed limit, in KB/s, as Settings offers them.</summary>
    public const int MinKbps = 64;
    public const int MaxKbps = 102400;

    /// <summary>The most downloads at once Settings → Downloads, the queue and the timed limits allow, as in Tartube.</summary>
    public const int MaxDownloadsAtOnce = 32;

    /// <summary>
    /// Enable bandwidth limiting
    /// </summary>
    [ObservableProperty]
    private bool _limitEnabled;

    /// <summary>
    /// Bandwidth limit in kilobytes per second (KB/s)
    /// Default: 1024 KB/s (1 MB/s)
    /// </summary>
    [ObservableProperty]
    private int _limitKbps = 1024;

    /// <summary>
    /// Every speed limit (the usual one, the timed one and a schedule's) is for all downloads together: as in
    /// Tartube, each download gets an equal share of it (<see cref="ShareKbps"/>). Off, it is for each download.
    /// </summary>
    [ObservableProperty]
    private bool _limitIsForAllDownloads;

    /// <summary>
    /// The old "limit only between certain hours" switch: the speed limit applied inside the hours and none outside.
    /// Read from older settings and settings files only, and moved to the timed limits by
    /// <see cref="UpgradeLegacySchedule"/>, which turns it off.
    /// </summary>
    [ObservableProperty]
    private bool _scheduleEnabled;

    /// <summary>Other limits apply during the set hours and days.</summary>
    [ObservableProperty]
    private bool _timedLimitsEnabled;

    /// <summary>When the timed limits start.</summary>
    [ObservableProperty]
    private TimeSpan _scheduleStart = TimeSpan.Zero;

    /// <summary>When the timed limits end.</summary>
    [ObservableProperty]
    private TimeSpan _scheduleEnd = TimeSpan.Zero;

    /// <summary>The days the timed limits start on.</summary>
    [ObservableProperty]
    private TimedLimitDays _scheduleDays = TimedLimitDays.EveryDay;

    /// <summary>During the timed limits, limit the speed to <see cref="TimedLimitKbps"/>; off is no speed limit.</summary>
    [ObservableProperty]
    private bool _timedLimitSpeed = true;

    /// <summary>The speed limit during the timed limits, in KB/s.</summary>
    [ObservableProperty]
    private int _timedLimitKbps = 512;

    /// <summary>How many downloads run at once during the timed limits; empty keeps the usual number.</summary>
    [ObservableProperty]
    private int? _timedMaxConcurrentDownloads;

    /// <summary>
    /// Moves the old "limit only between certain hours" choice to the timed limits: the same hours with the speed
    /// limit, and no usual limit, as before. Returns whether anything changed.
    /// </summary>
    public bool UpgradeLegacySchedule()
    {
        if (!ScheduleEnabled)
            return false;

        if (LimitEnabled)
        {
            TimedLimitsEnabled = true;
            TimedLimitSpeed = true;
            TimedLimitKbps = LimitKbps;
            ScheduleDays = TimedLimitDays.EveryDay;
            LimitEnabled = false;
        }

        ScheduleEnabled = false;
        return true;
    }

    /// <summary>Whether the timed limits apply at <paramref name="time"/> (local time).</summary>
    public bool IsInTimedPeriod(DateTime time)
    {
        if (!TimedLimitsEnabled)
            return false;

        var timeOfDay = time.TimeOfDay;
        if (ScheduleStart == ScheduleEnd)
            return IsChosenDay(time.DayOfWeek);
        if (ScheduleStart < ScheduleEnd)
            return timeOfDay >= ScheduleStart && timeOfDay < ScheduleEnd && IsChosenDay(time.DayOfWeek);

        // Past midnight: the hours after midnight belong to the day the period started on
        if (timeOfDay >= ScheduleStart)
            return IsChosenDay(time.DayOfWeek);
        return timeOfDay < ScheduleEnd && IsChosenDay(time.AddDays(-1).DayOfWeek);
    }

    /// <summary>Whether the timed limits may start on <paramref name="day"/>.</summary>
    public bool IsChosenDay(DayOfWeek day) => ScheduleDays switch
    {
        TimedLimitDays.EveryDay => true,
        TimedLimitDays.Weekdays => day is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
        TimedLimitDays.Weekends => day is DayOfWeek.Saturday or DayOfWeek.Sunday,
        TimedLimitDays.Monday => day == DayOfWeek.Monday,
        TimedLimitDays.Tuesday => day == DayOfWeek.Tuesday,
        TimedLimitDays.Wednesday => day == DayOfWeek.Wednesday,
        TimedLimitDays.Thursday => day == DayOfWeek.Thursday,
        TimedLimitDays.Friday => day == DayOfWeek.Friday,
        TimedLimitDays.Saturday => day == DayOfWeek.Saturday,
        TimedLimitDays.Sunday => day == DayOfWeek.Sunday,
        _ => true
    };

    /// <summary>The speed limit at <paramref name="time"/> in KB/s, or null for none.</summary>
    public int? SpeedLimitKbpsAt(DateTime time)
    {
        if (IsInTimedPeriod(time))
            return TimedLimitSpeed ? Math.Max(1, TimedLimitKbps) : null;
        return LimitEnabled ? Math.Max(1, LimitKbps) : null;
    }

    /// <summary>
    /// How many downloads run at once at <paramref name="time"/>: the timed number during the timed limits when it
    /// is set, else <paramref name="usual"/>.
    /// </summary>
    public int MaxDownloadsAt(int usual, DateTime time) =>
        TimedMaxConcurrentDownloads is int timed && timed > 0 && IsInTimedPeriod(time)
            ? Math.Min(timed, MaxDownloadsAtOnce)
            : usual;

    /// <summary>
    /// What one download may use of a limit of <paramref name="kbps"/>: all of it, or its share when the limit is for
    /// all downloads together and <paramref name="downloadsAtOnce"/> of them may run at once.
    /// </summary>
    public int ShareKbps(int kbps, int downloadsAtOnce) =>
        LimitIsForAllDownloads ? Math.Max(1, kbps / Math.Max(1, downloadsAtOnce)) : kbps;

    /// <summary>
    /// Build yt-dlp bandwidth limiting options
    /// </summary>
    /// <param name="currentTime">Current time for schedule checking (defaults to DateTime.Now)</param>
    /// <param name="usualDownloadsAtOnce">How many downloads run at once outside the timed limits</param>
    /// <returns>yt-dlp command line options for bandwidth limiting</returns>
    public List<string> ToYtDlpOptions(DateTime? currentTime = null, int usualDownloadsAtOnce = 1)
    {
        var options = new List<string>();
        var time = currentTime ?? DateTime.Now;
        if (SpeedLimitKbpsAt(time) is int kbps)
        {
            // Format: number followed by K for KB/s
            options.Add("--limit-rate");
            options.Add($"{ShareKbps(kbps, MaxDownloadsAt(usualDownloadsAtOnce, time))}K");
        }

        return options;
    }

    /// <summary>
    /// Get a user-friendly description of bandwidth settings, for the log
    /// </summary>
    public string GetDescription()
    {
        var usual = LimitEnabled ? $"Limited to {FormatSpeed(LimitKbps)}" : "Bandwidth limiting disabled";
        if (!TimedLimitsEnabled)
            return usual;

        var startTime = ScheduleStart.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        var endTime = ScheduleEnd.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        var speed = TimedLimitSpeed ? FormatSpeed(TimedLimitKbps) : "no speed limit";
        var downloads = TimedMaxConcurrentDownloads is int count && count > 0 ? $", {count} at once" : string.Empty;
        return $"{usual}; {startTime} to {endTime} ({ScheduleDays}): {speed}{downloads}";
    }

    /// <summary>
    /// Format bandwidth speed for display
    /// </summary>
    /// <param name="kbps">Speed in KB/s</param>
    /// <returns>Formatted string (e.g., "1.0 MB/s" or "512.0 KB/s")</returns>
    private static string FormatSpeed(int kbps)
    {
        if (kbps >= 1024)
        {
            var mbps = kbps / 1024.0;
            return string.Format(CultureInfo.InvariantCulture, "{0:F1} MB/s", mbps);
        }

        return string.Format(CultureInfo.InvariantCulture, "{0:F1} KB/s", kbps);
    }

    /// <summary>
    /// Clone these settings
    /// </summary>
    public BandwidthSettings Clone()
    {
        return new BandwidthSettings
        {
            LimitEnabled = LimitEnabled,
            LimitKbps = LimitKbps,
            LimitIsForAllDownloads = LimitIsForAllDownloads,
            ScheduleEnabled = ScheduleEnabled,
            TimedLimitsEnabled = TimedLimitsEnabled,
            ScheduleStart = ScheduleStart,
            ScheduleEnd = ScheduleEnd,
            ScheduleDays = ScheduleDays,
            TimedLimitSpeed = TimedLimitSpeed,
            TimedLimitKbps = TimedLimitKbps,
            TimedMaxConcurrentDownloads = TimedMaxConcurrentDownloads
        };
    }
}
