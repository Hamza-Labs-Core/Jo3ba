using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service interface for managing channel and playlist subscriptions
/// </summary>
public interface ISubscriptionService
{
    /// <summary>
    /// Raised when subscription details arrive or a streaming check finishes. Not raised on the UI thread.
    /// </summary>
    event EventHandler? DetailsLoaded;

    Task<IReadOnlyList<PendingDownload>> GetPendingDownloadsAsync(int? channelId, int? playlistId);

    /// <summary>
    /// The videos not downloaded yet that are in one of these library folders by themselves, or, without folders, those
    /// of no channel and no playlist. Videos of a channel with "Don't download" on are left out.
    /// </summary>
    Task<IReadOnlyList<PendingDownload>> GetPendingOfFoldersAsync(IReadOnlyCollection<int>? folderIds);

    /// <summary>
    /// The same for a custom download (null for none, <paramref name="set"/> with filters as in
    /// <see cref="GetPendingDownloadsAsync(int?, int?, CustomDownload)"/>) or for a schedule.
    /// </summary>
    /// <param name="automatic">
    /// Nobody asked for it now, so leave out videos the user cancelled, those that are gone from their site, and those
    /// whose download failed less than a day ago.
    /// </param>
    Task<IReadOnlyList<PendingDownload>> GetPendingOfFoldersAsync(IReadOnlyCollection<int>? folderIds, CustomDownload? set, bool automatic);

    /// <summary>
    /// The same for a custom download with filters: says which of them it left out before
    /// (<see cref="PendingDownload.LeftOutBefore"/>), and has the live streams it left out that are due for another look.
    /// </summary>
    Task<IReadOnlyList<PendingDownload>> GetPendingDownloadsAsync(int? channelId, int? playlistId, CustomDownload set);

    /// <summary>
    /// The addresses of videos without a library row that the custom download, with its filters as they are, left out
    /// before (<see cref="UnlistedDownloads"/>).
    /// </summary>
    Task<IReadOnlySet<string>> GetUnlistedLeftOutAsync(CustomDownload set);

    /// <summary>Whether an enabled download rule can queue videos of this channel or playlist, so a check of it downloads.</summary>
    Task<bool> RuleDownloadsFromAsync(int? channelId, int? playlistId);

    /// <summary>The streams of the channel or playlist that are live now and not downloaded.</summary>
    Task<IReadOnlyList<Video>> GetLiveNowAsync(int? channelId, int? playlistId);

    // Channel subscription operations
    Task<Channel> SubscribeToChannelAsync(string url, bool autoDownload = false);
    Task<Channel> SubscribeToChannelAsync(string url, bool autoDownload, string? vpnRoute);
    Task UnsubscribeFromChannelAsync(int channelId);
    Task<IEnumerable<Channel>> GetAllChannelSubscriptionsAsync();
    Task<IReadOnlyList<Video>> GetChannelVideosAsync(int channelId, int limit);
    Task<Channel?> GetChannelByIdAsync(int channelId);
    Task UpdateChannelSettingsAsync(int channelId, bool autoDownload);

    // Playlist subscription operations
    Task<Playlist> SubscribeToPlaylistAsync(string url, bool autoDownload = false);
    Task<Playlist> SubscribeToPlaylistAsync(string url, bool autoDownload, string? vpnRoute);
    Task UnsubscribeFromPlaylistAsync(int playlistId);
    Task<IEnumerable<Playlist>> GetAllPlaylistSubscriptionsAsync();
    Task<Playlist?> GetPlaylistByIdAsync(int playlistId);
    Task UpdatePlaylistSettingsAsync(int playlistId, bool autoDownload);

    /// <summary>
    /// A check saw a stream of the library start or end, and saved it. The livestream watcher does the rest: the
    /// notification, alarm, browser, recording and download.
    /// </summary>
    event EventHandler<LivestreamChange>? LivestreamChanged;

    /// <summary>
    /// Sets the feed read after a check for new livestreams; null or empty uses the site's own.
    /// Throws <see cref="ArgumentException"/> when it is not a web address.
    /// </summary>
    Task SetChannelFeedAsync(int channelId, string? feedUrl);

