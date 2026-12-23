using System;
using System.Linq;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Where the videos in a list from yt-dlp are. A YouTube video always has the address <c>watch?v=ID</c>; a video of any
/// other site has the one yt-dlp reports.
/// </summary>
internal static class SubscriptionEntries
{
    public const string YouTubeWatchUrl = "https://www.youtube.com/watch?v=";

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
    /// address without its scheme, <c>www.</c> and last slash.
    /// </summary>
    public static string KeyOf(string url)
    {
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
        !string.IsNullOrEmpty(other) && SubscriptionUrls.Key(url) == SubscriptionUrls.Key(other);

    private static string? YouTubeId(string url) =>
        DuplicateDetectionService.ExtractId(url.Replace("youtube-nocookie.com", "youtube.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>The end of the address, which names the video in the check's output and its picture file.</summary>
    private static string IdOf(string url)
    {
        if (DuplicateDetectionService.ExtractId(url) is { Length: > 0 } id)
            return id;
        var uri = new Uri(url);
        var name = uri.AbsolutePath.TrimEnd('/').Split('/')[^1] + uri.Query;
        return name.Length > 0 ? name : uri.Host;
    }
}
