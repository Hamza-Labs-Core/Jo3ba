using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Which videos a statistic or a download history counts: all of them, a channel's, a playlist's, or those of a
/// library folder (its own videos and those of its channels and playlists, its subfolders included). It is a SQL
/// condition on <c>"Videos" AS v</c>; the ids are numbers written into it, never text.
/// </summary>
public sealed class VideoScope
{
    private VideoScope(string where, string label)
    {
        WhereSql = where;
        Label = label;
    }

    /// <summary>The condition on <c>v</c>, e.g. <c>v."ChannelId" = 3</c>.</summary>
    public string WhereSql { get; }

    /// <summary>Which videos these are, for the log: "all", "channel 3", "playlist 5", "folder 2".</summary>
    public string Label { get; }

    /// <summary>Every video of the library.</summary>
    public static VideoScope All { get; } = new("1 = 1", "all");

    /// <summary>The videos of a channel.</summary>
    public static VideoScope Channel(int channelId) =>
        new($"v.\"ChannelId\" = {Number(channelId)}", $"channel {Number(channelId)}");

    /// <summary>The videos of a playlist.</summary>
    public static VideoScope Playlist(int playlistId) =>
        new($"v.\"Id\" IN (SELECT pv.\"VideoId\" FROM \"PlaylistVideos\" AS pv WHERE pv.\"PlaylistId\" = {Number(playlistId)})",
            $"playlist {Number(playlistId)}");

    /// <summary>
    /// The videos of a library folder: those put in <paramref name="folderIds"/> (the folder and its subfolders), and
    /// those of the channels and playlists in them. Nothing when all are empty.
    /// </summary>
    public static VideoScope Folder(int folderId, IEnumerable<int> folderIds, IEnumerable<int> channelIds, IEnumerable<int> playlistIds)
    {
        var parts = new List<string>();
        if (List(folderIds) is { } folders)
            parts.Add($"v.\"FolderId\" IN ({folders})");
        if (List(channelIds) is { } channels)
            parts.Add($"v.\"ChannelId\" IN ({channels})");
        if (List(playlistIds) is { } playlists)
            parts.Add($"v.\"Id\" IN (SELECT pv.\"VideoId\" FROM \"PlaylistVideos\" AS pv WHERE pv.\"PlaylistId\" IN ({playlists}))");
        return new VideoScope(parts.Count == 0 ? "1 = 0" : $"({string.Join(" OR ", parts)})", $"folder {Number(folderId)}");
    }

    private static string? List(IEnumerable<int> ids)
    {
        var distinct = ids.Distinct().Order().Select(Number).ToList();
        return distinct.Count == 0 ? null : string.Join(", ", distinct);
    }

    private static string Number(int id) => id.ToString(CultureInfo.InvariantCulture);

    public override string ToString() => Label;
}
