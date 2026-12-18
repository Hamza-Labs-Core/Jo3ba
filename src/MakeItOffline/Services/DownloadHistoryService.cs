using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>How long each bar of the download history covers.</summary>
public enum HistoryPeriod
{
    Day,
    Week,
    Month
}

/// <summary>Downloads in one stretch of time: from SQL, in UTC, a quarter of an hour long.</summary>
public readonly record struct HistorySlot(DateTime StartUtc, int Videos, long Bytes);

/// <summary>One bar of the download history: the videos downloaded in a day, week or month, and their size.</summary>
public sealed record HistoryBucket(DateTime Start, HistoryPeriod Period, int Videos, long Bytes)
{
    /// <summary>The bar's label under the chart, in the interface's culture.</summary>
    public string Label => Period switch
    {
        HistoryPeriod.Month => Start.ToString("MMM yyyy", CultureInfo.CurrentCulture),
        _ => Start.ToString("MMM d", CultureInfo.CurrentCulture)
    };

    /// <summary>What the bar's tooltip says.</summary>
    public string Text => Loc.F(Period switch
    {
        HistoryPeriod.Week => "DownloadHistory.WeekOf",
        HistoryPeriod.Month => "DownloadHistory.MonthOf",
        _ => "DownloadHistory.DayOf"
    }, Period == HistoryPeriod.Month ? Start.ToString("MMMM yyyy", CultureInfo.CurrentCulture) : Start.ToString("D", CultureInfo.CurrentCulture),
        Videos.ToString("N0", CultureInfo.CurrentCulture), DiskSpace.Format(Bytes));
}

/// <summary>
/// Puts downloads into days, weeks or months of the person's own time zone. SQL adds up the downloads per quarter
/// hour in UTC (every time zone's offset is a whole number of quarter hours), so the days are cut at local midnight,
/// also across a change of summer time.
/// </summary>
public static class DownloadHistoryBuckets
{
    /// <summary>How many bars each period shows: a month of days, half a year of weeks, two years of months.</summary>
    public static int BarCount(HistoryPeriod period) => period switch
    {
        HistoryPeriod.Week => 26,
        HistoryPeriod.Month => 24,
        _ => 30
    };

    /// <summary>The local start of the bar that holds <paramref name="local"/>.</summary>
    public static DateTime StartOf(DateTime local, HistoryPeriod period, DayOfWeek firstDay) => period switch
    {
        HistoryPeriod.Month => new DateTime(local.Year, local.Month, 1),
        HistoryPeriod.Week => local.Date.AddDays(-(((int)local.DayOfWeek - (int)firstDay + 7) % 7)),
        _ => local.Date
    };

    private static DateTime Step(DateTime start, HistoryPeriod period, int count) => period switch
    {
        HistoryPeriod.Month => start.AddMonths(count),
        HistoryPeriod.Week => start.AddDays(7 * count),
        _ => start.AddDays(count)
    };

    /// <summary>The local start of the oldest bar shown.</summary>
    public static DateTime FirstStart(DateTime nowUtc, HistoryPeriod period, TimeZoneInfo zone, DayOfWeek firstDay) =>
        Step(StartOf(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), zone), period, firstDay), period, -(BarCount(period) - 1));

    /// <summary>
    /// A UTC time before the oldest bar starts in any time zone (offsets run from -12 to +14 hours), for the SQL
    /// filter. Slots before the oldest bar are left out by <see cref="Build"/>.
    /// </summary>
    public static DateTime SinceUtc(DateTime nowUtc, HistoryPeriod period, TimeZoneInfo zone, DayOfWeek firstDay) =>
        DateTime.SpecifyKind(FirstStart(nowUtc, period, zone, firstDay).AddDays(-1), DateTimeKind.Utc);

    /// <summary>Every bar from the oldest to the one holding now, empty ones too, oldest first.</summary>
    public static IReadOnlyList<HistoryBucket> Build(IEnumerable<HistorySlot> slots, HistoryPeriod period, DateTime nowUtc,
        TimeZoneInfo zone, DayOfWeek firstDay)
    {
        var first = FirstStart(nowUtc, period, zone, firstDay);
        var count = BarCount(period);
        var videos = new int[count];
        var bytes = new long[count];
        var index = new Dictionary<DateTime, int>(count);
        for (var i = 0; i < count; i++)
            index[Step(first, period, i)] = i;

        foreach (var slot in slots)
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(slot.StartUtc, DateTimeKind.Utc), zone);
            if (index.TryGetValue(StartOf(local, period, firstDay), out var i))
            {
                videos[i] += slot.Videos;
                bytes[i] += slot.Bytes;
            }
        }

        return Enumerable.Range(0, count).Select(i => new HistoryBucket(Step(first, period, i), period, videos[i], bytes[i])).ToList();
    }
}

