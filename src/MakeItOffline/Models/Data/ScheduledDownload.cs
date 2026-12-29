using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// Schedule type for recurring downloads
/// </summary>
public enum ScheduleType
{
    /// <summary>
    /// One-time download at a specific date/time
    /// </summary>
    Once,

    /// <summary>
    /// Daily recurring download
    /// </summary>
    Daily,

    /// <summary>
    /// Weekly recurring download
    /// </summary>
    Weekly,

    /// <summary>
    /// Monthly recurring download
    /// </summary>
    Monthly,

    /// <summary>
    /// Custom schedule using cron expression
    /// </summary>
    Custom,

    /// <summary>
    /// Once each time the app starts
    /// </summary>
    AtStartup,

    /// <summary>
    /// Every <see cref="ScheduledDownload.IntervalMinutes"/> minutes (shown as minutes, hours or days)
    /// </summary>
    Interval
}

/// <summary>What a schedule checks.</summary>
public enum ScheduleTargetKind
{
    /// <summary>The channels, playlists and library folders in <see cref="ScheduledDownload.Targets"/>.</summary>
    Chosen,

    /// <summary>Every subscribed channel and playlist, as they are when it runs.</summary>
    All,

    /// <summary>Downloads <see cref="ScheduledDownload.Url"/>.</summary>
    Url
}

/// <summary>What a schedule does with the videos its checks find.</summary>
public enum ScheduleMode
{
    /// <summary>Queues them, all videos of a run as one batch.</summary>
    CheckAndDownload,

    /// <summary>Leaves them on each check's operation for its Download All button.</summary>
    CheckOnly,

    /// <summary>Runs <see cref="ScheduledDownload.CustomDownloadId"/> on them (Tartube's "custom_real" schedules).</summary>
    CustomDownload
}

/// <summary>The days a weekly schedule runs on. None means the day of its date.</summary>
[Flags]
public enum ScheduleWeekdays
{
    None = 0,
    Sunday = 1,
    Monday = 2,
    Tuesday = 4,
    Wednesday = 8,
    Thursday = 16,
    Friday = 32,
    Saturday = 64
}

/// <summary>
/// Which schedule goes first when several want the queue at once: their downloads are queued at this priority, and
/// due schedules run from the highest one down (Tartube's "priority" join mode).
/// </summary>
public enum SchedulePriority
{
    Normal = 0,
    High = 1,
    Low = 2
}

/// <summary>One channel, playlist or library folder a schedule checks.</summary>
public class ScheduledDownloadTarget
{
    public int Id { get; set; }

    public int ScheduledDownloadId { get; set; }

    /// <summary>The channel checked; null for a playlist.</summary>
    public int? ChannelId { get; set; }

    public Channel? Channel { get; set; }

    /// <summary>The playlist checked; null for a channel.</summary>
    public int? PlaylistId { get; set; }

    public Playlist? Playlist { get; set; }

    /// <summary>
    /// The library folder checked: every channel and playlist in it and in its subfolders, as they are when the
    /// schedule runs; null for a channel or playlist. Added by SchemaRepair; a removed folder is skipped.
    /// </summary>
    public int? FolderId { get; set; }

    /// <summary>The library folder's name, filled in when schedules are read; null when it was removed. Not stored.</summary>
    public string? FolderName { get; set; }

    /// <summary>The channel's, playlist's or library folder's name, or why there is none.</summary>
    public string Name => Channel?.Name ?? Playlist?.Name ?? (FolderId.HasValue
        ? FolderName ?? Loc.T("ScheduledDownload.ARemovedLibraryFolder")
        : ChannelId.HasValue ? Loc.T("ScheduledDownload.ARemovedChannel") : Loc.T("ScheduledDownload.ARemovedPlaylist"));
}

/// <summary>
/// Entity representing a scheduled download task
/// </summary>
public class ScheduledDownload : ShownItem
{
    /// <summary>
    /// Primary key
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// User-friendly name for this scheduled download
    /// </summary>
    public required string Name { get; set; }

    /// <summary>
    /// URL to download (e.g., video URL, channel URL)
    /// Can be null if ChannelId is specified
    /// </summary>
    public string? Url { get; set; }

    /// <summary>
    /// Associated channel ID for channel-based schedules
    /// Can be null if URL is specified directly
    /// </summary>
    public int? ChannelId { get; set; }

    /// <summary>
    /// Navigation property for channel relationship
    /// </summary>
    public Channel? Channel { get; set; }

