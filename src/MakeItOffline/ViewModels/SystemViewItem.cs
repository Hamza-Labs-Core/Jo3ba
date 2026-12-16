using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// One system view in the Library section of the sidebar, like Tartube's system folders: New, Watch later, Bookmarks…
/// </summary>
public partial class SystemViewItem : ObservableObject
{
    public SystemViewItem(LibraryShow show, string name, string tip)
    {
        Show = show;
        Name = name;
        Tip = tip;
    }

    /// <summary>The "Show" choice this view sets.</summary>
    public LibraryShow Show { get; }

    public string Name { get; }

    public string Tip { get; }

    /// <summary>The name screen readers and the test harness use, apart from the "All Videos" button.</summary>
    public string AutomationName => $"{Name} view";

    [ObservableProperty]
    private int _count;

    /// <summary>Whether this view is the one shown.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>The views in the order the sidebar shows them.</summary>
    public static IReadOnlyList<SystemViewItem> CreateAll() =>
    [
        new(LibraryShow.All, Loc.T("SystemViewItem.AllVideos"), Loc.T("SystemViewItem.AllVideosInTheCurrent")),
        new(LibraryShow.NotDownloaded, Loc.T("Duplicates.NotDownloaded"), Loc.T("SystemViewItem.VideosWithoutALocalFile")),
        new(LibraryShow.New, "New", Loc.T("SystemViewItem.DownloadsMarkedNewUntilYou")),
        new(LibraryShow.ContinueWatching, Loc.T("Library.ContinueWatching"), Loc.T("SystemViewItem.StartedButNotFinishedThe")),
        new(LibraryShow.WatchLater, Loc.T("Library.WatchLater"), Loc.T("SystemViewItem.VideosToWatchNextThe")),
        new(LibraryShow.Bookmarks, "Bookmarks", Loc.T("SystemViewItem.VideosYouSavedForReference")),
        new(LibraryShow.Favorites, "Favorites", Loc.T("SystemViewItem.VideosYouLikedOrThat")),
        new(LibraryShow.Unwatched, "Unwatched", Loc.T("SystemViewItem.VideosNotWatchedYet")),
        new(LibraryShow.Recent, "Recent", Loc.F("SystemViewItem.DownloadedInTheLastDays", LibraryShowFilter.RecentDays)),
        new(LibraryShow.Unsorted, "Unsorted", Loc.T("SystemViewItem.VideosWithNoChannelAnd")),
        new(LibraryShow.Missing, "Missing", Loc.T("SystemViewItem.VideosRemovedOnlineOrWhose"))
    ];
}
