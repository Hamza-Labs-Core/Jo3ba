using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Opens a stream in the browser, once by itself when it starts and whenever it is asked to.</summary>
public sealed class LivestreamBrowser
{
    private readonly IMirrorService _mirrors;
    private readonly Action<string> _open;
    private readonly ConcurrentDictionary<int, byte> _attempted = new();
    private readonly ILoggerService _logger = LoggerService.ForContext<LivestreamBrowser>();

    public LivestreamBrowser(IMirrorService mirrors)
        : this(mirrors, url => SystemShell.Start(new ProcessStartInfo(url) { UseShellExecute = true }))
    {
    }

    internal LivestreamBrowser(IMirrorService mirrors, Action<string> open)
    {
        _mirrors = mirrors;
        _open = open;
    }

    public bool OpenOnStart(Video video, LivestreamSettings? settings)
    {
        // A temporary return to Upcoming must not keep opening tabs. Manual clicks can always retry.
        return settings is { Watch: true } && (video.LiveOpenOverride ?? settings.OpenInBrowserOnStart) && _attempted.TryAdd(video.Id, 0) && Open(video);
    }

    public bool Open(Video video)
    {
        try
        {
            var target = _mirrors.ResolveBrowserUrl(video.Url);
            if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                _logger.LogWarning("No web address for livestream {VideoId}", video.Id);
                return false;
            }

            _open(uri.AbsoluteUri);
            _logger.LogInformation("Opened livestream {VideoId} in the browser", video.Id);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not open livestream {VideoId} in the browser", video.Id);
            return false;
        }
    }
}