/// <summary>The download history of the whole library, of one channel, playlist or library folder.</summary>
public interface IDownloadHistoryService
{
    /// <param name="channelId">One channel's videos; null for the whole library.</param>
    Task<IReadOnlyList<HistoryBucket>> GetAsync(int? channelId, HistoryPeriod period, CancellationToken cancellationToken = default);

    /// <summary>The download history of the videos in <paramref name="scope"/>: a playlist's or a library folder's.</summary>
    Task<IReadOnlyList<HistoryBucket>> GetForScopeAsync(VideoScope scope, HistoryPeriod period, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This download history reads channels only");
}

/// <summary>
/// Reads the download history from the time each video was downloaded (<c>Videos.DownloadedAt</c>, in UTC). The
/// database adds up the videos and their sizes per quarter hour, using the index on the channel and the download time;
/// only those sums are read, never the videos.
/// </summary>
public sealed class DownloadHistoryService : IDownloadHistoryService
{
    // DownloadedAt is stored as text, "yyyy-MM-dd HH:mm:ss.fffffff": the hour, then the minute cut to its quarter
    private const string SlotsSql = """
        SELECT substr(v."DownloadedAt", 1, 13) AS "Hour",
               CAST(substr(v."DownloadedAt", 15, 2) AS INTEGER) / 15 AS "Quarter",
               COUNT(*) AS "Videos",
               COALESCE(SUM(v."FileSizeBytes"), 0) AS "Bytes"
        FROM "Videos" AS v
        WHERE v."DownloadedAt" IS NOT NULL AND v."DownloadedAt" >= @since
        """;

    private const string GroupSql = """

        GROUP BY "Hour", "Quarter"
        """;

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly Func<DateTime> _utcNow;
    private readonly TimeZoneInfo? _zone;
    private readonly ILoggerService _logger;

    public DownloadHistoryService(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
        : this(contextFactory, null, null)
    {
    }

    internal DownloadHistoryService(IDbContextFactory<MakeItOfflineDbContext> contextFactory, Func<DateTime>? utcNow, TimeZoneInfo? zone)
    {
        _contextFactory = contextFactory;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _zone = zone;
        _logger = LoggerService.ForContext<DownloadHistoryService>();
    }

    private sealed class SlotRow
    {
        public string? Hour { get; set; }
        public int Quarter { get; set; }
        public int Videos { get; set; }
        public long Bytes { get; set; }
    }

    public Task<IReadOnlyList<HistoryBucket>> GetAsync(int? channelId, HistoryPeriod period, CancellationToken cancellationToken = default) =>
        GetForScopeAsync(channelId is int id ? VideoScope.Channel(id) : VideoScope.All, period, cancellationToken);

    public async Task<IReadOnlyList<HistoryBucket>> GetForScopeAsync(VideoScope scope, HistoryPeriod period, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var zone = _zone ?? TimeZoneInfo.Local;
        var firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var now = _utcNow();
        var since = DownloadHistoryBuckets.SinceUtc(now, period, zone, firstDay);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var sql = SlotsSql + "\n  AND " + scope.WhereSql;
        var rows = await context.Database.SqlQueryRaw<SlotRow>(sql + GroupSql, new SqliteParameter("@since", since)).ToListAsync(cancellationToken);
        var slots = rows.Select(ToSlot).OfType<HistorySlot>().ToList();
        var buckets = DownloadHistoryBuckets.Build(slots, period, now, zone, firstDay);
        _logger.LogInformation("Download history read: Scope={Scope}, Period={Period}, Slots={Slots}, Videos={Videos} in {Duration}ms",
            scope.Label, period, rows.Count, buckets.Sum(b => b.Videos), stopwatch.ElapsedMilliseconds);
        return buckets;
    }

    private HistorySlot? ToSlot(SlotRow row)
    {
        if (row.Hour is not { Length: 13 } hour ||
            !DateTime.TryParseExact(hour.Replace('T', ' '), "yyyy-MM-dd HH", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start))
        {
            _logger.LogWarning("Download history: a download time that is not a date was left out: {Hour}", row.Hour ?? "(none)");
            return null;
        }

        return new HistorySlot(DateTime.SpecifyKind(start, DateTimeKind.Utc).AddMinutes(15 * Math.Clamp(row.Quarter, 0, 3)), row.Videos, row.Bytes);
    }
}
