using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Which part of a channel's or playlist's list a check reads, and how many new videos one check takes, like
/// Tartube's playlist_start, playlist_end, playlist_items and max_downloads. Items count from 1, the newest video of a
/// channel.
/// <list type="bullet">
/// <item><see cref="Start"/>: the first item read (yt-dlp --playlist-start); empty starts at 1.</item>
/// <item><see cref="End"/>: the last item read (yt-dlp --playlist-end); empty reads the usual number of items.</item>
/// <item><see cref="Items"/>: a list of items and ranges such as <c>1,3,5-7</c> (yt-dlp --playlist-items), read
/// instead of <see cref="Start"/> to <see cref="End"/>; the two cannot be used together. The list names exactly
/// what is read, in its own order, so "stop checking after N known videos" is off with it.</item>
/// <item><see cref="MaxNew"/>: one check takes at most this many new videos, the first ones in the list, and stops
/// there (like yt-dlp --max-downloads). The rest are found by later checks, once these are downloaded.</item>
/// </list>
/// A channel or playlist uses its own range; when it has none, the range of its download profile.
/// A value of 0 (Tartube's "no limit") or less is the same as empty.
/// </summary>
public sealed record PlaylistRange(int? Start, int? End, int? MaxNew, string? Items = null)
{
    /// <summary>The highest item number or count allowed.</summary>
    public const int MaxValue = 100_000;

    /// <summary>The longest item list allowed, in characters.</summary>
    public const int MaxItemsLength = 500;

    public static PlaylistRange None { get; } = new(null, null, null);

    public bool IsEmpty => Start == null && End == null && MaxNew == null && Items == null;

    /// <summary>Whether the range reads an item list (<see cref="Items"/>) rather than from one item to another.</summary>
    public bool HasItems => ValidSpans != null;

    /// <summary>A range from entered values: 0 or less is empty, and so is an item list of only spaces.</summary>
    public static PlaylistRange Of(int? start, int? end, int? maxNew, string? items = null) =>
        new(Positive(start), Positive(end), Positive(maxNew), NormalizeItems(items));

    public static PlaylistRange Of(Channel channel) =>
        Of(channel.PlaylistStart, channel.PlaylistEnd, channel.MaxNewDownloads, channel.PlaylistItems);

    public static PlaylistRange Of(Playlist playlist) =>
        Of(playlist.PlaylistStart, playlist.PlaylistEnd, playlist.MaxNewDownloads, playlist.PlaylistItems);

    public static PlaylistRange Of(DownloadProfile? profile) => profile == null
        ? None
        : Of(profile.PlaylistStart, profile.PlaylistEnd, profile.MaxNewDownloads, profile.PlaylistItems);

    /// <summary>The range a check of the channel uses: its own, else its profile's.</summary>
    public static PlaylistRange For(Channel channel) => Of(channel) is { IsEmpty: false } own ? own : Of(channel.DownloadProfile);

    /// <summary>The range a check of the playlist uses: its own, else its profile's.</summary>
    public static PlaylistRange For(Playlist playlist) => Of(playlist) is { IsEmpty: false } own ? own : Of(playlist.DownloadProfile);

    /// <summary>What is wrong with the entered values, in plain words, or null when they are fine.</summary>
    public static string? Validate(int? start, int? end, int? maxNew, string? items = null)
    {
        if (start is < 0 or > MaxValue || end is < 0 or > MaxValue || maxNew is < 0 or > MaxValue)
            return Loc.F("PlaylistRange.OutOfRange", MaxValue);
        if (start is > 0 && end is > 0 && end < start)
            return Loc.T("PlaylistRange.EndBeforeStart");
        if (NormalizeItems(items) is not { } list)
            return null;
        if (start is > 0 || end is > 0)
            return Loc.T("PlaylistRange.ItemsAndRange");
        if (list.Length > MaxItemsLength)
            return Loc.F("PlaylistRange.ItemsTooLong", MaxItemsLength);
        foreach (var part in list.Split(','))
        {
            if (!TryParsePart(part, out var from, out var to))
                return Loc.F("PlaylistRange.ItemsInvalid", part.Length == 0 ? "," : part);
            if (from is < 1 or > MaxValue || to is < 1 or > MaxValue)
                return Loc.F("PlaylistRange.OutOfRange", MaxValue);
            if (to < from)
                return Loc.F("PlaylistRange.ItemsBackwards", part);
        }

        return null;
    }

    /// <summary>
    /// The item list to keep from an imported profile: null when it cannot be used with <paramref name="start"/> and
    /// <paramref name="end"/>, or is not valid, so an imported file never gives a check a list it would refuse.
    /// </summary>
    public static string? ImportedItems(int? start, int? end, string? items) =>
        Validate(start, end, null, items) == null ? NormalizeItems(items) : null;

    /// <summary>
    /// An entered item list as stored and given to yt-dlp: spaces taken out ("1, 3, 5 - 7" is "1,3,5-7"), or null
    /// when nothing is left.
    /// </summary>
    public static string? NormalizeItems(string? items)
    {
        if (string.IsNullOrWhiteSpace(items))
            return null;
        return string.Concat(items.Where(c => !char.IsWhiteSpace(c)));
    }

