using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>What part of a channel a source is: one of its tabs, or one of its playlists.</summary>
public enum ChannelSourceKind
{
    Videos,
    Shorts,
    Streams,
    Playlist
}

/// <summary>Which parts of a channel to list.</summary>
[Flags]
public enum ChannelSourceKinds
{
    None = 0,
    Videos = 1,
    Shorts = 2,
    Streams = 4,
    Playlists = 8,
    All = Videos | Shorts | Streams | Playlists
}

/// <summary>
/// A tab or a playlist of a channel that can be added as its own playlist subscription, under the channel.
/// </summary>
public sealed partial class ChannelSource(ChannelSourceKind kind, string title, string url, string? playlistId) : ObservableObject
{
    public ChannelSourceKind Kind { get; } = kind;

    /// <summary>"Shorts", or the playlist's title.</summary>
    public string Title { get; } = title;

    public string Url { get; } = url;

    /// <summary>The playlist's ID (<c>PL…</c>); null for a tab.</summary>
    public string? PlaylistId { get; } = playlistId;

    public bool IsTab => Kind != ChannelSourceKind.Playlist;

    /// <summary>The channel's name as the site gave it when the tab was listed; used while the channel has no name yet.</summary>
    public string? ChannelName { get; init; }

    /// <summary>Already a subscription: shown, but it can't be chosen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChoose), nameof(Label))]
    private bool _alreadyAdded;

    [ObservableProperty]
    private bool _isChosen;

    public bool CanChoose => !AlreadyAdded;

    /// <summary>What the list shows: "Shorts (tab)", "Mix", "Mix (already subscribed)".</summary>
    public string Label
    {
        get
        {
            var name = IsTab ? Loc.F("ChannelSources.TabLabel", Title) : Title;
            return AlreadyAdded ? Loc.F("ChannelSources.AlreadyAddedLabel", name) : name;
        }
    }

    /// <summary>The kinds to list for a set of choices.</summary>
    public static ChannelSourceKinds KindsOf(bool videos, bool shorts, bool streams, bool playlists) =>
        (videos ? ChannelSourceKinds.Videos : 0) | (shorts ? ChannelSourceKinds.Shorts : 0) |
        (streams ? ChannelSourceKinds.Streams : 0) | (playlists ? ChannelSourceKinds.Playlists : 0);
}

/// <summary>
/// What a channel has: the tabs and playlists that can be added, and what could not be read, one line each
/// (for example "Shorts: … This channel does not have a shorts tab").
/// </summary>
public sealed record ChannelSourceListing(IReadOnlyList<ChannelSource> Sources, IReadOnlyList<string> Problems);

/// <summary>What adding a channel's tabs and playlists did, by title. A failure is "title: error".</summary>
public sealed record ChannelSourcesAddResult(
    IReadOnlyList<string> Added,
    IReadOnlyList<string> AlreadyAdded,
    IReadOnlyList<string> Failed)
{
    /// <summary>"2 added, 1 already subscribed, 1 failed"; "Nothing was added" when the list was empty.</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (Added.Count > 0)
                parts.Add(Loc.F("ChannelSources.CountAdded", Added.Count));
            if (AlreadyAdded.Count > 0)
                parts.Add(Loc.F("ChannelSources.CountAlreadyAdded", AlreadyAdded.Count));
            if (Failed.Count > 0)
                parts.Add(Loc.F("ChannelSources.CountFailed", Failed.Count));
            return parts.Count == 0 ? Loc.T("ChannelSources.NothingAdded") : string.Join(", ", parts);
        }
    }

    /// <summary>One line per tab or playlist.</summary>
    public string Details => string.Join(Environment.NewLine,
        Added.Select(a => Loc.F("ChannelSources.LineAdded", a))
            .Concat(AlreadyAdded.Select(a => Loc.F("ChannelSources.LineAlreadyAdded", a)))
            .Concat(Failed.Select(f => Loc.F("ChannelSources.LineFailed", f))));
}
