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
/// (Remove… in select mode, or the Delete key). The question offers "Remove from library", "Remove and delete files"
/// and "Delete video file only" (the video stays in the library, not downloaded), with how many files that deletes
/// and their size.
/// </summary>
public partial class LibraryViewModel
{
    private LibraryVideoRemover? _videoRemover;
    private CancellationTokenSource? _deletePlanCts;

    /// <summary>Removes videos and their files; tests give one with a fake Recycle Bin.</summary>
    internal LibraryVideoRemover VideoRemover
    {
        get => _videoRemover ??= new LibraryVideoRemover(
            _contextFactory, new FileTrash(_logger), _logger, GetDownloadFolder, id => _videoRepository.DeleteAsync(id),
            leaveQueue: RemovedVideoDownloads.LeaveAppQueueAsync);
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
    [NotifyCanExecuteChangedFor(nameof(ConfirmDeleteVideoFileOnlyCommand))]
    private VideoFilesPlan? _deleteFilesPlan;

    public bool IsDeleteConfirmOpen => VideosPendingDelete is { Count: > 0 };

    /// <summary>The one video the question is about, or null for several.</summary>
    public Video? VideoPendingDelete => VideosPendingDelete is { Count: 1 } one ? one[0] : null;

    public string DeleteConfirmTitle => VideosPendingDelete is { Count: > 1 } many
        ? Loc.F("Library.RemoveVideosFromLibraryQuestion", many.Count)
        : Loc.T("Library.RemoveFromLibrary");

    public string DeleteConfirmSubject => VideosPendingDelete switch
    {
        { Count: 1 } one => one[0].Title,
        { Count: > 1 } many => many.Count > 3
            ? Loc.F("Library.TitlesAndMore", Loc.Join(", ", many.Take(3).Select(v => v.Title)), many.Count - 3)
            : string.Join(", ", many.Select(v => v.Title)),
        _ => ""
    };

    public bool CanDeletePendingFiles => DeleteFilesPlan is { FileCount: > 0 };

    /// <summary>"3 files on disk, 1.2 GB. Deleted files go to the Recycle Bin."</summary>
    public string DeleteFilesSummary => DeleteFilesPlan switch
    {
        null => Loc.T("Library.LookingForTheFilesOnDisk"),
        { FileCount: 0 } => VideosPendingDelete is { Count: > 1 }
            ? Loc.T("Library.NoneOfTheseVideosHasAFile")
            : Loc.T("Library.ThisVideoHasNoFile"),
        var plan => string.Join(" ", new[]
        {
            plan.FileCount == 1
                ? Loc.F("Library.OneFileOnDisk", DiskSpace.Format(plan.TotalBytes))
                : Loc.F("Library.FilesOnDisk", plan.FileCount, DiskSpace.Format(plan.TotalBytes)),
            Loc.T(OperatingSystem.IsWindows() ? "Library.DeletedFilesGoToRecycleBin" : "Library.DeletedFilesGoToTrash"),
            plan.SharedFiles switch
            {
                0 => "",
                1 => Loc.T("Library.OneSharedFileKept"),
                var shared => Loc.F("Library.SharedFilesKept", shared)
            }
        }.Where(part => part.Length > 0))
    };

    /// <summary>The search for the files of the videos in the question; tests wait for it.</summary>
    internal Task DeleteFilesPlanTask { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Ask before removing a video unless confirmation prompts for video removal are disabled in Settings.
    /// </summary>
    [RelayCommand]
    private async Task RequestDeleteVideoAsync(Video? video)
    {
        var target = video ?? SelectedVideo;
        if (target == null)
            return;

        await RemoveOrAskAsync([target]);
    }

    /// <summary>Asks, or removes right away when the question is off; Settings say whether the files go too then.</summary>
    private async Task RemoveOrAskAsync(IReadOnlyList<Video> targets)
    {
        if (_settings?.ConfirmBeforeDeleteVideo != false)
        {
            OpenDeleteConfirm(targets);
            return;
        }

        var deleteFiles = _settings.DeleteVideoFilesWithoutAsking;
        _logger.LogInformation("Removing {Count} videos from library (confirmation skipped): DeleteFiles={DeleteFiles}", targets.Count, deleteFiles);
        await RemoveVideosAsync(targets, deleteFiles);
    }

    /// <summary>Remove… in select mode: asks about the ticked videos.</summary>
    [RelayCommand(CanExecute = nameof(CanExecuteBatchOperation))]
    private async Task DeleteSelectedAsync()
    {
        if (SelectedVideos.Count == 0)
            return;

        await RemoveOrAskAsync(SelectedVideos.ToList());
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

    /// <summary>
    /// Deletes only the video files and keeps the videos in the library, with their details, thumbnail and subtitles;
    /// they then show as not downloaded (Tartube #692).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeletePendingFiles))]
    private async Task ConfirmDeleteVideoFileOnlyAsync()
    {
        var videos = VideosPendingDelete;
        CancelDeleteVideo();
        if (videos is not { Count: > 0 })
            return;

        _logger.LogInformation("Deleting the video files of {Count} videos, keeping them in the library", videos.Count);
        var several = videos.Count > 1;
        if (several)
        {
            IsPerformingBatchOperation = true;
            BatchOperationStatus = Loc.T("Library.DeletingVideoFiles");
        }

        try
        {
            using var progress = new OperationProgress<BatchOperationProgress>(p =>
            {
                if (!several)
                    return;
                BatchOperationProgress = p.PercentageComplete;
                BatchOperationStatus = Loc.Text($"{p.Status} ({p.CompletedItems}/{p.TotalItems})");
            });

            var ids = videos.Select(v => v.Id).ToList();
            var remover = VideoRemover;
            var result = await Task.Run(() => remover.DeleteVideoFilesAsync(ids, progress));
            if (result.Problems.Count > 0)
            {
                ShowResult(Loc.F("Library.DeletedSomeVideoFilesKept", result.RemovedIds.Count, videos.Count,
                    string.Join("; ", result.Problems)), isError: true);
            }
            else
            {
                var videoCount = result.RemovedIds.Count == 1 ? Loc.T("Library.T1Video") : Loc.F("Library.CountVideos", result.RemovedIds.Count);
                ShowResult(Loc.F("Library.DeletedVideoFilesKept", videoCount, DiskSpace.Format(result.BytesFreed)));
            }

            await UpdateRowsAsync(ids);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting the video files of {Count} videos", videos.Count);
            ShowResult(Loc.F("Library.CouldNotDeleteVideoFiles", ex.Message), isError: true);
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
            BatchOperationStatus = Loc.F("Library.RemovingVideos", videos.Count);
        }

        try
        {
            using var progress = new OperationProgress<BatchOperationProgress>(p =>
            {
                if (!several)
                    return;
                BatchOperationProgress = p.PercentageComplete;
                BatchOperationStatus = Loc.Text($"{p.Status} ({p.CompletedItems}/{p.TotalItems})");
            });

            var ids = videos.Select(v => v.Id).ToList();
            var remover = VideoRemover;
            var result = await Task.Run(() => remover.RemoveAsync(ids, deleteFiles, progress));
            var removed = result.RemovedIds.ToHashSet();
            // A temporary video was never meant to stay; everything else deleted here must not come back with a check
            var deleted = deleteFiles ? videos.Where(v => removed.Contains(v.Id) && !v.IsTemporary).ToList() : [];
            if (deleted.Count > 0)
            {
                await _videoRepository.RememberDeletedAsync(deleted.Select(v => v.Url));
                _logger.LogInformation("Checks leave out {Count} videos removed with their files", deleted.Count);
            }

            var shown = Videos.Where(v => removed.Contains(v.Id)).ToList();
            foreach (var video in shown)
                Videos.Remove(video);
            foreach (var video in SelectedVideos.Where(v => removed.Contains(v.Id)).ToList())
                SelectedVideos.Remove(video);
            if (SelectedVideo is { } selected && removed.Contains(selected.Id))
                SelectedVideo = null;

            if (shown.Count == removed.Count)
            {
                TotalCount = Math.Max(0, TotalCount - removed.Count);
                LoadedCount = Videos.Count;
                RecordDeletedFromContinuousScroll(removed);
            }
            else
            {
                // A library folder's own videos: some, or all, are not in the list that is open
                await LoadPageAsync(CurrentPage);
            }

            if (removed.Count > 0)
                await RefreshFolderTreeAsync();

            var files = result.FilesTrashed + result.FilesDeleted;
            if (result.Problems.Count > 0)
            {
                ShowResult(Loc.F("Library.RemovedSomeVideosKept", removed.Count, videos.Count, Loc.Join("; ", result.Problems)), isError: true);
            }
            else if (deleteFiles)
            {
                var windows = OperatingSystem.IsWindows();
                var where = result.FilesDeleted == 0
                    ? Loc.T(windows ? "Library.MovedToTheRecycleBin" : "Library.MovedToTheTrash")
                    : result.FilesTrashed == 0
                        ? Loc.T("Library.FilesDeleted")
                        : Loc.F(windows ? "Library.SomeMovedToTheRecycleBinSomeDeleted" : "Library.SomeMovedToTheTrashSomeDeleted",
                            result.FilesTrashed, result.FilesDeleted);
                var videoCount = removed.Count == 1 ? Loc.T("Library.T1Video") : Loc.F("Library.CountVideos", removed.Count);
                var fileCount = files == 1 ? Loc.T("Library.CountOneFile") : Loc.F("Library.CountFiles", files);
                var text = Loc.F("Library.RemovedVideosAndFiles", videoCount, fileCount, DiskSpace.Format(result.BytesFreed), where);
                ShowResult(deleted.Count > 0 ? Loc.Join(" ", [text, Loc.T("Library.ChecksLeaveOutDeleted")]) : text);
            }
            else if (several)
            {
                ShowResult(Loc.F("Library.RemovedVideosFilesStay", removed.Count));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing {Count} videos", videos.Count);
            ShowResult(Loc.F("Library.CouldNotRemoveTheVideos", ex.Message), isError: true);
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
