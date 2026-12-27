using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MakeItOffline.Avalonia.Models;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for monitoring clipboard and detecting video URLs
/// </summary>
public class ClipboardMonitorService : IClipboardMonitorService
{
    private readonly ILogger<ClipboardMonitorService> _logger;
    private ClipboardMonitorSettings _settings;
    private Timer? _pollingTimer;
    private string? _lastProcessedUrl;
    private readonly HashSet<string> _processedUrls = new();

    public event EventHandler<UrlDetectionResult>? UrlDetected;

    public bool IsMonitoring { get; private set; }

    /// <summary>Reads the clipboard's text; a test gives its own.</summary>
    internal Func<Task<string?>>? ReadText { get; set; }

    // YouTube URL patterns
    private static readonly Regex YoutubeVideoRegex = new(
        @"(?:https?://)?(?:www\.|m\.)?(?:youtube\.com/watch\?v=|youtu\.be/|youtube\.com/embed/|youtube\.com/v/)([a-zA-Z0-9_-]{11})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex YoutubeShortRegex = new(
        @"(?:https?://)?(?:www\.|m\.)?youtube\.com/shorts/([a-zA-Z0-9_-]{11})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex YoutubeChannelRegex = new(
        @"(?:https?://)?(?:www\.|m\.)?youtube\.com/channel/([a-zA-Z0-9_-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex YoutubeUserRegex = new(
        @"(?:https?://)?(?:www\.|m\.)?youtube\.com/@([a-zA-Z0-9_-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex YoutubePlaylistRegex = new(
        @"(?:https?://)?(?:www\.|m\.)?youtube\.com/playlist\?list=([a-zA-Z0-9_-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex YoutubeLiveRegex = new(
        @"(?:https?://)?(?:www\.|m\.)?youtube\.com/live/([a-zA-Z0-9_-]{11})",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // General video URL patterns (for other platforms)
    private static readonly Regex VimeoRegex = new(
        @"(?:https?://)?(?:www\.)?vimeo\.com/(\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex DailymotionRegex = new(
        @"(?:https?://)?(?:www\.)?dailymotion\.com/video/([a-zA-Z0-9]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public ClipboardMonitorService(ILogger<ClipboardMonitorService> logger, ClipboardMonitorSettings settings)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        _logger.LogDebug("ClipboardMonitorService initialized with settings: Enabled={Enabled}, AutoAdd={AutoAdd}, Continuous={Continuous}",
            settings.Enabled, settings.AutoAddToQueue, settings.ContinuousMonitoring);
    }

    public async Task StartMonitoringAsync()
    {
        if (!_settings.Enabled)
        {
            _logger.LogInformation("Clipboard monitoring is disabled in settings");
            return;
        }

        if (IsMonitoring)
        {
            _logger.LogWarning("Clipboard monitoring is already active");
            return;
        }

        _logger.LogInformation("Starting clipboard monitoring (Continuous: {Continuous}, Interval: {Interval}s)",
            _settings.ContinuousMonitoring, _settings.PollingIntervalSeconds);

        IsMonitoring = true;

        // Note: Clipboard access will be initialized when needed
        // Avalonia's clipboard API requires a TopLevel (Window) instance
        // The clipboard will be accessed via TopLevel.GetTopLevel() when checking

        if (_settings.ContinuousMonitoring)
        {
            // Start polling timer
            var interval = TimeSpan.FromSeconds(_settings.PollingIntervalSeconds);
            _pollingTimer = new Timer(
                async _ => await CheckClipboardAsync(),
                null,
                TimeSpan.Zero,
                interval);

            _logger.LogDebug("Started continuous clipboard polling with {Interval}s interval", _settings.PollingIntervalSeconds);
        }
        else
        {
            _logger.LogDebug("Focus-based monitoring enabled (no continuous polling)");
        }

        await Task.CompletedTask;
    }

    public void StopMonitoring()
    {
        if (!IsMonitoring)
        {
            return;
        }

        _logger.LogInformation("Stopping clipboard monitoring");

        _pollingTimer?.Dispose();
        _pollingTimer = null;
        IsMonitoring = false;

        _logger.LogDebug("Clipboard monitoring stopped");
    }

