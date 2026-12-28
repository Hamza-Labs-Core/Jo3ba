using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models.Import;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>A Tartube folder that becomes a library folder.</summary>
/// <param name="DbId">Tartube's id of the folder.</param>
/// <param name="Name">Its name.</param>
/// <param name="ParentDbId">The nearest Tartube folder above it that is imported too; null at the top.</param>
/// <param name="SortOrder">Its place among the folders next to it, as in Tartube.</param>
public sealed record TartubeFolderNode(int DbId, string Name, int? ParentDbId, int SortOrder)
{
    public bool DontCheck { get; init; }
    public bool DontDownload { get; init; }
    public bool AlwaysSimulate { get; init; }
    public bool DontAddVideos { get; init; }
    public bool IsFavorite { get; init; }
    public bool IsHidden { get; init; }
}

/// <summary>
/// The folders of a Tartube database and what is inside them: which become library folders, which library folder
/// each channel, playlist and loose video belongs to, and the folders each channel sits in on disk.
/// </summary>
public sealed class TartubeFolderTree
{
    /// <summary>
    /// Tartube's own folders that are virtual or hold copies of videos kept elsewhere. "Unsorted Videos" and
    /// "Video Clips" hold real files, so they are imported like any folder.
    /// </summary>
    public static IReadOnlySet<string> DefaultSystemFolders { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "All Videos",
        "Bookmarks",
        "Favourite Videos",
        "Livestreams",
        "Missing Videos",
        "New Videos",
        "Recent Videos",
        "Waiting Videos",
        "Temporary Videos"
    };

    /// <summary>Tartube folders with files of their own, imported although Tartube made them.</summary>
    private static readonly HashSet<string> KeptFixedFolders = new(StringComparer.OrdinalIgnoreCase) { "Unsorted Videos", "Video Clips" };

    private readonly Dictionary<int, int> _containerFolders = new();
    private readonly Dictionary<int, int> _videoFolders = new();
    private readonly Dictionary<int, IReadOnlyList<string>> _diskParents = new();
    private readonly Dictionary<int, TartubeMediaObject> _containers = new();

    private TartubeFolderTree()
    {
    }

    /// <summary>The folders to import, parents before their subfolders.</summary>
    public IReadOnlyList<TartubeFolderNode> Folders { get; private set; } = [];

    /// <summary>Names of the system folders that were left out.</summary>
    public IReadOnlyList<string> SkippedFolders { get; private set; } = [];

    /// <summary>Names of other folders Tartube marks as fixed or private; they are imported, and logged.</summary>
    public IReadOnlyList<string> FlaggedFolders { get; private set; } = [];

    /// <summary>The Tartube id of the library folder a channel or playlist goes in, or null when it is in none.</summary>
    public int? FolderOf(TartubeMediaObject container) =>
        _containerFolders.TryGetValue(container.DbId, out var folder) ? folder : null;

    /// <summary>The Tartube id of the folder a video sits in directly (not inside a channel or playlist), or null.</summary>
    public int? FolderOfVideo(TartubeMediaObject video) =>
        _videoFolders.TryGetValue(video.DbId, out var folder) ? folder : null;

    /// <summary>
    /// The Tartube folders a channel, playlist or folder sits in, outermost first. Tartube keeps a container's files
    /// in its parent's folder on disk: downloads/Music/Channel for a channel inside the folder "Music".
    /// </summary>
    public IReadOnlyList<string> DiskParentsOf(TartubeMediaObject container) =>
        _diskParents.TryGetValue(container.DbId, out var parents) ? parents : [];

    /// <summary>Finds any container (channel, playlist or folder) in the Tartube database by its dbid.</summary>
    public TartubeMediaObject? ContainerByDbId(int dbId) =>
        _containers.TryGetValue(dbId, out var container) ? container : null;