    /// <summary>
    /// Type of schedule (Once, Daily, Weekly, Monthly, Custom, AtStartup, Interval)
    /// </summary>
    public ScheduleType ScheduleType { get; set; }

    /// <summary>What it checks: chosen channels, playlists and library folders, all of them, or a URL.</summary>
    public ScheduleTargetKind TargetKind { get; set; }

    /// <summary>The channels and playlists it checks when <see cref="TargetKind"/> is Chosen.</summary>
    public List<ScheduledDownloadTarget> Targets { get; set; } = new();

    /// <summary>Check and download, check only, or a custom download.</summary>
    public ScheduleMode Mode { get; set; }

    /// <summary>
    /// For <see cref="ScheduleMode.CustomDownload"/>: the id of the custom download of Settings → Downloads it runs. When
    /// that one was removed, the schedule checks and downloads as usual, as in Tartube. Added by SchemaRepair.
    /// </summary>
    public string? CustomDownloadId { get; set; }

    /// <summary>The custom download's name now, filled in for the list; null when it was removed. Not stored.</summary>
    public string? CustomDownloadName { get; set; }

    /// <summary>For <see cref="ScheduleType.Interval"/>: minutes between runs.</summary>
    public int IntervalMinutes { get; set; }

    /// <summary>For <see cref="ScheduleType.AtStartup"/>: minutes after the app starts before it runs; 0 runs at once.</summary>
    public int StartDelayMinutes { get; set; }

    /// <summary>For <see cref="ScheduleType.Weekly"/>: the days it runs on; None is the day of its date.</summary>
    public ScheduleWeekdays Weekdays { get; set; }

    /// <summary>Stop each run after this many videos; null uses Settings, 0 is no limit.</summary>
    public int? LimitVideos { get; set; }

    /// <summary>Stop each run after this many MB; null uses Settings, 0 is no limit.</summary>
    public int? LimitMegabytes { get; set; }

    /// <summary>Stop each run this many minutes after it started; null uses Settings, 0 is no limit.</summary>
    public int? LimitMinutes { get; set; }

    /// <summary>
    /// The speed limit of the downloads it queues, in KB/s (yt-dlp --limit-rate), instead of the one in Settings →
    /// Network; null follows Settings. Added by SchemaRepair.
    /// </summary>
    public int? SpeedLimitKbps { get; set; }

    /// <summary>
    /// At most this many of its downloads run at once (still within the queue's own number); null follows the
    /// queue. Added by SchemaRepair.
    /// </summary>
    public int? MaxDownloadsAtOnce { get; set; }

    /// <summary>The priority of its downloads, and of its runs when several schedules are due at once.</summary>
    public SchedulePriority Priority { get; set; }

    /// <summary>
    /// When it is due while downloads are still running or waiting in the queue (another schedule's, say), it waits
    /// for its next time instead of adding to them (Tartube's "skip" join mode).
    /// </summary>
    public bool SkipWhenBusy { get; set; }

    /// <summary>
    /// When several schedules are due in the same minute, only one exclusive schedule runs: the one with the highest
    /// priority, then the earliest. The other exclusive ones wait for their next time (Tartube's exclusive flag).
    /// </summary>
    public bool Exclusive { get; set; }

    /// <summary>
    /// Its checks read each list to the end, whatever Settings says about stopping after known videos (Tartube's
    /// ignore_limits_flag). Added by SchemaRepair.
    /// </summary>
    public bool ReadWholeList { get; set; }

    /// <summary>
    /// Quit Jo3ba once a run has finished: its checks are done and the downloads have finished (Tartube's
    /// "shut down Tartube" of a scheduled download). Quits the app only, never the computer.
    /// </summary>
    public bool QuitWhenFinished { get; set; }

    /// <summary>
    /// Cron expression for custom schedules
    /// Example: "0 2 * * *" for daily at 2 AM
    /// Only used when ScheduleType is Custom
    /// </summary>
    public string? CronExpression { get; set; }

    /// <summary>
    /// Next scheduled run time (UTC)
    /// </summary>
    public DateTime NextRunTime { get; set; }

    /// <summary>
    /// Last time this schedule executed (UTC)
    /// Null if never executed
    /// </summary>
    public DateTime? LastRunTime { get; set; }

    /// <summary>
    /// What its last run did, e.g. "Queued 3 of 3 videos" or "Channel no longer exists". Null if it never ran.
    /// </summary>
    public string? LastResult { get; set; }

