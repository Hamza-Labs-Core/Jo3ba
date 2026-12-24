using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What can have auto-delete on: a channel, a playlist or a library folder.</summary>
public enum AutoDeleteItemKind
{
    Channel,
    Playlist,
    Folder
}

/// <summary>
/// A channel, playlist or library folder with auto-delete on. <paramref name="OlderThanDays"/> is its own number of
/// days; null uses the default in Settings.
/// </summary>
public sealed record AutoDeleteItem(AutoDeleteItemKind Kind, int Id, string Name, int? OlderThanDays) : ShownRecord
{
    /// <summary>"channel", "playlist" or "library folder", within a sentence.</summary>
    public string KindText => Kind switch
    {
        AutoDeleteItemKind.Channel => Loc.T("AutoDeleteItem.Channel"),
        AutoDeleteItemKind.Playlist => Loc.T("AutoDeleteItem.Playlist"),
        _ => Loc.T("AutoDeleteItem.LibraryFolder")
    };

    /// <summary>"Channel Speaker", "Library folder Talks".</summary>
    public string Label => Loc.Text($"{Loc.T(Kind switch
    {
        AutoDeleteItemKind.Channel => "ClipboardNotification.Channel",
        AutoDeleteItemKind.Playlist => "ClipboardNotification.Playlist",
        _ => "ContainerDetails.LibraryFolder"
    })} {Name}");
}

/// <summary>
/// Where a video is: its channel, the playlists it is in, and the library folders that contain it: its own folder and
/// the folders its channel and its playlists are in.
/// </summary>
public sealed record VideoPlace(int? ChannelId, IReadOnlyCollection<int> PlaylistIds, IReadOnlyCollection<int> FolderIds);

/// <summary>A video auto-delete takes, the item that decided it, and the days that applied.</summary>
public sealed record AutoDeleteMatch(Video Video, AutoDeleteItem Item, int Days);

/// <summary>
/// The auto-delete settings with the channels, playlists and library folders that have it on. A video is deleted only
/// when one of them contains it. When several do, the longest number of days applies: the safest choice.
/// </summary>
public sealed class AutoDeleteRules
{
    private readonly Dictionary<(AutoDeleteItemKind, int), AutoDeleteItem> _items;

    private AutoDeleteRules(int defaultDays, bool onlyWatched, bool keepFavorites, IEnumerable<AutoDeleteItem> items,
        bool countFromUploadDate = false, bool removeFromLibraryOnly = false)
    {
        DefaultDays = defaultDays;
        OnlyWatched = onlyWatched;
        KeepFavorites = keepFavorites;
        CountFromUploadDate = countFromUploadDate;
        RemoveFromLibraryOnly = removeFromLibraryOnly;
        _items = new Dictionary<(AutoDeleteItemKind, int), AutoDeleteItem>();
        foreach (var item in items)
            _items[(item.Kind, item.Id)] = item;
    }

    public static AutoDeleteRules From(AppSettings settings, IEnumerable<AutoDeleteItem> items) =>
        new(settings.AutoDeleteOlderThanDays, settings.AutoDeleteOnlyWatched, settings.AutoDeleteKeepFavorites, items,
            settings.AutoDeleteCountFromUploadDate, settings.AutoDeleteRemoveFromLibraryOnly);

    /// <summary>Days after the download (or upload), for items without their own.</summary>
    public int DefaultDays { get; }

    /// <summary>The days count from the upload date; a video without one counts from its download.</summary>
    public bool CountFromUploadDate { get; }

    /// <summary>The videos are removed from the library and their files kept.</summary>
    public bool RemoveFromLibraryOnly { get; }

    /// <summary>
    /// The date a video's days count from: its upload (never the date of a file, which can be years ago), or when Jo3ba got its file, which for an imported one is later
    /// than its download.
    /// </summary>
    public DateTime? AgeDateOf(Video video) => CountFromUploadDate && video.KnownUploadDate is { } uploaded
        ? DateTime.SpecifyKind(uploaded, DateTimeKind.Utc)
        : video.FileAddedAt > video.DownloadedAt ? video.FileAddedAt : video.DownloadedAt;

    public bool OnlyWatched { get; }

    public bool KeepFavorites { get; }

    public IReadOnlyList<AutoDeleteItem> Items => _items.Values.ToList();

    public bool HasItems => _items.Count > 0;

    public IEnumerable<int> IdsOf(AutoDeleteItemKind kind) => _items.Keys.Where(k => k.Item1 == kind).Select(k => k.Item2);

    /// <summary>The days that apply to an item: its own, or the default.</summary>
    public int DaysOf(AutoDeleteItem item) => item.OlderThanDays is > 0 and var days ? days : DefaultDays;

    /// <summary>The fewest days of any item: no video downloaded after that can be deleted.</summary>
    public int ShortestDays => _items.Count == 0 ? 0 : _items.Values.Min(DaysOf);

    /// <summary>These rules with <paramref name="item"/> on too (its days replaced when it was on already).</summary>
    public AutoDeleteRules With(AutoDeleteItem item) =>
        new(DefaultDays, OnlyWatched, KeepFavorites, _items.Values.Where(i => (i.Kind, i.Id) != (item.Kind, item.Id)).Append(item),
            CountFromUploadDate, RemoveFromLibraryOnly);

    /// <summary>The item with auto-delete on that contains the video with the most days, or null when none does.</summary>
    public AutoDeleteItem? Decide(VideoPlace place)
    {
        var containing = new List<AutoDeleteItem>();
        if (place.ChannelId is int channelId && _items.TryGetValue((AutoDeleteItemKind.Channel, channelId), out var channel))
            containing.Add(channel);
        containing.AddRange(place.PlaylistIds.Distinct()
            .Select(id => _items.GetValueOrDefault((AutoDeleteItemKind.Playlist, id)))
            .OfType<AutoDeleteItem>());
        containing.AddRange(place.FolderIds.Distinct()
            .Select(id => _items.GetValueOrDefault((AutoDeleteItemKind.Folder, id)))
            .OfType<AutoDeleteItem>());

        return containing.OrderByDescending(DaysOf).ThenBy(i => i.Kind).ThenBy(i => i.Id).FirstOrDefault();
    }
}
