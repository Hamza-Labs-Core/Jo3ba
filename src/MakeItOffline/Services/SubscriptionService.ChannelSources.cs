using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// A channel's tabs (Videos, Shorts, Live) and playlists, each added as its own playlist subscription under the
/// channel. Videos found in several of them stay one library item: checks find videos by their ID.
/// </summary>
public partial class SubscriptionService
{
    private static readonly ChannelSourceKind[] Tabs = [ChannelSourceKind.Videos, ChannelSourceKind.Shorts, ChannelSourceKind.Streams];

    /// <summary>The most playlists read from a channel's list of playlists.</summary>
    private const int MaxChannelPlaylists = 500;

    /// <inheritdoc />
    public async Task<ChannelSourceListing> ListChannelSourcesAsync(int channelId, ChannelSourceKinds kinds, CancellationToken cancellationToken = default)
    {
        var channel = await _channelRepository.GetByIdAsync(channelId)
            ?? throw new ArgumentException($"Channel {channelId} does not exist.", nameof(channelId));
        var baseUrl = ChannelTabs.BaseUrlOf(channel.AllUrls, channel.ChannelId);
        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("Listing a channel's tabs and playlists: ChannelId={ChannelId}, Name={Name}, Base={Base}, Kinds={Kinds}",
            channel.Id, channel.Name, baseUrl ?? "(not a YouTube channel)", kinds);
        if (baseUrl == null)
            return new ChannelSourceListing([], [Loc.T("ChannelSources.OnlyYouTube")]);

        var sources = new List<ChannelSource>();
        var problems = new List<string>();
        foreach (var tab in Tabs.Where(tab => kinds.HasFlag(KindsOf(tab))))
        {
            var url = ChannelTabs.TabUrl(baseUrl, tab);
            var result = await FetchThroughRouteAsync(url, channel.VpnRoute, route => CreateListingOptions(route, 1), cancellationToken);
            var title = TabTitle(tab);
            if (result.Success && result.Data != null)
                sources.Add(new ChannelSource(tab, title, url, null) { ChannelName = result.Data.Channel ?? result.Data.Uploader });
            else
                problems.Add(Problem(title, result));
        }

        if (kinds.HasFlag(ChannelSourceKinds.Playlists))
        {
            var result = await FetchThroughRouteAsync(ChannelTabs.PlaylistsUrl(baseUrl), channel.VpnRoute,
                route => CreateListingOptions(route, MaxChannelPlaylists), cancellationToken);
            var title = Loc.T("ChannelSources.Playlists");
            if (result.Success && result.Data != null)
            {
                var playlists = PlaylistsIn(result.Data);
                sources.AddRange(playlists);
                if (playlists.Count == 0)
                    problems.Add(Loc.F("ChannelSources.Problem", title, Loc.T("ChannelSources.NoPlaylists")));
            }
            else
            {
                problems.Add(Problem(title, result));
            }
        }

        var subscribed = (await _playlistRepository.GetSubscribedAsync()).ToList();
        foreach (var source in sources)
            source.AlreadyAdded = FindExisting(subscribed, source) != null;

        stopwatch.Stop();
        _logger.LogInformation(
            "Listed a channel's tabs and playlists: ChannelId={ChannelId}, Sources={Sources}, AlreadyAdded={AlreadyAdded}, Problems={Problems}, Duration={Duration}ms",
            channel.Id, sources.Count, sources.Count(s => s.AlreadyAdded), problems, stopwatch.ElapsedMilliseconds);
        return new ChannelSourceListing(sources, problems);
    }

    /// <inheritdoc />
    public async Task<ChannelSourcesAddResult> AddChannelSourcesAsync(int channelId, IReadOnlyList<ChannelSource> sources, CancellationToken cancellationToken = default)
    {
        var channel = await _channelRepository.GetByIdAsync(channelId)
            ?? throw new ArgumentException($"Channel {channelId} does not exist.", nameof(channelId));
        _logger.LogInformation("Adding a channel's tabs and playlists: ChannelId={ChannelId}, Name={Name}, Count={Count}",
            channel.Id, channel.Name, sources.Count);

        var added = new List<string>();
        var already = new List<string>();
        var failed = new List<string>();
        var known = (await _playlistRepository.GetAllAsync()).ToList();
        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!SubscriptionUrls.IsWebAddress(source.Url))
                    throw new ArgumentException(Loc.F("ChannelSources.NotAWebAddress", source.Url));

                var existing = FindExisting(known, source);
                if (existing is { IsSubscribed: true })
                {
                    already.Add(source.Title);
                    _logger.LogInformation("Channel source already subscribed: ChannelId={ChannelId}, PlaylistId={PlaylistId}, Url={Url}",
                        channel.Id, existing.Id, source.Url);
                    continue;
                }

