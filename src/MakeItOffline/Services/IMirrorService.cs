using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Result of probing a mirror instance for reachability and latency.
/// </summary>
public sealed record MirrorHealthCheckResult(
    bool IsHealthy,
    long LatencyMs,
    int? StatusCode,
    string? ErrorMessage,
    DateTime CheckedAtUtc);

/// <summary>
/// Rewrites YouTube URLs to configured Invidious, Piped, or custom mirrors and checks mirror health.
/// </summary>
public interface IMirrorService
{
    /// <summary>
    /// True when at least one enabled mirror instance has a valid HTTP/HTTPS base URL.
    /// </summary>
    bool HasConfiguredMirror { get; }

    /// <summary>
    /// True when mirrors are enabled, configured for "Open in browser", and an active valid mirror exists.
    /// </summary>
    bool IsBrowserMirrorActive { get; }

    /// <summary>
    /// True when mirrors are enabled, configured as a download fallback, and an active valid mirror exists.
    /// </summary>
    bool IsDownloadFallbackActive { get; }

    /// <summary>
    /// Returns the currently active enabled mirror with a valid base URL, or null if none is available.
    /// </summary>
    MirrorInstance? GetActiveMirror();

    /// <summary>Every enabled mirror with a valid address, in the order of Settings.</summary>
    IReadOnlyList<MirrorInstance> GetMirrors() => [];

    /// <summary>
    /// Validates and normalizes a mirror base URL. Only absolute HTTP and HTTPS URLs are permitted.
    /// </summary>
    bool IsValidBaseUrl(string? baseUrl, out string normalizedBaseUrl, out string? error);

    /// <summary>
    /// Returns true if the URL points to a supported YouTube host over HTTP/HTTPS.
    /// </summary>
    bool IsYouTubeUrl(string? url);

    /// <summary>
    /// Rewrites a YouTube URL to the specified (or active) mirror. Non-YouTube URLs or invalid inputs
    /// are returned untouched.
    /// </summary>
    string RewriteUrl(string url, MirrorInstance? mirror = null);

    /// <summary>
    /// Resolves the URL to open in a browser, rewriting YouTube URLs when <see cref="IsBrowserMirrorActive"/> is true.
    /// </summary>
    string ResolveBrowserUrl(string url);

    /// <summary>
    /// Explicitly rewrites a YouTube URL using the specified (or active) mirror, returning null if no valid mirror
    /// is available or the URL is not a rewritable YouTube URL.
    /// </summary>
    string? TryGetMirrorUrl(string url, MirrorInstance? mirror = null);

    /// <summary>
    /// Returns a rewritten mirror URL for download fallback when <see cref="IsDownloadFallbackActive"/> is true
    /// and the URL is a YouTube URL; otherwise returns null.
    /// </summary>
    string? TryGetDownloadFallbackUrl(string url);

    /// <summary>
    /// Probes a mirror instance with a lightweight HTTP health check, updating its health metadata.
    /// </summary>
    Task<MirrorHealthCheckResult> TestMirrorAsync(MirrorInstance instance, CancellationToken cancellationToken = default);
}
