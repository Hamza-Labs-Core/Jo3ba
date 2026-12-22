using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A check saw a stream of the library change: which video, and its live status before and after.</summary>
public sealed record LivestreamChange(int VideoId, VideoLiveStatus From, VideoLiveStatus To);

/// <summary>One video of a feed.</summary>
public sealed record FeedEntry(string Url, string? Title, DateTime? PublishedUtc);

/// <summary>
/// Reads the RSS or Atom feed of a channel or playlist. A channel's feed names a new stream even when the list a check
/// reads leaves it out, for example because the address is the channel's Videos tab.
/// </summary>
internal sealed class LivestreamFeedReader
{
    private const string FeedBase = "https://www.youtube.com/feeds/videos.xml";
    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private readonly Func<string, string?, string?, CancellationToken, Task<string?>> _read;
    private readonly ILoggerService _logger = LoggerService.ForContext<LivestreamFeedReader>();

    /// <summary>Reads nothing.</summary>
    public static readonly LivestreamFeedReader None = new((_, _, _, _) => Task.FromResult<string?>(null));

    /// <summary>Reads through the route of the channel or playlist, like its pictures.</summary>
    public LivestreamFeedReader(VideoThumbnailSaver web)
        : this(web.ReadTextAsync)
    {
    }

    /// <param name="read">Address, VPN route and the route that last worked, to the text at that address.</param>
    internal LivestreamFeedReader(Func<string, string?, string?, CancellationToken, Task<string?>> read) => _read = read;

    /// <summary>YouTube's feed of a channel; null for a channel of another site or one without a known ID.</summary>
    public static string? DefaultFeed(Channel channel)
    {
        var id = SubscriptionUrls.IsChannelId(channel.ChannelId) ? channel.ChannelId : SubscriptionUrls.ChannelIdOf(channel.Url);
        return id == null ? null : $"{FeedBase}?channel_id={id}";
    }

    /// <summary>YouTube's feed of a playlist; null for one of another site.</summary>
    public static string? DefaultFeed(Playlist playlist) =>
        IsYouTube(playlist.Url) && SubscriptionUrls.PlaylistIdOf(playlist.Url) is { } id ? $"{FeedBase}?playlist_id={id}" : null;

    /// <summary>The feed to store: null when it is empty or the site's own, so that it follows the address.</summary>
    public static string? ToStore(string? feedUrl, string? defaultFeed)
    {
        var address = feedUrl?.Trim();
        return string.IsNullOrEmpty(address) || address.Equals(defaultFeed, StringComparison.OrdinalIgnoreCase) ? null : address;
    }

    internal static bool IsYouTube(string url) =>
        url.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) || url.Contains("youtu.be", StringComparison.OrdinalIgnoreCase);

    /// <summary>The entries of a feed, or null when it could not be read. Never fails the check.</summary>
    public async Task<IReadOnlyList<FeedEntry>?> ReadAsync(string url, string? vpnRoute, string? workingRoute, CancellationToken cancellationToken)
    {
        try
        {
            var text = await _read(url, vpnRoute, workingRoute, cancellationToken);
            if (text == null)
                return null;
            var entries = Parse(text);
            _logger.LogDebug("Feed read: Url={Url}, Entries={Count}", url, entries.Count);
            return entries;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Could not read the feed {Url}: {Error}", url, ex.Message);
            return null;
        }
    }

    /// <summary>Reads Atom entries (YouTube) and RSS items (most other sites).</summary>
    /// <exception cref="XmlException">The text is not XML.</exception>
    internal static IReadOnlyList<FeedEntry> Parse(string text)
    {
        using var reader = XmlReader.Create(new StringReader(text.TrimStart('\uFEFF', ' ', '\r', '\n')),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        var document = XDocument.Load(reader);

        var atom = document.Descendants(Atom + "entry").Select(entry => (
            Url: entry.Elements(Atom + "link")
                .Where(link => (string?)link.Attribute("rel") is null or "alternate")
                .Select(link => (string?)link.Attribute("href")).FirstOrDefault(),
            Title: (string?)entry.Element(Atom + "title"),
            Date: (string?)entry.Element(Atom + "published") ?? (string?)entry.Element(Atom + "updated")));
        var rss = document.Descendants().Where(item => item.Name.LocalName == "item").Select(item => (
            Url: Child(item, "link"),
            Title: Child(item, "title"),
            Date: Child(item, "pubDate") ?? Child(item, "date")));

        return atom.Concat(rss)
            .Where(entry => SubscriptionUrls.IsWebAddress(entry.Url?.Trim() ?? string.Empty))
            .Select(entry => new FeedEntry(entry.Url!.Trim(), entry.Title?.Trim(), ParseDate(entry.Date)))
            .DistinctBy(entry => entry.Url)
            .ToList();
    }

    private static string? Child(XElement item, string name) =>
        item.Elements().FirstOrDefault(element => element.Name.LocalName == name)?.Value;

    private static DateTime? ParseDate(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) ? date.UtcDateTime : null;
}
