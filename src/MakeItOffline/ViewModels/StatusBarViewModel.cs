using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for the bottom status bar
/// </summary>
public partial class StatusBarViewModel : ViewModelBase
{
    [ObservableProperty]
    private ObservableCollection<BackgroundJob> _activeJobs = new();

    [ObservableProperty]
    private ObservableCollection<BackgroundJob> _completedJobs = new();

    [ObservableProperty]
    private bool _isExpanded = false;

    [ObservableProperty]
    private bool _hasActiveJobs = false;

    [ObservableProperty]
    private string _statusSummary = Loc.T("Splash.Ready");

    [ObservableProperty]
    private int _totalActiveJobs = 0;

    [ObservableProperty]
    private int _downloadingCount = 0;

    [ObservableProperty]
    private int _queuedDownloadsCount = 0;

    [ObservableProperty]
    private double _overallProgress = 0.0;

    [ObservableProperty]
    private long _totalDownloadSpeed = 0;

    [ObservableProperty]
    private bool _isNetworkOnline = true;

    [ObservableProperty]
    private long _sessionDownloadedBytes = 0;

    /// <summary>"D:\ 3.1 GB free" when the download drive is under the warning limit; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLowDiskSpace))]
    private string _lowDiskSpaceText = string.Empty;

    public bool HasLowDiskSpace => !string.IsNullOrEmpty(LowDiskSpaceText);

    /// <summary>Shows the download drive's free space when it is under the warning limit (0 = off, nothing shown).</summary>
    public void ShowDiskSpace(Services.DriveSpace? space, double limitGb) => LowDiskSpaceText = LowDiskSpaceLabel(space, limitGb);

    /// <summary>"C:\ 3.0 GB free" under the limit; empty when there is room, the limit is off or the drive is unknown.</summary>
    public static string LowDiskSpaceLabel(Services.DriveSpace? space, double limitGb) =>
        space != null && limitGb > 0 && space.FreeBytes < Services.DiskSpace.GbToBytes(limitGb)
            ? Loc.F("StatusBar.DriveFree", space.Root, Services.DiskSpace.Format(space.FreeBytes))
            : string.Empty;

    /// <summary>
    /// Formatted total download speed across all active downloads
    /// </summary>
    public string FormattedTotalSpeed
    {
        get
        {
            if (TotalDownloadSpeed <= 0)
                return "0 B/s";

            double bytes = TotalDownloadSpeed;
            string[] units = { "B/s", "KB/s", "MB/s", "GB/s" };
            int unitIndex = 0;

            while (bytes >= 1024 && unitIndex < units.Length - 1)
            {
                bytes /= 1024;
                unitIndex++;
            }

            // The same rounding as the speed on each download, so the sum can be checked
            return $"{bytes:0.##} {units[unitIndex]}";
        }
    }

    /// <summary>
    /// Network status string
    /// </summary>
    public string NetworkStatus => IsNetworkOnline ? Loc.T("StatusBar.Online") : Loc.T("StatusBar.Offline");

    /// <summary>
    /// Formatted session download total
    /// </summary>
    public string FormattedSessionTotal
    {
        get
        {
            if (SessionDownloadedBytes <= 0)
                return "0 B";

            double bytes = SessionDownloadedBytes;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int unitIndex = 0;

            while (bytes >= 1024 && unitIndex < units.Length - 1)
            {
                bytes /= 1024;
                unitIndex++;
            }

            return $"{bytes:F1} {units[unitIndex]}";
        }
    }

    public StatusBarViewModel()
    {
        ActiveJobs.CollectionChanged += (s, e) => UpdateStatusSummary();

        // Check network status periodically
        _ = WatchNetworkAsync();
    }

