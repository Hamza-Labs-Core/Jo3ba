using System;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// A video's whole comment thread, kept in the database (DL27) so it can be read when the .info.json is gone. In a
/// table of its own, which <see cref="Video"/> does not lead to: listing the library never reads it.
/// </summary>
public class VideoCommentThread
{
    public int VideoId { get; set; }

    public Video? Video { get; set; }

    /// <summary>The comments, compressed (<see cref="Services.CommentThreads"/>).</summary>
    public byte[] Data { get; set; } = [];

    public int CommentCount { get; set; }

    /// <summary>When the thread was kept (UTC).</summary>
    public DateTime StoredAt { get; set; }
}
