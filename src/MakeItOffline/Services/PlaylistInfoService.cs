using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for fetching playlist information using yt-dlp
/// </summary>
public class PlaylistInfoService : IPlaylistInfoService
{
    private readonly IYtDlpRunner _ytdl;
    private readonly ILoggerService _logger;
    private readonly AppSettings? _settings;
    private readonly Func<string?, CancellationToken, Task<string?>> _useRoute;
    private readonly ProxyRotator _proxies;

    public PlaylistInfoService(string ytDlpPath, ILoggerService logger, AppSettings? settings = null, DownloadService? downloads = null)
        : this(new YoutubeDlRunner(settings ?? new AppSettings()) { YoutubeDLPath = ytDlpPath }, logger, settings,
            downloads == null ? null : downloads.UseRouteAsync, downloads?.ProxyRotator)
    {
        _logger.LogDebug("PlaylistInfoService initialized with yt-dlp path: {YtDlpPath}", ytDlpPath);
    }

    internal PlaylistInfoService(IYtDlpRunner runner, ILoggerService logger, AppSettings? settings,
        Func<string?, CancellationToken, Task<string?>>? useRoute = null, ProxyRotator? proxies = null)
    {
        _proxies = proxies ?? new ProxyRotator();
        _ytdl = runner;
        _logger = logger;
        _settings = settings;
        _useRoute = useRoute ?? ((choice, _) => Task.FromResult(SubscriptionService.CheckRoutes(choice, _settings?.VpnGateways)[0]));
    }

    /// <summary>The VPN route, else the proxy of Settings → Network, as for downloads.</summary>
    private async Task ApplyRouteAsync(OptionSet options, string? vpnRoute, CancellationToken cancellationToken)
    {
        var route = await _useRoute(vpnRoute, cancellationToken);
        if (_settings != null)
            SettingsProxy.ApplyToFetch(options, _settings, _proxies, route, _logger);
        VpnRoutes.Apply(options, _settings?.VpnGateways, route);
    }

    /// <inheritdoc/>
    public Task<PlaylistInfo?> GetPlaylistInfoAsync(string playlistUrl, CancellationToken cancellationToken = default)
        => GetPlaylistInfoAsync(playlistUrl, null, cancellationToken);

    public async Task<PlaylistInfo?> GetPlaylistInfoAsync(string playlistUrl, string? vpnRoute, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("Fetching playlist info: URL={Url}", playlistUrl);

        try
        {
            // Use flat-playlist to quickly get playlist metadata without downloading video info
            var options = new OptionSet
            {
                FlatPlaylist = true
            };
            await ApplyRouteAsync(options, vpnRoute, cancellationToken);

            var result = await _ytdl.RunVideoDataFetchAsync(playlistUrl, ct: cancellationToken, overrideOptions: options);

            if (result.Success && result.Data != null)
            {
                var data = result.Data;

                var playlistInfo = new PlaylistInfo
                {
                    Title = data.Title ?? "Unknown Playlist",
                    VideoCount = data.Entries?.Count() ?? 0,
                    Uploader = data.Uploader ?? data.Channel,
                    Description = data.Description,
                    Id = data.ID
                };

                stopwatch.Stop();
                _logger.LogInformation("Playlist info fetched successfully: Title={Title}, VideoCount={Count}, Duration={Duration}ms",
                    playlistInfo.Title, playlistInfo.VideoCount, stopwatch.ElapsedMilliseconds);

                return playlistInfo;
            }
            else
            {
                stopwatch.Stop();
                _logger.LogWarning("Failed to fetch playlist info: URL={Url}, Duration={Duration}ms",
                    playlistUrl, stopwatch.ElapsedMilliseconds);
                return null;
            }
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Exception while fetching playlist info: URL={Url}, Duration={Duration}ms",
                playlistUrl, stopwatch.ElapsedMilliseconds);
            return null;
        }
    }

    /// <inheritdoc/>
    public Task<List<PlaylistVideoEntry>> GetPlaylistVideosAsync(string playlistUrl, CancellationToken cancellationToken = default)
        => GetPlaylistVideosAsync(playlistUrl, null, cancellationToken);

    public Task<List<PlaylistVideoEntry>> GetPlaylistVideosAsync(string playlistUrl, string? vpnRoute, CancellationToken cancellationToken = default)
        => GetPlaylistVideosAsync(playlistUrl, vpnRoute, PlaylistRange.None, PlaylistOrder.Normal, cancellationToken);

    /// <inheritdoc/>
    public async Task<List<PlaylistVideoEntry>> GetPlaylistVideosAsync(string playlistUrl, string? vpnRoute, PlaylistRange range, PlaylistOrder order,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("Fetching playlist videos: URL={Url}, Range={Range}, Order={Order}", playlistUrl, range.Describe(), order);

        try
        {
            // Use flat-playlist to get video list without full metadata
            var options = new OptionSet
            {
                FlatPlaylist = true
            };
            range.ApplyTo(options);
            PlaylistOrders.ApplyTo(options, order);
            await ApplyRouteAsync(options, vpnRoute, cancellationToken);

            var result = await _ytdl.RunVideoDataFetchAsync(playlistUrl, ct: cancellationToken, overrideOptions: options);

            if (result.Success && result.Data != null && result.Data.Entries != null)
            {
                SubscriptionEntries.Prepare(result.Data, playlistUrl);
                var videos = new List<PlaylistVideoEntry>();
                int index = 1;

                foreach (var entry in result.Data.Entries.Where(entry => !string.IsNullOrEmpty(entry.WebpageUrl)))
                {
                    var videoEntry = new PlaylistVideoEntry
                    {
                        Url = entry.WebpageUrl,
                        Title = entry.Title ?? "Unknown Title",
                        Id = entry.ID,
                        Duration = entry.Duration,
                        Uploader = entry.Uploader ?? entry.Channel,
                        PlaylistIndex = index++
                    };

                    videos.Add(videoEntry);
                }

                stopwatch.Stop();
                _logger.LogInformation("Playlist videos fetched successfully: VideoCount={Count}, Duration={Duration}ms",
                    videos.Count, stopwatch.ElapsedMilliseconds);

                return videos;
            }
            else
            {
                stopwatch.Stop();
                var error = string.Join(" ", YtDlpOutput.GetErrors(result.ErrorOutput)).Trim();
                _logger.LogWarning("Failed to fetch playlist videos: URL={Url}, Duration={Duration}ms, Error={Error}",
                    playlistUrl, stopwatch.ElapsedMilliseconds, error);
                throw new PlaylistReadException(error);
            }
        }
        catch (Exception ex) when (ex is not PlaylistReadException)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Exception while fetching playlist videos: URL={Url}, Duration={Duration}ms",
                playlistUrl, stopwatch.ElapsedMilliseconds);
            throw new PlaylistReadException(ex.Message, ex);
        }
    }
}
