using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MakeItOffline.Avalonia.Models.Import;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Reads lists of subscriptions: Google Takeout's <c>subscriptions.csv</c> (in any language), Tartube's
/// CSV export, OPML exports of other apps, and plain lists of addresses, one per line. No database, no network.
/// </summary>
public static class SubscriptionListParser
{
    private static readonly ILoggerService Logger = LoggerService.ForContext(nameof(SubscriptionListParser));

    /// <summary>
    /// The channels and playlists in <paramref name="content"/>, in order and without repeats, and the lines that
    /// are neither. <paramref name="fileName"/> only helps tell an OPML file from a list.
    /// </summary>
    public static SubscriptionList Parse(string content, string? fileName)
    {
        var text = (content ?? string.Empty).TrimStart('﻿');
        var isOpml = text.TrimStart().StartsWith('<')
                     || fileName?.EndsWith(".opml", StringComparison.OrdinalIgnoreCase) == true
                     || fileName?.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) == true;
        var candidates = new List<SubscriptionCandidate>();
        var unreadable = new List<UnreadableLine>();
        if (!isOpml && LibraryListFormat.TryReadCsv(text) is { } own)
        {
            // Jo3ba's own spreadsheet: its videos and folders are no subscriptions, nor are channels that only have videos in it
            candidates.AddRange(own.Channels.Where(c => c.IsSubscribed).Select(c => FromAddress(c.Url, 0, c.Name) with { Kind = SubscriptionKind.Channel }));
            candidates.AddRange(own.Playlists.Where(p => p.IsSubscribed).Select(p => new SubscriptionCandidate(SubscriptionKind.Playlist, p.Url, null, p.Name)));
        }
        else if (isOpml)
            ReadOpml(text, candidates, unreadable);
        else
            ReadLines(text, candidates, unreadable);

