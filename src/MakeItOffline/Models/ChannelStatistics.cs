using System;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Rich aggregated statistics computed from SQLite for a single channel.
/// </summary>
public sealed class ChannelStatistics : ShownItem
{
    public int ChannelId { get; set; }
    public int TotalVideos { get; set; }
    public int DownloadedCount { get; set; }
    public int PendingCount { get; set; }
    public int MissingCount { get; set; }
    public int FavoritesCount { get; set; }
    public int WatchedCount { get; set; }
    public long TotalSizeBytes { get; set; }
    public long TotalDurationSeconds { get; set; }
    public long? SubscriberCount { get; set; }
    public DateTime? LastChecked { get; set; }

    public string TotalSizeFormatted => FormatBytes(TotalSizeBytes);

    public string TotalDurationFormatted => FormatDuration(TotalDurationSeconds);

    public string SubscriberCountFormatted => FormatCount(SubscriberCount);

    public string LastCheckedFormatted => FormatLastChecked(LastChecked);

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
            return "0 B";

        string[] sizes = ["B", "KB", "MB", "GB", "TB"];
        double len = bytes;
        var order = 0;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len /= 1024;
        }

        return $"{len:0.##} {sizes[order]}";
    }

    public static string FormatDuration(long totalSeconds)
    {
        if (totalSeconds <= 0)
            return "0m";

        var span = TimeSpan.FromSeconds(totalSeconds);
        if (span.TotalDays >= 1)
            return span.Hours > 0 ? $"{(int)span.TotalDays}d {span.Hours}h" : $"{(int)span.TotalDays}d";
        if (span.TotalHours >= 1)
            return span.Minutes > 0 ? $"{(int)span.TotalHours}h {span.Minutes}m" : $"{(int)span.TotalHours}h";
        if (span.TotalMinutes >= 1)
            return $"{(int)span.TotalMinutes}m";
        return $"{span.Seconds}s";
    }

    public static string FormatCount(long? count)
    {
        if (count is null)
            return "—";

        var value = count.Value;
        if (value >= 1_000_000_000)
            return $"{value / 1_000_000_000d:0.##}B";
        if (value >= 1_000_000)
            return $"{value / 1_000_000d:0.##}M";
        if (value >= 1_000)
            return $"{value / 1_000d:0.##}K";
        return value.ToString("N0");
    }

    public static string FormatLastChecked(DateTime? lastChecked)
    {
        if (lastChecked is null)
            return Loc.T("Common.Never");

        var utc = lastChecked.Value.Kind == DateTimeKind.Local
            ? lastChecked.Value.ToUniversalTime()
            : DateTime.SpecifyKind(lastChecked.Value, DateTimeKind.Utc);
        var elapsed = DateTime.UtcNow - utc;

        if (elapsed.TotalSeconds < 60 && elapsed.TotalSeconds >= 0)
            return Loc.T("Collection.JustNow");
        if (elapsed.TotalMinutes < 60 && elapsed.TotalMinutes >= 0)
            return Loc.F("Collection.MinutesAgo", (int)elapsed.TotalMinutes);
        if (elapsed.TotalHours < 24 && elapsed.TotalHours >= 0)
            return Loc.F("Collection.HoursAgo", (int)elapsed.TotalHours);

        return utc.ToLocalTime().ToString("MMM d, yyyy HH:mm", Loc.Culture);
    }
}