    /// <inheritdoc cref="SetChannelFeedAsync"/>
    Task SetPlaylistFeedAsync(int playlistId, string? feedUrl);

    /// <summary>
    /// Sets the addresses of a channel: the first is its main one, the others are checked too.
    /// Blank lines and repeats are dropped. Throws <see cref="ArgumentException"/> when none is left or one is not a web address.
    /// </summary>
    Task<Channel> UpdateChannelUrlsAsync(int channelId, IEnumerable<string> urls);

    /// <summary>Set the single web address used by future checks of an existing playlist.</summary>
    Task UpdatePlaylistUrlAsync(int playlistId, string url);

    /// <summary>
    /// The download profile for the channel's videos queued from now on; null follows Settings. Nothing else of the
    /// channel changes (its folder, addresses and route stay).
    /// </summary>
    /// <exception cref="ArgumentException">The profile does not exist.</exception>
    Task SetChannelDownloadProfileAsync(int channelId, int? profileId);

    /// <summary>
    /// The download profile for the playlist's videos queued from now on; null follows Settings.
    /// </summary>
    /// <exception cref="ArgumentException">The profile does not exist.</exception>
    Task SetPlaylistDownloadProfileAsync(int playlistId, int? profileId);

    /// <summary>
    /// Sets a channel's own file-name rules; null (or rules that set nothing) follows its profile and Settings.
    /// </summary>
    /// <exception cref="ArgumentException">The rules are not allowed (the message says why).</exception>
    Task SetChannelFileNamesAsync(int channelId, Models.FileNameRules? rules);

    /// <summary>
    /// Sets a playlist's own file-name rules; null (or rules that set nothing) follows its profile and Settings.
    /// </summary>
    /// <exception cref="ArgumentException">The rules are not allowed (the message says why).</exception>
    Task SetPlaylistFileNamesAsync(int playlistId, Models.FileNameRules? rules);

    /// <summary>
    /// Sets the custom download folder for a channel (may be shared with other channels); null or blank follows default.
    /// </summary>
    Task SetChannelDownloadFolderAsync(int channelId, string? downloadFolder);

    /// <summary>
    /// Sets the custom download folder for a playlist (may be shared with other playlists/channels); null or blank follows default.
    /// </summary>
    Task SetPlaylistDownloadFolderAsync(int playlistId, string? downloadFolder);

    /// <summary>Sets or clears a channel's VPN route; null follows App default.</summary>
    Task SetChannelVpnRouteAsync(int channelId, string? vpnRoute);

    /// <summary>
    /// Sets the channel's "Don't check" and "Don't download" switches (see <see cref="SubscriptionSwitches"/>).
    /// It stays subscribed either way.
    /// </summary>
    Task SetChannelSwitchesAsync(int channelId, bool dontCheck, bool dontDownload);

    /// <summary>Sets the channel's "Always simulate" switch (see <see cref="AlwaysSimulate"/>).</summary>
    Task SetChannelAlwaysSimulateAsync(int channelId, bool alwaysSimulate);

    /// <summary>Sets the channel's "Don't add videos to the library" switch (see <see cref="UnlistedDownloads"/>).</summary>
    Task SetChannelDontAddVideosAsync(int channelId, bool dontAddVideos);

    /// <summary>Sets the playlist's "Don't check" and "Don't download" switches. It stays subscribed either way.</summary>
    Task SetPlaylistSwitchesAsync(int playlistId, bool dontCheck, bool dontDownload);

    /// <summary>Sets the playlist's "Always simulate" switch (see <see cref="AlwaysSimulate"/>).</summary>
    Task SetPlaylistAlwaysSimulateAsync(int playlistId, bool alwaysSimulate);

    /// <summary>Sets the playlist's "Don't add videos to the library" switch (see <see cref="UnlistedDownloads"/>).</summary>
    Task SetPlaylistDontAddVideosAsync(int playlistId, bool dontAddVideos);

