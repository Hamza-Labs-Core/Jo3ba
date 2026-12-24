using System;
using System.Collections.Generic;

namespace MakeItOffline.Avalonia.Models.Data;

/// <summary>
/// Entity representing a folder/category for organizing videos
/// Supports hierarchical organization with parent-child relationships
/// </summary>
public class Folder
{
    public int Id { get; set; }

    /// <summary>Defaults for downloads in this library folder and its descendants.</summary>
    public int? DownloadProfileId { get; set; }
    public DownloadProfile? DownloadProfile { get; set; }
    public string? VpnRoute { get; set; }

    public bool DontCheck { get; set; }
    public bool DontDownload { get; set; }

    /// <summary>"Always simulate" for everything in it and its subfolders. Added by SchemaRepair.</summary>
    public bool AlwaysSimulate { get; set; }

    /// <summary>"Don't add videos to the library" for the channels and playlists in it and its subfolders. Added by SchemaRepair.</summary>
    public bool DontAddVideos { get; set; }

    /// <summary>
    /// Name of the folder (e.g., "Music Videos", "Tutorials")
    /// </summary>
    public required string Name { get; set; }

    /// <summary>
    /// Optional description of the folder's purpose
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Color code for folder icon/display (e.g., "#3B82F6")
    /// </summary>
    public string? Color { get; set; }

    /// <summary>
    /// Icon name for folder display (e.g., "Folder", "Music", "School")
    /// </summary>
    public string? Icon { get; set; }

    /// <summary>
    /// Parent folder ID for hierarchical organization (null for root folders)
    /// </summary>
    public int? ParentFolderId { get; set; }

    /// <summary>
    /// Parent folder reference (null for root folders)
    /// </summary>
    public Folder? ParentFolder { get; set; }

    /// <summary>
    /// Child folders (subfolders)
    /// </summary>
    public ICollection<Folder> ChildFolders { get; set; } = new List<Folder>();

    /// <summary>
    /// Videos contained in this folder
    /// </summary>
    public ICollection<Video> Videos { get; set; } = new List<Video>();

    /// <summary>
    /// Position/order within parent folder (for custom sorting)
    /// </summary>
    public int SortOrder { get; set; }

    /// <summary>
    /// Date folder was created
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Date folder was last modified
    /// </summary>
    public DateTime? ModifiedAt { get; set; }

    /// <summary>
    /// Whether the folder tree node should be expanded in UI (persisted state)
    /// </summary>
    public bool IsExpanded { get; set; }

    /// <summary>
    /// Auto-delete removes old downloaded videos of this library folder (its own videos and those of its channels and playlists) (only while the switch in Settings → Library &amp; storage
    /// is on). Off by default; never turned on by an import.
    /// </summary>
    public bool AutoDelete { get; set; }

    /// <summary>Its own "older than" for auto-delete, in days; null uses the default in Settings.</summary>
    public int? AutoDeleteOlderThanDays { get; set; }

    /// <summary>
    /// Favourite library folder: new videos a check finds in its channels and playlists (or those of the folders in
    /// it) are marked as favourites.
    /// </summary>
    public bool IsFavorite { get; set; }

    /// <summary>
    /// Hidden library folder: the folder tree leaves it out, with its subfolders, until "Show hidden folders" shows
    /// them all again (Tartube's Hide folder). Its videos stay in the library. Added by SchemaRepair.
    /// </summary>
    public bool IsHidden { get; set; }

    /// <summary>
    /// Gets the full path of the folder (e.g., "Music/Rock/Classic Rock")
    /// </summary>
    public string GetFullPath()
    {
        if (ParentFolder == null)
            return Name;

        return $"{ParentFolder.GetFullPath()}/{Name}";
    }

    /// <summary>
    /// Gets the depth level of the folder (0 for root, 1 for first level child, etc.)
    /// </summary>
    public int GetDepth()
    {
        if (ParentFolder == null)
            return 0;

        return ParentFolder.GetDepth() + 1;
    }

    /// <summary>
    /// Checks if this folder is a descendant of the specified folder
    /// </summary>
    public bool IsDescendantOf(Folder ancestor)
    {
        if (ParentFolder == null)
            return false;

        if (ParentFolder.Id == ancestor.Id)
            return true;

        return ParentFolder.IsDescendantOf(ancestor);
    }
}
