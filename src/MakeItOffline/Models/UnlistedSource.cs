namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// The channel or playlist of a download that is saved to disk only, because "Don't add videos to the library" is on
/// for it. The download takes its folder, profile, route and file names from there.
/// </summary>
/// <param name="ChannelId">The channel, when it was found in a channel.</param>
/// <param name="PlaylistId">The playlist, when it was found in a playlist.</param>
/// <param name="Position">Its place in the list, for the playlist fields of a file name.</param>
public sealed record UnlistedSource(int? ChannelId, int? PlaylistId, int Position = 0);