    /// <summary>Sets or clears a playlist's VPN route; null follows App default.</summary>
    Task SetPlaylistVpnRouteAsync(int playlistId, string? vpnRoute);

    /// <summary>
    /// Sets which items of the channel's list a check reads and how many new videos one check takes
    /// (<see cref="Models.PlaylistRange"/>). An empty range follows the channel's profile.
    /// </summary>
    /// <exception cref="ArgumentException">The values are not allowed (<see cref="Models.PlaylistRange.Validate"/>).</exception>
    Task SetChannelPlaylistRangeAsync(int channelId, Models.PlaylistRange range);

    /// <summary>Sets the playlist's playlist range; an empty range follows its profile.</summary>
    /// <exception cref="ArgumentException">The values are not allowed.</exception>
    Task SetPlaylistPlaylistRangeAsync(int playlistId, Models.PlaylistRange range);

    /// <summary>Persists locally cached avatar and/or banner file paths for a channel.</summary>
    Task UpdateChannelMediaPathsAsync(int channelId, string? thumbnailFilePath, string? bannerFilePath);

    // Many at once (imports and several pasted addresses)

    /// <summary>
    /// What adding each candidate would do (new, merge into an existing channel, subscribe again, already
    /// subscribed, not valid), from one read of the library. Changes nothing.
    /// </summary>
    Task<IReadOnlyList<SubscriptionMatch>> MatchManyAsync(IReadOnlyList<SubscriptionCandidate> candidates);

    /// <summary>
    /// Adds many channels and playlists. A channel already in the library (same channel ID, or one of its
    /// addresses) gets the new address as an extra one instead of a second row; an unsubscribed one is subscribed
    /// again, keeping its folder, route and addresses. New ones get their folder at their first download, and their
    /// details are fetched afterwards, a few at a time, as one operation in the Queue. Rows are saved in batches;
    /// cancelling keeps what was saved. Never throws for a single bad row: it is reported in the result.
    /// </summary>
    Task<AddManyResult> AddManyAsync(
        IReadOnlyList<SubscriptionCandidate> candidates,
        bool autoDownload,
        string? vpnRoute,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default);

    // A channel's tabs and playlists

