using System.Collections.Generic;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository interface for Folder entity operations
/// Provides hierarchical folder management with CRUD operations
/// </summary>
public interface IFolderRepository
{
    /// <summary>
    /// Get a folder by its ID
    /// </summary>
    Task<Folder?> GetByIdAsync(int id);

    /// <summary>
    /// Get a folder by its ID including all child folders recursively
    /// </summary>
    Task<Folder?> GetByIdWithChildrenAsync(int id);

    /// <summary>
    /// Get all folders (flat list)
    /// </summary>
    Task<IEnumerable<Folder>> GetAllAsync();

    /// <summary>
    /// Get all root folders (folders without a parent)
    /// </summary>
    Task<IEnumerable<Folder>> GetRootFoldersAsync();

    /// <summary>
    /// Get all root folders with their immediate children
    /// </summary>
    Task<IEnumerable<Folder>> GetRootFoldersWithChildrenAsync();

    /// <summary>
    /// Get all folders in a hierarchical tree structure
    /// </summary>
    Task<IEnumerable<Folder>> GetFolderTreeAsync();

    /// <summary>
    /// Get child folders of a specific parent folder
    /// </summary>
    Task<IEnumerable<Folder>> GetChildFoldersAsync(int parentFolderId);

    /// <summary>
    /// Get a folder by name (case-insensitive)
    /// </summary>
    Task<Folder?> GetByNameAsync(string name, int? parentFolderId = null);

    /// <summary>
    /// Get the full path from root to a specific folder
    /// </summary>
    Task<List<Folder>> GetFolderPathAsync(int folderId);

    /// <summary>
    /// Get all descendant folders (recursive children) of a folder
    /// </summary>
    Task<IEnumerable<Folder>> GetAllDescendantsAsync(int folderId);

    /// <summary>
    /// Add a new folder
    /// </summary>
    Task<Folder> AddAsync(Folder folder);

    /// <summary>
    /// Update an existing folder
    /// </summary>
    Task<Folder> UpdateAsync(Folder folder);

    /// <summary>
    /// Delete a folder by ID
    /// </summary>
    /// <param name="id">Folder ID to delete</param>
    /// <param name="moveVideosToFolderId">If specified, move videos to this folder instead of setting to null</param>
    /// <param name="deleteChildren">If true, delete all child folders recursively; if false, move children to parent</param>
    Task DeleteAsync(int id, int? moveVideosToFolderId = null, bool deleteChildren = false);

    /// <summary>
    /// Move a folder to a new parent folder
    /// </summary>
    Task<Folder> MoveAsync(int folderId, int? newParentFolderId);

    /// <summary>
    /// Check if a folder exists by ID
    /// </summary>
    Task<bool> ExistsAsync(int id);

    /// <summary>
    /// Check if a folder name exists under a specific parent
    /// </summary>
    Task<bool> NameExistsAsync(string name, int? parentFolderId = null, int? excludeFolderId = null);

    /// <summary>
    /// Get the count of videos in a folder (including subfolders if recursive)
    /// </summary>
    Task<int> GetVideoCountAsync(int folderId, bool includeSubfolders = false);

    /// <summary>
    /// Get the total size of videos in a folder (including subfolders if recursive)
    /// </summary>
    Task<long> GetTotalSizeAsync(int folderId, bool includeSubfolders = false);

    /// <summary>
    /// Search folders by name
    /// </summary>
    Task<IEnumerable<Folder>> SearchAsync(string searchQuery);

    /// <summary>
    /// Update the sort order of folders
    /// </summary>
    Task UpdateSortOrdersAsync(Dictionary<int, int> folderSortOrders);

    /// <summary>
    /// How many videos each library folder holds itself (not counting its subfolders), by folder id.
    /// Folders without videos are left out.
    /// </summary>
    Task<Dictionary<int, int>> GetDirectVideoCountsAsync();

    /// <summary>Remembers whether a folder is open in the tree, without changing anything else of it.</summary>
    Task SetExpandedAsync(int folderId, bool isExpanded);

    /// <summary>Hides a library folder from the tree (with its subfolders), or shows it again. Its videos stay in the library.</summary>
    Task SetHiddenAsync(int folderId, bool isHidden);

    /// <summary>Shows every hidden library folder again, as Tartube's "Show hidden folders"; returns how many were hidden.</summary>
    Task<int> ShowAllHiddenAsync();

    /// <summary>
    /// The videos each library folder holds itself (not counting its subfolders), by folder id: videos put in it, and
    /// every video of the channels and playlists in it. Folders without videos are left out.
    /// </summary>
    Task<Dictionary<int, HashSet<int>>> GetDirectVideoIdsAsync();

    /// <summary>The channels and playlists that are in a library folder.</summary>
    Task<IReadOnlyList<LibraryFolderSource>> GetSourcesAsync();

    /// <summary>Puts a channel in a library folder, or in none for null. Files on disk are not touched.</summary>
    Task SetChannelLibraryFolderAsync(int channelId, int? folderId);

    /// <summary>Puts a playlist in a library folder, or in none for null. Files on disk are not touched.</summary>
    Task SetPlaylistLibraryFolderAsync(int playlistId, int? folderId);
}
