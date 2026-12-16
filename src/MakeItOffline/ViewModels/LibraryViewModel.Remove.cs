using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Common;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Removing videos from the library: one video (its row button, its menu, the Delete key) or the ticked videos
/// (Remove… in select mode, or the Delete key). The question offers "Remove from library" and "Remove and delete files",
/// with how many files that deletes and their size.
/// </summary>
public partial class LibraryViewModel
{
    private LibraryVideoRemover? _videoRemover;
    private CancellationTokenSource? _deletePlanCts;

    /// <summary>Removes videos and their files; tests give one with a fake Recycle Bin.</summary>
    internal LibraryVideoRemover VideoRemover
    {
        get => _videoRemover ??= new LibraryVideoRemover(
            _contextFactory, new FileTrash(_logger), _logger, GetDownloadFolder, id => _videoRepository.DeleteAsync(id));
        set => _videoRemover = value;
    }

    /// <summary>The videos the remove question is about; null when it is closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeleteConfirmOpen))]
    [NotifyPropertyChangedFor(nameof(VideoPendingDelete))]
    [NotifyPropertyChangedFor(nameof(DeleteConfirmTitle))]
    [NotifyPropertyChangedFor(nameof(DeleteConfirmSubject))]
    private IReadOnlyList<Video>? _videosPendingDelete;

