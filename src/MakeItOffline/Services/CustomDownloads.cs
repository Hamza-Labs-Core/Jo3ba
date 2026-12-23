using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// What a custom download (<see cref="CustomDownload"/>) does to one of its videos when it downloads: its waits, and
/// whether the video is left out for its subtitles or livestream status. Read from the video's details before yt-dlp
/// downloads it, as Tartube does.
/// </summary>
public static class CustomDownloads
{
    /// <summary>The custom download with this id in Settings, or null (none, or it was removed since it was queued).</summary>
    public static CustomDownload? Find(AppSettings? settings, string? id) =>
        string.IsNullOrWhiteSpace(id) ? null : settings?.CustomDownloads?.FirstOrDefault(c => c.Id == id);

    /// <summary>The languages of <see cref="CustomDownload.SubtitleLanguages"/>: trimmed, lower case, without repeats.</summary>
    public static IReadOnlyList<string> Languages(string? languages) =>
        (languages ?? string.Empty).Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(l => l.ToLowerInvariant())
        .Distinct()
        .ToList();

    /// <summary>
    /// Why the custom download leaves this video out, in plain words, or null when it is downloaded. A video whose
    /// details could not be read is downloaded: yt-dlp reports what is wrong with it.
    /// </summary>
    public static string? WhyLeftOut(CustomDownload set, VideoData? data)
    {
        if (data == null)
            return null;

        if (LeftOutByLivestream(set, LiveStatusText.FromVideoData(data)) is { } leftOut)
            return Loc.F(leftOut, set.Name);

        if (set.OnlyWithSubtitles)
        {
            var have = SubtitleLanguagesOf(data);
            var wanted = Languages(set.SubtitleLanguages);
            if (have.Count == 0)
                return Loc.F("CustomDownloads.LeftOutNoSubtitles", set.Name);
            if (wanted.Count > 0 && !have.Any(language => wanted.Any(w => IsLanguage(language, w))))
                return Loc.F("CustomDownloads.LeftOutNoSubtitlesIn", set.Name, string.Join(", ", wanted));
        }

        return null;
    }

    /// <summary>Why its livestream choice leaves out a video of this status, as the text's key, or null.</summary>
    private static string? LeftOutByLivestream(CustomDownload set, VideoLiveStatus status)
    {
        var finished = LiveStatusText.IsFinished(status);
        var broadcasting = !finished && status != VideoLiveStatus.NotLive;
        return set.Livestreams switch
        {
            CustomDownloadLivestreams.Skip when broadcasting || finished => "CustomDownloads.LeftOutLivestream",
            CustomDownloadLivestreams.Only when !broadcasting && !finished => "CustomDownloads.LeftOutNotLivestream",
            CustomDownloadLivestreams.SkipBroadcasting when broadcasting => "CustomDownloads.LeftOutBroadcasting",
            CustomDownloadLivestreams.SkipFinished when finished => "CustomDownloads.LeftOutFinished",
            CustomDownloadLivestreams.OnlyBroadcasting when !broadcasting => "CustomDownloads.LeftOutNotBroadcasting",
            CustomDownloadLivestreams.OnlyFinished when !finished => "CustomDownloads.LeftOutNotFinished",
            _ => null
        };
    }

    /// <summary>
    /// Whether it records streams that are live now, as Tartube does for every choice that takes them. A stream has no
    /// subtitles by its creator while it is live, so a set that asks for them waits for its end, except the one
    /// that wants nothing but live streams.
    /// </summary>
    public static bool RecordsLiveStreams(CustomDownload set) =>
        LeftOutByLivestream(set, VideoLiveStatus.Live) == null &&
        (!set.OnlyWithSubtitles || set.Livestreams == CustomDownloadLivestreams.OnlyBroadcasting);

    /// <summary>
    /// Whether the library already knows that it leaves this video out: it did before, or the video is a livestream that
    /// ended and it does not take those. Any other status can be out of date, except that of a video without a library
    /// row: it was listed just now.
    /// </summary>
    public static bool IsKnownLeftOut(CustomDownload set, PendingDownload video) =>
        video.LeftOutBefore ||
        ((video.Unlisted != null || LiveStatusText.IsFinished(video.LiveStatus)) && LeftOutByLivestream(set, video.LiveStatus) != null);

    /// <summary>Whether the reason it left out a video of this status can pass: missing subtitles, or a stream that can end.</summary>
    public static bool CanChange(CustomDownload set, VideoLiveStatus status) =>
        status is VideoLiveStatus.Live or VideoLiveStatus.Upcoming || LeftOutByLivestream(set, status) == null;

    /// <summary>Its filters as a text that changes when one of them does.</summary>
    public static string FilterKey(CustomDownload set) =>
        $"{set.Livestreams}{(set.OnlyWithSubtitles ? $"; subtitles: {string.Join(",", Languages(set.SubtitleLanguages).Order())}" : string.Empty)}";

    /// <summary>
    /// The languages the video has subtitles in, made by its creator: not auto-generated captions, and not the chat
    /// of a livestream, which yt-dlp lists with them.
    /// </summary>
    public static IReadOnlyList<string> SubtitleLanguagesOf(VideoData data) =>
        (data.Subtitles ?? [])
        .Where(pair => pair.Value is { Length: > 0 } && !pair.Key.StartsWith("live_chat", StringComparison.OrdinalIgnoreCase))
        .Select(pair => pair.Key)
        .ToList();

    /// <summary>Whether a subtitle language (<c>en-US</c>) is the wanted one (<c>en</c> or <c>en-us</c>).</summary>
    private static bool IsLanguage(string language, string wanted) =>
        language.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
        language.StartsWith(wanted + "-", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Puts the custom download's waits on the download, over those of Settings → Downloads (the profile's extra
    /// arguments still win). Returns what was added, for the log.
    /// </summary>
    public static IReadOnlyList<string> ApplyWaits(OptionSet options, CustomDownload set, string? profileArguments)
    {
        if (set.MinWaitSeconds is not > 0)
            return [];
        return PacingArguments.Apply(options,
            new DownloadPacing { SleepIntervalSeconds = set.MinWaitSeconds, MaxSleepIntervalSeconds = set.MaxWaitSeconds },
            profileArguments);
    }

    /// <summary>What is wrong with the custom download, in plain words, or null.</summary>
    public static string? Problem(CustomDownload set)
    {
        if (string.IsNullOrWhiteSpace(set.Name))
            return Loc.T("CustomDownloads.NeedsName");
        var waits = PacingArguments.Describe(new DownloadPacing
        {
            SleepIntervalSeconds = set.MinWaitSeconds,
            MaxSleepIntervalSeconds = set.MaxWaitSeconds
        });
        return waits;
    }
}