    /// <summary>
    /// Whether this scheduled download is enabled
    /// Disabled schedules will not execute
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Download profile to use for quality settings
    /// Null means use default profile
    /// </summary>
    public int? DownloadProfileId { get; set; }

    /// <summary>
    /// Navigation property for download profile relationship
    /// </summary>
    public DownloadProfile? DownloadProfile { get; set; }

    /// <summary>
    /// When this scheduled download was created (UTC)
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// When this scheduled download was last updated (UTC)
    /// </summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>
    /// Check if this schedule is due to run now
    /// </summary>
    public bool IsDue()
    {
        return IsEnabled && ScheduleType != ScheduleType.AtStartup && DateTime.UtcNow >= NextRunTime;
    }

    /// <summary>The next run of an At-startup schedule: never by the clock.</summary>
    public static readonly DateTime NotByTheClock = new(9999, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// What it checks when it runs, as (channel, playlist) ids: its targets, or the channel of a schedule made before
    /// schedules had several targets. Empty for a URL schedule or "all".
    /// </summary>
    public IReadOnlyList<(int? ChannelId, int? PlaylistId)> ChosenTargets =>
        Targets.Count > 0
            ? Targets.Where(t => t.FolderId == null).Select(t => (t.ChannelId, t.PlaylistId)).ToList()
            : ChannelId is int channelId ? [(channelId, null)] : [];

    /// <summary>The library folders it checks: every channel and playlist in each, and in its subfolders.</summary>
    public IReadOnlyList<int> ChosenFolders => Targets.Where(t => t.FolderId != null).Select(t => t.FolderId!.Value).ToList();

    /// <summary>What it checks: the URL, all subscriptions, or the chosen ones.</summary>
    public ScheduleTargetKind EffectiveTargetKind => !string.IsNullOrWhiteSpace(Url) ? ScheduleTargetKind.Url
        : TargetKind == ScheduleTargetKind.All ? ScheduleTargetKind.All
        : ScheduleTargetKind.Chosen;

    /// <summary>"Every 6 hours", "Every 90 minutes", "Every 2 days".</summary>
    public static string DescribeInterval(int minutes) => minutes switch
    {
        <= 0 => Loc.T("ScheduledDownload.EveryUnknownMinutes"),
        _ when minutes % 1440 == 0 => minutes == 1440
            ? Loc.T("ScheduledDownload.EveryDay")
            : Loc.F("ScheduledDownload.EveryNDays", minutes / 1440),
        _ when minutes % 60 == 0 => minutes == 60
            ? Loc.T("ScheduledDownload.EveryHour")
            : Loc.F("ScheduledDownload.EveryNHours", minutes / 60),
        _ => Loc.F("ScheduledDownload.EveryNMinutes", minutes)
    };

    /// <summary>"When the app starts", or "10 minutes after the app starts".</summary>
    public static string DescribeStartup(int delayMinutes) => delayMinutes <= 0
        ? Loc.T("ScheduledDownload.WhenTheAppStarts")
        : delayMinutes == 1
            ? Loc.T("ScheduledDownload.OneMinuteAfterTheAppStarts")
            : Loc.F("ScheduledDownload.NMinutesAfterTheAppStarts", delayMinutes);

    /// <summary>"Mon, Wed, Fri".</summary>
    public static string DescribeWeekdays(ScheduleWeekdays days)
    {
        var names = Loc.Culture.DateTimeFormat.AbbreviatedDayNames;
        var order = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
        return string.Join(", ", order.Where(d => days.HasFlag(ToFlag(d))).Select(d => names[(int)d]));
    }

    /// <summary>The flag of one day.</summary>
    public static ScheduleWeekdays ToFlag(DayOfWeek day) => (ScheduleWeekdays)(1 << (int)day);

    /// <summary>
    /// Get a user-friendly description of the schedule, in local time
    /// </summary>
    public string GetScheduleDescription()
    {
        var next = LocalNextRunTime;
        var when = ScheduleType switch
        {
            ScheduleType.Once => Loc.F("ScheduledDownload.OnceOn", next.ToString("g", Loc.Culture)),
            ScheduleType.Daily => Loc.F("ScheduledDownload.DailyAt", next.ToString("t", Loc.Culture)),
            ScheduleType.Weekly when Weekdays != ScheduleWeekdays.None =>
                Loc.F("ScheduledDownload.WeeklyOnAt", DescribeWeekdays(Weekdays), next.ToString("t", Loc.Culture)),
            ScheduleType.Weekly => Loc.F("ScheduledDownload.WeeklyOnAt", next.ToString("dddd", Loc.Culture), next.ToString("t", Loc.Culture)),
            ScheduleType.Monthly => Loc.F("ScheduledDownload.MonthlyOnDayAt", next.Day, next.ToString("t", Loc.Culture)),
            ScheduleType.Custom => Loc.F("ScheduledDownload.CustomCron", CronExpression ?? Loc.T("ScheduledDownload.NotSet")),
            ScheduleType.AtStartup => DescribeStartup(StartDelayMinutes),
            ScheduleType.Interval => DescribeInterval(IntervalMinutes),
            _ => Loc.T("ScheduledDownload.UnknownSchedule")
        };
        return EffectiveTargetKind == ScheduleTargetKind.Url ? when
            : $"{when} · {DescribeMode()}";
    }

    private string DescribeMode() => Mode switch
    {
        ScheduleMode.CheckOnly => Loc.T("ScheduledDownload.CheckOnly"),
        ScheduleMode.CustomDownload => CustomDownloadName is { } name
            ? Loc.F("ScheduledDownload.CustomDownloadNamed", name)
            : Loc.T("ScheduledDownload.CustomDownloadRemoved"),
        _ => Loc.T("ScheduledDownload.CheckAndDownload")
    };

    /// <summary>The next run in local time.</summary>
    public DateTime LocalNextRunTime => DateTime.SpecifyKind(NextRunTime, DateTimeKind.Utc).ToLocalTime();

    /// <summary>When it runs, for the list of schedules.</summary>
    public string Description => GetScheduleDescription();

    /// <summary>What it checks or downloads: the URL, all subscriptions, or the names of its channels and playlists.</summary>
    public string Target => EffectiveTargetKind switch
    {
        ScheduleTargetKind.Url => Url!,
        ScheduleTargetKind.All => Loc.T("ScheduledDownload.AllChannelsAndPlaylists"),
        _ when Targets.Count > 0 => Targets.Count <= 3
            ? string.Join(", ", Targets.Select(t => t.Name))
            : Loc.F("ScheduledDownload.AndNMore", Loc.Join(", ", Targets.Take(2).Select(t => t.Name)), Targets.Count - 2),
        _ => Channel?.Name ?? (ChannelId.HasValue ? Loc.T("ScheduledDownload.ARemovedChannel") : Loc.T("ScheduledDownload.Nothing"))
    };

    /// <summary>The next run for the list, e.g. "Next: 01/12/2026 02:00", or "Off" when switched off.</summary>
    public string NextRunDisplay => !IsEnabled ? Loc.T("Common.Off")
        : ScheduleType == ScheduleType.AtStartup
            ? StartDelayMinutes <= 0
                ? Loc.T("ScheduledDownload.NextAtStartup")
                : Loc.F("ScheduledDownload.Next", DescribeStartup(StartDelayMinutes))
        : Loc.F("ScheduledDownload.Next", LocalNextRunTime.ToString("g", Loc.Culture));

    /// <summary>The last run for the list, e.g. "Last: 30/11/2026 02:00", or "Never run".</summary>
    public string LastRunDisplay => LastRunTime is { } last
        ? Loc.F("ScheduledDownload.Last", DateTime.SpecifyKind(last, DateTimeKind.Utc).ToLocalTime().ToString("g", Loc.Culture))
        : Loc.T("ScheduledDownload.NeverRun");

    /// <summary>
    /// Validate that the schedule has required fields based on type
    /// </summary>
    public bool IsValid()
    {
        // Must have a URL, all subscriptions, or something chosen
        if (EffectiveTargetKind == ScheduleTargetKind.Chosen && ChosenTargets.Count == 0 && ChosenFolders.Count == 0)
            return false;

        // Custom schedules must have cron expression
        if (ScheduleType == ScheduleType.Custom && string.IsNullOrWhiteSpace(CronExpression))
            return false;

        if (ScheduleType == ScheduleType.Interval && IntervalMinutes <= 0)
            return false;

        // An At-startup schedule has no time
        if (ScheduleType == ScheduleType.AtStartup)
            return true;

        // NextRunTime must be in the future for new schedules
        if (LastRunTime == null && NextRunTime <= DateTime.UtcNow)
            return false;

        return true;
    }
}
