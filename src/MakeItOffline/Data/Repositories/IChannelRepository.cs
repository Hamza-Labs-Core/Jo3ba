using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository interface for Channel entity operations
/// </summary>
public interface IChannelRepository
{
    Task<Channel?> GetByIdAsync(int id);
    Task<Channel?> GetByUrlAsync(string url);
    Task<Channel?> GetByChannelIdAsync(string channelId);

    /// <summary>
    /// The channel that is already in the library for this channel ID or address: first one with the same
    /// <see cref="Channel.ChannelId"/>, else one whose main or extra address is the same, ignoring case,
    /// http/https, www. and a trailing slash. Null when there is none.
    /// </summary>
    Task<Channel?> FindExistingAsync(string? channelId, string url);

    /// <summary>
    /// Adds the new channels and saves the changed ones in one database transaction.
    /// </summary>
    Task SaveManyAsync(IReadOnlyCollection<Channel> added, IReadOnlyCollection<Channel> changed);
    Task<IEnumerable<Channel>> GetAllAsync();
    Task<IEnumerable<Channel>> GetSubscribedAsync();
    Task<IEnumerable<Channel>> GetDueForCheckAsync(int maxIntervalMinutes);
    Task<Channel> AddAsync(Channel channel);
    Task<Channel> UpdateAsync(Channel channel);
    Task RecordCheckAsync(int id, DateTime checkedAt, string? error, string? warnings = null);

    /// <summary>Adds a line to the warnings of its last check, for work that went on after the check.</summary>
    Task AddCheckWarningAsync(int id, string warning);
    /// <summary>A check read the whole list, so nothing is left from when checks read only its first items.</summary>
    Task SetWholeListReadAsync(int id);
    /// <summary>The list a check got through; empty while one is under way. Changes nothing else.</summary>
    Task SetReadListAsync(int id, string list);
    /// <summary>Sets the feed read for new livestreams; null uses the site's own. Changes nothing else.</summary>
    Task SetFeedAsync(int id, string? feedUrl);
    Task DeleteAsync(int id);
    Task<bool> ExistsAsync(string url);
    Task<int> GetTotalCountAsync();
    Task<int> GetSubscribedCountAsync();

    /// <summary>
    /// Sets (or, with null, clears) the download profile of a channel, changing nothing else.
    /// </summary>
    /// <exception cref="ArgumentException">The profile does not exist.</exception>
    /// <exception cref="InvalidOperationException">The channel does not exist.</exception>
    Task SetDownloadProfileAsync(int channelId, int? profileId);

    /// <summary>
    /// Sets (or, with null or rules that set nothing, clears) the channel's own file-name rules, changing nothing else.
    /// </summary>
    /// <exception cref="InvalidOperationException">The channel does not exist.</exception>
    Task SetFileNamesAsync(int channelId, Models.FileNameRules? rules);

    /// <summary>Sets or clears a channel's custom download folder; null follows the default library folder.</summary>
    Task SetDownloadFolderAsync(int channelId, string? downloadFolder);

    /// <summary>Sets or clears a channel's VPN route; null follows App default.</summary>
    Task SetVpnRouteAsync(int channelId, string? vpnRoute);

    /// <summary>
    /// Sets the channel's playlist range (<see cref="Models.PlaylistRange"/>); an empty range follows its profile.
    /// Only these three columns change.
    /// </summary>
    /// <exception cref="InvalidOperationException">The channel does not exist.</exception>
    Task SetPlaylistRangeAsync(int channelId, Models.PlaylistRange range);

    /// <summary>Sets its "Don't check" and "Don't download" switches. Throws when the channel is gone.</summary>
    Task SetSwitchesAsync(int channelId, bool dontCheck, bool dontDownload);

    /// <summary>Sets its "Always simulate" switch. Throws when the channel is gone.</summary>
    Task SetAlwaysSimulateAsync(int channelId, bool alwaysSimulate);

    /// <summary>Sets "Don't add videos to the library"; turning it on turns the other switches off.</summary>
    Task SetDontAddVideosAsync(int channelId, bool dontAddVideos);

    /// <summary>Updates the cached local avatar and/or banner file paths for a channel.</summary>
    Task UpdateMediaPathsAsync(int channelId, string? thumbnailFilePath, string? bannerFilePath);

    /// <summary>Computes rich video, watch, storage, and duration statistics for a channel from SQLite.</summary>
    Task<Models.ChannelStatistics> GetChannelStatisticsAsync(int channelId);

    /// <summary>
    /// Number of videos per channel ID. Channels without videos are left out.
    /// </summary>
    Task<IReadOnlyDictionary<int, int>> GetVideoCountsAsync();
}