    /// <summary>
    /// Lists what the channel has, with <c>yt-dlp --flat-playlist</c> on its tabs (<c>/videos</c>, <c>/shorts</c>,
    /// <c>/streams</c>) and its <c>/playlists</c>, through the channel's route. Ones already subscribed are marked. A tab
    /// the channel does not have, or a list that can't be read, is a problem line, not an error. YouTube only: for
    /// another site the listing has one problem that says so.
    /// </summary>
    /// <exception cref="ArgumentException">The channel does not exist.</exception>
    Task<ChannelSourceListing> ListChannelSourcesAsync(int channelId, ChannelSourceKinds kinds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds each tab or playlist as its own playlist subscription under the channel (<see cref="Playlist.ChannelId"/>),
    /// with the channel's settings. Ones already subscribed are skipped, unsubscribed ones are subscribed again. A
    /// failure is reported in the result and the others are still added.
    /// </summary>
    /// <exception cref="ArgumentException">The channel does not exist.</exception>
    Task<ChannelSourcesAddResult> AddChannelSourcesAsync(int channelId, IReadOnlyList<ChannelSource> sources, CancellationToken cancellationToken = default);

    // Metadata fetching
    Task<Channel> FetchChannelMetadataAsync(Channel channel);
    Task<Playlist> FetchPlaylistMetadataAsync(Playlist playlist);

    // Check for new videos
    /// <summary>Whether this channel or playlist adds no videos to the library, by its own switch or that of a folder it is in.</summary>
    Task<bool> AddsNoVideosAsync(int? channelId, int? playlistId);

    Task<IEnumerable<Video>> CheckChannelForNewVideosAsync(int channelId);
    Task<ChannelCheckResult> CheckChannelForNewVideosWithDetailsAsync(int channelId);
    /// <summary>
    /// Check channel for new videos with streaming output via callback
    /// </summary>
    Task<ChannelCheckResult> CheckChannelForNewVideosStreamingAsync(int channelId, Action<string> outputCallback);

    /// <summary>
    /// Check channel for new videos with streaming output and cancellation support.
    /// </summary>
    Task<ChannelCheckResult> CheckChannelForNewVideosStreamingAsync(int channelId, Action<string> outputCallback, CancellationToken cancellationToken)
        => CheckChannelForNewVideosStreamingAsync(channelId, outputCallback);

    /// <summary>
    /// The same as part of a run with a video limit: <paramref name="countFound"/> is called for each video the check adds
    /// to the library, and the check stops there when it gives the limit reached (<see cref="LimitedRun.CountFound"/>).
    /// </summary>
    Task<ChannelCheckResult> CheckChannelForNewVideosStreamingAsync(int channelId, Action<string> outputCallback, Func<string?>? countFound, CancellationToken cancellationToken)
        => CheckChannelForNewVideosStreamingAsync(channelId, outputCallback, cancellationToken);

    Task<IEnumerable<Video>> CheckPlaylistForNewVideosAsync(int playlistId);
    Task<ChannelCheckResult> CheckPlaylistForNewVideosWithDetailsAsync(int playlistId);
    /// <summary>
    /// Check playlist for new videos with streaming output via callback
    /// </summary>
    Task<ChannelCheckResult> CheckPlaylistForNewVideosStreamingAsync(int playlistId, Action<string> outputCallback);

    /// <summary>
    /// Check playlist for new videos with streaming output and cancellation support.
    /// </summary>
    Task<ChannelCheckResult> CheckPlaylistForNewVideosStreamingAsync(int playlistId, Action<string> outputCallback, CancellationToken cancellationToken)
        => CheckPlaylistForNewVideosStreamingAsync(playlistId, outputCallback);

    /// <summary>
    /// The same as part of a run with a video limit: <paramref name="countFound"/> is called for each video the check adds
    /// to the library, and the check stops there when it gives the limit reached (<see cref="LimitedRun.CountFound"/>).
    /// </summary>
    Task<ChannelCheckResult> CheckPlaylistForNewVideosStreamingAsync(int playlistId, Action<string> outputCallback, Func<string?>? countFound, CancellationToken cancellationToken)
        => CheckPlaylistForNewVideosStreamingAsync(playlistId, outputCallback, cancellationToken);
    Task<IEnumerable<Video>> CheckAllSubscriptionsForNewVideosAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Does, in the background, what finished checks left: gives files named after a video's ID their real name, and reads
    /// comments (Settings → Downloads → Get comments with checks). Called once what a check found is handed over; nothing
    /// needs to wait for it.
    /// </summary>
    Task RunAfterChecksAsync();

    // Statistics
    Task<SubscriptionStats> GetSubscriptionStatsAsync();
    Task<ChannelStatistics> GetChannelStatisticsAsync(int channelId);

    /// <summary>
    /// Fetches one video's metadata (<c>-J</c>) through a VPN route, the way a check does: the pinned route, or the
    /// app's pool with a move to another server when YouTube blocks one. Upcoming streams answer too.
    /// </summary>
    Task<YoutubeDLSharp.RunResult<YoutubeDLSharp.Metadata.VideoData>> FetchVideoAsync(string url, string? vpnRoute);

    /// <summary>As <see cref="FetchVideoAsync"/>, with the video's comments (up to Settings → Downloads → most comments).</summary>
    Task<YoutubeDLSharp.RunResult<YoutubeDLSharp.Metadata.VideoData>> FetchVideoWithCommentsAsync(string url, string? vpnRoute);
}

/// <summary>
/// Statistics about subscriptions
/// </summary>
public class SubscriptionStats : ShownItem
{
    public int TotalPendingDownloads { get; set; }
    public bool HasPendingDownloads => TotalPendingDownloads > 0;
    public int TotalChannels { get; set; }
    public int SubscribedChannels { get; set; }
    public int TotalPlaylists { get; set; }
    public int SubscribedPlaylists { get; set; }
    public int NewVideosToday { get; set; }
    public int NewVideosThisWeek { get; set; }
}
