using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Reads the live status yt-dlp reports, and words it for the Library and the check output.
/// </summary>
public static partial class LiveStatusText
{
    /// <summary>The status of a video as yt-dlp reports it (<c>live_status</c>).</summary>
    public static VideoLiveStatus FromYtDlp(LiveStatus status) => status switch
    {
        LiveStatus.IsUpcoming => VideoLiveStatus.Upcoming,
        LiveStatus.IsLive => VideoLiveStatus.Live,
        LiveStatus.WasLive => VideoLiveStatus.WasLive,
        LiveStatus.PostLive => VideoLiveStatus.PostLive,
        _ => VideoLiveStatus.NotLive
    };

    /// <summary>The status of an entry, also from the older is_live / was_live fields.</summary>
    public static VideoLiveStatus FromVideoData(VideoData data)
    {
        var status = FromYtDlp(data.LiveStatus);
        if (status != VideoLiveStatus.NotLive)
            return status;
        if (data.IsLive == true)
            return VideoLiveStatus.Live;
        return data.WasLive == true ? VideoLiveStatus.WasLive : VideoLiveStatus.NotLive;
    }

    /// <summary>When an upcoming entry starts (UTC), or null.</summary>
    public static DateTime? StartsAt(VideoData data, VideoLiveStatus status) =>
        status == VideoLiveStatus.Upcoming && data.ReleaseTimestamp is { } release
            ? DateTime.SpecifyKind(release.ToUniversalTime(), DateTimeKind.Utc)
            : null;

    /// <summary>Whether the stream has ended (finished video ready, or still being processed).</summary>
    public static bool IsFinished(VideoLiveStatus status) => status is VideoLiveStatus.WasLive or VideoLiveStatus.PostLive;

    /// <summary>The badge in the Library and the video info: "Upcoming · starts Tue 18:00", "● Live" or "Was live".</summary>
    public static string? Badge(VideoLiveStatus status, DateTime? startsAt) => status switch
    {
        VideoLiveStatus.Upcoming => startsAt is { } start
            ? Loc.F("Library.BadgeUpcomingStarts", ToLocal(start).ToString("ddd HH:mm", Loc.Culture))
            : Loc.T("Library.BadgeUpcoming"),
        VideoLiveStatus.Live => Loc.T("Library.BadgeLive"),
        VideoLiveStatus.WasLive or VideoLiveStatus.PostLive => Loc.T("Library.BadgeWasLive"),
        _ => null
    };

    /// <summary>How a check's output marks a stream: "UPCOMING (starts 18:00)", "LIVE", "WAS LIVE"; null otherwise.</summary>
    public static string? CheckLabel(VideoLiveStatus status, DateTime? startsAt) => status switch
    {
        VideoLiveStatus.Upcoming => startsAt is { } start
            ? Loc.F("Library.CheckLabelUpcomingStarts", ToLocal(start).ToString("HH:mm", Loc.Culture))
            : Loc.T("Library.CheckLabelUpcoming"),
        VideoLiveStatus.Live => Loc.T("Library.CheckLabelLive"),
        VideoLiveStatus.WasLive or VideoLiveStatus.PostLive => Loc.T("Library.CheckLabelWasLive"),
        _ => null
    };

    /// <summary>
    /// Whether yt-dlp refused a video because its stream has not started ("This live event will begin in 60
    /// minutes", "Premieres in 2 hours"), with when it starts when the message says.
    /// </summary>
    public static bool IsNotStartedError(IEnumerable<string>? lines, DateTime nowUtc, out DateTime? startsAt)
    {
        startsAt = null;
        foreach (var line in lines ?? [])
        {
            var match = NotStartedPattern().Match(line);
            if (!match.Success)
                continue;

            if (match.Groups["count"].Success &&
                int.TryParse(match.Groups["count"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                var unit = match.Groups["unit"].Value.ToLowerInvariant();
                startsAt = unit.StartsWith("day", StringComparison.Ordinal) ? nowUtc.AddDays(count)
                    : unit.StartsWith("hour", StringComparison.Ordinal) ? nowUtc.AddHours(count)
                    : nowUtc.AddMinutes(count);
            }

            return true;
        }

        return false;
    }

    private static DateTime ToLocal(DateTime utc) =>
        (utc.Kind == DateTimeKind.Local ? utc : DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToLocalTime();

    [GeneratedRegex(@"(?:live event will begin|Premieres) in (?:(?<count>\d+) (?<unit>minutes?|hours?|days?)|a few moments)", RegexOptions.IgnoreCase)]
    private static partial Regex NotStartedPattern();
}
