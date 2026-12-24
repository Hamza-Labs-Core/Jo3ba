using System;
using System.Collections.Generic;
using System.Globalization;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// When a batch of downloads stops: after this many videos, this many bytes or this many minutes. A batch is the
/// videos queued together from one operation: Download All, or all channels of one schedule run or Download Selected
/// (<see cref="Services.LimitedRun"/>, where the limits stop the checks too). 0 is no limit.
/// A schedule's batch can also run its own way: at most <see cref="MaxAtOnce"/> of its downloads at once, each at
/// most <see cref="SpeedLimitKbps"/> fast, queued at <see cref="Priority"/>.
/// </summary>
public sealed record BatchLimits(int MaxVideos = 0, long MaxBytes = 0, int MaxMinutes = 0, int MaxAtOnce = 0, int SpeedLimitKbps = 0,
    DownloadPriority Priority = DownloadPriority.Normal)
{
    private const long Megabyte = 1024L * 1024;

    /// <summary>No limit at all.</summary>
    public static BatchLimits None { get; } = new();

    /// <summary>The units offered for the size limit in Settings.</summary>
    public static IReadOnlyList<string> SizeUnits { get; } = ["MB", "GB"];

    /// <summary>Whether a limit can stop the batch.</summary>
    public bool HasStopLimits => MaxVideos > 0 || MaxBytes > 0 || MaxMinutes > 0;

    /// <summary>Whether nothing limits the batch, and it runs as any download does.</summary>
    public bool IsOff => !HasStopLimits && MaxAtOnce <= 0 && SpeedLimitKbps <= 0 && Priority == DownloadPriority.Normal;

    /// <summary>The limits set in Settings > Download Behavior.</summary>
    public static BatchLimits FromSettings(AppSettings settings) => new(
        Math.Max(0, settings.BatchStopAfterVideos),
        ToBytes(settings.BatchStopAfterSize, settings.BatchStopSizeUnit),
        Math.Max(0, settings.BatchStopAfterMinutes));

    /// <summary>A size in MB or GB, in bytes; 0 or less is 0.</summary>
    public static long ToBytes(int size, string? unit) => size <= 0
        ? 0
        : string.Equals(unit, "GB", StringComparison.OrdinalIgnoreCase) ? size * 1024 * Megabyte : size * Megabyte;

    /// <summary>
    /// These limits with some replaced, e.g. a schedule's own limits over the Settings default. Null keeps the
    /// default; 0 means no limit.
    /// </summary>
    public BatchLimits With(int? videos, int? megabytes, int? minutes) => this with
    {
        MaxVideos = videos is int v ? Math.Max(0, v) : MaxVideos,
        MaxBytes = megabytes is int mb ? ToBytes(mb, "MB") : MaxBytes,
        MaxMinutes = minutes is int m ? Math.Max(0, m) : MaxMinutes
    };

    /// <summary>
    /// These limits with how the batch runs: at most <paramref name="atOnce"/> downloads at once and
    /// <paramref name="speedKbps"/> KB/s each (null or 0 for none), at <paramref name="priority"/>.
    /// </summary>
    public BatchLimits Running(int? atOnce, int? speedKbps, DownloadPriority priority) => this with
    {
        MaxAtOnce = Math.Max(0, atOnce ?? 0),
        SpeedLimitKbps = Math.Max(0, speedKbps ?? 0),
        Priority = priority
    };

    /// <summary>How the batch runs, e.g. "2 at once, 500 KB/s, high priority", or "as usual".</summary>
    public string DescribeRunning()
    {
        var parts = new List<string>();
        if (MaxAtOnce > 0)
            parts.Add(Loc.F("BatchLimits.AtOnce", MaxAtOnce));
        if (SpeedLimitKbps > 0)
            parts.Add($"{SpeedLimitKbps} KB/s");
        if (Priority != DownloadPriority.Normal)
            parts.Add(Loc.T(Priority == DownloadPriority.High ? "BatchLimits.HighPriority" : "BatchLimits.LowPriority"));
        return parts.Count == 0 ? Loc.T("BatchLimits.AsUsual") : Loc.Join(", ", parts);
    }

    /// <summary>What the limits are, e.g. "2 videos, 500 MB, 30 minutes", or "no limit".</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (MaxVideos > 0)
            parts.Add(Loc.F("Library.CountVideos", MaxVideos));
        if (MaxBytes > 0)
            parts.Add(FormatSize(MaxBytes, Loc.Culture));
        if (MaxMinutes > 0)
            parts.Add(Loc.F("BatchLimits.Minutes", MaxMinutes));
        return parts.Count == 0 ? Loc.T("BatchLimits.NoLimit") : Loc.Join(", ", parts);
    }

    /// <summary>A size as "500 MB" or "2 GB" (whole GB when it is one).</summary>
    public static string FormatSize(long bytes, CultureInfo culture) => bytes >= 1024 * Megabyte && bytes % (1024 * Megabyte) == 0
        ? string.Create(culture, $"{bytes / (1024 * Megabyte)} GB")
        : string.Create(culture, $"{Math.Round(bytes / (double)Megabyte, 1)} MB");
}

