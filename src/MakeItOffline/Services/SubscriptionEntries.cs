using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Where the videos in a list from yt-dlp are. A YouTube video always has the address <c>watch?v=ID</c>; a video of any
/// other site has the one yt-dlp reports.
/// </summary>
internal static partial class SubscriptionEntries
{
    public const string YouTubeWatchUrl = "https://www.youtube.com/watch?v=";

    /// <summary>Starts what yt-dlp adds to an address for its own use, such as the page a video was found on.</summary>
    public const string SmuggledPart = "#__youtubedl_smuggle";

    /// <summary>
    /// Whether the entry is a list of its own (an album on an artist's page, a Twitch collection), not a video. yt-dlp
    /// does not say so in its output, so the name of the extractor decides, or the address when there is none.
    /// </summary>
    public static bool IsList(VideoData entry) =>
        entry.ResultType is MetadataType.Url or MetadataType.UrlTransparent && !SubscriptionUrls.IsChannelId(entry.ID) &&
        (string.IsNullOrEmpty(entry.ExtractorKey)
            ? ListAddress().IsMatch(WithoutSmuggledPart(entry.Url ?? string.Empty))
            : ListExtractor().IsMatch(entry.ExtractorKey));

    /// <summary>The address without what yt-dlp added to it, which can change from one check to the next.</summary>
    public static string WithoutSmuggledPart(string url)
    {
        var at = url.IndexOf(SmuggledPart, StringComparison.Ordinal);
        return at < 0 ? url : url[..at];
    }

    /// <summary>
    /// Gives every video in the list its address in <see cref="VideoData.WebpageUrl"/>, empty when the list has no
    /// address for it, and an ID when the site lists none (Rumble, web feeds). Videos yt-dlp could not read, which are
    /// null in a list of complete entries, are left out.
    /// </summary>
    /// <param name="url">The address the list was read from.</param>
    public static void Prepare(VideoData? list, string url)
    {
        if (list?.Entries == null)
            return;

        list.Entries = list.Entries.Where(entry => entry != null).ToArray();
        foreach (var entry in list.Entries)
        {
            if (entry.Entries != null)
            {
                Prepare(entry, string.IsNullOrEmpty(entry.WebpageUrl) ? url : entry.WebpageUrl);
                continue;
            }

            var address = AddressOf(entry, url, list.WebpageUrl);
            entry.WebpageUrl = address ?? string.Empty;
            if (address == null)
                continue;
            if (address.StartsWith(YouTubeWatchUrl, StringComparison.Ordinal))
                entry.ID = address[YouTubeWatchUrl.Length..];
            else if (string.IsNullOrEmpty(entry.ID))
                entry.ID = IdOf(address);
        }
    }

    /// <summary>
    /// What two addresses of the same video share: the video ID where it is known how the site writes it, otherwise the
    /// address without its scheme, <c>www.</c>, last slash and what yt-dlp added to it.
    /// </summary>
    public static string KeyOf(string url)
    {
        url = WithoutSmuggledPart(url);
        if (DuplicateDetectionService.ExtractId(url) is { Length: > 0 } id)
            return id;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return url;
        var host = uri.Host.StartsWith("www.", StringComparison.Ordinal) ? uri.Host[4..] : uri.Host;
        return host + uri.PathAndQuery.TrimEnd('/') + uri.Fragment;
    }

    /// <summary>Whether this is certainly the address of another site than YouTube.</summary>
    public static bool IsOtherSite(string? url) => SubscriptionUrls.IsWebAddress(url) && !IsYouTube(url);

    private static bool IsYouTube(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Host is "youtu.be" or "youtube.com" or "youtube-nocookie.com" ||
         uri.Host.EndsWith(".youtube.com", StringComparison.Ordinal) || uri.Host.EndsWith(".youtube-nocookie.com", StringComparison.Ordinal));

    private static string? AddressOf(VideoData entry, string listUrl, string? listPage)
    {
        // A complete entry has a media file in url. Without a page of its own yt-dlp gives it the page of the list,
        // which would download every video of the list.
        var page = Usable(entry.WebpageUrl);
        if (page != null && (SameAddress(page, listUrl) || SameAddress(page, listPage)))
            page = null;
        if (page == null && entry.ResultType is MetadataType.Url or MetadataType.UrlTransparent)
            page = Usable(entry.Url);

        if (page != null && IsList(entry))
            return page;

        var youTube = page != null ? IsYouTube(page) : IsYouTube(entry.Url);
        if (youTube && YouTubeId(page ?? entry.Url) is { } id)
            return YouTubeWatchUrl + id;
        if (page != null && !youTube && entry.ExtractorKey != "Youtube")
            return page;

        // Only the ID says which video it is: the extractor or the list says whether it is one of YouTube
        if (!string.IsNullOrEmpty(entry.ID) && (entry.ExtractorKey == "Youtube" || !IsOtherSite(listUrl)))
            return YouTubeWatchUrl + entry.ID;
        return page;
    }

    private static string? Usable(string? url) => SubscriptionUrls.IsWebAddress(url) ? url!.Trim() : null;

    private static bool SameAddress(string url, string? other) =>
        !string.IsNullOrEmpty(other) && SubscriptionUrls.Key(WithoutSmuggledPart(url)) == SubscriptionUrls.Key(WithoutSmuggledPart(other));

    private static string? YouTubeId(string url) =>
        DuplicateDetectionService.ExtractId(url.Replace("youtube-nocookie.com", "youtube.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Names the video in the check's output and its picture file: the end of the address, and a hash of all of it
    /// because the end alone can be the same for every episode.
    /// </summary>
    private static string IdOf(string url)
    {
        if (DuplicateDetectionService.ExtractId(url) is { Length: > 0 } id)
            return id;
        var name = string.Concat(new Uri(url).AbsolutePath.TrimEnd('/').Split('/')[^1]
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').Take(40));
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(KeyOf(url))))[..12];
        return name.Length > 0 ? $"{name}-{hash}" : hash;
    }

    [GeneratedRegex("(?:Playlists?|Albums?|Channels?|Users?|Series|Seasons?|Shows?|Collections?|Sets?|Lists?|Tab|Courses?|Artists?|Singers?|" +
        "Category|Folders?|Search|Groups?|Profiles?|Tags?|Topics?|Podcasts?|Programs?|Programme|Videos|Vods|Episodes|Charts?)$")]
    private static partial Regex ListExtractor();

    [GeneratedRegex(@"^https?://[^?#]*/(?:albums?|playlists?|collections?|sets|series|seasons?)/[^/?#]+/?(?:[?#]|$)|^https?://[^?#]*/playlist\?(?:[^#]*&)?list=", RegexOptions.IgnoreCase)]
    private static partial Regex ListAddress();
}
