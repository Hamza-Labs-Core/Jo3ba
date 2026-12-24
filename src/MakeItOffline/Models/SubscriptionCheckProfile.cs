using System;
using System.Collections.Generic;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// A named set of ticks on the Subscriptions screen: channels, playlists and library folders, which stand for what is
/// in them. A set saved before folders could be ticked has none.
/// </summary>
public sealed record SubscriptionCheckProfile(Guid Id, string Name, List<int> ChannelIds, List<int> PlaylistIds, List<int>? FolderIds = null)
{
    public override string ToString() => Name;
}
