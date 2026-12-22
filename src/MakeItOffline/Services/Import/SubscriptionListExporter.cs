using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>The kinds of file the subscriptions can be exported to.</summary>
public enum SubscriptionExportFormat
{
    /// <summary>OPML, as YouTube and feed readers write it.</summary>
    Opml,

    /// <summary>A text file with one address per line.</summary>
    UrlList
}

/// <summary>What an export wrote: how many channels and playlists, and where.</summary>
public sealed record SubscriptionExportResult(int Channels, int Playlists, string Path)
{
    public string Message =>
        Loc.F("Subscriptions.ExportedTo",
            Channels == 1 ? Loc.T("Subscriptions.CountOneChannel") : Loc.F("Subscriptions.CountChannels", Channels),
            Playlists == 1 ? Loc.T("Subscriptions.CountOnePlaylist") : Loc.F("Subscriptions.CountPlaylists", Playlists),
            Path);
}

/// <summary>
/// Writes the subscribed channels and playlists as OPML or as a list of addresses. Both read back through
/// <see cref="SubscriptionListParser"/>. No database, no network.
/// </summary>
public static class SubscriptionListExporter
{
    private static readonly ILoggerService Logger = LoggerService.ForContext(nameof(SubscriptionListExporter));

    private const string FeedBase = "https://www.youtube.com/feeds/videos.xml";

    /// <summary>
    /// OPML in the form YouTube used to export: one <c>outline</c> per subscription with its video feed. A
    /// subscription that has no YouTube feed (another site, a channel known only by its handle) has its address as
    /// both <c>xmlUrl</c> and <c>htmlUrl</c>, which the importer reads back as that address.
    /// </summary>
    public static string ToOpml(IEnumerable<Channel> channels, IEnumerable<Playlist> playlists, DateTime? createdUtc = null)
    {
        var group = new XElement("outline",
            new XAttribute("text", "YouTube Subscriptions"),
            new XAttribute("title", "YouTube Subscriptions"));
        foreach (var channel in channels)
        {
            var id = ChannelIdOf(channel);
            group.Add(Outline(channel.Name, id != null ? $"{FeedBase}?channel_id={id}" : null, PageOf(channel)));
        }

        foreach (var playlist in playlists)
        {
            var id = PlaylistIdOf(playlist);
            group.Add(Outline(playlist.Name, id != null ? $"{FeedBase}?playlist_id={id}" : null, PageOf(playlist)));
        }

        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("opml",
                new XAttribute("version", "1.1"),
                new XElement("head",
                    new XElement("title", "Jo3ba subscriptions"),
                    new XElement("dateCreated", (createdUtc ?? DateTime.UtcNow).ToString("r"))),
                new XElement("body", group)));

        var builder = new StringBuilder();
        using (var writer = XmlWriter.Create(new Utf8StringWriter(builder), new XmlWriterSettings { Indent = true }))
        {
            document.Save(writer);
        }

        return builder.ToString();
    }

    /// <summary>One address per line: channels first, then playlists. Lines starting with # are notes.</summary>
    public static string ToUrlList(IEnumerable<Channel> channels, IEnumerable<Playlist> playlists)
    {
        var builder = new StringBuilder();
        builder.Append("# Jo3ba subscriptions: one address per line\n");
        foreach (var channel in channels)
            builder.Append(PageOf(channel)).Append('\n');

        foreach (var playlist in playlists)
            builder.Append(PageOf(playlist)).Append('\n');

        return builder.ToString();
    }

    /// <summary>The format a file name asks for: <c>.txt</c> is a list of addresses, anything else OPML.</summary>
    public static SubscriptionExportFormat FormatOf(string path) =>
        string.Equals(System.IO.Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase)
            ? SubscriptionExportFormat.UrlList
            : SubscriptionExportFormat.Opml;

    /// <summary>Writes the file, as UTF-8, and says what was written.</summary>
    public static async Task<SubscriptionExportResult> WriteFileAsync(
        string path, SubscriptionExportFormat format, IReadOnlyCollection<Channel> channels,
        IReadOnlyCollection<Playlist> playlists, CancellationToken cancellationToken = default)
    {
        var text = format == SubscriptionExportFormat.Opml ? ToOpml(channels, playlists) : ToUrlList(channels, playlists);
        var directory = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        await WholeFile.WriteAsync(path, async stream =>
        {
            await stream.WriteAsync(new UTF8Encoding(false).GetBytes(text), cancellationToken);
            return true;
        });
        Logger.LogInformation("Subscriptions exported: Format={Format}, Channels={Channels}, Playlists={Playlists}, Path={Path}",
            format, channels.Count, playlists.Count, path);
        return new SubscriptionExportResult(channels.Count, playlists.Count, path);
    }

    /// <summary>The channel's YouTube ID: the one it was saved with, else the one in its address.</summary>
    private static string? ChannelIdOf(Channel channel) =>
        SubscriptionUrls.IsChannelId(channel.ChannelId) ? channel.ChannelId : SubscriptionUrls.ChannelIdOf(channel.Url);

    private static string? PlaylistIdOf(Playlist playlist) =>
        IsYouTube(playlist.Url) ? SubscriptionUrls.PlaylistIdOf(playlist.Url) : null;

    /// <summary>The address written for a channel: by its ID when it has one, so the importer matches it.</summary>
    private static string PageOf(Channel channel) =>
        ChannelIdOf(channel) is { } id ? SubscriptionUrls.ChannelUrl(id) : channel.Url.Trim();

    private static string PageOf(Playlist playlist) =>
        PlaylistIdOf(playlist) is { } id ? $"https://www.youtube.com/playlist?list={id}" : playlist.Url.Trim();

    private static XElement Outline(string? name, string? feed, string page)
    {
        var title = string.IsNullOrWhiteSpace(name) ? page : name.Trim();
        return new XElement("outline",
            new XAttribute("text", title),
            new XAttribute("title", title),
            new XAttribute("type", "rss"),
            new XAttribute("xmlUrl", feed ?? page),
            new XAttribute("htmlUrl", page));
    }

    private static bool IsYouTube(string url) =>
        url.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) || url.Contains("youtu.be", StringComparison.OrdinalIgnoreCase);

    /// <summary>A writer that says UTF-8 in the XML declaration, though it writes to a string.</summary>
    private sealed class Utf8StringWriter(StringBuilder builder) : StringWriter(builder)
    {
        public override Encoding Encoding => new UTF8Encoding(false);
    }
}
