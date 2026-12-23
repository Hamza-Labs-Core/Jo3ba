using System;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// A video downloaded from a channel or playlist that adds no videos to the library. It has no video row; this keeps
/// the next check from downloading it again, as Tartube's download archive in the container's folder does. Table added
/// by SchemaRepair.
/// </summary>
public class UnlistedDownload
{
    public int Id { get; set; }
    public string Url { get; set; } = string.Empty;
    public int? ChannelId { get; set; }
    public Channel? Channel { get; set; }
    public int? PlaylistId { get; set; }
    public Playlist? Playlist { get; set; }
    public DateTime DownloadedAt { get; set; }
}
