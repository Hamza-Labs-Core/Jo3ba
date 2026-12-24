using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A picture to save: the library row it is for, its address, and the file (without extension) to save it as.</summary>
internal sealed record ThumbnailRequest(int VideoId, string Url, string TargetWithoutExtension);

/// <summary>
/// Saves the pictures of videos a check found. A source that uses a VPN route has its pictures fetched through
/// that route too, any other through the proxy of Settings → Network. When no route answers, or the proxy list has no
/// usable proxy, they are left for the next check and never fetched directly.
/// </summary>
internal sealed class VideoThumbnailSaver
{
    private const long MaxBytes = 10L * 1024 * 1024;
    private const int Parallel = 6;
    private const int MaxFailures = 10;
    private const int MaxRoutesToTry = 3;

    private readonly AppSettings _settings;
    private readonly IVpnGatewayManager? _vpnGatewayManager;
    private readonly Func<Uri?, HttpMessageHandler> _createHandler;
    private readonly ILoggerService _logger = LoggerService.ForContext<VideoThumbnailSaver>();

    /// <param name="createHandler">Makes the web client for a proxy address, or for null a direct one. For tests.</param>
    public VideoThumbnailSaver(AppSettings settings, IVpnGatewayManager? vpnGatewayManager, Func<Uri?, HttpMessageHandler>? createHandler = null)
    {
        _settings = settings;
        _vpnGatewayManager = vpnGatewayManager;
        _createHandler = createHandler ?? (proxy => SettingsProxyHandler.CreateHandler(proxy));
    }

    /// <summary>Hands out the proxies of the proxy list, as for checks.</summary>
    internal ProxyRotator ProxyRotator { get; set; } = new();

    /// <summary>The longest one check waits for pictures; the rest are saved by the next check.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The address of a video's picture. The quick lists checks read have no single thumbnail, only a list of
    /// sizes, which yt-dlp sorts from worst to best: then it is the largest one.
    /// </summary>
    public static string? PictureUrl(VideoData entry)
    {
        if (IsWebAddress(entry.Thumbnail))
            return entry.Thumbnail;
        return (entry.Thumbnails ?? [])
            .Where(t => IsWebAddress(t.Url))
            .Reverse()
            .OrderByDescending(t => (long)(t.Width ?? 0) * (t.Height ?? 0))
            .FirstOrDefault()?.Url;
    }

