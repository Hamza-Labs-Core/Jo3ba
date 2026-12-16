using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;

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
        new(LibraryShow.All, "All videos", "All videos in the current selection and search"),
        new(LibraryShow.NotDownloaded, "Not downloaded", "Videos without a local file that are not marked downloaded"),
        new(LibraryShow.New, "New", "Downloads marked new until you watch them or clear the mark"),
        new(LibraryShow.ContinueWatching, "Continue watching", "Started but not finished, the most recently played first"),
        new(LibraryShow.WatchLater, "Watch later", "Videos to watch next, the oldest added first (Tartube: Waiting)"),
        new(LibraryShow.Bookmarks, "Bookmarks", "Videos you saved for reference, independent of Favorites"),
        new(LibraryShow.Favorites, "Favorites", "Videos you liked or that were marked automatically by a favorite channel"),
        new(LibraryShow.Unwatched, "Unwatched", "Videos not watched yet"),
        new(LibraryShow.Recent, "Recent", $"Downloaded in the last {LibraryShowFilter.RecentDays} days, including watched videos"),
        new(LibraryShow.Unsorted, "Unsorted", "Videos with no channel and no library folder"),
        new(LibraryShow.Missing, "Missing", "Videos removed online or whose local file is missing on disk"),
        new(LibraryShow.Livestreams, "Livestreams", "Streams that have not started yet or are live now"),
        new(LibraryShow.Archived, "Archived", "Videos you archived. Auto-delete keeps them")
    ];
}
