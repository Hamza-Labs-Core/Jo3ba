using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for managing background jobs displayed in the status bar
/// </summary>
public interface IBackgroundJobService
{
    /// <summary>
    /// Gets the StatusBarViewModel instance
    /// </summary>
    StatusBarViewModel StatusBarViewModel { get; }

    /// <summary>
    /// Creates and tracks a new download job
    /// </summary>
    BackgroundJob CreateDownloadJob(string title, string description);

    /// <summary>
    /// Creates and tracks a subscription check job
    /// </summary>
    BackgroundJob CreateSubscriptionCheckJob(string channelName);

    /// <summary>
    /// Creates and tracks an auto-download job
    /// </summary>
    BackgroundJob CreateAutoDownloadJob(string title);

    /// <summary>
    /// Creates and tracks an import job
    /// </summary>
    BackgroundJob CreateImportJob(string title, int totalItems);

    /// <summary>
    /// Creates and tracks an export job
    /// </summary>
    BackgroundJob CreateExportJob(string title, int totalItems);

    /// <summary>
    /// Creates and tracks a database operation job
    /// </summary>
    BackgroundJob CreateDatabaseJob(string title);

    /// <summary>
    /// Creates and tracks a media conversion job
    /// </summary>
    BackgroundJob CreateConversionJob(string title, int totalItems);

    /// <summary>
    /// Updates job progress
    /// </summary>
    void UpdateJobProgress(BackgroundJob job, double progress, string progressText);

    /// <summary>
    /// Marks job as complete
    /// </summary>
    void CompleteJob(BackgroundJob job);

    /// <summary>
    /// Marks job as failed
    /// </summary>
    void FailJob(BackgroundJob job, string errorMessage);

    /// <summary>
    /// Cancels a job
    /// </summary>
    void CancelJob(BackgroundJob job);
}

/// <summary>
/// Implementation of background job service
/// </summary>
public class BackgroundJobService : IBackgroundJobService
{
    public StatusBarViewModel StatusBarViewModel { get; }

    public BackgroundJobService()
    {
        StatusBarViewModel = new StatusBarViewModel();
    }

