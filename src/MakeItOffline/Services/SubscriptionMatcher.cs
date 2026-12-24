using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Finds the channel or playlist of the library a candidate is, from one read of all of them, so that a list of
/// a thousand subscriptions needs no query per row. Channels match by channel ID, then by any of their addresses;
/// playlists by playlist ID or address. Names are only compared to warn, never to merge.
/// </summary>
internal sealed class SubscriptionMatcher
{
    private readonly Dictionary<string, Channel> _channelsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Channel> _channelsByUrl = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Channel> _channelsByName = new(StringComparer.InvariantCultureIgnoreCase);
    private readonly Dictionary<string, Playlist> _playlistsById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Playlist> _playlistsByUrl = new(StringComparer.Ordinal);

    public SubscriptionMatcher(IEnumerable<Channel> channels, IEnumerable<Playlist> playlists)
    {
        foreach (var channel in channels)
            Register(channel);
        foreach (var playlist in playlists)
            Register(playlist);
    }

    /// <summary>The channel matched, and whether the candidate's address is already one of its addresses.</summary>
    public (Channel? Channel, bool KnowsUrl) FindChannel(SubscriptionCandidate candidate)
    {
        var key = SubscriptionUrls.Key(candidate.Url);
        var id = candidate.ChannelId ?? SubscriptionUrls.ChannelIdOf(candidate.Url);
        if (id != null && _channelsById.TryGetValue(id, out var byId))
            return (byId, byId.AllUrls.Any(u => SubscriptionUrls.Key(u) == key));
        return _channelsByUrl.TryGetValue(key, out var byUrl) ? (byUrl, true) : (null, false);
    }

    public Playlist? FindPlaylist(SubscriptionCandidate candidate)
    {
        var id = SubscriptionUrls.PlaylistIdOf(candidate.Url);
        if (id != null && _playlistsById.TryGetValue(id, out var byId))
            return byId;
        return _playlistsByUrl.GetValueOrDefault(SubscriptionUrls.Key(candidate.Url));
    }

    /// <summary>A channel of the library with the candidate's name, to warn that it may be the same one.</summary>
    public Channel? FindSameName(SubscriptionCandidate candidate) =>
        string.IsNullOrWhiteSpace(candidate.Title) ? null : _channelsByName.GetValueOrDefault(ArabicMarks.Without(candidate.Title.Trim()));

    /// <summary>What adding the candidate would do.</summary>
    public SubscriptionMatch Match(SubscriptionCandidate candidate)
    {
        if (!SubscriptionUrls.IsWebAddress(candidate.Url))
            return new SubscriptionMatch(candidate, MatchState.Invalid);

        if (candidate.Kind == SubscriptionKind.Playlist)
        {
            var playlist = FindPlaylist(candidate);
            return playlist == null
                ? new SubscriptionMatch(candidate, MatchState.New)
                : new SubscriptionMatch(candidate, playlist.IsSubscribed ? MatchState.AlreadySubscribed : MatchState.Resubscribe, playlist.Name);
        }

        var (channel, knowsUrl) = FindChannel(candidate);
        if (channel == null)
            return new SubscriptionMatch(candidate, MatchState.New, PossibleDuplicateOf: FindSameName(candidate)?.Name);
        if (!channel.IsSubscribed)
            return new SubscriptionMatch(candidate, MatchState.Resubscribe, channel.Name);
        return new SubscriptionMatch(candidate, knowsUrl ? MatchState.AlreadySubscribed : MatchState.Merge, channel.Name);
    }

    /// <summary>Remembers a channel, or the new addresses of one, so later rows of the same list find it.</summary>
    public void Register(Channel channel)
    {
        if (!string.IsNullOrWhiteSpace(channel.ChannelId))
            _channelsById.TryAdd(channel.ChannelId, channel);
        foreach (var url in channel.AllUrls)
        {
            _channelsByUrl.TryAdd(SubscriptionUrls.Key(url), channel);
            var id = SubscriptionUrls.ChannelIdOf(url);
            if (id != null)
                _channelsById.TryAdd(id, channel);
        }

        if (!string.IsNullOrWhiteSpace(channel.Name))
            _channelsByName.TryAdd(ArabicMarks.Without(channel.Name.Trim()), channel);
    }

    public void Register(Playlist playlist)
    {
        var id = playlist.PlaylistId ?? SubscriptionUrls.PlaylistIdOf(playlist.Url);
        if (!string.IsNullOrWhiteSpace(id))
            _playlistsById.TryAdd(id, playlist);
        _playlistsByUrl.TryAdd(SubscriptionUrls.Key(playlist.Url), playlist);
    }
}
