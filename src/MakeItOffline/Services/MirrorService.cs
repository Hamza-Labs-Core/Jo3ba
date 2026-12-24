using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Rewrites YouTube URLs to configured Invidious, Piped, or custom mirrors and probes mirror health.
/// </summary>
public class MirrorService : IMirrorService
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    private static readonly HashSet<string> YouTubeHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "youtube.com",
        "www.youtube.com",
        "m.youtube.com",
        "music.youtube.com",
        "youtube-nocookie.com",
        "www.youtube-nocookie.com"
    };

    private static readonly HashSet<string> ShortYouTubeHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "youtu.be",
        "www.youtu.be"
    };

    private readonly Func<AppSettings> _getSettings;
    private readonly ILoggerService _logger;
    private readonly HttpClient _httpClient;
    private readonly TimeSpan _timeout;

    public MirrorService(AppSettings settings, ILoggerService? logger = null)
        : this(() => settings, logger, httpClient: null, timeout: null)
    {
    }

    internal MirrorService(
        Func<AppSettings> getSettings,
        ILoggerService? logger = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null)
    {
        _getSettings = getSettings ?? throw new ArgumentNullException(nameof(getSettings));
        _logger = logger ?? LoggerService.ForContext<MirrorService>();
        _timeout = timeout ?? DefaultTimeout;
        _httpClient = httpClient ?? SharedHttpClient;
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AllowAutoRedirect = false
        };
        var client = new HttpClient(handler, disposeHandler: true)
        {
            // Per-request timeout is enforced via CancellationTokenSource so injected clients behave identically.
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Jo3ba/1.0");
        return client;
    }

    private MirrorSettings CurrentSettings => _getSettings()?.Mirror ?? new MirrorSettings();

    public bool HasConfiguredMirror => GetActiveMirror() != null;

    public bool IsBrowserMirrorActive
    {
        get
        {
            var settings = CurrentSettings;
            return settings.Enabled && settings.UseMirrorForOpenInBrowser && GetActiveMirror() != null;
        }
    }

    public bool IsDownloadFallbackActive
    {
        get
        {
            var settings = CurrentSettings;
            return settings.Enabled && settings.UseMirrorFallbackForDownloads && GetActiveMirror() != null;
        }
    }

    public IReadOnlyList<MirrorInstance> GetMirrors() =>
        (CurrentSettings.Instances ?? []).FindAll(m => m.IsEnabled && IsValidBaseUrl(m.BaseUrl, out _, out _));

    public MirrorInstance? GetActiveMirror()
    {
        var settings = CurrentSettings;
        var instances = settings.Instances;
        if (instances == null || instances.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(settings.ActiveMirrorId))
        {
            foreach (var instance in instances)
            {
                if (string.Equals(instance.Id, settings.ActiveMirrorId, StringComparison.Ordinal)
                    && instance.IsEnabled
                    && IsValidBaseUrl(instance.BaseUrl, out _, out _))
                {
                    return instance;
                }
            }
        }

        foreach (var instance in instances)
        {
            if (instance.IsEnabled && IsValidBaseUrl(instance.BaseUrl, out _, out _))
            {
                return instance;
            }
        }

        return null;
    }

    public bool IsValidBaseUrl(string? baseUrl, out string normalizedBaseUrl, out string? error)
    {
        normalizedBaseUrl = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            error = Loc.T("MirrorSettings.URLRequired");
            return false;
        }

        var trimmed = baseUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            error = Loc.T("MirrorSettings.EnterAValidURLStarting");
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            error = Loc.F("MirrorSettings.UnsupportedURLScheme", uri.Scheme);
            return false;
        }

        if (string.IsNullOrWhiteSpace(uri.Host) || Uri.CheckHostName(uri.Host) == UriHostNameType.Unknown)
        {
            error = Loc.T("MirrorSettings.URLMustIncludeHost");
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            error = Loc.T("MirrorSettings.URLMustNotIncludeCredentials");
            return false;
        }

        if (YouTubeHosts.Contains(uri.Host) || ShortYouTubeHosts.Contains(uri.Host))
        {
            error = Loc.T("MirrorSettings.URLCannotPointToYouTube");
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = Loc.T("MirrorSettings.URLMustNotIncludeQuery");
            return false;
        }

        var leftPath = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        if (string.IsNullOrWhiteSpace(leftPath))
        {
            error = Loc.T("MirrorSettings.EnterAValidURLStarting");
            return false;
        }

        normalizedBaseUrl = leftPath;
        return true;
    }

    public bool IsYouTubeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            return false;
        }

        return YouTubeHosts.Contains(uri.Host) || ShortYouTubeHosts.Contains(uri.Host);
    }

    public string RewriteUrl(string url, MirrorInstance? mirror = null)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return url;
        }

        return TryGetMirrorUrl(url, mirror) ?? url;
    }

    public string ResolveBrowserUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !IsBrowserMirrorActive)
        {
            return url;
        }

        var active = GetActiveMirror();
        var rewritten = TryGetMirrorUrl(url, active);
        if (rewritten != null && !string.Equals(rewritten, url, StringComparison.Ordinal))
        {
            _logger.LogInformation("Rewrote browser URL via mirror {MirrorName} ({MirrorKind}): {OriginalUrl} -> {MirrorUrl}",
                active!.Name, active.Kind, url, rewritten);
            return rewritten;
        }

        return url;
    }

    public string? TryGetMirrorUrl(string url, MirrorInstance? mirror = null)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        var targetMirror = mirror ?? GetActiveMirror();
        if (targetMirror == null || !targetMirror.IsEnabled)
        {
            return null;
        }

        if (!IsValidBaseUrl(targetMirror.BaseUrl, out var normalizedBase, out var error))
        {
            _logger.LogWarning("Rejected mirror base URL for {MirrorName}: {BaseUrl} ({Error})",
                targetMirror.Name, targetMirror.BaseUrl, error ?? "invalid");
            return null;
        }

        if (!TryBuildMirrorUrl(url, normalizedBase, out var rewritten))
        {
            return null;
        }

        _logger.LogDebug("Mapped YouTube URL to mirror {MirrorName} ({MirrorKind}): {OriginalUrl} -> {MirrorUrl}",
            targetMirror.Name, targetMirror.Kind, url, rewritten);
        return rewritten;
    }

    public string? TryGetDownloadFallbackUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !IsDownloadFallbackActive)
        {
            return null;
        }

        var active = GetActiveMirror();
        var rewritten = TryGetMirrorUrl(url, active);
        if (rewritten == null || string.Equals(rewritten, url, StringComparison.Ordinal))
        {
            return null;
        }

        return rewritten;
    }

    public async Task<MirrorHealthCheckResult> TestMirrorAsync(MirrorInstance instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);

        var checkedAt = DateTime.UtcNow;
        if (!IsValidBaseUrl(instance.BaseUrl, out var normalizedBase, out var validationError))
        {
            _logger.LogWarning("Mirror health check skipped for {MirrorName}: invalid base URL ({Error})",
                instance.Name, validationError ?? "invalid");
            instance.LastHealthy = false;
            instance.LastLatencyMs = null;
            instance.LastHealthCheckUtc = checkedAt;
            return new MirrorHealthCheckResult(false, 0, null, validationError ?? Loc.T("MirrorSettings.InvalidBaseURL"), checkedAt);
        }

        var probeUrl = instance.Kind == MirrorKind.Invidious
            ? $"{normalizedBase}/api/v1/stats"
            : $"{normalizedBase}/";

        var primaryMethod = instance.Kind == MirrorKind.Invidious ? HttpMethod.Get : HttpMethod.Head;

        _logger.LogInformation("Testing mirror health: Name={MirrorName}, Kind={MirrorKind}, ProbeUrl={ProbeUrl}, Method={Method}",
            instance.Name, instance.Kind, probeUrl, primaryMethod.Method);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(primaryMethod, probeUrl);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);

            var finalResponse = response;
            HttpResponseMessage? fallbackResponse = null;

            try
            {
                if (primaryMethod == HttpMethod.Head && response.StatusCode == HttpStatusCode.MethodNotAllowed)
                {
                    _logger.LogDebug("Mirror {MirrorName} returned 405 to HEAD; retrying with GET {ProbeUrl}",
                        instance.Name, probeUrl);
                    using var getRequest = new HttpRequestMessage(HttpMethod.Get, probeUrl);
                    fallbackResponse = await _httpClient.SendAsync(getRequest, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
                    finalResponse = fallbackResponse;
                }

                stopwatch.Stop();
                var latencyMs = stopwatch.ElapsedMilliseconds;
                var statusCode = (int)finalResponse.StatusCode;
                var isHealthy = finalResponse.IsSuccessStatusCode;
                var errorMessage = isHealthy ? null : $"HTTP {statusCode} ({finalResponse.ReasonPhrase ?? finalResponse.StatusCode.ToString()})";

                checkedAt = DateTime.UtcNow;
                instance.LastHealthy = isHealthy;
                instance.LastLatencyMs = latencyMs;
                instance.LastHealthCheckUtc = checkedAt;

                if (isHealthy)
                {
                    _logger.LogInformation("Mirror health check succeeded: Name={MirrorName}, Status={StatusCode}, LatencyMs={LatencyMs}",
                        instance.Name, statusCode, latencyMs);
                }
                else
                {
                    _logger.LogWarning("Mirror health check failed: Name={MirrorName}, Status={StatusCode}, LatencyMs={LatencyMs}, Error={Error}",
                        instance.Name, statusCode, latencyMs, errorMessage ?? "unhealthy");
                }

                return new MirrorHealthCheckResult(isHealthy, latencyMs, statusCode, errorMessage, checkedAt);
            }
            finally
            {
                fallbackResponse?.Dispose();
            }
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            var latencyMs = stopwatch.ElapsedMilliseconds;
            var error = Loc.F("MirrorSettings.TimedOutAfterSeconds", _timeout.TotalSeconds.ToString("0.#", Loc.Culture));
            checkedAt = DateTime.UtcNow;
            instance.LastHealthy = false;
            instance.LastLatencyMs = latencyMs;
            instance.LastHealthCheckUtc = checkedAt;

            _logger.LogWarning("Mirror health check timed out: Name={MirrorName}, ProbeUrl={ProbeUrl}, LatencyMs={LatencyMs}",
                instance.Name, probeUrl, latencyMs);
            return new MirrorHealthCheckResult(false, latencyMs, null, error, checkedAt);
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            var latencyMs = stopwatch.ElapsedMilliseconds;
            checkedAt = DateTime.UtcNow;
            instance.LastHealthy = false;
            instance.LastLatencyMs = latencyMs;
            instance.LastHealthCheckUtc = checkedAt;

            _logger.LogWarning("Mirror health check network error: Name={MirrorName}, ProbeUrl={ProbeUrl}, Error={Error}",
                instance.Name, probeUrl, ex.Message);
            return new MirrorHealthCheckResult(false, latencyMs, null, ex.Message, checkedAt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            stopwatch.Stop();
            var latencyMs = stopwatch.ElapsedMilliseconds;
            checkedAt = DateTime.UtcNow;
            instance.LastHealthy = false;
            instance.LastLatencyMs = latencyMs;
            instance.LastHealthCheckUtc = checkedAt;

            _logger.LogError(ex, "Unexpected error during mirror health check: Name={MirrorName}, ProbeUrl={ProbeUrl}",
                instance.Name, probeUrl);
            return new MirrorHealthCheckResult(false, latencyMs, null, ex.Message, checkedAt);
        }
    }

    private static bool TryBuildMirrorUrl(string url, string normalizedBaseUrl, out string rewritten)
    {
        rewritten = string.Empty;

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
        {
            return false;
        }

        var isShortHost = ShortYouTubeHosts.Contains(uri.Host);
        var isMainHost = YouTubeHosts.Contains(uri.Host);
        if (!isShortHost && !isMainHost)
        {
            return false;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var query = ParseQuery(uri.Query);

        // youtu.be/<videoId>
        if (isShortHost)
        {
            if (segments.Length >= 1 && TryCleanSegment(segments[0], out var shortVideoId))
            {
                rewritten = BuildWatchUrl(normalizedBaseUrl, shortVideoId, query);
                return true;
            }

            return false;
        }

        if (segments.Length == 0)
        {
            return false;
        }

        var first = segments[0];

        // youtube.com/watch?v=<id>
        if (first.Equals("watch", StringComparison.OrdinalIgnoreCase))
        {
            if (query.TryGetValue("v", out var videoId) && !string.IsNullOrWhiteSpace(videoId))
            {
                rewritten = BuildWatchUrl(normalizedBaseUrl, videoId, query);
                return true;
            }

            return false;
        }

        // youtube.com/shorts/<id>, youtube.com/live/<id>, youtube.com/embed/<id>
        if (segments.Length >= 2 &&
            (first.Equals("shorts", StringComparison.OrdinalIgnoreCase)
             || first.Equals("live", StringComparison.OrdinalIgnoreCase)
             || first.Equals("embed", StringComparison.OrdinalIgnoreCase)))
        {
            if (TryCleanSegment(segments[1], out var videoId))
            {
                rewritten = BuildWatchUrl(normalizedBaseUrl, videoId, query);
                return true;
            }

            return false;
        }

        // youtube.com/playlist?list=<id>
        if (first.Equals("playlist", StringComparison.OrdinalIgnoreCase))
        {
            if (query.TryGetValue("list", out var listId) && !string.IsNullOrWhiteSpace(listId))
            {
                rewritten = $"{normalizedBaseUrl}/playlist?list={Uri.EscapeDataString(listId)}";
                return true;
            }

            return false;
        }

        // youtube.com/channel/<id>[/...]
        if (segments.Length >= 2 && first.Equals("channel", StringComparison.OrdinalIgnoreCase))
        {
            if (TryCleanSegment(segments[1], out var channelId))
            {
                rewritten = $"{normalizedBaseUrl}/channel/{Uri.EscapeDataString(channelId)}";
                return true;
            }

            return false;
        }

        // youtube.com/@handle[/...]
        if (first.StartsWith('@') && first.Length > 1)
        {
            if (TryCleanSegment(first[1..], out var handleName))
            {
                rewritten = $"{normalizedBaseUrl}/@{Uri.EscapeDataString(handleName)}";
                return true;
            }

            return false;
        }

        // youtube.com/c/<name> or youtube.com/user/<name>
        if (segments.Length >= 2 &&
            (first.Equals("c", StringComparison.OrdinalIgnoreCase) || first.Equals("user", StringComparison.OrdinalIgnoreCase)))
        {
            if (TryCleanSegment(segments[1], out var name))
            {
                rewritten = $"{normalizedBaseUrl}/{first.ToLowerInvariant()}/{Uri.EscapeDataString(name)}";
                return true;
            }
        }

        return false;
    }

    private static bool TryCleanSegment(string raw, out string cleaned)
    {
        cleaned = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var unescaped = Uri.UnescapeDataString(raw).Trim();
        if (string.IsNullOrWhiteSpace(unescaped)
            || unescaped is "." or ".."
            || unescaped.Contains('/')
            || unescaped.Contains('\\'))
        {
            return false;
        }

        cleaned = unescaped;
        return true;
    }

    private static string BuildWatchUrl(string normalizedBaseUrl, string videoId, Dictionary<string, string> query)
    {
        var sb = new StringBuilder();
        sb.Append(normalizedBaseUrl);
        sb.Append("/watch?v=");
        sb.Append(Uri.EscapeDataString(videoId));

        if (query.TryGetValue("list", out var listId) && !string.IsNullOrWhiteSpace(listId))
        {
            sb.Append("&list=");
            sb.Append(Uri.EscapeDataString(listId));

            if (query.TryGetValue("index", out var index) && !string.IsNullOrWhiteSpace(index))
            {
                sb.Append("&index=");
                sb.Append(Uri.EscapeDataString(index));
            }
        }

        if (query.TryGetValue("t", out var timestamp) && !string.IsNullOrWhiteSpace(timestamp))
        {
            sb.Append("&t=");
            sb.Append(Uri.EscapeDataString(timestamp));
        }
        else if (query.TryGetValue("start", out var start) && !string.IsNullOrWhiteSpace(start))
        {
            sb.Append("&t=");
            sb.Append(Uri.EscapeDataString(start));
        }

        return sb.ToString();
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query))
        {
            return result;
        }

        var trimmed = query.StartsWith('?') ? query[1..] : query;
        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separatorIndex = pair.IndexOf('=');
            if (separatorIndex < 0)
            {
                var keyOnly = WebUtility.UrlDecode(pair);
                if (!string.IsNullOrEmpty(keyOnly))
                {
                    result[keyOnly] = string.Empty;
                }

                continue;
            }

            var key = WebUtility.UrlDecode(pair[..separatorIndex]);
            var value = WebUtility.UrlDecode(pair[(separatorIndex + 1)..]);
            if (!string.IsNullOrEmpty(key))
            {
                result[key] = value;
            }
        }

        return result;
    }
}
