using System;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// The text of a video's saved comments, copied from its .info.json so the Library can search it (SE4). The comments
/// themselves stay in the .info.json; this is only what the search index reads. A video whose file holds no comments
/// has a row with no text, so its file is not read again until it changes.
/// </summary>
public class VideoCommentText
{
    /// <summary>The video, and the row's id in the comments' full-text index.</summary>
    public int VideoId { get; set; }

    public Video? Video { get; set; }

    /// <summary>Each comment's author and text, one comment per line.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>How many comments the text holds.</summary>
    public int CommentCount { get; set; }

    /// <summary>When the .info.json the text was read from was last written (UTC), to read it again when it changes.</summary>
    public DateTime? InfoFileWrittenAt { get; set; }

    /// <summary>When the text was read (UTC).</summary>
    public DateTime IndexedAt { get; set; }
}
