using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// A library folder on the Subscriptions screen, ticked for a run like a channel or playlist. It stands for the
/// channels and playlists in it and its subfolders.
/// </summary>
public sealed partial class SubscriptionFolderRow(int id, string name, int depth, int channelCount, int playlistCount) : ShownObject
{
    public int Id { get; } = id;

    public string Name { get; } = name;

    /// <summary>How many folders it is in; its row is set in that far.</summary>
    public int Depth { get; } = depth;

    public Thickness Indent => new(Depth * 20, 0, 0, 0);

    public int ChannelCount { get; } = channelCount;

    public int PlaylistCount { get; } = playlistCount;

    /// <summary>What a run of it covers, e.g. "3 channel(s), 1 playlist(s)".</summary>
    public string Contents => Loc.F("Subscriptions.FolderContents", ChannelCount, PlaylistCount);

    [ObservableProperty] private bool _isCheckedForRun;
}