    public async Task<UrlDetectionResult?> CheckClipboardOnceAsync()
    {
        _logger.LogDebug("Manual clipboard check triggered");
        return await CheckClipboardAsync();
    }

    public async Task CheckOnFocusAsync()
    {
        if (IsMonitoring && !_settings.ContinuousMonitoring)
            await CheckClipboardAsync();
    }

    public async Task<UrlDetectionResult?> ReadLinkAsync()
    {
        var text = await (ReadText ?? GetClipboardTextAsync)();
        var link = string.IsNullOrWhiteSpace(text) ? null : ParseUrl(LinkIn(text));
        return link is { IsValid: true } ? link : null;
    }

    private async Task<UrlDetectionResult?> CheckClipboardAsync()
    {
        try
        {
            var text = await (ReadText ?? GetClipboardTextAsync)();

            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            // Check if this URL was already processed
            if (_settings.IgnoreDuplicates && _processedUrls.Contains(text))
            {
                _logger.LogDebug("Ignoring duplicate URL: {Url}", text);
                return null;
            }

            // Check if URL has changed since last check
            if (text == _lastProcessedUrl)
            {
                return null;
            }

            _logger.LogDebug("Clipboard content changed: {Text}", text.Length > 100 ? text.Substring(0, 100) + "..." : text);

            // Try to parse as URL
            var result = ParseUrl(LinkIn(text));

            if (result.IsValid)
            {
                _logger.LogInformation("Valid {Type} URL detected: {Url} (Platform: {Platform})",
                    result.UrlType, result.NormalizedUrl, result.Platform);

                _lastProcessedUrl = text;
                _processedUrls.Add(text);

                // Raise event on UI thread
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    UrlDetected?.Invoke(this, result);
                });

                return result;
            }
            else
            {
                _logger.LogDebug("Clipboard content is not a supported video URL: {Text}",
                    text.Length > 50 ? text.Substring(0, 50) + "..." : text);
            }

