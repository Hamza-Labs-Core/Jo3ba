using System;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// Join table for many-to-many relationship between Playlists and Videos
/// </summary>
public class PlaylistVideo
{
    public int PlaylistId { get; set; }
    public required Playlist Playlist { get; set; }

    public int VideoId { get; set; }
    public required Video Video { get; set; }

    public int Position { get; set; }
    public DateTime AddedAt { get; set; }

    /// <summary>The user put it in: the site's list never held it, so a check does not miss it there.</summary>
    public bool AddedByHand { get; set; }
}
