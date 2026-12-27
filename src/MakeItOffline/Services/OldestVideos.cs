using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Reads the "Oldest" list of a YouTube channel's tab. The "Latest" list, the only one yt-dlp reads, ends early on
/// channels with tens of thousands of videos, so their oldest videos are in no list a check gets.
/// </summary>
internal sealed partial class OldestVideos(HttpClient client, ILoggerService logger)
{
    /// <summary>Shorter lists are taken as complete: it takes a request or two to find out.</summary>
    internal const int MinListed = 1000;

    /// <summary>Pages of about 30 videos; only stops a list that never ends.</summary>
    private const int MaxPages = 5000;

    private const string Address = "https://www.youtube.com/youtubei/v1/browse?prettyPrint=false";
    private const string Marker = "youtube:oldest";

    /// <summary>The wait before a page is asked for again.</summary>
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Whether the entry was only found through the "Oldest" list.</summary>
    public static bool IsFrom(VideoData entry) => entry.Extractor == Marker;

    /// <summary>
    /// Adds the videos that are not in <paramref name="known"/> to <paramref name="found"/>, oldest first, up to the first
    /// page with only known ones: from there on the other list has them. What was found stays there when a page fails.
    /// </summary>
    /// <param name="progress">Told the number of videos found so far, now and then.</param>
    /// <exception cref="HttpRequestException">A page could not be read.</exception>
    public async Task ReadAsync(string channelId, ChannelSourceKind tab, IReadOnlySet<string> known, List<VideoData> found,
        Action<int>? progress, CancellationToken cancellationToken)
    {
        var parameters = tab switch
        {
            ChannelSourceKind.Videos => "EgZ2aWRlb3PyBgQKAjoA",
            ChannelSourceKind.Shorts => "EgZzaG9ydHPyBgUKA5oBAA==",
            ChannelSourceKind.Streams => "EgdzdHJlYW1z8gYECgJ6AA==",
            _ => throw new ArgumentOutOfRangeException(nameof(tab), tab, "Not a tab with videos")
        };
        var first = await PostAsync(new JsonObject { ["browseId"] = channelId, ["params"] = parameters }, cancellationToken);
        // Asked for in English, so the name of the list is known
        var next = Objects(first, "chipViewModel").Where(chip => Text(chip["text"]) == "Oldest").Select(Token).FirstOrDefault();
        if (next == null)
        {
            logger.LogInformation("The channel has no list of its oldest videos: Channel={Channel}, Tab={Tab}", channelId, tab);
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pages = 0;
        while (next != null && pages < MaxPages)
        {
            var page = await PostAsync(new JsonObject { ["continuation"] = next }, cancellationToken);
            pages++;
            var videos = Videos(page).ToList();
            if (videos.Count == 0 && pages == 1)
                throw new HttpRequestException("YouTube's answer has no videos.");
            var fresh = videos.Where(video => !known.Contains(video.ID) && seen.Add(video.ID)).ToList();
            found.AddRange(fresh);
            if (fresh.Count == 0)
                break;
            if (pages % 50 == 0)
                progress?.Invoke(found.Count);
            next = Objects(page, "continuationItemRenderer").Select(Token).LastOrDefault(token => token != null);
        }

        logger.LogInformation("Oldest videos read: Channel={Channel}, Tab={Tab}, Pages={Pages}, NotListed={Count}", channelId, tab, pages, found.Count);
    }

    private async Task<JsonNode> PostAsync(JsonObject body, CancellationToken cancellationToken)
    {
        body["context"] = new JsonObject
        {
            ["client"] = new JsonObject { ["clientName"] = "WEB", ["clientVersion"] = "2.20261120.01.00", ["hl"] = "en" }
        };
        var json = body.ToJsonString();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await client.PostAsync(Address, content, cancellationToken);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                return await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken)
                       ?? throw new HttpRequestException("YouTube's answer is empty.");
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or System.IO.IOException ||
                                       ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("A page of the oldest videos could not be read: Attempt={Attempt}, Error={Error}", attempt, ex.Message);
                if (attempt == 4)
                    throw ex as HttpRequestException ?? new HttpRequestException(ex.Message, ex);
                await Task.Delay(RetryDelay, cancellationToken);
            }
        }
    }

    private static IEnumerable<VideoData> Videos(JsonNode page)
    {
        foreach (var item in Objects(page, "lockupViewModel"))
        {
            if (Text(item["contentType"]) != "LOCKUP_CONTENT_TYPE_VIDEO" || Text(item["contentId"]) is not { Length: > 0 } id)
                continue;
            var about = item["metadata"]?["lockupMetadataViewModel"];
            var details = about?["metadata"] is { } rows
                ? Objects(rows, "text").Select(text => Text(text["content"])).OfType<string>().ToList()
                : [];
            yield return Entry(id, Text(about?["title"]?["content"]),
                item["contentImage"] is { } image ? Objects(image, "thumbnailBadgeViewModel").Select(badge => Seconds(Text(badge["text"]))).FirstOrDefault(s => s != null) : null,
                details.Select(DateOf).FirstOrDefault(date => date != null),
                details.Select(ViewsOf).FirstOrDefault(views => views != null),
                item["contentImage"]);
        }

        foreach (var item in Objects(page, "shortsLockupViewModel"))
        {
            if (Objects(item, "reelWatchEndpoint").Select(endpoint => Text(endpoint["videoId"])).FirstOrDefault(id => id != null) is { } id)
                yield return Entry(id, Text(item["overlayMetadata"]?["primaryText"]?["content"]), null, null,
                    ViewsOf(Text(item["overlayMetadata"]?["secondaryText"]?["content"])), item["thumbnailViewModel"] ?? item["thumbnail"]);
        }
    }

    private static VideoData Entry(string id, string? title, float? duration, DateTime? date, long? views, JsonNode? image) => new()
    {
        ResultType = MetadataType.Url,
        ID = id,
        Url = SubscriptionEntries.YouTubeWatchUrl + id,
        WebpageUrl = SubscriptionEntries.YouTubeWatchUrl + id,
        ExtractorKey = "Youtube",
        Extractor = Marker,
        Title = title,
        Duration = duration,
        Timestamp = date,
        ViewCount = views,
        Thumbnails = image == null ? null : Arrays(image, "sources").SelectMany(sources => sources).OfType<JsonObject>()
            .Where(source => Text(source["url"]) != null)
            .Select(source => new ThumbnailData { Url = Text(source["url"]) }).ToArray()
    };

    /// <summary>About when a video was uploaded, from "13 years ago", as yt-dlp works it out for the other list.</summary>
    internal static DateTime? DateOf(string? text)
    {
        var match = Age().Match(text ?? string.Empty);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var count) || count > 1000)
            return null;
        var now = DateTime.UtcNow;
        return match.Groups[2].Value switch
        {
            "year" => now.AddYears(-count),
            "month" => now.AddMonths(-count),
            "week" => now.AddDays(-7 * count),
            "day" => now.AddDays(-count),
            "hour" => now.AddHours(-count),
            "minute" => now.AddMinutes(-count),
            _ => now.AddSeconds(-count)
        };
    }

    /// <summary>The length on a picture, such as "1:02:03"; null for other text, such as "LIVE".</summary>
    internal static float? Seconds(string? text)
    {
        var parts = (text ?? string.Empty).Split(':');
        if (parts.Length is < 2 or > 3)
            return null;
        var total = 0;
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number > 9999)
                return null;
            total = total * 60 + number;
        }

        return total;
    }

    /// <summary>"44K views" as a number.</summary>
    internal static long? ViewsOf(string? text)
    {
        var match = Views().Match(text ?? string.Empty);
        if (!match.Success || !double.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var count))
            return null;
        return (long)Math.Round(count * match.Groups[2].Value switch { "K" => 1e3, "M" => 1e6, "B" => 1e9, _ => 1 });
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static string? Token(JsonObject node) =>
        Objects(node, "continuationCommand").Select(command => Text(command["token"])).FirstOrDefault(token => token != null);

    private static IEnumerable<JsonObject> Objects(JsonNode node, string name) => Named(node, name).OfType<JsonObject>();

    private static IEnumerable<JsonArray> Arrays(JsonNode node, string name) => Named(node, name).OfType<JsonArray>();

    /// <summary>Everything called <paramref name="name"/>, however deep: where YouTube puts things changes often.</summary>
    private static IEnumerable<JsonNode> Named(JsonNode? node, string name)
    {
        if (node is JsonArray array)
        {
            foreach (var found in array.SelectMany(item => Named(item, name)))
                yield return found;
        }
        else if (node is JsonObject obj)
        {
            foreach (var (key, value) in obj)
            {
                if (value == null)
                    continue;
                if (key == name)
                    yield return value;
                foreach (var found in Named(value, name))
                    yield return found;
            }
        }
    }

    [GeneratedRegex(@"\b(\d+) (second|minute|hour|day|week|month|year)s? ago")]
    private static partial Regex Age();

    [GeneratedRegex(@"^([\d.,]+)([KMB]?) views?$")]
    private static partial Regex Views();
}