    /// <summary>Walks the database once.</summary>
    /// <param name="dbDict">The top of Tartube's database.</param>
    /// <param name="systemFoldersToSkip">Folder names not to import; null for <see cref="DefaultSystemFolders"/>.</param>
    public static TartubeFolderTree Build(
        Dictionary<string, TartubeMediaObject>? dbDict,
        IEnumerable<string>? systemFoldersToSkip = null)
    {
        var skip = new HashSet<string>(systemFoldersToSkip ?? DefaultSystemFolders, StringComparer.OrdinalIgnoreCase);
        var tree = new TartubeFolderTree();
        var folders = new List<TartubeFolderNode>();
        var skipped = new List<string>();
        var flagged = new List<string>();
        tree.Walk(dbDict, null, [], skip, folders, skipped, flagged, insideSkipped: false);
        tree.Folders = folders;
        tree.SkippedFolders = skipped;
        tree.FlaggedFolders = flagged;
        return tree;
    }

    private void Walk(
        Dictionary<string, TartubeMediaObject>? dbDict,
        int? importedParent,
        IReadOnlyList<string> diskParents,
        HashSet<string> skip,
        List<TartubeFolderNode> folders,
        List<string> skipped,
        List<string> flagged,
        bool insideSkipped)
    {
        if (dbDict == null)
            return;

        var order = 0;
        foreach (var item in dbDict.Values)
        {
            if (item.IsFolder)
            {
                var name = string.IsNullOrWhiteSpace(item.Name) ? item.Nickname ?? string.Empty : item.Name;
                var isSkipped = insideSkipped || skip.Contains(name) || string.IsNullOrWhiteSpace(name) || IsSystemFolder(item);
                _containers.TryAdd(item.DbId, item);
                if (diskParents.Count > 0)
                    _diskParents.TryAdd(item.DbId, diskParents);

                int? parentForChildren = importedParent;
                if (isSkipped)
                {
                    skipped.Add(name);
                }
                else
                {
                    if ((item.FixedFlag == true || item.PrivFlag == true) && !KeptFixedFolders.Contains(name))
                        flagged.Add(name);
                    folders.Add(new TartubeFolderNode(item.DbId, name, importedParent, order++)
                    {
                        DontCheck = item.DownloadDisabled == true,
                        DontDownload = item.DownloadDisabled == true || item.DlSimFlag == true,
                        AlwaysSimulate = item.DlSimFlag == true,
                        DontAddVideos = item.DontAddVideos,
                        IsFavorite = item.FavFlag == true,
                        IsHidden = item.HiddenFlag == true
                    });
                    parentForChildren = item.DbId;
                }

                Walk(item.DbDict, parentForChildren, [.. diskParents, name], skip, folders, skipped, flagged, isSkipped);
                continue;
            }

            if (item.IsChannel || item.IsPlaylist)
            {
                _containers.TryAdd(item.DbId, item);
                if (!insideSkipped && importedParent is { } folder)
                    _containerFolders.TryAdd(item.DbId, folder);
                if (diskParents.Count > 0)
                    _diskParents.TryAdd(item.DbId, diskParents);

                // A playlist inside a channel sits in the channel's folder on disk; it is not in a library folder of its own
                Walk(item.DbDict, null, [.. diskParents, item.Name], skip, folders, skipped, flagged, insideSkipped: true);
                continue;
            }

            if (item.IsVideo && !insideSkipped && importedParent is { } videoFolder)
                _videoFolders.TryAdd(item.DbId, videoFolder);
        }
    }

    /// <summary>
    /// One of Tartube's own folders that are not imported, whatever its name: Tartube translates the names. Only its views
    /// of other videos are fixed and private; its folder of temporary videos is fixed and temporary.
    /// </summary>
    private static bool IsSystemFolder(TartubeMediaObject folder) =>
        folder.FixedFlag == true && (folder.PrivFlag == true || folder.TempFlag == true);

    /// <summary>The names of the folders, for the log.</summary>
    public override string ToString() => string.Join(", ", Folders.Select(f => f.Name));
}
