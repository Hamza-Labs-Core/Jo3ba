using System.Collections.Generic;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Which part of a channel's or playlist's list a check reads, and how many new videos one check takes, like
/// Tartube's playlist_start, playlist_end and max_downloads. Items count from 1, the newest video of a channel.
/// <list type="bullet">
/// <item><see cref="Start"/>: the first item read (yt-dlp --playlist-start); empty starts at 1.</item>
/// <item><see cref="End"/>: the last item read (yt-dlp --playlist-end); empty reads the usual number of items.</item>
/// <item><see cref="MaxNew"/>: one check takes at most this many new videos, the first ones in the list, and stops
/// there (like yt-dlp --max-downloads). The rest are found by later checks, once these are downloaded.</item>
/// </list>
/// A channel or playlist uses its own range; when it has none, the range of its download profile.
/// A value of 0 (Tartube's "no limit") or less is the same as empty.
/// </summary>
public sealed record PlaylistRange(int? Start, int? End, int? MaxNew)
{
    /// <summary>The highest item number or count allowed.</summary>
    public const int MaxValue = 100_000;

    public static PlaylistRange None { get; } = new(null, null, null);

    public bool IsEmpty => Start == null && End == null && MaxNew == null;

    /// <summary>A range from entered values: 0 or less is empty.</summary>
    public static PlaylistRange Of(int? start, int? end, int? maxNew) =>
        new(Positive(start), Positive(end), Positive(maxNew));

    public static PlaylistRange Of(Channel channel) => Of(channel.PlaylistStart, channel.PlaylistEnd, channel.MaxNewDownloads);

    public static PlaylistRange Of(Playlist playlist) => Of(playlist.PlaylistStart, playlist.PlaylistEnd, playlist.MaxNewDownloads);

    public static PlaylistRange Of(DownloadProfile? profile) => profile == null
        ? None
        : Of(profile.PlaylistStart, profile.PlaylistEnd, profile.MaxNewDownloads);

    /// <summary>The range a check of the channel uses: its own, else its profile's.</summary>
    public static PlaylistRange For(Channel channel) => Of(channel) is { IsEmpty: false } own ? own : Of(channel.DownloadProfile);

    /// <summary>The range a check of the playlist uses: its own, else its profile's.</summary>
    public static PlaylistRange For(Playlist playlist) => Of(playlist) is { IsEmpty: false } own ? own : Of(playlist.DownloadProfile);

    /// <summary>What is wrong with the entered values, in plain words, or null when they are fine.</summary>
    public static string? Validate(int? start, int? end, int? maxNew)
    {
        if (start is < 0 or > MaxValue || end is < 0 or > MaxValue || maxNew is < 0 or > MaxValue)
            return Loc.F("PlaylistRange.OutOfRange", MaxValue);
        if (start is > 0 && end is > 0 && end < start)
            return Loc.T("PlaylistRange.EndBeforeStart");
        return null;
    }

    /// <summary>The first item a check reads.</summary>
    public int FirstItem => Start ?? 1;

    /// <summary>The last item a check reads: <see cref="End"/>, else <paramref name="usualCount"/> items from the first.</summary>
    public int LastItem(int usualCount) => End ?? FirstItem - 1 + usualCount;

    /// <summary>How many items a check reads at most.</summary>
    public int ItemCount(int usualCount) => System.Math.Max(0, LastItem(usualCount) - FirstItem + 1);

    /// <summary>Asks yt-dlp for only the items of the range (<paramref name="usualCount"/> items when it has no end).</summary>
    public void ApplyTo(OptionSet options, int usualCount)
    {
#pragma warning disable CS0618 // yt-dlp still takes --playlist-start/--playlist-end, and checks always sent --playlist-end
        options.PlaylistStart = Start;
        options.PlaylistEnd = LastItem(usualCount);
#pragma warning restore CS0618
    }

    /// <summary>Whether a check that has taken <paramref name="newCount"/> new videos takes no more.</summary>
    public bool ReachedMax(int newCount) => MaxNew is int max && newCount >= max;

    /// <summary>The range for the log and the check's output, e.g. "items 5 to 20, at most 3 new videos".</summary>
    public string Describe()
    {
        if (IsEmpty)
            return "all items";
        var parts = new List<string>();
        if (Start != null || End != null)
            parts.Add(End is int end ? $"items {FirstItem} to {end}" : $"items from {FirstItem}");
        if (MaxNew is int max)
            parts.Add(max == 1 ? "at most 1 new video" : $"at most {max} new videos");
        return string.Join(", ", parts);
    }

    /// <summary>The range in the interface language, e.g. "items 5 to 20, at most 3 new videos".</summary>
    public string Summary()
    {
        if (IsEmpty)
            return Loc.T("PlaylistRange.AllItems");
        var parts = new List<string>();
        if (Start != null || End != null)
            parts.Add(End is int end ? Loc.F("PlaylistRange.Items", FirstItem, end) : Loc.F("PlaylistRange.ItemsFrom", FirstItem));
        if (MaxNew is int max)
            parts.Add(Loc.F("PlaylistRange.AtMostNew", max));
        return string.Join(", ", parts);
    }

    private static int? Positive(int? value) => value is > 0 ? value : null;
}
