using System.Collections.Generic;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Repository interface for ScheduledDownload entity operations
/// </summary>
public interface IScheduledDownloadRepository
{
    /// <summary>
    /// Get a scheduled download by ID
    /// </summary>
    Task<ScheduledDownload?> GetByIdAsync(int id);

    /// <summary>
    /// Get all scheduled downloads
    /// </summary>
    Task<IEnumerable<ScheduledDownload>> GetAllAsync();

    /// <summary>
    /// Get all enabled scheduled downloads
    /// </summary>
    Task<IEnumerable<ScheduledDownload>> GetEnabledAsync();

    /// <summary>
    /// Get scheduled downloads that are due to run now
    /// Returns all enabled schedules where NextRunTime <= current time
    /// </summary>
    Task<IEnumerable<ScheduledDownload>> GetDueSchedulesAsync();

    /// <summary>
    /// Get all scheduled downloads for a specific channel
    /// </summary>
    Task<IEnumerable<ScheduledDownload>> GetByChannelIdAsync(int channelId);

    /// <summary>
    /// Add a new scheduled download
    /// </summary>
    Task<ScheduledDownload> AddAsync(ScheduledDownload schedule);

    /// <summary>
    /// Update an existing scheduled download
    /// </summary>
    Task<ScheduledDownload> UpdateAsync(ScheduledDownload schedule);

    /// <summary>
    /// Adds a channel, playlist or library folder to what a schedule checks and leaves the rest of it as it is, its next
    /// run too. False when the schedule is gone, or checks everything or a URL.
    /// </summary>
    Task<bool> AddTargetAsync(int scheduleId, ScheduledDownloadTarget target);

    /// <summary>
    /// Update the next run time for a scheduled download
    /// This is a lightweight operation for updating just the next run time
    /// </summary>
    Task UpdateNextRunTimeAsync(int id, System.DateTime nextRunTime);

    /// <summary>
    /// Delete a scheduled download
    /// </summary>
    Task DeleteAsync(int id);

    /// <summary>
    /// Check if a scheduled download exists by name
    /// </summary>
    Task<bool> ExistsByNameAsync(string name);

    /// <summary>
    /// Get count of all scheduled downloads
    /// </summary>
    Task<int> GetTotalCountAsync();

    /// <summary>
    /// Get count of enabled scheduled downloads
    /// </summary>
    Task<int> GetEnabledCountAsync();

    /// <summary>Saves only what the schedule's last run did, e.g. when its batch stopped at a limit later.</summary>
    Task UpdateLastResultAsync(int id, string lastResult);

    /// <summary>
    /// Turns schedules made before schedules had several targets into the new form: a channel becomes a one-item
    /// target list, a URL schedule's kind becomes URL. Returns how many changed.
    /// </summary>
    Task<int> MigrateOldSchedulesAsync();
}
