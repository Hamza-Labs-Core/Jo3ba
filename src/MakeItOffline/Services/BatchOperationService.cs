using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for performing batch operations on multiple videos
/// Implements operations like delete, tag assignment, collection management, etc.
/// </summary>
public class BatchOperationService : IBatchOperationService
{
    private readonly IVideoRepository _videoRepository;
    private readonly ITagRepository _tagRepository;
    private readonly ICollectionRepository _collectionRepository;
    private readonly IFolderRepository _folderRepository;
    private readonly ILoggerService _logger;

    public BatchOperationService(
        IVideoRepository videoRepository,
        ITagRepository tagRepository,
        ICollectionRepository collectionRepository,
        IFolderRepository folderRepository,
        ILoggerService logger)
    {
        _videoRepository = videoRepository ?? throw new ArgumentNullException(nameof(videoRepository));
        _tagRepository = tagRepository ?? throw new ArgumentNullException(nameof(tagRepository));
        _collectionRepository = collectionRepository ?? throw new ArgumentNullException(nameof(collectionRepository));
        _folderRepository = folderRepository ?? throw new ArgumentNullException(nameof(folderRepository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public async Task<int> DeleteVideosAsync(IEnumerable<int> videoIds, IProgress<BatchOperationProgress>? progress = null)
    {
        var ids = videoIds.ToList();
        if (ids.Count == 0)
        {
            _logger.LogInformation("DeleteVideosAsync: No video IDs provided");
            return 0;
        }

        _logger.LogInformation("DeleteVideosAsync: Starting batch delete for {Count} videos", ids.Count);

        var deletedCount = 0;
        var totalItems = ids.Count;

        for (int i = 0; i < ids.Count; i++)
        {
            var videoId = ids[i];

            try
            {
                var video = await _videoRepository.GetByIdAsync(videoId);
                if (video != null)
                {
                    progress?.Report(new BatchOperationProgress
                    {
                        TotalItems = totalItems,
                        CompletedItems = i,
                        CurrentItem = video.Title,
                        Status = "Deleting videos..."
                    });

                    await _videoRepository.DeleteAsync(videoId);
                    deletedCount++;

                    _logger.LogDebug("Deleted video {VideoId}: {Title}", videoId, video.Title);
                }
                else
                {
                    _logger.LogWarning("Video {VideoId} not found, skipping", videoId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting video {VideoId}", videoId);
            }
        }

        progress?.Report(new BatchOperationProgress
        {
            TotalItems = totalItems,
            CompletedItems = totalItems,
            Status = "Delete complete"
        });

        _logger.LogInformation("DeleteVideosAsync: Completed. Deleted {DeletedCount}/{TotalCount} videos", deletedCount, totalItems);
        return deletedCount;
    }

    /// <inheritdoc/>
    public async Task<int> AddToCollectionAsync(IEnumerable<int> videoIds, int collectionId, IProgress<BatchOperationProgress>? progress = null)
    {
        var ids = videoIds.ToList();
        if (ids.Count == 0)
        {
            _logger.LogInformation("AddToCollectionAsync: No video IDs provided");
            return 0;
        }

        _logger.LogInformation("AddToCollectionAsync: Adding {Count} videos to collection {CollectionId}", ids.Count, collectionId);

        var collection = await _collectionRepository.GetByIdAsync(collectionId);
        if (collection == null)
        {
            _logger.LogError("Collection {CollectionId} not found", collectionId);
            throw new InvalidOperationException($"Collection {collectionId} not found");
        }

        var addedCount = 0;
        var totalItems = ids.Count;

        for (int i = 0; i < ids.Count; i++)
        {
            var videoId = ids[i];

            try
            {
                // Use GetByIdForEditAsync to get tracked video for collection relationship
                var video = await _videoRepository.GetByIdForEditAsync(videoId);
                if (video != null)
                {
                    progress?.Report(new BatchOperationProgress
                    {
                        TotalItems = totalItems,
                        CompletedItems = i,
                        CurrentItem = video.Title,
                        Status = $"Adding to collection '{collection.Name}'..."
                    });

                    // Check if video is already in collection
                    if (!collection.Videos.Any(v => v.Id == videoId))
                    {
                        await _collectionRepository.AddVideoToCollectionAsync(collectionId, videoId);
                        collection.Videos.Add(video);
                        addedCount++;
                        _logger.LogDebug("Added video {VideoId}: {Title} to collection {CollectionId}", videoId, video.Title, collectionId);
                    }
                    else
                    {
                        _logger.LogDebug("Video {VideoId} already in collection {CollectionId}, skipping", videoId, collectionId);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding video {VideoId} to collection {CollectionId}", videoId, collectionId);
            }
        }

        progress?.Report(new BatchOperationProgress
        {
            TotalItems = totalItems,
            CompletedItems = totalItems,
            Status = "Add to collection complete"
        });

        _logger.LogInformation("AddToCollectionAsync: Completed. Added {AddedCount}/{TotalCount} videos", addedCount, totalItems);
        return addedCount;
    }

    /// <inheritdoc/>
    public async Task<int> RemoveFromCollectionAsync(IEnumerable<int> videoIds, int collectionId, IProgress<BatchOperationProgress>? progress = null)
    {
        var ids = videoIds.ToList();
        if (ids.Count == 0)
        {
            _logger.LogInformation("RemoveFromCollectionAsync: No video IDs provided");
            return 0;
        }

        _logger.LogInformation("RemoveFromCollectionAsync: Removing {Count} videos from collection {CollectionId}", ids.Count, collectionId);

        var collection = await _collectionRepository.GetByIdAsync(collectionId);
        if (collection == null)
        {
            _logger.LogError("Collection {CollectionId} not found", collectionId);
            throw new InvalidOperationException($"Collection {collectionId} not found");
        }

        var removedCount = 0;
        var totalItems = ids.Count;

        for (int i = 0; i < ids.Count; i++)
        {
            var videoId = ids[i];

            try
            {
                var video = collection.Videos.FirstOrDefault(v => v.Id == videoId);
                if (video != null)
                {
                    progress?.Report(new BatchOperationProgress
                    {
                        TotalItems = totalItems,
                        CompletedItems = i,
                        CurrentItem = video.Title,
                        Status = $"Removing from collection '{collection.Name}'..."
                    });

                    await _collectionRepository.RemoveVideoFromCollectionAsync(collectionId, videoId);
                    collection.Videos.Remove(video);
                    removedCount++;
                    _logger.LogDebug("Removed video {VideoId}: {Title} from collection {CollectionId}", videoId, video.Title, collectionId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error removing video {VideoId} from collection {CollectionId}", videoId, collectionId);
            }
        }

        progress?.Report(new BatchOperationProgress
        {
            TotalItems = totalItems,
            CompletedItems = totalItems,
            Status = "Remove from collection complete"
        });

        _logger.LogInformation("RemoveFromCollectionAsync: Completed. Removed {RemovedCount}/{TotalCount} videos", removedCount, totalItems);
        return removedCount;
    }

    /// <inheritdoc/>
    public async Task<int> AddTagsAsync(IEnumerable<int> videoIds, IEnumerable<int> tagIds, IProgress<BatchOperationProgress>? progress = null)
    {
        var videoIdList = videoIds.ToList();
        var tagIdList = tagIds.ToList();

        if (videoIdList.Count == 0 || tagIdList.Count == 0)
        {
            _logger.LogInformation("AddTagsAsync: No video IDs or tag IDs provided");
            return 0;
        }

        _logger.LogInformation("AddTagsAsync: Adding {TagCount} tags to {VideoCount} videos", tagIdList.Count, videoIdList.Count);

        // Load all tags with tracking enabled for relationship management
        var tags = new List<Tag>();
        foreach (var tagId in tagIdList)
        {
            var tag = await _tagRepository.GetByIdForEditAsync(tagId);
            if (tag != null)
            {
                tags.Add(tag);
            }
            else
            {
                _logger.LogWarning("Tag {TagId} not found", tagId);
            }
        }

        if (tags.Count == 0)
        {
            _logger.LogWarning("No valid tags found");
            return 0;
        }

        var taggedCount = 0;
        var totalItems = videoIdList.Count;

        for (int i = 0; i < videoIdList.Count; i++)
        {
            var videoId = videoIdList[i];

            try
            {
                // Use GetByIdForEditAsync to enable change tracking for navigation collections
                var video = await _videoRepository.GetByIdForEditAsync(videoId);
                if (video != null)
                {
                    progress?.Report(new BatchOperationProgress
                    {
                        TotalItems = totalItems,
                        CompletedItems = i,
                        CurrentItem = video.Title,
                        Status = "Adding tags..."
                    });

                    var addedAny = false;
                    var updatedTagIds = video.Tags.Select(t => t.Id).ToHashSet();
                    foreach (var tag in tags)
                    {
                        if (updatedTagIds.Add(tag.Id))
                        {
                            addedAny = true;
                        }
                    }

                    if (addedAny)
                    {
                        await _videoRepository.UpdateTagsAsync(videoId, updatedTagIds);
                        taggedCount++;
                        _logger.LogDebug("Added {TagCount} tags to video {VideoId}: {Title}", tags.Count, videoId, video.Title);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error adding tags to video {VideoId}", videoId);
            }
        }

        progress?.Report(new BatchOperationProgress
        {
            TotalItems = totalItems,
            CompletedItems = totalItems,
            Status = "Add tags complete"
        });

        _logger.LogInformation("AddTagsAsync: Completed. Tagged {TaggedCount}/{TotalCount} videos", taggedCount, totalItems);
        return taggedCount;
    }

    /// <inheritdoc/>
    public async Task<int> RemoveTagsAsync(IEnumerable<int> videoIds, IEnumerable<int> tagIds, IProgress<BatchOperationProgress>? progress = null)
    {
        var videoIdList = videoIds.ToList();
        var tagIdList = tagIds.ToList();

        if (videoIdList.Count == 0 || tagIdList.Count == 0)
        {
            _logger.LogInformation("RemoveTagsAsync: No video IDs or tag IDs provided");
            return 0;
        }

        _logger.LogInformation("RemoveTagsAsync: Removing {TagCount} tags from {VideoCount} videos", tagIdList.Count, videoIdList.Count);

        var untaggedCount = 0;
        var totalItems = videoIdList.Count;

        for (int i = 0; i < videoIdList.Count; i++)
        {
            var videoId = videoIdList[i];

            try
            {
                // Use GetByIdForEditAsync to enable change tracking for navigation collections
                var video = await _videoRepository.GetByIdForEditAsync(videoId);
                if (video != null)
                {
                    progress?.Report(new BatchOperationProgress
                    {
                        TotalItems = totalItems,
                        CompletedItems = i,
                        CurrentItem = video.Title,
                        Status = "Removing tags..."
                    });

                    var removedAny = false;
                    var remainingTagIds = video.Tags.Select(t => t.Id).ToHashSet();
                    foreach (var tagId in tagIdList)
                    {
                        if (remainingTagIds.Remove(tagId))
                        {
                            removedAny = true;
                        }
                    }

                    if (removedAny)
                    {
                        await _videoRepository.UpdateTagsAsync(videoId, remainingTagIds);
                        untaggedCount++;
                        _logger.LogDebug("Removed tags from video {VideoId}: {Title}", videoId, video.Title);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error removing tags from video {VideoId}", videoId);
            }
        }

        progress?.Report(new BatchOperationProgress
        {
            TotalItems = totalItems,
            CompletedItems = totalItems,
            Status = "Remove tags complete"
        });

        _logger.LogInformation("RemoveTagsAsync: Completed. Untagged {UntaggedCount}/{TotalCount} videos", untaggedCount, totalItems);
        return untaggedCount;
    }

    /// <inheritdoc/>
    public async Task<int> MoveToFolderAsync(IEnumerable<int> videoIds, int? folderId, IProgress<BatchOperationProgress>? progress = null)
    {
        var ids = videoIds.ToList();
        if (ids.Count == 0)
        {
            _logger.LogInformation("MoveToFolderAsync: No video IDs provided");
            return 0;
        }

        _logger.LogInformation("MoveToFolderAsync: Moving {Count} videos to folder {FolderId}", ids.Count, folderId?.ToString() ?? "root");

        // Validate folder exists if not null
        if (folderId.HasValue)
        {
            var folder = await _folderRepository.GetByIdAsync(folderId.Value);
            if (folder == null)
            {
                _logger.LogError("Folder {FolderId} not found", folderId);
                throw new InvalidOperationException($"Folder {folderId} not found");
            }
        }

        var movedCount = 0;
        var totalItems = ids.Count;

        for (int i = 0; i < ids.Count; i++)
        {
            var videoId = ids[i];

            try
            {
                // Use GetByIdForEditAsync to avoid tracking conflicts
                var video = await _videoRepository.GetByIdForEditAsync(videoId);
                if (video != null)
                {
                    progress?.Report(new BatchOperationProgress
                    {
                        TotalItems = totalItems,
                        CompletedItems = i,
                        CurrentItem = video.Title,
                        Status = "Moving to folder..."
                    });

                    video.FolderId = folderId;
                    await _videoRepository.UpdateAsync(video);
                    movedCount++;

                    _logger.LogDebug("Moved video {VideoId}: {Title} to folder {FolderId}", videoId, video.Title, folderId?.ToString() ?? "root");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error moving video {VideoId} to folder {FolderId}", videoId, folderId);
            }
        }

        progress?.Report(new BatchOperationProgress
        {
            TotalItems = totalItems,
            CompletedItems = totalItems,
            Status = "Move to folder complete"
        });

        _logger.LogInformation("MoveToFolderAsync: Completed. Moved {MovedCount}/{TotalCount} videos", movedCount, totalItems);
        return movedCount;
    }

    /// <inheritdoc/>
    public async Task<int> ReDownloadVideosAsync(IEnumerable<int> videoIds, IProgress<BatchOperationProgress>? progress = null)
    {
        var ids = videoIds.ToList();
        if (ids.Count == 0)
        {
            _logger.LogInformation("ReDownloadVideosAsync: No video IDs provided");
            return 0;
        }

        _logger.LogInformation("ReDownloadVideosAsync: Queueing {Count} videos for re-download", ids.Count);

        var queuedCount = 0;
        var totalItems = ids.Count;

        for (int i = 0; i < ids.Count; i++)
        {
            var videoId = ids[i];

            try
            {
                // Use GetByIdForEditAsync to avoid tracking conflicts
                var video = await _videoRepository.GetByIdForEditAsync(videoId);
                if (video != null)
                {
                    progress?.Report(new BatchOperationProgress
                    {
                        TotalItems = totalItems,
                        CompletedItems = i,
                        CurrentItem = video.Title,
                        Status = "Queueing for re-download..."
                    });

                    // With "Always simulate" on no new file comes, so the video keeps the one it has
                    if (await _videoRepository.FindAlwaysSimulateAsync(video.Url) == null)
                    {
                        video.Status = Models.Data.DownloadStatus.Queued;
                        video.FilePath = null;
                        video.FileSizeBytes = null;
                        video.ErrorMessage = null;
                        await _videoRepository.UpdateAsync(video);
                    }

                    queuedCount++;

                    _logger.LogDebug("Queued video {VideoId}: {Title} for re-download", videoId, video.Title);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error queuing video {VideoId} for re-download", videoId);
            }
        }

        progress?.Report(new BatchOperationProgress
        {
            TotalItems = totalItems,
            CompletedItems = totalItems,
            Status = "Re-download queue complete"
        });

        _logger.LogInformation("ReDownloadVideosAsync: Completed. Queued {QueuedCount}/{TotalCount} videos", queuedCount, totalItems);
        return queuedCount;
    }

    /// <inheritdoc/>
    public async Task<int> ExportMetadataAsync(IEnumerable<int> videoIds, string exportPath, IProgress<BatchOperationProgress>? progress = null)
    {
        var ids = videoIds.ToList();
        if (ids.Count == 0)
        {
            _logger.LogInformation("ExportMetadataAsync: No video IDs provided");
            return 0;
        }

        if (string.IsNullOrWhiteSpace(exportPath))
        {
            throw new ArgumentException("Export path cannot be null or empty", nameof(exportPath));
        }

        _logger.LogInformation("ExportMetadataAsync: Exporting {Count} videos to {Path}", ids.Count, exportPath);

        // Create directory if it doesn't exist
        if (!Directory.Exists(exportPath))
        {
            Directory.CreateDirectory(exportPath);
            _logger.LogDebug("Created export directory: {Path}", exportPath);
        }

        var exportedCount = 0;
        var totalItems = ids.Count;

        var jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        for (int i = 0; i < ids.Count; i++)
        {
            var videoId = ids[i];

            try
            {
                var video = await _videoRepository.GetByIdAsync(videoId);
                if (video != null)
                {
                    progress?.Report(new BatchOperationProgress
                    {
                        TotalItems = totalItems,
                        CompletedItems = i,
                        CurrentItem = video.Title,
                        Status = "Exporting metadata..."
                    });

                    // Create a sanitized filename from video title
                    var sanitizedTitle = string.Join("_", video.Title.Split(Path.GetInvalidFileNameChars()));
                    var fileName = $"{videoId}_{sanitizedTitle}.json";
                    var filePath = Path.Combine(exportPath, fileName);

                    // Export video metadata to JSON
                    var json = JsonSerializer.Serialize(video, jsonOptions);
                    await File.WriteAllTextAsync(filePath, json);
                    exportedCount++;

                    _logger.LogDebug("Exported video {VideoId}: {Title} to {FilePath}", videoId, video.Title, filePath);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error exporting video {VideoId}", videoId);
            }
        }

        progress?.Report(new BatchOperationProgress
        {
            TotalItems = totalItems,
            CompletedItems = totalItems,
            Status = "Export complete"
        });

        _logger.LogInformation("ExportMetadataAsync: Completed. Exported {ExportedCount}/{TotalCount} videos", exportedCount, totalItems);
        return exportedCount;
    }

    /// <inheritdoc/>
    public async Task<int> SetFavoritesAsync(IEnumerable<int> videoIds, bool isFavorite, IProgress<BatchOperationProgress>? progress = null)
    {
        var ids = videoIds.ToList();
        if (ids.Count == 0)
        {
            _logger.LogInformation("SetFavoritesAsync: No video IDs provided");
            return 0;
        }

        _logger.LogInformation("SetFavoritesAsync: Setting {Count} videos to favorite={IsFavorite}", ids.Count, isFavorite);

        var updatedCount = 0;
        var totalItems = ids.Count;

        for (int i = 0; i < ids.Count; i++)
        {
            var videoId = ids[i];

            try
            {
                // Use GetByIdForEditAsync to avoid tracking conflicts
                var video = await _videoRepository.GetByIdForEditAsync(videoId);
                if (video != null)
                {
                    progress?.Report(new BatchOperationProgress
                    {
                        TotalItems = totalItems,
                        CompletedItems = i,
                        CurrentItem = video.Title,
                        Status = isFavorite ? "Marking as favorite..." : "Unmarking as favorite..."
                    });

                    video.IsFavorite = isFavorite;
                    video.FavoriteChangedAt = DateTime.UtcNow;
                    await _videoRepository.UpdateAsync(video);
                    updatedCount++;

                    _logger.LogDebug("Set video {VideoId}: {Title} favorite={IsFavorite}", videoId, video.Title, isFavorite);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error setting favorite for video {VideoId}", videoId);
            }
        }

        progress?.Report(new BatchOperationProgress
        {
            TotalItems = totalItems,
            CompletedItems = totalItems,
            Status = "Set favorites complete"
        });

        _logger.LogInformation("SetFavoritesAsync: Completed. Updated {UpdatedCount}/{TotalCount} videos", updatedCount, totalItems);
        return updatedCount;
    }
}
