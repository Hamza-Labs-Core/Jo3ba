using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The addresses of a YouTube channel's tabs (Videos, Shorts, Live) and of its list of playlists. yt-dlp reads each
/// tab as a playlist of its own, so each one can be a subscription.
/// </summary>
public static partial class ChannelTabs
{
    private const string YouTube = "https://www.youtube.com/";

    /// <summary>
    /// The channel's address without a tab, as <c>https://www.youtube.com/@name</c> (or <c>/channel/UC…</c>,
    /// <c>/c/name</c>, <c>/user/name</c>); null when the address is not a YouTube channel.
    /// </summary>
    public static string? BaseUrl(string? url)
    {
        var match = ChannelAddress().Match(url?.Trim() ?? string.Empty);
        return match.Success ? YouTube + match.Groups["path"].Value : null;
    }

    /// <summary>Whether the channel's tabs and playlists can be listed.</summary>
    public static bool IsSupported(string? url) => BaseUrl(url) != null;

    /// <summary>Whether the address is a YouTube channel's own, not one of its tabs: yt-dlp lists its tabs.</summary>
    public static bool IsHome(string? url)
    {
        var match = ChannelAddress().Match(url?.Trim() ?? string.Empty);
        return match.Success && match.Groups["tab"].Value.ToLowerInvariant() is "" or "featured";
    }

    /// <summary>The first of a channel's addresses that is a YouTube channel, else its <c>UC…</c> ID's address.</summary>
    public static string? BaseUrlOf(IEnumerable<string> urls, string? channelId)
    {
        var fromUrl = urls.Select(BaseUrl).FirstOrDefault(u => u != null);
        if (fromUrl != null)
            return fromUrl;
        var id = urls.Select(SubscriptionUrls.ChannelIdOf).FirstOrDefault(i => i != null)
            ?? (SubscriptionUrls.IsChannelId(channelId) ? channelId : null);
        return id == null ? null : SubscriptionUrls.ChannelUrl(id);
    }

    /// <summary>The address of one of the channel's tabs.</summary>
    public static string TabUrl(string channelUrl, ChannelSourceKind tab) => tab switch
    {
        ChannelSourceKind.Videos => Under(channelUrl, "videos"),
        ChannelSourceKind.Shorts => Under(channelUrl, "shorts"),
        ChannelSourceKind.Streams => Under(channelUrl, "streams"),
        _ => throw new ArgumentOutOfRangeException(nameof(tab), tab, "A playlist is not a tab")
    };

    /// <summary>The address of the channel's list of playlists.</summary>
    public static string PlaylistsUrl(string channelUrl) => Under(channelUrl, "playlists");

    /// <summary>The address of a playlist from its ID.</summary>
    public static string PlaylistUrl(string playlistId) => YouTube + "playlist?list=" + playlistId;

    /// <summary>The tab a channel address points at (Videos, Shorts or Live), or null.</summary>
    public static ChannelSourceKind? TabOf(string? url)
    {
        var match = ChannelAddress().Match(url?.Trim() ?? string.Empty);
        return match.Groups["tab"].Value.ToLowerInvariant() switch
        {
            "videos" => ChannelSourceKind.Videos,
            "shorts" => ChannelSourceKind.Shorts,
            "streams" => ChannelSourceKind.Streams,
            _ => null
        };
    }

    /// <summary>Whether two addresses are the same tab or playlist (scheme, www, case and a last slash aside).</summary>
    public static bool SameSource(string a, string b) =>
        string.Equals(SubscriptionUrls.Key(a), SubscriptionUrls.Key(b), StringComparison.Ordinal);

    /// <summary>
    /// Gives a channel other addresses. Its ID names the feed that is read for new streams, so it follows the first one:
    /// an address without an ID, such as @name, leaves it to the next check, unless it is still the same channel.
    /// </summary>
    public static void SetAddresses(Channel channel, IReadOnlyList<string> urls)
    {
        if (SubscriptionUrls.ChannelIdOf(urls[0]) is { } id)
            channel.ChannelId = id;
        else if (!SameSource(BaseUrl(channel.Url) ?? channel.Url, BaseUrl(urls[0]) ?? urls[0]))
            channel.ChannelId = null;
        channel.Url = urls[0];
        channel.ExtraUrls = urls.Count > 1 ? string.Join("\n", urls.Skip(1)) : null;
    }

    private static string Under(string channelUrl, string tab) =>
        (BaseUrl(channelUrl) ?? throw new ArgumentException("Not a YouTube channel address: " + channelUrl, nameof(channelUrl))) + "/" + tab;

    [GeneratedRegex(
        @"^https?://(?:www\.|m\.)?youtube\.com/(?<path>@[^/?#\s]+|channel/UC[\w-]{22}|c/[^/?#\s]+|user/[^/?#\s]+)" +
        @"(?:/(?<tab>featured|videos|shorts|streams|live|playlists|community|podcasts|releases|about|channels|store|search)?)?/?(?:[?#].*)?$",
        RegexOptions.IgnoreCase)]
    private static partial Regex ChannelAddress();
}