                if (existing != null)
                {
                    existing.IsSubscribed = true;
                    existing.ChannelId ??= channel.Id;
                    CopyChannelSettings(channel, existing);
                    await _playlistRepository.UpdateAsync(existing);
                    _logger.LogInformation("Channel source subscribed again: ChannelId={ChannelId}, PlaylistId={PlaylistId}, Url={Url}",
                        channel.Id, existing.Id, source.Url);
                }
                else
                {
                    var playlist = new Playlist
                    {
                        Url = source.Url,
                        Name = source.IsTab ? Loc.F("ChannelSources.TabName", NameOf(channel, source), source.Title) : source.Title,
                        PlaylistId = source.PlaylistId,
                        ChannelId = channel.Id,
                        IsSubscribed = true,
                        CreatedAt = DateTime.UtcNow
                    };
                    CopyChannelSettings(channel, playlist);
                    playlist = await _playlistRepository.AddAsync(playlist);
                    known.Add(playlist);
                    _logger.LogInformation("Channel source added: ChannelId={ChannelId}, PlaylistId={PlaylistId}, Kind={Kind}, Url={Url}",
                        channel.Id, playlist.Id, source.Kind, source.Url);
                }

                source.AlreadyAdded = true;
                source.IsChosen = false;
                added.Add(source.Title);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Channel source not added: ChannelId={ChannelId}, Url={Url}", channel.Id, source.Url);
                failed.Add(Loc.F("ChannelSources.Problem", source.Title, ex.Message));
            }
        }

        var result = new ChannelSourcesAddResult(added, already, failed);
        _logger.LogInformation("Added a channel's tabs and playlists: ChannelId={ChannelId}, {Summary}", channel.Id, result.Summary);
        return result;
    }

    /// <summary>The name a new channel has until its details are fetched.</summary>
    public const string PendingName = "Loading...";

    /// <summary>The channel's name; while it has none yet, the name the tab's listing gave, else its address.</summary>
    public static string NameOf(Channel channel, ChannelSource? source = null) =>
        channel.Name != PendingName || channel.IsRenamed
            ? channel.DisplayName
            : source?.ChannelName is { } name && !string.IsNullOrWhiteSpace(name) ? name : channel.Url;

    /// <summary>
    /// The channel's settings are the defaults of its tabs and playlists: auto-download, route, download folder,
    /// profile, library folder and its switches.
    /// </summary>
    private static void CopyChannelSettings(Channel channel, Playlist playlist)
    {
        playlist.AutoDownload = channel.AutoDownload;
        playlist.VpnRoute = channel.VpnRoute;
        playlist.DownloadFolder = channel.DownloadFolder;
        playlist.DownloadProfileId = channel.DownloadProfileId;
        playlist.LibraryFolderId = channel.LibraryFolderId;
        playlist.DontCheck = channel.DontCheck;
        playlist.DontDownload = channel.DontDownload;
        playlist.AlwaysSimulate = channel.AlwaysSimulate;
    }

    /// <summary>A playlist already in the library with the same playlist ID or address.</summary>
    private static Playlist? FindExisting(IEnumerable<Playlist> playlists, ChannelSource source) =>
        playlists.FirstOrDefault(p =>
            source.PlaylistId != null && (p.PlaylistId == source.PlaylistId || SubscriptionUrls.PlaylistIdOf(p.Url) == source.PlaylistId) ||
            ChannelTabs.SameSource(p.Url, source.Url));

    /// <summary>The playlists in a channel's list of playlists, each once, by ID.</summary>
    private static List<ChannelSource> PlaylistsIn(VideoData data) =>
        (data.Entries ?? [])
            .Where(entry => !string.IsNullOrWhiteSpace(entry?.ID))
            .DistinctBy(entry => entry.ID)
            .Select(entry => new ChannelSource(ChannelSourceKind.Playlist,
                string.IsNullOrWhiteSpace(entry.Title) ? entry.ID : entry.Title.Trim(),
                ChannelTabs.PlaylistUrl(entry.ID),
                entry.ID))
            .ToList();

    /// <summary>Only the entries' IDs and titles, and only as many as needed.</summary>
    private OptionSet CreateListingOptions(string? vpnRoute, int max)
    {
        var options = new OptionSet { FlatPlaylist = true };
        options.AddCustomOption("--playlist-items", $"1:{max}");
        VpnRoutes.Apply(options, _settings.VpnGateways, vpnRoute);
        return options;
    }

    private static string Problem(string title, RunResult<VideoData> result)
    {
        var errors = string.Join(" ", YtDlpOutput.GetErrors(result.ErrorOutput)).Trim();
        return Loc.F("ChannelSources.Problem", title, errors.Length == 0 ? Loc.T("ChannelSources.NoAnswer") : errors);
    }

    private static ChannelSourceKinds KindsOf(ChannelSourceKind tab) => tab switch
    {
        ChannelSourceKind.Videos => ChannelSourceKinds.Videos,
        ChannelSourceKind.Shorts => ChannelSourceKinds.Shorts,
        ChannelSourceKind.Streams => ChannelSourceKinds.Streams,
        _ => ChannelSourceKinds.Playlists
    };

    /// <summary>"Videos", "Shorts" or "Live", as YouTube names the tabs.</summary>
    public static string TabTitle(ChannelSourceKind tab) => tab switch
    {
        ChannelSourceKind.Videos => Loc.T("ChannelSources.Videos"),
        ChannelSourceKind.Shorts => Loc.T("ChannelSources.Shorts"),
        ChannelSourceKind.Streams => Loc.T("ChannelSources.Streams"),
        _ => Loc.T("ChannelSources.Playlists")
    };
}