    /// <summary>
    /// The spans of <see cref="Items"/> in the list's order, or null when it has none or it is not valid. Not kept in a
    /// field: a record compares and copies its fields, and the list is short.
    /// </summary>
    private List<(int From, int To)>? ValidSpans => ParseItems(Items) is { Count: > 0 } spans ? spans : null;

    private static List<(int From, int To)>? ParseItems(string? items)
    {
        if (NormalizeItems(items) is not { } list || Validate(null, null, null, list) != null)
            return null;
        var spans = new List<(int From, int To)>();
        foreach (var part in list.Split(','))
        {
            TryParsePart(part, out var from, out var to);
            spans.Add((from, to));
        }

        return spans;
    }

    /// <summary>One part of an item list: a number ("3") or two numbers joined by a dash ("5-7").</summary>
    private static bool TryParsePart(string part, out int from, out int to)
    {
        to = 0;
        var dash = part.IndexOf('-');
        if (dash < 0)
        {
            var single = TryParseNumber(part, out from);
            to = from;
            return single;
        }

        return TryParseNumber(part[..dash], out from) && TryParseNumber(part[(dash + 1)..], out to);
    }

    private static bool TryParseNumber(string text, out int value)
    {
        value = 0;
        // Digits only: no sign, no other digits, and at most 6 of them so the number fits
        if (text.Length is 0 or > 6 || !text.All(char.IsAsciiDigit))
            return false;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>The first item a check reads: the lowest of the item list, else <see cref="Start"/>, else 1.</summary>
    public int FirstItem => ValidSpans?.Min(s => s.From) ?? Start ?? 1;

    /// <summary>
    /// The last item a check reads: the highest of the item list, else <see cref="End"/>, else
    /// <paramref name="usualCount"/> items from the first.
    /// </summary>
    public int LastItem(int usualCount) => ValidSpans?.Max(s => s.To) ?? End ?? FirstItem - 1 + usualCount;

    /// <summary>How many items a check reads at most: the items of the list once each, else from first to last.</summary>
    public int ItemCount(int usualCount)
    {
        if (ValidSpans is not { } spans)
            return Math.Max(0, LastItem(usualCount) - FirstItem + 1);

        // Items named twice ("1-5,3") are read once: count the merged spans
        var count = 0;
        var reached = 0;
        foreach (var (from, to) in spans.OrderBy(s => s.From))
        {
            var start = Math.Max(from, reached + 1);
            if (to >= start)
                count += to - start + 1;
            reached = Math.Max(reached, to);
        }

        return count;
    }

    /// <summary>
    /// Asks yt-dlp for only the items of the range: the item list (--playlist-items), else from the first item to the
    /// last (--playlist-start, --playlist-end), <paramref name="usualCount"/> items when it has no end.
    /// </summary>
    public void ApplyTo(OptionSet options, int usualCount)
    {
        if (ValidSpans != null)
        {
            options.AddCustomOption("--playlist-items", Items!);
            return;
        }

#pragma warning disable CS0618 // yt-dlp still takes --playlist-start/--playlist-end, and checks always sent --playlist-end
        options.PlaylistStart = Start;
        options.PlaylistEnd = LastItem(usualCount);
#pragma warning restore CS0618
    }

    /// <summary>The yt-dlp options <see cref="ApplyTo"/> adds, for the log.</summary>
    public string Arguments(int usualCount) => ValidSpans != null
        ? $"--playlist-items {Items}"
        : $"--playlist-start {FirstItem} --playlist-end {LastItem(usualCount)}";

    /// <summary>
    /// The "stop after N known videos" limit a check with this range uses: off (0) with an item list, which names
    /// exactly what is read, in its own order.
    /// </summary>
    public int KnownVideoLimit(int setting) => ValidSpans != null ? 0 : setting;

    /// <summary>Whether a check that has taken <paramref name="newCount"/> new videos takes no more.</summary>
    public bool ReachedMax(int newCount) => MaxNew is int max && newCount >= max;

    /// <summary>The range for the log and the check's output, e.g. "items 5 to 20, at most 3 new videos".</summary>
    public string Describe()
    {
        if (IsEmpty)
            return "all items";
        var parts = new List<string>();
        if (Items != null)
            parts.Add($"items {Items}");
        else if (Start != null || End != null)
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
        if (Items != null)
            parts.Add(Loc.F("PlaylistRange.ItemsListed", Items));
        else if (Start != null || End != null)
            parts.Add(End is int end ? Loc.F("PlaylistRange.Items", FirstItem, end) : Loc.F("PlaylistRange.ItemsFrom", FirstItem));
        if (MaxNew is int max)
            parts.Add(Loc.F("PlaylistRange.AtMostNew", max));
        return string.Join(", ", parts);
    }

    private static int? Positive(int? value) => value is > 0 ? value : null;
}
