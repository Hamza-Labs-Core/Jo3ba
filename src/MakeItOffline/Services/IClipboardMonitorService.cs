using System;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for monitoring clipboard and detecting video URLs
/// </summary>
public interface IClipboardMonitorService
{
    /// <summary>
    /// Event raised when a valid URL is detected in clipboard
    /// </summary>
    event EventHandler<UrlDetectionResult>? UrlDetected;

    /// <summary>
    /// Start monitoring clipboard
    /// </summary>
    Task StartMonitoringAsync();

    /// <summary>
    /// Stop monitoring clipboard
    /// </summary>
    void StopMonitoring();

    /// <summary>
    /// Check clipboard once for URLs (useful for focus-based monitoring)
    /// </summary>
    /// <returns>URL detection result if URL found, null otherwise</returns>
    Task<UrlDetectionResult?> CheckClipboardOnceAsync();

    /// <summary>
    /// The app's window came to the front: looks at the clipboard once, unless watching is off or it is already
    /// looked at all the time.
    /// </summary>
    Task CheckOnFocusAsync();

    /// <summary>The video link on the clipboard now, or null. For when the user asks: it offers nothing by itself.</summary>
    Task<UrlDetectionResult?> ReadLinkAsync();

    /// <summary>
    /// Parse a URL and detect its type and metadata
    /// </summary>
    /// <param name="url">URL to parse</param>
    /// <returns>URL detection result</returns>
    UrlDetectionResult ParseUrl(string url);

    /// <summary>
    /// Validate if a URL is supported for downloading
    /// </summary>
    /// <param name="url">URL to validate</param>
    /// <returns>True if URL is valid and supported</returns>
    bool IsUrlSupported(string url);

    /// <summary>
    /// Get current clipboard text content
    /// </summary>
    /// <returns>Clipboard text or null if empty/not text</returns>
    Task<string?> GetClipboardTextAsync();

    /// <summary>
    /// Whether monitoring is currently active
    /// </summary>
    bool IsMonitoring { get; }

    /// <summary>
    /// Update monitoring settings
    /// </summary>
    /// <param name="settings">New settings to apply</param>
    void UpdateSettings(ClipboardMonitorSettings settings);
}
