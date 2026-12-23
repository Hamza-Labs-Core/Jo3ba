using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service interface for performing batch operations on multiple videos
/// Supports operations like delete, tag assignment, collection management, etc.
/// </summary>
public interface IBatchOperationService
{
    /// <summary>
    /// Delete multiple videos by their IDs
    /// </summary>
    /// <param name="videoIds">Collection of video IDs to delete</param>
    /// <param name="progress">Optional progress reporter</param>
    /// <returns>Number of videos successfully deleted</returns>
    Task<int> DeleteVideosAsync(IEnumerable<int> videoIds, IProgress<BatchOperationProgress>? progress = null);

    /// <summary>
    /// Add multiple videos to a collection
    /// </summary>
    /// <param name="videoIds">Collection of video IDs to add</param>
    /// <param name="collectionId">Target collection ID</param>
    /// <param name="progress">Optional progress reporter</param>
    /// <returns>Number of videos successfully added</returns>
    Task<int> AddToCollectionAsync(IEnumerable<int> videoIds, int collectionId, IProgress<BatchOperationProgress>? progress = null);

    /// <summary>
    /// Remove multiple videos from a collection
    /// </summary>
    /// <param name="videoIds">Collection of video IDs to remove</param>
    /// <param name="collectionId">Source collection ID</param>
    /// <param name="progress">Optional progress reporter</param>
    /// <returns>Number of videos successfully removed</returns>
    Task<int> RemoveFromCollectionAsync(IEnumerable<int> videoIds, int collectionId, IProgress<BatchOperationProgress>? progress = null);

    /// <summary>
    /// Add tags to multiple videos
    /// </summary>
    /// <param name="videoIds">Collection of video IDs to tag</param>
    /// <param name="tagIds">Collection of tag IDs to add</param>
    /// <param name="progress">Optional progress reporter</param>
    /// <returns>Number of videos successfully tagged</returns>
    Task<int> AddTagsAsync(IEnumerable<int> videoIds, IEnumerable<int> tagIds, IProgress<BatchOperationProgress>? progress = null);

    /// <summary>
    /// Remove tags from multiple videos
    /// </summary>
    /// <param name="videoIds">Collection of video IDs</param>
    /// <param name="tagIds">Collection of tag IDs to remove</param>
    /// <param name="progress">Optional progress reporter</param>
    /// <returns>Number of videos successfully untagged</returns>
    Task<int> RemoveTagsAsync(IEnumerable<int> videoIds, IEnumerable<int> tagIds, IProgress<BatchOperationProgress>? progress = null);

    /// <summary>
    /// Move multiple videos to a different folder
    /// </summary>
    /// <param name="videoIds">Collection of video IDs to move</param>
    /// <param name="folderId">Target folder ID (null for root)</param>
    /// <param name="progress">Optional progress reporter</param>
    /// <returns>Number of videos successfully moved</returns>
    Task<int> MoveToFolderAsync(IEnumerable<int> videoIds, int? folderId, IProgress<BatchOperationProgress>? progress = null);

    /// <summary>
    /// Export metadata for multiple videos to JSON files
    /// </summary>
    /// <param name="videoIds">Collection of video IDs to export</param>
    /// <param name="exportPath">Directory path for export files</param>
    /// <param name="progress">Optional progress reporter</param>
    /// <returns>Number of videos successfully exported</returns>
    Task<int> ExportMetadataAsync(IEnumerable<int> videoIds, string exportPath, IProgress<BatchOperationProgress>? progress = null);

    /// <summary>
    /// Mark multiple videos as favorites
    /// </summary>
    /// <param name="videoIds">Collection of video IDs to mark as favorites</param>
    /// <param name="isFavorite">True to mark as favorite, false to unmark</param>
    /// <param name="progress">Optional progress reporter</param>
    /// <returns>Number of videos successfully updated</returns>
    Task<int> SetFavoritesAsync(IEnumerable<int> videoIds, bool isFavorite, IProgress<BatchOperationProgress>? progress = null);
}
