using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for managing download throttling and per-domain rate limiting
/// </summary>
public interface IDownloadThrottleService
{
    /// <summary>
    /// Attempts to acquire a download slot for the specified domain
    /// </summary>
    /// <param name="domain">The domain (e.g., "youtube.com")</param>
    /// <param name="queueId">The unique identifier for the download</param>
    /// <returns>True if slot was acquired, false if domain limit reached</returns>
    Task<bool> TryAcquireSlotAsync(string domain, Guid queueId);

    /// <summary>
    /// How long the pause between downloads still lasts. The queue starts nothing meanwhile, and does not wait for it
    /// while it holds its lock: cancelling, pausing and removing must work during a long pause.
    /// </summary>
    TimeSpan RemainingPause => TimeSpan.Zero;

    /// <summary>
    /// Releases a download slot for the specified domain
    /// </summary>
    /// <param name="domain">The domain</param>
    /// <param name="queueId">The unique identifier for the download</param>
    Task ReleaseSlotAsync(string domain, Guid queueId);

    /// <summary>
    /// Gets the number of active downloads for a specific domain
    /// </summary>
    /// <param name="domain">The domain</param>
    /// <returns>Number of active downloads</returns>
    int GetActiveDownloads(string domain);

    /// <summary>
    /// Gets all domains that currently have active downloads
    /// </summary>
    /// <returns>List of domain names</returns>
    IReadOnlyList<string> GetActiveDownloadDomains();

    /// <summary>
    /// Gets per-domain download statistics
    /// </summary>
    /// <returns>Dictionary mapping domain to active download count</returns>
    IReadOnlyDictionary<string, int> GetDomainStatistics();

    /// <summary>
    /// Checks if a domain has reached its concurrent download limit
    /// </summary>
    /// <param name="domain">The domain</param>
    /// <returns>True if limit reached</returns>
    bool IsDomainAtLimit(string domain);

    /// <summary>
    /// Gets the configured maximum concurrent downloads per domain
    /// </summary>
    int PerDomainLimit { get; }

    /// <summary>
    /// Gets the configured delay between downloads in milliseconds
    /// </summary>
    int DelayBetweenDownloadsMs { get; }
}
