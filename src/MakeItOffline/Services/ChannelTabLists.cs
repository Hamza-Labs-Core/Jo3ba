using System;
using System.Collections.Generic;
using System.Linq;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The lists in what yt-dlp returns for an address. The plain address of a YouTube channel with several tabs gives
/// one entry for each tab (Videos, Shorts, Live), and the videos are inside those entries.
/// </summary>
internal static class ChannelTabLists
{
    /// <summary>Whether the entries are tabs with videos in them, not videos.</summary>
    public static bool HasTabs(VideoData data) => data.Entries?.Any(entry => entry?.Entries != null) == true;

    /// <summary>The videos of each tab, in the site's order; the one list itself when there are no tabs.</summary>
    public static IReadOnlyList<VideoData[]> Of(VideoData data)
    {
        if (!HasTabs(data))
            return [data.Entries ?? []];
        var lists = data.Entries.Where(entry => entry?.Entries != null).SelectMany(Of).ToList();
        var single = data.Entries.Where(entry => entry != null && entry.Entries == null).ToArray();
        if (single.Length > 0)
            lists.Add(single);
        return lists;
    }
}
