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
    Month,
    Hour,
    Quarter
}

/// <summary>Downloads in one stretch of time: from SQL, in UTC, a quarter of an hour long.</summary>
public readonly record struct HistorySlot(DateTime StartUtc, int Videos, long Bytes);

/// <summary>
/// One bar of the history: the videos downloaded (or uploaded) in an hour, day, week, month or quarter, and their size; or, for the file
/// size and duration graphs, the videos in one range of sizes or lengths (<see cref="Category"/>).
/// </summary>
public sealed record HistoryBucket(DateTime Start, HistoryPeriod Period, int Videos, long Bytes, string? Category = null)
{
    /// <summary>The bar's label under the chart, in the interface's culture.</summary>
    public string Label => Category ?? Period switch
    {
        HistoryPeriod.Month => Start.ToString("MMM yyyy", CultureInfo.CurrentCulture),
        HistoryPeriod.Quarter => QuarterName,
        HistoryPeriod.Hour => Start.ToString("t", CultureInfo.CurrentCulture),
        _ => Start.ToString("MMM d", CultureInfo.CurrentCulture)
    };

    private string QuarterName => Loc.F("DownloadHistory.QuarterName", (Start.Month + 2) / 3, Start.Year);

    /// <summary>What the bar's tooltip says.</summary>
    public string Text => Category != null
        ? Loc.F("DownloadHistory.CategoryText", Category, Videos.ToString("N0", CultureInfo.CurrentCulture), DiskSpace.Format(Bytes))
        : Loc.F(Period switch
        {
            HistoryPeriod.Week => "DownloadHistory.WeekOf",
            HistoryPeriod.Month => "DownloadHistory.MonthOf",
            _ => "DownloadHistory.DayOf"
        }, Period switch
        {
            HistoryPeriod.Month => Start.ToString("MMMM yyyy", CultureInfo.CurrentCulture),
            HistoryPeriod.Quarter => QuarterName,
            HistoryPeriod.Hour => Start.ToString("f", CultureInfo.CurrentCulture),
            _ => Start.ToString("D", CultureInfo.CurrentCulture)
        },
            Videos.ToString("N0", CultureInfo.CurrentCulture), DiskSpace.Format(Bytes));
}

/// <summary>What a history graph shows, like Tartube's graph data types.</summary>
public enum HistoryGraph
{
    /// <summary>When the videos were downloaded.</summary>
    Downloads,

    /// <summary>When the videos were uploaded to the site.</summary>
    Uploads,

    /// <summary>How many videos have a file of each range of sizes.</summary>
    FileSize,

    /// <summary>How many videos last each range of lengths.</summary>
    Duration
}

/// <summary>Whose videos a history graph counts.</summary>
public enum HistoryScopeKind
{
    Library,
    Channel,
    Playlist,
    LibraryFolder
}

/// <summary>The whole library, a channel, a playlist, or a library folder with its subfolders and what is in them.</summary>
public sealed record HistoryScope(HistoryScopeKind Kind, int Id = 0)
{
    public static HistoryScope Library { get; } = new(HistoryScopeKind.Library);

    public static HistoryScope Channel(int id) => new(HistoryScopeKind.Channel, id);

    public static HistoryScope Playlist(int id) => new(HistoryScopeKind.Playlist, id);

    public static HistoryScope LibraryFolder(int id) => new(HistoryScopeKind.LibraryFolder, id);

    /// <summary>For the log.</summary>
    public override string ToString() => Kind == HistoryScopeKind.Library ? "all" : $"{Kind} {Id.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>
/// The ranges of the file size and duration graphs, the same as Tartube's: each holds the videos below its limit and at
/// or above the one before; the last holds the rest.
/// </summary>
public static class HistoryCategories
{
    /// <summary>The upper limits of the file size ranges, in bytes, as Tartube counts them (1 MB = 1,000,000 bytes).</summary>
    public static IReadOnlyList<long> SizeLimits { get; } =
        [10_000_000, 25_000_000, 50_000_000, 100_000_000, 250_000_000, 500_000_000, 1_000_000_000, 2_000_000_000, 5_000_000_000];

    /// <summary>The upper limits of the duration ranges, in seconds.</summary>
    public static IReadOnlyList<long> DurationLimits { get; } = [10, 60, 300, 600, 1200, 1800, 3600, 7200, 18000];

