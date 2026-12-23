using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for fetching playlist information from video platforms
/// </summary>
public interface IPlaylistInfoService
{
    /// <summary>
    /// Fetch basic information about a playlist without downloading videos
    /// </summary>
    /// <param name="playlistUrl">The playlist URL</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Playlist information or null if fetch fails</returns>
    Task<PlaylistInfo?> GetPlaylistInfoAsync(string playlistUrl, CancellationToken cancellationToken = default);
    Task<PlaylistInfo?> GetPlaylistInfoAsync(string playlistUrl, string vpnRoute, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fetch detailed list of videos in a playlist
    /// </summary>
    /// <param name="playlistUrl">The playlist URL</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>List of video entries in the playlist</returns>
    /// <exception cref="PlaylistReadException">The playlist could not be read, which is not an empty playlist.</exception>
    Task<List<PlaylistVideoEntry>> GetPlaylistVideosAsync(string playlistUrl, CancellationToken cancellationToken = default);
    Task<List<PlaylistVideoEntry>> GetPlaylistVideosAsync(string playlistUrl, string vpnRoute, CancellationToken cancellationToken = default);

    /// <summary>The videos of the items in <paramref name="range"/> only, in <paramref name="order"/>.</summary>
    Task<List<PlaylistVideoEntry>> GetPlaylistVideosAsync(string playlistUrl, string? vpnRoute, PlaylistRange range, PlaylistOrder order,
        CancellationToken cancellationToken = default);
}

/// <summary>yt-dlp could not read a playlist.</summary>
public sealed class PlaylistReadException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Basic information about a playlist
/// </summary>
public class PlaylistInfo
{
    /// <summary>
    /// Playlist title
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Number of videos in the playlist
    /// </summary>
    public int VideoCount { get; set; }

    /// <summary>
    /// Playlist uploader/creator
    /// </summary>
    public string? Uploader { get; set; }

    /// <summary>
    /// Playlist description
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Playlist ID
    /// </summary>
    public string? Id { get; set; }
}

/// <summary>
/// Information about a single video in a playlist
/// </summary>
public class PlaylistVideoEntry
{
    /// <summary>
    /// Video URL
    /// </summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// Video title
    /// </summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Video ID
    /// </summary>
    public string? Id { get; set; }

    /// <summary>
    /// Duration in seconds
    /// </summary>
    public double? Duration { get; set; }

    /// <summary>
    /// Uploader name
    /// </summary>
    public string? Uploader { get; set; }

    /// <summary>
    /// Position in playlist (1-based)
    /// </summary>
    public int PlaylistIndex { get; set; }
}
