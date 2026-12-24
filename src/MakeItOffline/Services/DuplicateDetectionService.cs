using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for detecting duplicate videos using multiple strategies
/// </summary>
public class DuplicateDetectionService : IDuplicateDetectionService
{
    private readonly IVideoRepository _videoRepository;
    private readonly IHashService _hashService;
    private readonly ILoggerService _logger;
    private readonly IDownloadQueueManager? _queue;
    private readonly IChannelRepository? _channels;

    // Regex patterns for video ID extraction
    private static readonly Dictionary<string, Regex> VideoIdPatterns = new()
    {
        // YouTube patterns
        ["youtube_watch"] = new Regex(@"(?:youtube\.com/watch\?.*v=|youtu\.be/)([a-zA-Z0-9_-]{11})(?![a-zA-Z0-9_-])", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        ["youtube_embed"] = new Regex(@"youtube\.com/(?:embed|shorts|live)/([a-zA-Z0-9_-]{11})(?![a-zA-Z0-9_-])", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        ["youtube_v"] = new Regex(@"youtube\.com/v/([a-zA-Z0-9_-]{11})(?![a-zA-Z0-9_-])", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),

        // Vimeo patterns
        ["vimeo"] = new Regex(@"vimeo\.com/(?:video/)?(?:channels/[^/]+/)?(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),

        // Dailymotion patterns
        ["dailymotion"] = new Regex(@"(?:dailymotion\.com/video/|dai\.ly/)([a-zA-Z0-9]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
    };

    public DuplicateDetectionService(
        IVideoRepository videoRepository,
        IHashService hashService,
        ILoggerService logger,
        IDownloadQueueManager? queue = null,
        IChannelRepository? channels = null)
    {
        _videoRepository = videoRepository;
        _hashService = hashService;
        _logger = logger;
        _queue = queue;
        _channels = channels;
    }

    /// <inheritdoc />
    public async Task<DuplicateCheckResult> CheckForDuplicatesAsync(string url, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = new DuplicateCheckResult
        {
            CheckedUrl = url ?? string.Empty
        };

        if (string.IsNullOrWhiteSpace(url))
        {
            _logger.LogWarning("Duplicate check requested for null or empty URL");
            return result;
        }

        _logger.LogDebug("Checking for duplicates: {Url}", url);

        try
        {
            // Strategy 1: Exact URL match
            await CheckExactUrlMatchAsync(url, result, cancellationToken);

            // Strategy 2: Video ID match, so youtu.be/X and watch?v=X are the same video
            await CheckVideoIdMatchAsync(url, result, cancellationToken);

            // Strategy 3: already waiting in the download queue
            CheckQueue(url, result);

            // Strategy 4: one of a subscribed channel's addresses
            await CheckChannelUrlsAsync(url, result, cancellationToken);

            _logger.LogInformation("Duplicate check completed for {Url}: {MatchCount} matches found",
                url, result.Matches.Count);

            return result;
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Duplicate check cancelled for {Url}", url);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking for duplicates: {Url}", url);
            return result;
        }
    }

    /// <inheritdoc />
    public async Task<HashSet<string>> FindPresentAsync(IReadOnlyCollection<string> urls)
    {
        // The queue belongs to the window, so it is read here and not in the background
        var queued = QueuedDownloads().Select(i => i.Url ?? string.Empty).ToList();
        var present = await UiThread.QueryAsync("addresses already there", async () =>
        {
            var library = await _videoRepository.GetUrlsAsync();
            var addresses = library.ToHashSet(StringComparer.Ordinal);
            var inQueue = queued.Select(u => u.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var ids = library.Concat(queued).Select(ExtractId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var channels = _channels == null || urls.All(u => ExtractId(u) != null) ? []
                : (await _channels.GetAllAsync()).SelectMany(c => c.AllUrls).Select(ChannelKey).ToHashSet();
            return urls.Where(url => addresses.Contains(url) || inQueue.Contains(url.Trim()) ||
                                     (ExtractId(url) is { } id ? ids.Contains(id) : channels.Contains(ChannelKey(url)))).ToHashSet();
        });
        _logger.LogInformation("Looked up {Count} addresses: {Present} are in the library or the queue", urls.Count, present.Count);
        return present;
    }

    private static string ChannelKey(string url) => SubscriptionUrls.Key(SubscriptionUrls.NormalizeChannelUrl(url));

    /// <inheritdoc />
    public async Task<DuplicateCheckResult> CheckFileHashDuplicatesAsync(string filePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = new DuplicateCheckResult
        {
            CheckedUrl = filePath ?? string.Empty
        };

        if (string.IsNullOrWhiteSpace(filePath))
        {
            _logger.LogWarning("File hash duplicate check requested for null or empty path");
            return result;
        }

        try
        {
            _logger.LogDebug("Calculating hash for file: {FilePath}", filePath);

            var fileHash = await _hashService.CalculateSha256Async(filePath, cancellationToken);

            if (string.IsNullOrWhiteSpace(fileHash))
            {
                _logger.LogWarning("Failed to calculate hash for file: {FilePath}", filePath);
                return result;
            }

            _logger.LogDebug("Hash calculated: {Hash}, checking for matches", fileHash);

            // Get all videos with this hash
            var allVideos = await _videoRepository.GetAllAsync();
            var matchingVideos = allVideos.Where(v => v.FileHash == fileHash).ToList();

            foreach (var video in matchingVideos)
            {
                result.Matches.Add(new DuplicateMatch
                {
                    VideoId = video.Id,
                    VideoTitle = video.Title,
                    VideoUrl = video.Url,
                    MatchType = MatchType.FileHash,
                    Confidence = 100,
                    Details = $"File hash match: {fileHash}"
                });
            }

            _logger.LogInformation("File hash check completed: {MatchCount} matches found", result.Matches.Count);

            return result;
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("File hash check cancelled for {FilePath}", filePath);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking file hash duplicates: {FilePath}", filePath);
            return result;
        }
    }

    /// <summary>The video ID in an address (YouTube, Vimeo, Dailymotion), or null; without logging.</summary>
    public static string? ExtractId(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return null;
        foreach (var pattern in VideoIdPatterns.Values)
        {
            var match = pattern.Match(url);
            if (match.Success && match.Groups.Count > 1)
                return match.Groups[1].Value;
        }

        return null;
    }

    /// <summary>The site's id of the video at this address, or null; for the header of a download's output.</summary>
    internal static string? VideoIdOf(string? url) =>
        string.IsNullOrWhiteSpace(url)
            ? null
            : VideoIdPatterns.Values.Select(p => p.Match(url)).FirstOrDefault(m => m.Success && m.Groups.Count > 1)?.Groups[1].Value;

    /// <inheritdoc />
    public string? ExtractVideoId(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        foreach (var (platform, pattern) in VideoIdPatterns)
        {
            var match = pattern.Match(url);
            if (match.Success && match.Groups.Count > 1)
            {
                var videoId = match.Groups[1].Value;
                _logger.LogDebug("Extracted video ID '{VideoId}' from {Platform} URL: {Url}",
                    videoId, platform, url);
                return videoId;
            }
        }

        _logger.LogDebug("No video ID pattern matched for URL: {Url}", url);
        return null;
    }

    /// <inheritdoc />
    public int CalculateLevenshteinDistance(string source, string target)
    {
        if (string.IsNullOrEmpty(source))
        {
            return target?.Length ?? 0;
        }

        if (string.IsNullOrEmpty(target))
        {
            return source.Length;
        }

        // Normalize to lowercase for case-insensitive comparison
        source = source.ToLowerInvariant();
        target = target.ToLowerInvariant();

        if (source == target)
        {
            return 0;
        }

        var sourceLength = source.Length;
        var targetLength = target.Length;

        // Use a single-dimensional array for space optimization
        var previousRow = new int[targetLength + 1];
        var currentRow = new int[targetLength + 1];

        // Initialize first row
        for (int j = 0; j <= targetLength; j++)
        {
            previousRow[j] = j;
        }

        // Calculate Levenshtein distance
        for (int i = 1; i <= sourceLength; i++)
        {
            currentRow[0] = i;

            for (int j = 1; j <= targetLength; j++)
            {
                var cost = source[i - 1] == target[j - 1] ? 0 : 1;

                currentRow[j] = Math.Min(
                    Math.Min(
                        currentRow[j - 1] + 1,      // Insertion
                        previousRow[j] + 1          // Deletion
                    ),
                    previousRow[j - 1] + cost       // Substitution
                );
            }

            // Swap rows
            var temp = previousRow;
            previousRow = currentRow;
            currentRow = temp;
        }

        return previousRow[targetLength];
    }

    #region Private Helper Methods

    private async Task CheckExactUrlMatchAsync(
        string url,
        DuplicateCheckResult result,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var existingVideo = await _videoRepository.GetByUrlAsync(url);

        if (existingVideo != null)
        {
            _logger.LogDebug("Exact URL match found: {VideoId} - {Title}",
                existingVideo.Id, existingVideo.Title);

            result.Matches.Add(new DuplicateMatch
            {
                VideoId = existingVideo.Id,
                VideoTitle = existingVideo.Title,
                VideoUrl = existingVideo.Url,
                MatchType = MatchType.UrlExact,
                Confidence = 100,
                Details = "Exact URL match",
                FilePath = existingVideo.FilePath,
                Source = await _videoRepository.GetSourceAsync(url)
            });
        }
    }

    private async Task CheckVideoIdMatchAsync(
        string url,
        DuplicateCheckResult result,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var videoId = ExtractVideoId(url);

        if (string.IsNullOrEmpty(videoId))
        {
            _logger.LogDebug("No video ID extracted from URL: {Url}", url);
            return;
        }

        // Only addresses that contain the ID are read (no file hashing here), so this stays fast in a large library
        var candidates = await _videoRepository.FindByVideoIdAsync(videoId);

        foreach (var video in candidates)
        {
            if (ExtractVideoId(video.Url) != videoId || result.Matches.Any(m => m.VideoId == video.Id))
            {
                continue;
            }

            _logger.LogDebug("Video ID match found: {VideoId} - {Title}", video.Id, video.Title);

            result.Matches.Add(new DuplicateMatch
            {
                VideoId = video.Id,
                VideoTitle = video.Title,
                VideoUrl = video.Url,
                MatchType = MatchType.VideoId,
                Confidence = 95,
                Details = $"Matching video ID: {videoId}",
                FilePath = video.FilePath,
                Source = video.Source
            });
        }
    }

    /// <summary>The downloads in the queue that did not fail or were cancelled, without videos that are only added to the library.</summary>
    private List<DownloadItem> QueuedDownloads()
    {
        try
        {
            return _queue?.QueueItems.Where(i => !i.CheckOnly && i.Status is not (Models.DownloadStatus.Failed or Models.DownloadStatus.Cancelled)).ToList() ?? [];
        }
        catch (InvalidOperationException)
        {
            // Changed while read; the next check sees it
            return [];
        }
    }

    /// <summary>The same video waiting, downloading or paused in the queue (by address or video ID).</summary>
    private void CheckQueue(string url, DuplicateCheckResult result)
    {
        var videoId = ExtractVideoId(url);
        foreach (var item in QueuedDownloads())
        {
            var same = string.Equals(item.Url?.Trim(), url.Trim(), StringComparison.OrdinalIgnoreCase)
                       || (videoId != null && ExtractVideoId(item.Url ?? string.Empty) == videoId);
            if (!same)
            {
                continue;
            }

            _logger.LogDebug("Queued duplicate found: {QueueId} - {Title} ({Status})", item.QueueId, item.Title, item.Status);
            result.Matches.Add(new DuplicateMatch
            {
                VideoTitle = string.IsNullOrWhiteSpace(item.Title) ? item.Url ?? url : item.Title,
                VideoUrl = item.Url ?? url,
                MatchType = MatchType.Queued,
                Confidence = 100,
                Details = $"In the download queue ({item.Status})",
                FilePath = item.FilePath,
                Source = item.Source
            });
        }
    }

    /// <summary>An address of a subscribed channel, compared with all of its addresses.</summary>
    private async Task CheckChannelUrlsAsync(string url, DuplicateCheckResult result, CancellationToken cancellationToken)
    {
        if (_channels == null || ExtractVideoId(url) != null)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var key = ChannelKey(url);
        foreach (var channel in await _channels.GetAllAsync())
        {
            if (!channel.AllUrls.Any(u => ChannelKey(u) == key))
            {
                continue;
            }

            result.Matches.Add(new DuplicateMatch
            {
                VideoTitle = channel.Name,
                VideoUrl = channel.Url,
                MatchType = MatchType.Channel,
                Confidence = 100,
                Details = channel.IsSubscribed ? "A subscribed channel" : "A channel in the library",
                FilePath = channel.DownloadFolder,
                Source = $"Channel: {channel.Name}"
            });
        }
    }

    #endregion
}
