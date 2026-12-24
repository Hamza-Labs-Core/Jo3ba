using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository interface for Playlist entity operations
/// </summary>
public interface IPlaylistRepository
{
    Task<Playlist?> GetByIdAsync(int id);
    /// <summary>Change just the address and its external playlist ID, preserving the local ID and video links.</summary>
    Task SetUrlAsync(int id, string url, string? externalId);
    Task<Playlist?> GetByUrlAsync(string url);
    Task<Playlist?> GetByPlaylistIdAsync(string playlistId);

    /// <summary>
    /// Adds the new playlists and saves the changed ones in one database transaction.
    /// </summary>
    Task SaveManyAsync(IReadOnlyCollection<Playlist> added, IReadOnlyCollection<Playlist> changed);
    Task<IEnumerable<Playlist>> GetAllAsync();
    Task<IEnumerable<Playlist>> GetSubscribedAsync();
    Task<IEnumerable<Playlist>> GetDueForCheckAsync(int maxIntervalMinutes);
    Task<IEnumerable<Playlist>> GetByChannelIdAsync(int channelId);
    Task<Playlist> AddAsync(Playlist playlist);
    Task<Playlist> UpdateAsync(Playlist playlist);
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
    /// Sets (or, with null, clears) the download profile of a playlist, changing nothing else.
    /// </summary>
    /// <exception cref="ArgumentException">The profile does not exist.</exception>
    /// <exception cref="InvalidOperationException">The playlist does not exist.</exception>
    Task SetDownloadProfileAsync(int playlistId, int? profileId);

    /// <summary>
    /// Sets (or, with null or rules that set nothing, clears) the playlist's own file-name rules, changing nothing else.
    /// </summary>
    /// <exception cref="InvalidOperationException">The playlist does not exist.</exception>
    Task SetFileNamesAsync(int playlistId, Models.FileNameRules? rules);

    /// <summary>Sets or clears a playlist's custom download folder; null follows the default library folder.</summary>
    Task SetDownloadFolderAsync(int playlistId, string? downloadFolder);

    /// <summary>Sets or clears a playlist's VPN route; null follows App default.</summary>
    Task SetVpnRouteAsync(int playlistId, string? vpnRoute);

    /// <summary>
    /// Sets the playlist's playlist range (<see cref="Models.PlaylistRange"/>); an empty range follows its profile.
    /// Only these three columns change.
    /// </summary>
    /// <exception cref="InvalidOperationException">The playlist does not exist.</exception>
    Task SetPlaylistRangeAsync(int playlistId, Models.PlaylistRange range);

    /// <summary>Sets its "Don't check" and "Don't download" switches. Throws when the playlist is gone.</summary>
    Task SetSwitchesAsync(int playlistId, bool dontCheck, bool dontDownload);

    /// <summary>Sets its "Always simulate" switch. Throws when the playlist is gone.</summary>
    Task SetAlwaysSimulateAsync(int playlistId, bool alwaysSimulate);

    /// <summary>Sets "Don't add videos to the library"; turning it on turns the other switches off.</summary>
    Task SetDontAddVideosAsync(int playlistId, bool dontAddVideos);
    Task<Playlist?> GetAutoDownloadPlaylistForVideoAsync(int videoId);

    /// <summary>The playlists each of these videos is in, by video ID. Videos in none are left out.</summary>
    Task<IReadOnlyDictionary<int, IReadOnlyCollection<int>>> GetPlaylistIdsOfVideosAsync(IReadOnlyCollection<int> videoIds);

    /// <summary>
    /// Number of videos per playlist ID. Playlists without videos are left out.
    /// </summary>
    Task<IReadOnlyDictionary<int, int>> GetVideoCountsAsync();

    /// <summary>
    /// Store that the videos belong to the playlist, after the ones it has. Links that already exist are left alone.
    /// Returns how many were added.
    /// </summary>
    Task<int> AddVideosAsync(int playlistId, IEnumerable<int> videoIds);

    /// <summary>
    /// Puts the playlist in the order a check read it from its start. Videos the check did not read keep their order and
    /// come after those it did.
    /// </summary>
    Task SetVideoOrderAsync(int playlistId, IReadOnlyList<int> videoIds);
}