    /// <summary>
    /// Show the downloads of the queue as jobs.
    /// </summary>
    /// <param name="queue">The download queue</param>
    /// <param name="runOnUiThread">How to change what is shown. Downloads report from other threads.</param>
    public void TrackDownloads(IDownloadQueueManager queue, Action<Action> runOnUiThread)
    {
        var jobs = new Dictionary<Guid, BackgroundJob>();

        void Update(DownloadItem item)
        {
            var isKnown = jobs.TryGetValue(item.QueueId, out var job);
            if (item.Status == DownloadStatus.Downloading)
            {
                if (!isKnown)
                {
                    job = CreateDownloadJob(item.Title, item.Url);
                    jobs[item.QueueId] = job;
                    ObeyStatusBar(job, item.QueueId);
                }

                job!.Title = item.Title;
                job.Progress = item.Progress;
                job.DownloadSpeedBytesPerSecond = (long)item.DownloadSpeedBytesPerSecond;
                job.EstimatedTimeRemaining = item.EstimatedTimeRemaining;
                job.Status = BackgroundJobStatus.Running;
            }
            else if (isKnown)
            {
                jobs.Remove(item.QueueId);
                job!.Status = item.Status switch
                {
                    DownloadStatus.Complete => BackgroundJobStatus.Complete,
                    DownloadStatus.Failed => BackgroundJobStatus.Failed,
                    _ => BackgroundJobStatus.Cancelled
                };
            }
        }

        // The buttons of the status bar only change the job
        void ObeyStatusBar(BackgroundJob job, Guid queueId)
        {
            job.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(BackgroundJob.Status) || !jobs.ContainsKey(queueId))
                {
                    return;
                }

                if (job.Status == BackgroundJobStatus.Paused)
                {
                    _ = queue.PauseDownloadAsync(queueId);
                }
                else if (job.Status == BackgroundJobStatus.Cancelled)
                {
                    _ = queue.CancelDownloadAsync(queueId);
                }
            };
        }

        void Watch(DownloadItem item)
        {
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(DownloadItem.Status) or nameof(DownloadItem.Progress) or nameof(DownloadItem.Title)
                    or nameof(DownloadItem.DownloadSpeedBytesPerSecond) or nameof(DownloadItem.EstimatedTimeRemaining))
                {
                    runOnUiThread(() => Update(item));
                }
            };
            runOnUiThread(() => Update(item));
        }

        foreach (var item in queue.QueueItems)
        {
            Watch(item);
        }

        queue.QueueItems.CollectionChanged += (_, e) =>
        {
            foreach (var item in e.NewItems?.OfType<DownloadItem>() ?? [])
            {
                Watch(item);
            }
        };
    }

    public BackgroundJob CreateDownloadJob(string title, string description)
    {
        var job = new BackgroundJob
        {
            Title = title,
            Description = description,
            JobType = BackgroundJobType.Download,
            Status = BackgroundJobStatus.Queued,
            IsCancellable = true,
            IsPausable = true
        };

        StatusBarViewModel.AddJob(job);
        return job;
    }

    public BackgroundJob CreateSubscriptionCheckJob(string channelName)
    {
        var job = new BackgroundJob
        {
            Title = Loc.T("BackgroundJob.CheckingSubscriptions"),
            Description = Loc.F("BackgroundJob.CheckingForNewContent", channelName),
            JobType = BackgroundJobType.SubscriptionCheck,
            Status = BackgroundJobStatus.Running,
            IsCancellable = true,
            IsPausable = false
        };

        StatusBarViewModel.AddJob(job);
        return job;
    }

    public BackgroundJob CreateAutoDownloadJob(string title)
    {
        var job = new BackgroundJob
        {
            Title = title,
            Description = Loc.T("BackgroundJob.AutoDownloadingNewVideos"),
            JobType = BackgroundJobType.AutoDownload,
            Status = BackgroundJobStatus.Running,
            IsCancellable = true,
            IsPausable = true
        };

        StatusBarViewModel.AddJob(job);
        return job;
    }

    public BackgroundJob CreateImportJob(string title, int totalItems)
    {
        var job = new BackgroundJob
        {
            Title = title,
            Description = $"Importing {totalItems} items",
            JobType = BackgroundJobType.Import,
            Status = BackgroundJobStatus.Running,
            ItemsTotal = totalItems,
            ItemsCompleted = 0,
            IsCancellable = true,
            IsPausable = false
        };

        StatusBarViewModel.AddJob(job);
        return job;
    }

    public BackgroundJob CreateExportJob(string title, int totalItems)
    {
        var job = new BackgroundJob
        {
            Title = title,
            Description = $"Exporting {totalItems} items",
            JobType = BackgroundJobType.Export,
            Status = BackgroundJobStatus.Running,
            ItemsTotal = totalItems,
            ItemsCompleted = 0,
            IsCancellable = true,
            IsPausable = false
        };

        StatusBarViewModel.AddJob(job);
        return job;
    }

    public BackgroundJob CreateDatabaseJob(string title)
    {
        var job = new BackgroundJob
        {
            Title = title,
            Description = Loc.T("BackgroundJob.DatabaseOperationInProgress"),
            JobType = BackgroundJobType.DatabaseOperation,
            Status = BackgroundJobStatus.Running,
            IsCancellable = false,
            IsPausable = false
        };

        StatusBarViewModel.AddJob(job);
        return job;
    }

    public BackgroundJob CreateConversionJob(string title, int totalItems)
    {
        var job = new BackgroundJob
        {
            Title = title,
            Description = Loc.F("BackgroundJob.ConvertingFiles", totalItems),
            JobType = BackgroundJobType.MediaConversion,
            Status = BackgroundJobStatus.Running,
            ItemsTotal = totalItems,
            ItemsCompleted = 0,
            IsCancellable = true,
            IsPausable = true
        };

        StatusBarViewModel.AddJob(job);
        return job;
    }

    public void UpdateJobProgress(BackgroundJob job, double progress, string progressText)
    {
        job.Progress = Math.Clamp(progress, 0, 100);
        job.ProgressText = progressText;
        job.Status = BackgroundJobStatus.Running;
    }

    public void CompleteJob(BackgroundJob job)
    {
        job.Status = BackgroundJobStatus.Complete;
        job.Progress = 100;
        job.CompletedAt = DateTime.Now;
    }

    public void FailJob(BackgroundJob job, string errorMessage)
    {
        job.Status = BackgroundJobStatus.Failed;
        job.ErrorMessage = errorMessage;
        job.CompletedAt = DateTime.Now;
    }

    public void CancelJob(BackgroundJob job)
    {
        job.Status = BackgroundJobStatus.Cancelled;
        job.CompletedAt = DateTime.Now;
    }
}