    public static IReadOnlyList<long> Limits(HistoryGraph graph) => graph == HistoryGraph.Duration ? DurationLimits : SizeLimits;

    /// <summary>The range a value falls in: 0 for below the first limit, the number of limits for the rest.</summary>
    public static int IndexOf(long value, IReadOnlyList<long> limits)
    {
        for (var i = 0; i < limits.Count; i++)
        {
            if (value < limits[i])
                return i;
        }

        return limits.Count;
    }

    /// <summary>The names of the ranges, such as "&lt; 10 MB" and "5 GB+".</summary>
    public static IReadOnlyList<string> Labels(HistoryGraph graph)
    {
        var limits = Limits(graph);
        var names = limits.Select(l => graph == HistoryGraph.Duration ? DurationName(l) : SizeName(l)).ToList();
        return names.Select(n => Loc.F("DownloadHistory.CategoryUnder", n)).Append(Loc.F("DownloadHistory.CategoryOver", names[^1])).ToList();
    }

    private static string SizeName(long bytes) => bytes >= 1_000_000_000
        ? (bytes / 1_000_000_000).ToString(CultureInfo.CurrentCulture) + " GB"
        : (bytes / 1_000_000).ToString(CultureInfo.CurrentCulture) + " MB";

    private static string DurationName(long seconds) => seconds switch
    {
        >= 3600 => (seconds / 3600).ToString(CultureInfo.CurrentCulture) + " h",
        >= 60 => (seconds / 60).ToString(CultureInfo.CurrentCulture) + " min",
        _ => seconds.ToString(CultureInfo.CurrentCulture) + " s"
    };

    /// <summary>One bar per range, empty ones too, smallest first.</summary>
    public static IReadOnlyList<HistoryBucket> Build(HistoryGraph graph, IEnumerable<(int Index, int Videos, long Bytes)> counts)
    {
        var labels = Labels(graph);
        var videos = new int[labels.Count];
        var bytes = new long[labels.Count];
        foreach (var (index, count, size) in counts)
        {
            var i = Math.Clamp(index, 0, labels.Count - 1);
            videos[i] += count;
            bytes[i] += size;
        }

        return labels.Select((label, i) => new HistoryBucket(default, HistoryPeriod.Day, videos[i], bytes[i], label)).ToList();
    }
}

/// <summary>
/// Puts downloads into hours, days, weeks, months or quarters of the person's own time zone. SQL adds up the downloads per quarter
/// hour in UTC (every time zone's offset is a whole number of quarter hours), so the days are cut at local midnight,
/// also across a change of summer time.
/// </summary>
public static class DownloadHistoryBuckets
{
    /// <summary>How many bars each period shows: a day of hours, a month of days, half a year of weeks, two years of months, ten years of quarters.</summary>
    public static int BarCount(HistoryPeriod period) => period switch
    {
        HistoryPeriod.Week => 26,
        HistoryPeriod.Month => 24,
        HistoryPeriod.Hour => 24,
        HistoryPeriod.Quarter => 40,
        _ => 30
    };

    /// <summary>The local start of the bar that holds <paramref name="local"/>.</summary>
    public static DateTime StartOf(DateTime local, HistoryPeriod period, DayOfWeek firstDay) => period switch
    {
        HistoryPeriod.Month => new DateTime(local.Year, local.Month, 1),
        HistoryPeriod.Quarter => new DateTime(local.Year, (local.Month - 1) / 3 * 3 + 1, 1),
        HistoryPeriod.Hour => local.Date.AddHours(local.Hour),
        HistoryPeriod.Week => local.Date.AddDays(-(((int)local.DayOfWeek - (int)firstDay + 7) % 7)),
        _ => local.Date
    };