    /// <summary>The files removing with files would delete; null while they are being looked for.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteFilesSummary))]
    [NotifyPropertyChangedFor(nameof(CanDeletePendingFiles))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmDeleteVideoAndFilesCommand))]
    private VideoFilesPlan? _deleteFilesPlan;

    public bool IsDeleteConfirmOpen => VideosPendingDelete is { Count: > 0 };

    /// <summary>The one video the question is about, or null for several.</summary>
    public Video? VideoPendingDelete => VideosPendingDelete is { Count: 1 } one ? one[0] : null;

    public string DeleteConfirmTitle => VideosPendingDelete is { Count: > 1 } many
        ? $"Remove {many.Count} videos from the library?"
        : "Remove from library?";

    public string DeleteConfirmSubject => VideosPendingDelete switch
    {
        { Count: 1 } one => one[0].Title,
        { Count: > 1 } many => string.Join(", ", many.Take(3).Select(v => v.Title)) + (many.Count > 3 ? $" and {many.Count - 3} more" : ""),
        _ => ""
    };

    public bool CanDeletePendingFiles => DeleteFilesPlan is { FileCount: > 0 };

    /// <summary>"3 files on disk, 1.2 GB. Deleted files go to the Recycle Bin."</summary>
    public string DeleteFilesSummary => DeleteFilesPlan switch
    {
        null => "Looking for the files on disk…",
        { FileCount: 0 } => VideosPendingDelete is { Count: > 1 }
            ? "None of these videos has a file on disk."
            : "This video has no file on disk.",
        var plan => $"{plan.FileCount} file{(plan.FileCount == 1 ? "" : "s")} on disk, {DiskSpace.Format(plan.TotalBytes)}. " +
                    $"Deleted files go to the {TrashName} where the system allows." +
                    (plan.SharedFiles > 0 ? $" {plan.SharedFiles} file{(plan.SharedFiles == 1 ? " is" : "s are")} kept because another video uses {(plan.SharedFiles == 1 ? "it" : "them")}." : "")
    };

    /// <summary>The search for the files of the videos in the question; tests wait for it.</summary>
    internal Task DeleteFilesPlanTask { get; private set; } = Task.CompletedTask;

    private static string TrashName => OperatingSystem.IsWindows() ? "Recycle Bin" : "Trash";

    /// <summary>
    /// Ask before removing a video unless confirmation prompts for video removal are disabled in Settings.
    /// </summary>
    [RelayCommand]
    private async Task RequestDeleteVideoAsync(Video? video)
    {
        var target = video ?? SelectedVideo;
        if (target == null)
            return;

        if (_settings?.ConfirmBeforeDeleteVideo != false)
        {
            OpenDeleteConfirm([target]);
            return;
        }

        _logger.LogInformation("Removing video from library (confirmation skipped): {VideoId} {Title}", target.Id, target.Title);
        await RemoveVideosAsync([target], deleteFiles: false);
    }

    /// <summary>Remove… in select mode: asks about the ticked videos.</summary>
    [RelayCommand(CanExecute = nameof(CanExecuteBatchOperation))]
    private async Task DeleteSelectedAsync()
    {
        if (SelectedVideos.Count == 0)
            return;

        var targets = SelectedVideos.ToList();
        if (_settings?.ConfirmBeforeDeleteVideo != false)
        {
            OpenDeleteConfirm(targets);
            return;
        }

        _logger.LogInformation("Removing {Count} selected videos from library (confirmation skipped)", targets.Count);
        await RemoveVideosAsync(targets, deleteFiles: false);
    }

    /// <summary>The Delete key in the video list: the ticked videos in select mode, otherwise the selected video.</summary>
    [RelayCommand]
    private Task RemoveWithDeleteKeyAsync()
    {
        if (IsDeleteConfirmOpen || IsPerformingBatchOperation)
            return Task.CompletedTask;
        if (IsSelectionMode && SelectedVideos.Count > 0)
            return DeleteSelectedAsync();
        return SelectedVideo != null ? RequestDeleteVideoAsync(SelectedVideo) : Task.CompletedTask;
    }

    [RelayCommand]
    private void CancelDeleteVideo()
    {
        _deletePlanCts?.Cancel();
        VideosPendingDelete = null;
        DeleteFilesPlan = null;
    }

    /// <summary>Removes the videos from the library and keeps their files.</summary>
    [RelayCommand]
    private Task ConfirmDeleteVideoAsync() => ConfirmPendingDeleteAsync(deleteFiles: false);

    /// <summary>Removes the videos from the library and deletes their files.</summary>
    [RelayCommand(CanExecute = nameof(CanDeletePendingFiles))]
    private Task ConfirmDeleteVideoAndFilesAsync() => ConfirmPendingDeleteAsync(deleteFiles: true);

    private Task ConfirmPendingDeleteAsync(bool deleteFiles)
    {
        var videos = VideosPendingDelete;
        CancelDeleteVideo();
        if (videos is not { Count: > 0 })
            return Task.CompletedTask;

        _logger.LogInformation("Removing {Count} videos from library: DeleteFiles={DeleteFiles}", videos.Count, deleteFiles);
        return RemoveVideosAsync(videos, deleteFiles);
    }

    private void OpenDeleteConfirm(IReadOnlyList<Video> videos)
    {
        _deletePlanCts?.Cancel();
        var cts = _deletePlanCts = new CancellationTokenSource();
        DeleteFilesPlan = null;
        VideosPendingDelete = videos;
        DeleteFilesPlanTask = LoadDeleteFilesPlanAsync(videos, cts.Token);
    }

    private async Task LoadDeleteFilesPlanAsync(IReadOnlyList<Video> videos, CancellationToken cancellationToken)
    {
        VideoFilesPlan plan;
        try
        {
            plan = await VideoRemover.PlanAsync(videos.Select(v => v.Id).ToList(), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not look for the files of {Count} videos", videos.Count);
            plan = VideoFilesPlan.Empty;
        }

        await UiThread.RunAsync(() =>
        {
            if (!cancellationToken.IsCancellationRequested && ReferenceEquals(VideosPendingDelete, videos))
                DeleteFilesPlan = plan;
        });
    }

    private async Task RemoveVideosAsync(IReadOnlyList<Video> videos, bool deleteFiles)
    {
        var several = videos.Count > 1;
        if (several)
        {
            IsPerformingBatchOperation = true;
            BatchOperationStatus = $"Removing {videos.Count} videos...";
        }

        try
        {
            using var progress = new OperationProgress<BatchOperationProgress>(p =>
            {
                if (!several)
                    return;
                BatchOperationProgress = p.PercentageComplete;
                BatchOperationStatus = $"{p.Status} ({p.CompletedItems}/{p.TotalItems})";
            });

            var ids = videos.Select(v => v.Id).ToList();
            var remover = VideoRemover;
            var result = await Task.Run(() => remover.RemoveAsync(ids, deleteFiles, progress));
            var removed = result.RemovedIds.ToHashSet();
            foreach (var video in videos.Where(v => removed.Contains(v.Id)))
            {
                Videos.Remove(video);
                SelectedVideos.Remove(video);
                if (ReferenceEquals(SelectedVideo, video))
                    SelectedVideo = null;
            }

            TotalCount = Math.Max(0, TotalCount - removed.Count);
            LoadedCount = Videos.Count;
            RecordDeletedFromContinuousScroll(removed);

            var files = result.FilesTrashed + result.FilesDeleted;
            if (result.Problems.Count > 0)
            {
                ShowResult($"Removed {removed.Count} of {videos.Count} videos. Kept: {string.Join("; ", result.Problems)}", isError: true);
            }
            else if (deleteFiles)
            {
                var where = result.FilesDeleted == 0
                    ? $"moved to the {TrashName}"
                    : result.FilesTrashed == 0 ? "deleted" : $"{result.FilesTrashed} moved to the {TrashName}, {result.FilesDeleted} deleted";
                ShowResult($"Removed {removed.Count} video{(removed.Count == 1 ? "" : "s")} and {files} file{(files == 1 ? "" : "s")} " +
                           $"({DiskSpace.Format(result.BytesFreed)}, {where}).");
            }
            else if (several)
            {
                ShowResult($"Removed {removed.Count} videos from the library. Their files stay on disk.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing {Count} videos", videos.Count);
            ShowResult($"Could not remove the videos: {ex.Message}", isError: true);
        }
        finally
        {
            if (several)
            {
                IsPerformingBatchOperation = false;
                BatchOperationStatus = null;
                BatchOperationProgress = 0;
            }
        }
    }
}
