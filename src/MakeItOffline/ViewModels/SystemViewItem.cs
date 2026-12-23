using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// One system view in the Library section of the sidebar, like Tartube's system folders: New, Watch later, Bookmarks…
/// </summary>
public partial class SystemViewItem : ShownObject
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

    /// <summary>What the view holds; the Recent view's changes with its days in Settings.</summary>
    [ObservableProperty]
    private string _tip = string.Empty;

    /// <summary>The name screen readers and the test harness use, apart from the "All Videos" button.</summary>
    public string AutomationName => Loc.F("SystemViewItem.View", Name);

    [ObservableProperty]
    private int _count;

    /// <summary>Whether this view is the one shown.</summary>
    [ObservableProperty]
    private bool _isSelected;

    /// <summary>The views in the order the sidebar shows them.</summary>
    public static IReadOnlyList<SystemViewItem> CreateAll(int recentDays = LibraryShowFilter.DefaultRecentDays) =>
    [
        new(LibraryShow.All, Loc.T("SystemViewItem.AllVideos"), Loc.T("SystemViewItem.AllVideosInTheCurrent")),
        new(LibraryShow.NotDownloaded, Loc.T("Duplicates.NotDownloaded"), Loc.T("SystemViewItem.VideosWithoutALocalFile")),
        new(LibraryShow.New, Loc.T("Library.New"), Loc.T("SystemViewItem.DownloadsMarkedNewUntilYou")),
        new(LibraryShow.ContinueWatching, Loc.T("Library.ContinueWatching"), Loc.T("SystemViewItem.StartedButNotFinishedThe")),
        new(LibraryShow.WatchLater, Loc.T("Library.WatchLater"), Loc.T("SystemViewItem.VideosToWatchNextThe")),
        new(LibraryShow.Bookmarks, Loc.T("Library.Bookmarks"), Loc.T("SystemViewItem.VideosYouSavedForReference")),
        new(LibraryShow.Favorites, Loc.T("Library.Favorites"), Loc.T("SystemViewItem.VideosYouLikedOrThat")),
        new(LibraryShow.Unwatched, Loc.T("Library.Unwatched"), Loc.T("SystemViewItem.VideosNotWatchedYet")),
        new(LibraryShow.Recent, Loc.T("Library.Recent"), LibraryShowFilter.RecentTip(recentDays)),
        new(LibraryShow.Unsorted, Loc.T("Library.Unsorted"), Loc.T("SystemViewItem.VideosWithNoChannelAnd")),
        new(LibraryShow.Missing, Loc.T("Common.Missing"), Loc.T("SystemViewItem.VideosRemovedOnlineOrWhose")),
        new(LibraryShow.Livestreams, Loc.T("Common.Livestreams"), Loc.T("SystemViewItem.StreamsNotStartedOrLive")),
        new(LibraryShow.Archived, Loc.T("Library.Archived"), Loc.T("SystemViewItem.VideosYouArchived")),
        new(LibraryShow.VideoClips, Loc.T("Clips.VideoClips"), Loc.T("Clips.VideoClipsViewTip")),
        new(LibraryShow.Temporary, Loc.T("Library.Temporary"), Loc.T("SystemViewItem.TemporaryVideosEmptiedOnExit"))
    ];
}
