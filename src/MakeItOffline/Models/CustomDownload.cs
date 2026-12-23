using System;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Which videos of a custom download are kept by their livestream status. Saved and exported as a number: new choices go
/// at the end, in the order of the list in Settings → Downloads.
/// </summary>
public enum CustomDownloadLivestreams
{
    /// <summary>Livestreams and other videos alike.</summary>
    All,

    /// <summary>Videos that are or were livestreams are left out (Tartube's ignore_stream_flag and ignore_old_stream_flag).</summary>
    Skip,

    /// <summary>Only videos that are or were livestreams (Tartube's dl_if_stream_flag and dl_if_old_stream_flag).</summary>
    Only,

    /// <summary>Streams that are live or upcoming are left out (Tartube's ignore_stream_flag).</summary>
    SkipBroadcasting,

    /// <summary>Streams that have ended are left out (Tartube's ignore_old_stream_flag).</summary>
    SkipFinished,

    /// <summary>
    /// Only streams that are live or upcoming (Tartube's dl_if_stream_flag). Run on a channel, playlist or folder it
    /// records the streams that are live now; the other choices leave those to the livestream watcher.
    /// </summary>
    OnlyBroadcasting,

    /// <summary>Only streams that have ended (Tartube's dl_if_old_stream_flag).</summary>
    OnlyFinished
}

/// <summary>
/// A named custom download (Tartube's custom downloads, <c>config.CustomDLEditWin</c> and <c>custom_dl_reg_dict</c>):
/// a way of downloading that is run on chosen channels, playlists and library folders. Each video is always queued as
/// a download of its own (Tartube's "download each video independently"); the set adds its own profile, a check
/// first, a YouTube mirror to download from first, waits between videos, and filters on subtitles and livestreams.
/// Made in Settings → Downloads → Custom downloads; run from a channel's, playlist's or library folder's menu.
/// </summary>
public sealed class CustomDownload
{
    /// <summary>The longest wait between videos, in seconds (an hour, as for Settings → Downloads).</summary>
    public const int LongestWaitSeconds = DownloadPacing.MaxWaitSeconds;

    /// <summary>Tells sets apart when two have the same name; queued downloads keep it.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>The name shown in the menus.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The download profile its videos use; null keeps each channel's or playlist's own (else Settings).</summary>
    public int? ProfileId { get; set; }

    /// <summary>
    /// Check each channel and playlist for new videos before queueing (Tartube's "check before downloading"). Off
    /// queues only the videos the library already knows and has not downloaded.
    /// </summary>
    public bool CheckFirst { get; set; } = true;

    /// <summary>
    /// Download YouTube videos from a mirror (Invidious, Piped or another) first, and from YouTube only when the mirror
    /// fails (Tartube's "divert" to HookTube, Invidious or another website). Logins and cookies never go to the mirror.
    /// </summary>
    public bool FromMirror { get; set; }

    /// <summary>The mirror of Settings → Network to use; null uses the active one.</summary>
    public string? MirrorId { get; set; }

    /// <summary>Seconds to wait before each video (yt-dlp's <c>--sleep-interval</c>); null or 0 waits as Settings say.</summary>
    public int? MinWaitSeconds { get; set; }

    /// <summary>The longest wait before each video: each wait is random between the two (<c>--max-sleep-interval</c>).</summary>
    public int? MaxWaitSeconds { get; set; }

    /// <summary>Download only videos that have subtitles made by their creator (Tartube's dl_if_subs_flag).</summary>
    public bool OnlyWithSubtitles { get; set; }

    /// <summary>
    /// With <see cref="OnlyWithSubtitles"/>: the languages one of which the subtitles must be in, comma-separated
    /// (e.g. <c>en, fr</c>; Tartube's dl_if_subs_list). Empty accepts any language.
    /// </summary>
    public string? SubtitleLanguages { get; set; }

    /// <summary>Which videos are kept by their livestream status.</summary>
    public CustomDownloadLivestreams Livestreams { get; set; } = CustomDownloadLivestreams.All;

    /// <summary>
    /// Cut each video into clips at its timestamps once it is downloaded (Tartube's split_flag); the video stays too.
    /// </summary>
    public bool SplitIntoClips { get; set; }

    /// <summary>Whether it leaves out some videos once their details are known (subtitles or livestreams).</summary>
    public bool HasFilters => OnlyWithSubtitles || Livestreams != CustomDownloadLivestreams.All;

    public CustomDownload Clone() => new()
    {
        Id = Id,
        Name = Name,
        ProfileId = ProfileId,
        CheckFirst = CheckFirst,
        FromMirror = FromMirror,
        MirrorId = MirrorId,
        MinWaitSeconds = MinWaitSeconds,
        MaxWaitSeconds = MaxWaitSeconds,
        OnlyWithSubtitles = OnlyWithSubtitles,
        SubtitleLanguages = SubtitleLanguages,
        Livestreams = Livestreams,
        SplitIntoClips = SplitIntoClips
    };

    public override string ToString() => Name;
}
