using System.Collections.Generic;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>One entry of "Mark all videos as": which mark, and whether it is set or cleared.</summary>
/// <param name="Mark">The mark.</param>
/// <param name="On">Set it, or clear it.</param>
/// <param name="TextKey">The entry's text in the interface catalogs.</param>
public sealed record VideoMarkChoice(VideoMark Mark, bool On, string TextKey)
{
    /// <summary>Every entry, each mark with its opposite, in the order of the menu.</summary>
    public static IReadOnlyList<VideoMarkChoice> All { get; } =
    [
        new(VideoMark.Downloaded, true, "MarkAll.Downloaded"),
        new(VideoMark.Downloaded, false, "MarkAll.NotDownloaded"),
        new(VideoMark.Watched, true, "MarkAll.Watched"),
        new(VideoMark.Watched, false, "MarkAll.Unwatched"),
        new(VideoMark.New, true, "MarkAll.New"),
        new(VideoMark.New, false, "MarkAll.NotNew"),
        new(VideoMark.Favourite, true, "MarkAll.Favourite"),
        new(VideoMark.Favourite, false, "MarkAll.NotFavourite"),
        new(VideoMark.WatchLater, true, "MarkAll.WatchLater"),
        new(VideoMark.WatchLater, false, "MarkAll.NotWatchLater"),
        new(VideoMark.Bookmarked, true, "MarkAll.Bookmarked"),
        new(VideoMark.Bookmarked, false, "MarkAll.NotBookmarked"),
        new(VideoMark.Archived, true, "MarkAll.Archived"),
        new(VideoMark.Archived, false, "MarkAll.NotArchived"),
        new(VideoMark.Missing, true, "MarkAll.Missing"),
        new(VideoMark.Missing, false, "MarkAll.NotMissing")
    ];
}

/// <summary>The videos of a row that has a menu for all of them.</summary>
internal static class VideoRows
{
    /// <summary>The videos of the row and its name; null for a row that holds no videos.</summary>
    /// <param name="recentSince">The start of the Recent view, for the menu of that system view.</param>
    /// <param name="onlyFolderVideos">For a library folder: only the videos put in the folder itself.</param>
    public static (LibraryFilter Scope, string Name)? Of(object? source, System.DateTime? recentSince = null, bool onlyFolderVideos = false) => source switch
    {
        LibrarySidebarItem { Channel: { } channel } => (new LibraryFilter { ChannelId = channel.Id }, channel.DisplayName),
        LibrarySidebarItem { Playlist: { } playlist } => (new LibraryFilter { PlaylistId = playlist.Id }, playlist.DisplayName),
        Channel channel => (new LibraryFilter { ChannelId = channel.Id }, channel.DisplayName),
        Playlist playlist => (new LibraryFilter { PlaylistId = playlist.Id }, playlist.DisplayName),
        FolderViewModel folder => (new LibraryFilter { LibraryFolderId = folder.Id, OnlyFolderVideos = onlyFolderVideos }, folder.Name),
        LibraryFolderSourceViewModel { IsChannel: true } row => (new LibraryFilter { ChannelId = row.Id }, row.Name),
        LibraryFolderSourceViewModel row => (new LibraryFilter { PlaylistId = row.Id }, row.Name),
        SystemViewItem view => (LibraryShowFilter.Apply(new LibraryFilter(), view.Show, System.DateTime.UtcNow, recentSince), view.Name),
        _ => null
    };
}

/// <summary>"Mark all videos as" chosen in the menu of a channel, a playlist, a library folder or a system view.</summary>
/// <param name="Source">The row the menu belongs to.</param>
/// <param name="Choice">The entry chosen.</param>
/// <param name="OnlyFolderVideos">For a library folder: only the videos put in the folder itself.</param>
public sealed record VideoMarkRequest(object? Source, VideoMarkChoice Choice, bool OnlyFolderVideos = false)
{
    /// <summary>The videos of the row and its name; null for a row that holds no videos.</summary>
    public (LibraryFilter Scope, string Name)? Target(System.DateTime? recentSince = null) => VideoRows.Of(Source, recentSince, OnlyFolderVideos);
}

/// <summary>An entry of the Descriptions menu: read them from the saved files, or clear them.</summary>
/// <param name="Source">The row the menu belongs to; null for the selected videos.</param>
/// <param name="Clear">Clear the descriptions instead of reading them.</param>
public sealed record DescriptionsRequest(object? Source, bool Clear);