    private static DateTime Step(DateTime start, HistoryPeriod period, int count) => period switch
    {
        HistoryPeriod.Month => start.AddMonths(count),
        HistoryPeriod.Quarter => start.AddMonths(3 * count),
        HistoryPeriod.Hour => start.AddHours(count),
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

/// <summary>The history graphs of the whole library, a channel, a playlist or a library folder.</summary>
public interface IDownloadHistoryService
{
    /// <summary>The bars of one graph: per hour, day, week, month or quarter for downloads and uploads, per range for size and duration.</summary>
    Task<IReadOnlyList<HistoryBucket>> GetAsync(HistoryScope scope, HistoryGraph graph, HistoryPeriod period, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads the history graphs. Downloads and uploads come from the time each video was downloaded
/// (<c>Videos.DownloadedAt</c>, in UTC) or uploaded (<c>Videos.UploadDate</c>, a day on the site's calendar); the
/// database adds up the videos and their sizes per quarter hour, using the indexes on those times. Size and duration
/// are counted per range in SQL too. Only those sums are read, never the videos.
/// </summary>
public sealed class DownloadHistoryService : IDownloadHistoryService
{
    // Times are stored as text, "yyyy-MM-dd HH:mm:ss.fffffff": the hour, then the minute cut to its quarter
    private const string SlotsSql = """
        SELECT substr(v."{0}", 1, 13) AS "Hour",
               CAST(substr(v."{0}", 15, 2) AS INTEGER) / 15 AS "Quarter",
               COUNT(*) AS "Videos",
               COALESCE(SUM(v."FileSizeBytes"), 0) AS "Bytes"
        FROM "Videos" AS v
        WHERE v."{0}" IS NOT NULL AND v."{0}" >= @since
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

    private sealed class CategoryRow
    {
        public int Category { get; set; }
        public int Videos { get; set; }
        public long Bytes { get; set; }
    }

    /// <summary>The downloads of the whole library (<paramref name="channelId"/> null) or of one channel.</summary>
    public Task<IReadOnlyList<HistoryBucket>> GetAsync(int? channelId, HistoryPeriod period, CancellationToken cancellationToken = default) =>
        GetAsync(channelId is { } id ? HistoryScope.Channel(id) : HistoryScope.Library, HistoryGraph.Downloads, period, cancellationToken);

    public async Task<IReadOnlyList<HistoryBucket>> GetAsync(HistoryScope scope, HistoryGraph graph, HistoryPeriod period,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var parameters = new List<object>();
        var where = await ScopeSqlAsync(context, scope, parameters, cancellationToken);

        IReadOnlyList<HistoryBucket> buckets;
        int rowCount;
        if (graph is HistoryGraph.FileSize or HistoryGraph.Duration)
        {
            var rows = await context.Database.SqlQueryRaw<CategoryRow>(CategorySql(graph) + where + "\n  GROUP BY \"Category\"", parameters.ToArray())
                .ToListAsync(cancellationToken);
            rowCount = rows.Count;
            buckets = HistoryCategories.Build(graph, rows.Select(r => (r.Category, r.Videos, r.Bytes)));
        }
        else
        {
            // An upload date is a day on the site's calendar, not a moment: it is not moved into the local time zone
            var uploads = graph == HistoryGraph.Uploads;
            var localZone = _zone ?? TimeZoneInfo.Local;
            var zone = uploads ? TimeZoneInfo.Utc : localZone;
            var now = _utcNow();
            if (uploads)
                now = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(now, DateTimeKind.Utc), localZone), DateTimeKind.Utc);
            var firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
            parameters.Add(new SqliteParameter("@since", DownloadHistoryBuckets.SinceUtc(now, period, zone, firstDay)));
            var column = uploads ? "UploadDate" : "DownloadedAt";
            var sql = string.Format(CultureInfo.InvariantCulture, SlotsSql, column) + where + GroupSql;
            var rows = await context.Database.SqlQueryRaw<SlotRow>(sql, parameters.ToArray()).ToListAsync(cancellationToken);
            rowCount = rows.Count;
            var slots = rows.Select(ToSlot).OfType<HistorySlot>().ToList();
            buckets = DownloadHistoryBuckets.Build(slots, period, now, zone, firstDay);
        }

        _logger.LogInformation("History read: Scope={Scope}, Graph={Graph}, Period={Period}, Rows={Rows}, Videos={Videos} in {Duration}ms",
            scope, graph, period, rowCount, buckets.Sum(b => b.Videos), stopwatch.ElapsedMilliseconds);
        return buckets;
    }

    /// <summary>The count per range of sizes or lengths: a CASE that numbers the ranges, smallest first.</summary>
    internal static string CategorySql(HistoryGraph graph)
    {
        var column = graph == HistoryGraph.Duration ? "DurationSeconds" : "FileSizeBytes";
        var limits = HistoryCategories.Limits(graph);
        var cases = string.Join(" ", limits.Select((limit, i) =>
            string.Format(CultureInfo.InvariantCulture, "WHEN v.\"{0}\" < {1} THEN {2}", column, limit, i)));
        return string.Format(CultureInfo.InvariantCulture,
            "SELECT CASE {0} ELSE {1} END AS \"Category\", COUNT(*) AS \"Videos\", COALESCE(SUM(v.\"FileSizeBytes\"), 0) AS \"Bytes\"\n" +
            "FROM \"Videos\" AS v\nWHERE v.\"{2}\" IS NOT NULL AND v.\"{2}\" >= 0", cases, limits.Count, column);
    }

    /// <summary>
    /// The SQL that keeps the scope's videos. A library folder holds the videos put in it and in its subfolders, and every
    /// video of the channels and playlists in them, as the Library shows it. The ids are numbers read from the database.
    /// </summary>
    private static async Task<string> ScopeSqlAsync(MakeItOfflineDbContext context, HistoryScope scope, List<object> parameters,
        CancellationToken cancellationToken)
    {
        switch (scope.Kind)
        {
            case HistoryScopeKind.Channel:
                parameters.Add(new SqliteParameter("@scopeId", scope.Id));
                return "\n  AND v.\"ChannelId\" = @scopeId";
            case HistoryScopeKind.Playlist:
                parameters.Add(new SqliteParameter("@scopeId", scope.Id));
                return "\n  AND EXISTS (SELECT 1 FROM \"PlaylistVideos\" AS pv WHERE pv.\"VideoId\" = v.\"Id\" AND pv.\"PlaylistId\" = @scopeId)";
            case HistoryScopeKind.LibraryFolder:
                var folders = await context.Folders.AsNoTracking().Select(f => new { f.Id, f.ParentFolderId }).ToListAsync(cancellationToken);
                var children = folders.Where(f => f.ParentFolderId != null).ToLookup(f => f.ParentFolderId!.Value, f => f.Id);
                var folderIds = new List<int> { scope.Id };
                for (var i = 0; i < folderIds.Count; i++)
                    folderIds.AddRange(children[folderIds[i]].Where(id => !folderIds.Contains(id)));

                var channelIds = await context.Channels.AsNoTracking()
                    .Where(c => c.LibraryFolderId != null && folderIds.Contains(c.LibraryFolderId.Value)).Select(c => c.Id).ToListAsync(cancellationToken);
                var playlistIds = await context.Playlists.AsNoTracking()
                    .Where(p => p.LibraryFolderId != null && folderIds.Contains(p.LibraryFolderId.Value)).Select(p => p.Id).ToListAsync(cancellationToken);

                var parts = new List<string> { $"v.\"FolderId\" IN ({Ids(folderIds)})" };
                if (channelIds.Count > 0)
                    parts.Add($"v.\"ChannelId\" IN ({Ids(channelIds)})");
                if (playlistIds.Count > 0)
                    parts.Add($"EXISTS (SELECT 1 FROM \"PlaylistVideos\" AS pv WHERE pv.\"VideoId\" = v.\"Id\" AND pv.\"PlaylistId\" IN ({Ids(playlistIds)}))");
                return "\n  AND (" + string.Join(" OR ", parts) + ")";
            default:
                return string.Empty;
        }
    }

    private static string Ids(IEnumerable<int> ids) => string.Join(",", ids.Select(id => id.ToString(CultureInfo.InvariantCulture)));

    private HistorySlot? ToSlot(SlotRow row)
    {
        if (row.Hour is not { Length: 13 } hour ||
            !DateTime.TryParseExact(hour.Replace('T', ' '), "yyyy-MM-dd HH", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start))
        {
            _logger.LogWarning("History: a time that is not a date was left out: {Hour}", row.Hour ?? "(none)");
            return null;
        }

        return new HistorySlot(DateTime.SpecifyKind(start, DateTimeKind.Utc).AddMinutes(15 * Math.Clamp(row.Quarter, 0, 3)), row.Videos, row.Bytes);
    }
}