    /// <summary>
    /// Saves the pictures and returns the file of each video whose picture is now on disk.
    /// </summary>
    /// <param name="vpnRoute">The route of the channel or playlist (null is App default).</param>
    /// <param name="workingRoute">The route a check last succeeded on, tried first.</param>
    public async Task<IReadOnlyDictionary<int, string>> SaveAsync(
        IReadOnlyCollection<ThumbnailRequest> requests, string? vpnRoute, string? workingRoute, CancellationToken cancellationToken)
    {
        var saved = new ConcurrentDictionary<int, string>();
        if (requests.Count == 0)
            return saved;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeLimit);
        var failures = 0;
        try
        {
            var (usable, proxy) = await WayOutAsync(vpnRoute, workingRoute, "Pictures", limit.Token);
            if (!usable)
                return saved;

            using var client = new HttpClient(_createHandler(proxy)) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = MaxBytes };
            await System.Threading.Tasks.Parallel.ForEachAsync(requests,
                new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = limit.Token },
                async (request, token) =>
                {
                    // Many failures mean the picture host or the route is down, not a missing picture
                    if (Volatile.Read(ref failures) >= MaxFailures)
                        return;
                    if (await SaveOneAsync(client, request, token) is { } file)
                        saved[request.VideoId] = file;
                    else
                        Interlocked.Increment(ref failures);
                });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Saving pictures took too long; the next check saves the rest. Saved={Saved}, Count={Count}", saved.Count, requests.Count);
        }

        _logger.LogInformation("Pictures saved: Saved={Saved}, Failed={Failed}, Count={Count}", saved.Count, failures, requests.Count);
        return saved;
    }

    /// <summary>
    /// The text at a web address, read through the same route or proxy as the pictures; null when it cannot be read or no
    /// VPN route or proxy can be used (it is then never read directly).
    /// </summary>
    public async Task<string?> ReadTextAsync(string url, string? vpnRoute, string? workingRoute, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeLimit);
        var (usable, proxy) = await WayOutAsync(vpnRoute, workingRoute, url, limit.Token);
        if (!usable)
            return null;

        using var client = new HttpClient(_createHandler(proxy)) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = MaxBytes };
        using var response = await client.GetAsync(url, limit.Token);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Not read: {Url}, Status={Status}", url, response.StatusCode);
            return null;
        }

        return await response.Content.ReadAsStringAsync(limit.Token);
    }

    /// <summary>
    /// How requests of a source go out: through its VPN route, else the proxy of Settings, else directly (no proxy). Not
    /// usable when no route answers or the proxy list has no usable proxy.
    /// </summary>
    private async Task<(bool Usable, Uri? Proxy)> WayOutAsync(string? vpnRoute, string? workingRoute, string what, CancellationToken cancellationToken)
    {
        if (VpnRoutes.UsesVpn(vpnRoute, _settings.VpnGateways))
        {
            var route = await FindRouteAsync(vpnRoute, workingRoute, cancellationToken);
            var address = route == null ? null : VpnRoutes.ProxyAddress(_settings.VpnGateways, route);
            if (address == null)
                _logger.LogWarning("Not fetched: no VPN route answers. Route={Route}, What={What}", vpnRoute ?? VpnRoutes.Default, what);
            return (address != null, address);
        }

        try
        {
            return (true, SettingsProxy.WebAddress(SettingsProxy.AddressForFetch(_settings, ProxyRotator, vpnRoute, _logger)));
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Not fetched: {Problem} What={What}", ex.Message, what);
            return (false, null);
        }
    }

    /// <summary>
    /// The first route that answers. Takes no lease: a few pictures do not disturb a download on the same connection, and
    /// waiting for a free one could hold the check up for as long as a download takes.
    /// </summary>
    internal async Task<string?> FindRouteAsync(string? vpnRoute, string? workingRoute, CancellationToken cancellationToken)
    {
        var routes = SubscriptionService.CheckRoutes(vpnRoute, _settings.VpnGateways).OfType<string>()
            .OrderByDescending(route => route.Equals(workingRoute, StringComparison.OrdinalIgnoreCase))
            .Take(MaxRoutesToTry);
        foreach (var route in routes)
        {
            if (VpnRoutes.ProxyAddress(_settings.VpnGateways, route) == null)
                continue;
            if (_vpnGatewayManager != null)
            {
                var started = await _vpnGatewayManager.EnsureRouteRunningAsync(route, cancellationToken);
                if (!started.Success || await _vpnGatewayManager.CheckRouteHealthAsync(route, fresh: false, cancellationToken) != null)
                {
                    _logger.LogDebug("Route not usable for pictures: Route={Route}", route);
                    continue;
                }
            }

            return route;
        }

        return null;
    }

    private async Task<string?> SaveOneAsync(HttpClient client, ThumbnailRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var target = request.TargetWithoutExtension + Extension(request.Url);
            if (File.Exists(target))
                return target;

            using var response = await client.GetAsync(request.Url, cancellationToken);
            var type = response.Content.Headers.ContentType?.MediaType;
            if (!response.IsSuccessStatusCode || type?.StartsWith("text/", StringComparison.OrdinalIgnoreCase) == true)
            {
                _logger.LogWarning("Failed to download thumbnail: {Url}, Status={Status}, Type={Type}", request.Url, response.StatusCode, type ?? "");
                return null;
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            if (bytes.Length == 0)
                return null;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            // Written aside first, so a half-written file is never taken for the picture
            var partial = $"{target}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllBytesAsync(partial, bytes, cancellationToken);
                File.Move(partial, target, overwrite: true);
            }
            finally
            {
                File.Delete(partial);
            }

            _logger.LogDebug("Downloaded thumbnail: {Path} ({Size} bytes)", target, bytes.Length);
            return target;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Error downloading thumbnail: {Url}, Error={Error}", request.Url, ex.Message);
            return null;
        }
    }

    private static bool IsWebAddress(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    private static string Extension(string url)
    {
        if (url.Contains(".jpg", StringComparison.OrdinalIgnoreCase) || url.Contains(".jpeg", StringComparison.OrdinalIgnoreCase))
            return ".jpg";
        return url.Contains(".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".webp";
    }
}