/// <summary>Why a batch stopped and what was left out.</summary>
/// <param name="Reason">The limit reached, e.g. "20 videos".</param>
/// <param name="Downloaded">How many of the batch's videos finished.</param>
/// <param name="RemovedUrls">The waiting videos taken off the queue.</param>
public sealed record BatchStop(string Reason, int Downloaded, IReadOnlyList<string> RemovedUrls)
{
    /// <summary>"Stopped after 20 videos (limit); 280 not downloaded".</summary>
    public string Message => Loc.F("BatchLimits.StoppedAfter", Reason, RemovedUrls.Count);
}

/// <summary>How many downloads finished, and the size of their files.</summary>
public readonly record struct FinishedDownloads(int Videos, long Bytes)
{
    public static FinishedDownloads operator +(FinishedDownloads a, FinishedDownloads b) => new(a.Videos + b.Videos, a.Bytes + b.Bytes);
}

/// <summary>
/// Videos queued together from one operation or run, stopped as a whole when one of its <see cref="Limits"/> is reached.
/// Downloads already running finish; the waiting ones are taken off the queue.
/// </summary>
public sealed class DownloadBatch
{
    private int _stopping;

    // The processor may run between any two inserts, even before the first one.
    internal volatile bool IsQueueing;

    public DownloadBatch(BatchLimits limits, DateTime startedUtc)
    {
        Limits = limits;
        StartedUtc = startedUtc;
    }

    public Guid Id { get; init; } = Guid.NewGuid();

    public BatchLimits Limits { get; }

    /// <summary>When it was queued, in UTC; the time limit counts from here.</summary>
    public DateTime StartedUtc { get; }

    /// <summary>How many of its videos were put in the queue (repeats of queued videos are not).</summary>
    public int Queued { get; internal set; }

    /// <summary>Its finished downloads that were cleared from the queue's list; saved with the batch.</summary>
    internal FinishedDownloads Cleared { get; set; }

    /// <summary>Its downloads that finished before the app was restarted, which the queue's list no longer shows.</summary>
    internal FinishedDownloads FromEarlierRuns { get; init; }

    /// <summary>The finished downloads that the queue's list does not show; they count towards the limits.</summary>
    internal FinishedDownloads NotListed => Cleared + FromEarlierRuns;

    /// <summary>Why it stopped; null while it runs.</summary>
    public BatchStop? Stop { get; private set; }

    /// <summary>Raised once, when a limit stops it.</summary>
    public event Action<BatchStop>? Stopped;

    /// <summary>Only the first caller may stop the batch.</summary>
    internal bool TryBeginStop() => System.Threading.Interlocked.Exchange(ref _stopping, 1) == 0;

    internal void MarkStopped(BatchStop stop)
    {
        Stop = stop;
        Stopped?.Invoke(stop);
    }
}