    /// <summary>
    /// Adds a new background job to track
    /// </summary>
    public void AddJob(BackgroundJob job)
    {
        ActiveJobs.Add(job);
        job.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(BackgroundJob.DownloadSpeedBytesPerSecond))
            {
                UpdateStatusSummary();
            }
            else if (e.PropertyName == nameof(BackgroundJob.Status))
            {
                UpdateStatusSummary();

                // Move to completed when done
                if (job.Status == BackgroundJobStatus.Complete ||
                    job.Status == BackgroundJobStatus.Failed ||
                    job.Status == BackgroundJobStatus.Cancelled)
                {
                    RemoveJobAfterDelay(job);
                }
            }
        };
        UpdateStatusSummary();
    }

    /// <summary>
    /// Removes a job from active list after a delay
    /// </summary>
    private async void RemoveJobAfterDelay(BackgroundJob job)
    {
        await System.Threading.Tasks.Task.Delay(3000); // Keep completed jobs visible for 3 seconds

        if (ActiveJobs.Contains(job))
        {
            ActiveJobs.Remove(job);
            CompletedJobs.Insert(0, job);

            // Keep only last 50 completed jobs
            while (CompletedJobs.Count > 50)
            {
                CompletedJobs.RemoveAt(CompletedJobs.Count - 1);
            }

            UpdateStatusSummary();
        }
    }

    /// <summary>
    /// Updates the status summary text
    /// </summary>
    private void UpdateStatusSummary()
    {
        TotalActiveJobs = ActiveJobs.Count;
        HasActiveJobs = TotalActiveJobs > 0;

        DownloadingCount = ActiveJobs.Count(j =>
            j.JobType == BackgroundJobType.Download &&
            j.Status == BackgroundJobStatus.Running);

        QueuedDownloadsCount = ActiveJobs.Count(j =>
            j.JobType == BackgroundJobType.Download &&
            j.Status == BackgroundJobStatus.Queued);

        // Calculate total download speed from active download jobs
        TotalDownloadSpeed = ActiveJobs
            .Where(j => j.JobType == BackgroundJobType.Download && j.Status == BackgroundJobStatus.Running)
            .Sum(j => j.DownloadSpeedBytesPerSecond);

        if (!HasActiveJobs)
        {
            StatusSummary = Loc.T("Splash.Ready");
            OverallProgress = 0;
            TotalDownloadSpeed = 0;
            return;
        }

        var runningJobs = ActiveJobs.Where(j => j.Status == BackgroundJobStatus.Running).ToList();

        if (runningJobs.Any())
        {
            // Calculate overall progress from running jobs
            OverallProgress = runningJobs.Average(j => j.Progress);

            if (runningJobs.Count == 1)
            {
                StatusSummary = runningJobs[0].Summary;
            }
            else
            {
                var downloadJobs = runningJobs.Where(j => j.JobType == BackgroundJobType.Download).Count();
                var otherJobs = runningJobs.Count - downloadJobs;

                if (downloadJobs > 0 && otherJobs == 0)
                {
                    StatusSummary = Loc.F(downloadJobs == 1 ? "StatusBar.OneDownloadActive" : "StatusBar.DownloadsActive", downloadJobs);
                }
                else if (downloadJobs == 0 && otherJobs > 0)
                {
                    StatusSummary = Loc.F(otherJobs == 1 ? "StatusBar.OneBackgroundJobRunning" : "StatusBar.BackgroundJobsRunning", otherJobs);
                }
                else
                {
                    StatusSummary = Loc.F("StatusBar.JobsRunning", runningJobs.Count);
                }
            }
        }
        else
        {
            var queuedCount = ActiveJobs.Count(j => j.Status == BackgroundJobStatus.Queued);
            StatusSummary = Loc.F(queuedCount == 1 ? "StatusBar.OneJobQueued" : "StatusBar.JobsQueued", queuedCount);
            OverallProgress = 0;
            TotalDownloadSpeed = 0;
        }

        OnPropertyChanged(nameof(FormattedTotalSpeed));
    }

    /// <summary>
    /// Toggles the expanded state of the status bar
    /// </summary>
    [RelayCommand]
    private void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
    }

    /// <summary>
    /// Pauses all pausable jobs
    /// </summary>
    [RelayCommand]
    private void PauseAll()
    {
        foreach (var job in ActiveJobs.Where(j => j.IsPausable && j.Status == BackgroundJobStatus.Running))
        {
            job.Status = BackgroundJobStatus.Paused;
        }
    }

    /// <summary>
    /// Cancels all cancellable jobs
    /// </summary>
    [RelayCommand]
    private void CancelAll()
    {
        foreach (var job in ActiveJobs.Where(j => j.IsCancellable).ToList())
        {
            job.Status = BackgroundJobStatus.Cancelled;
        }
    }

    /// <summary>
    /// Clears all completed jobs from history
    /// </summary>
    [RelayCommand]
    private void ClearCompleted()
    {
        CompletedJobs.Clear();
    }

    /// <summary>
    /// Cancels a specific job
    /// </summary>
    [RelayCommand]
    private void CancelJob(BackgroundJob job)
    {
        if (job.IsCancellable)
        {
            job.Status = BackgroundJobStatus.Cancelled;
        }
    }

    /// <summary>
    /// Shows details for a specific job
    /// </summary>
    [RelayCommand]
    private void ShowJobDetails(BackgroundJob job)
    {
        // This will be connected to a detail panel or popup
        // For now, just expand the status bar
        IsExpanded = true;
    }

    /// <summary>
    /// Resets session statistics
    /// </summary>
    [RelayCommand]
    private void ResetSessionStats()
    {
        SessionDownloadedBytes = 0;
        OnPropertyChanged(nameof(FormattedSessionTotal));
    }

    /// <summary>
    /// Follows whether the computer is online for as long as the app runs. A task and not "async void": this
    /// never ends, and whoever waits for such calls to finish (the window tests do) would wait forever.
    /// </summary>
    private async Task WatchNetworkAsync()
    {
        while (true)
        {
            await Task.Delay(5000); // Check every 5 seconds

            bool online;
            try
            {
                online = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable();
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Could not read whether the network is available");
                online = false;
            }

            if (online != IsNetworkOnline)
            {
                IsNetworkOnline = online;
                OnPropertyChanged(nameof(NetworkStatus));
            }
        }
    }

    /// <summary>
    /// Updates session download total when a job completes
    /// </summary>
    public void UpdateSessionDownloadTotal(long bytes)
    {
        SessionDownloadedBytes += bytes;
        OnPropertyChanged(nameof(FormattedSessionTotal));
    }
}