        var merged = Deduplicate(candidates);
        Logger.LogInformation(
            "Subscription list read: File={File}, Format={Format}, Channels={Channels}, Playlists={Playlists}, Repeats={Repeats}, Unreadable={Unreadable}",
            fileName ?? "(pasted)", isOpml ? "OPML" : "lines", merged.Count(c => c.Kind == SubscriptionKind.Channel),
            merged.Count(c => c.Kind == SubscriptionKind.Playlist), candidates.Count - merged.Count, unreadable.Count);
        return new SubscriptionList(merged, unreadable);
    }

    /// <summary>
    /// One candidate per address, in order and without repeats. Text that is not an address still becomes a
    /// candidate, so that adding it reports it as not valid.
    /// </summary>
    public static IReadOnlyList<SubscriptionCandidate> FromUrls(IEnumerable<string> urls) =>
        Deduplicate(urls.Select(url => FromAddress(url.Trim(), 0)).ToList());

    /// <summary>A candidate for one address typed by the user, who says what it is, its name and its library folder.</summary>
    public static SubscriptionCandidate FromLine(string url, SubscriptionKind kind, string? name, int? libraryFolderId)
    {
        var address = url.Trim();
        var candidate = kind == SubscriptionKind.Playlist
            ? new SubscriptionCandidate(SubscriptionKind.Playlist, address)
            : new SubscriptionCandidate(SubscriptionKind.Channel, SubscriptionUrls.NormalizeChannelUrl(address), SubscriptionUrls.ChannelIdOf(address));
        return candidate with { CustomName = name, LibraryFolderId = libraryFolderId };
    }

    /// <summary>A candidate for one address: a playlist or a channel, with the channel ID when the address has it.</summary>
    private static SubscriptionCandidate FromAddress(string url, int line, string? title = null)
    {
        if (SubscriptionUrls.IsPlaylistUrl(url))
            return new SubscriptionCandidate(SubscriptionKind.Playlist, url, null, title, line);
        return new SubscriptionCandidate(SubscriptionKind.Channel, SubscriptionUrls.NormalizeChannelUrl(url),
            SubscriptionUrls.ChannelIdOf(url), title, line);
    }

    private static void ReadLines(string text, List<SubscriptionCandidate> candidates, List<UnreadableLine> unreadable)
    {
        var lines = text.Split('\n');
        var separator = CsvText.DetectSeparator(lines);
        var firstContentLine = true;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].TrimEnd('\r').Trim();
            var number = index + 1;
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var isFirst = firstContentLine;
            firstContentLine = false;
            var fields = CsvText.Split(line, separator);
            // Tartube's own export begins each row with what it is; its videos and folders are no subscriptions
            if (fields.Count > 2 && fields[0] is "video" or "folder")
                continue;
            if (fields.Count > 2 && fields[0] is "channel" or "playlist")
                fields.RemoveAt(0);
            if (fields.Count == 1)
            {
                var single = fields[0];
                if (SubscriptionUrls.IsWebAddress(single))
                    candidates.Add(FromAddress(single, number));
                else if (SubscriptionUrls.IsChannelId(single))
                    candidates.Add(new SubscriptionCandidate(SubscriptionKind.Channel, SubscriptionUrls.ChannelUrl(single), single, null, number));
                else
                    unreadable.Add(new UnreadableLine(number, line));
                continue;
            }

            // A row of a table: the columns are told apart by what they hold, since the header can be in any language
            var id = fields.FirstOrDefault(SubscriptionUrls.IsChannelId);
            var url = fields.FirstOrDefault(SubscriptionUrls.IsWebAddress);
            var title = fields.FirstOrDefault(f => f.Length > 0 && f != id && f != url);
            if (url != null && SubscriptionUrls.IsPlaylistUrl(url))
            {
                candidates.Add(new SubscriptionCandidate(SubscriptionKind.Playlist, url, null, title, number));
                continue;
            }

            id ??= SubscriptionUrls.ChannelIdOf(url);
            if (id != null)
            {
                candidates.Add(new SubscriptionCandidate(SubscriptionKind.Channel, SubscriptionUrls.ChannelUrl(id), id, title, number));
            }
            else if (url != null)
            {
                candidates.Add(FromAddress(url, number, title));
            }
            else if (!isFirst)
            {
                // The first row without an ID or an address is the header
                unreadable.Add(new UnreadableLine(number, line));
            }
        }
    }

    private static void ReadOpml(string text, List<SubscriptionCandidate> candidates, List<UnreadableLine> unreadable)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(text, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            Logger.LogWarning("OPML could not be read: Line={Line}, Error={Error}", ex.LineNumber, ex.Message);
            unreadable.Add(new UnreadableLine(Math.Max(1, ex.LineNumber), $"Not readable as OPML: {ex.Message}"));
            return;
        }

        foreach (var outline in document.Descendants().Where(e => e.Name.LocalName == "outline"))
        {
            var feed = (string?)outline.Attribute("xmlUrl");
            if (string.IsNullOrWhiteSpace(feed))
                continue; // A folder of feeds

            var line = ((IXmlLineInfo)outline).HasLineInfo() ? ((IXmlLineInfo)outline).LineNumber : 0;
            var title = (string?)outline.Attribute("title") ?? (string?)outline.Attribute("text");
            var channelId = SubscriptionUrls.ChannelIdOf(feed);
            var playlistId = feed.Contains("youtube.com", StringComparison.OrdinalIgnoreCase)
                ? QueryValue(feed, "playlist_id")
                : null;
            if (channelId != null)
                candidates.Add(new SubscriptionCandidate(SubscriptionKind.Channel, SubscriptionUrls.ChannelUrl(channelId), channelId, title, line));
            else if (playlistId != null)
                candidates.Add(new SubscriptionCandidate(SubscriptionKind.Playlist,
                    $"https://www.youtube.com/playlist?list={playlistId}", null, title, line));
            else if (IsPageItself(feed, (string?)outline.Attribute("htmlUrl")))
                // Jo3ba writes a subscription without a YouTube feed with its address as both the feed and the page
                candidates.Add(FromAddress(feed.Trim(), line, title));
            else
                unreadable.Add(new UnreadableLine(line, $"{title} ({feed})".Trim()));
        }
    }

    /// <summary>Whether an outline's feed and page are the same web address, so the address itself is the subscription.</summary>
    private static bool IsPageItself(string feed, string? page) =>
        SubscriptionUrls.IsWebAddress(feed) && page != null && string.Equals(feed.Trim(), page.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? QueryValue(string url, string name)
    {
        var query = url.Split('?', 2).ElementAtOrDefault(1);
        return query?.Split('&')
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0] == name && pair[1].Length > 0)
            .Select(pair => Uri.UnescapeDataString(pair[1]))
            .FirstOrDefault();
    }

    /// <summary>Keeps the first of each channel (by its ID, else its address) and each playlist (by its address).</summary>
    public static IReadOnlyList<SubscriptionCandidate> Deduplicate(IReadOnlyList<SubscriptionCandidate> candidates)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<SubscriptionCandidate>();
        foreach (var candidate in candidates)
        {
            var key = candidate.ChannelId != null ? "id:" + candidate.ChannelId : "url:" + SubscriptionUrls.Key(candidate.Url);
            if (seen.Add(key))
                kept.Add(candidate);
        }

        return kept;
    }

    /// <summary>Reads a subscription list file; the encoding is taken from its byte order mark, else UTF-8.</summary>
    public static async System.Threading.Tasks.Task<SubscriptionList> ReadFileAsync(string path) =>
        Parse(await File.ReadAllTextAsync(path, Encoding.UTF8), Path.GetFileName(path));
}