            _lastProcessedUrl = text;
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking clipboard content");
            return null;
        }
    }

    /// <summary>
    /// The first link that has a line of its own, as Tartube reads the clipboard. A link inside a sentence, or in a
    /// copied log, was not copied to be downloaded.
    /// </summary>
    internal string LinkIn(string text) => text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .FirstOrDefault(line => !line.Any(char.IsWhiteSpace) && ParseUrl(line).IsValid) ?? string.Empty;

    public async Task<string?> GetClipboardTextAsync()
    {
        try
        {
            // Get the main window's TopLevel for clipboard access
            var topLevel = global::Avalonia.Application.Current?.ApplicationLifetime is
                IClassicDesktopStyleApplicationLifetime desktop
                ? TopLevel.GetTopLevel(desktop.MainWindow)
                : null;

            if (topLevel?.Clipboard == null)
            {
                _logger.LogWarning("Clipboard instance not available (no TopLevel or MainWindow)");
                return null;
            }

#pragma warning disable CS0618 // Type or member is obsolete
            var text = await topLevel.Clipboard.GetTextAsync();
#pragma warning restore CS0618 // Type or member is obsolete
            return text;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read clipboard text");
            return null;
        }
    }

    public UrlDetectionResult ParseUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return new UrlDetectionResult
            {
                IsValid = false,
                ErrorMessage = "URL is empty or whitespace"
            };
        }

        var trimmedUrl = url.Trim();

        // Try YouTube patterns first (most common)
        var result = TryParseYouTubeUrl(trimmedUrl);
        if (result != null) return result;

        // Try other platforms
        result = TryParseVimeoUrl(trimmedUrl);
        if (result != null) return result;

        result = TryParseDailymotionUrl(trimmedUrl);
        if (result != null) return result;

        // URL not recognized
        return new UrlDetectionResult
        {
            Url = trimmedUrl,
            IsValid = false,
            ErrorMessage = "URL is not from a supported platform",
            Platform = "Unknown"
        };
    }

    private UrlDetectionResult? TryParseYouTubeUrl(string url)
    {
        // Check for live streams
        var liveMatch = YoutubeLiveRegex.Match(url);
        if (liveMatch.Success)
        {
            return new UrlDetectionResult
            {
                Url = url,
                NormalizedUrl = $"https://www.youtube.com/watch?v={liveMatch.Groups[1].Value}",
                UrlType = UrlType.LiveStream,
                VideoId = liveMatch.Groups[1].Value,
                IsValid = true,
                Platform = "YouTube"
            };
        }

        // Check for shorts
        var shortMatch = YoutubeShortRegex.Match(url);
        if (shortMatch.Success)
        {
            return new UrlDetectionResult
            {
                Url = url,
                NormalizedUrl = $"https://www.youtube.com/watch?v={shortMatch.Groups[1].Value}",
                UrlType = UrlType.Short,
                VideoId = shortMatch.Groups[1].Value,
                IsValid = true,
                Platform = "YouTube"
            };
        }

        // Check for playlists
        var playlistMatch = YoutubePlaylistRegex.Match(url);
        if (playlistMatch.Success)
        {
            return new UrlDetectionResult
            {
                Url = url,
                NormalizedUrl = $"https://www.youtube.com/playlist?list={playlistMatch.Groups[1].Value}",
                UrlType = UrlType.Playlist,
                PlaylistId = playlistMatch.Groups[1].Value,
                IsValid = true,
                Platform = "YouTube"
            };
        }

        // Check for channels (by ID)
        var channelMatch = YoutubeChannelRegex.Match(url);
        if (channelMatch.Success)
        {
            return new UrlDetectionResult
            {
                Url = url,
                NormalizedUrl = $"https://www.youtube.com/channel/{channelMatch.Groups[1].Value}",
                UrlType = UrlType.Channel,
                ChannelId = channelMatch.Groups[1].Value,
                IsValid = true,
                Platform = "YouTube"
            };
        }

        // Check for channels (by username)
        var userMatch = YoutubeUserRegex.Match(url);
        if (userMatch.Success)
        {
            return new UrlDetectionResult
            {
                Url = url,
                NormalizedUrl = $"https://www.youtube.com/@{userMatch.Groups[1].Value}",
                UrlType = UrlType.Channel,
                ChannelUsername = userMatch.Groups[1].Value,
                IsValid = true,
                Platform = "YouTube"
            };
        }

        // Check for regular videos
        var videoMatch = YoutubeVideoRegex.Match(url);
        if (videoMatch.Success)
        {
            return new UrlDetectionResult
            {
                Url = url,
                NormalizedUrl = $"https://www.youtube.com/watch?v={videoMatch.Groups[1].Value}",
                UrlType = UrlType.Video,
                VideoId = videoMatch.Groups[1].Value,
                IsValid = true,
                Platform = "YouTube"
            };
        }

        return null;
    }

    private UrlDetectionResult? TryParseVimeoUrl(string url)
    {
        var match = VimeoRegex.Match(url);
        if (match.Success)
        {
            return new UrlDetectionResult
            {
                Url = url,
                NormalizedUrl = $"https://vimeo.com/{match.Groups[1].Value}",
                UrlType = UrlType.Video,
                VideoId = match.Groups[1].Value,
                IsValid = true,
                Platform = "Vimeo"
            };
        }

        return null;
    }

    private UrlDetectionResult? TryParseDailymotionUrl(string url)
    {
        var match = DailymotionRegex.Match(url);
        if (match.Success)
        {
            return new UrlDetectionResult
            {
                Url = url,
                NormalizedUrl = $"https://www.dailymotion.com/video/{match.Groups[1].Value}",
                UrlType = UrlType.Video,
                VideoId = match.Groups[1].Value,
                IsValid = true,
                Platform = "Dailymotion"
            };
        }

        return null;
    }

    public bool IsUrlSupported(string url)
    {
        var result = ParseUrl(url);
        return result.IsValid;
    }

    public void UpdateSettings(ClipboardMonitorSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _logger.LogInformation("Updating clipboard monitor settings");

        var wasMonitoring = IsMonitoring;
        var settingsChanged = _settings.ContinuousMonitoring != settings.ContinuousMonitoring ||
                             _settings.PollingIntervalSeconds != settings.PollingIntervalSeconds;

        _settings = settings;

        // Restart monitoring if settings changed
        if (wasMonitoring && settingsChanged)
        {
            _logger.LogDebug("Restarting monitoring due to settings change");
            StopMonitoring();
            _ = StartMonitoringAsync();
        }
    }

    public void Dispose()
    {
        StopMonitoring();
    }
}
