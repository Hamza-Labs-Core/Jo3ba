using System;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// A place to drop links on the main window (Tartube's drop zones of Classic Mode): links dropped on it are queued at
/// once with its download profile and, when set, into its own folder, instead of opening Add Download.
/// </summary>
public sealed class DropZone
{
    /// <summary>Tells zones apart when two have the same name.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>The name shown on the zone.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The download profile the links are queued with; null follows Settings.</summary>
    public int? ProfileId { get; set; }

    /// <summary>The folder the videos are saved in; empty uses the download folder (and a channel's own folder).</summary>
    public string? Folder { get; set; }

    public DropZone Clone() => new() { Id = Id, Name = Name, ProfileId = ProfileId, Folder = Folder };

    public override string ToString() => Name;
}
