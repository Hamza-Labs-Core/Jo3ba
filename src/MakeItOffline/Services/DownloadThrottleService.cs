using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Thread-safe service for managing download throttling and per-domain rate limiting
/// Implements SOLID principles: SRP (single responsibility), DIP (depends on abstractions)
/// </summary>
public class DownloadThrottleService : IDownloadThrottleService
{
    private readonly ILoggerService _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Track active downloads per domain: domain -> set of queueIds
    // (read by the interface without the lock, so both levels are safe to read while a download starts or ends)
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, byte>> _activeDownloadsByDomain = new();

    // Track last download start time for delay enforcement
    private DateTime _lastDownloadStartTime = DateTime.MinValue;

    private readonly AppSettings _settings;

    /// <summary>
    /// Read live from settings. With VPN connections the cap is one download per connection (enforced by the
    /// connection leases), so a site may use every connection at once; without them the setting applies.
    /// </summary>
    public int PerDomainLimit
    {
        get
        {
            var connections = VpnRoutes.Automatic(_settings.VpnGateways, Guid.Empty).Count;
            var configured = Math.Max(1, _settings.PerDomainConcurrentLimit);
            return connections > 0 ? Math.Max(configured, connections) : configured;
        }
    }

    public int DelayBetweenDownloadsMs => Math.Max(0, _settings.DelayBetweenDownloadsMs);

    /// <summary>The longest pause between starts; above <see cref="DelayBetweenDownloadsMs"/> each pause is random between the two.</summary>
    public int DelayBetweenDownloadsMaxMs => Math.Max(0, _settings.DelayBetweenDownloadsMaxMs);

    /// <summary>Picks the random pauses (tests give a seeded one).</summary>
    internal Random Random { get; set; } = Random.Shared;

    // The pause chosen when the last download started: the next one waits this long after it
    private int _pauseMs;

    /// <summary>
    /// The pause after a download starts: <paramref name="minMs"/>, or a random time between it and
    /// <paramref name="maxMs"/> when that is longer (Tartube's random delay between downloads).
    /// </summary>
    internal static int PickPauseMs(int minMs, int maxMs, Random random)
    {
        minMs = Math.Max(0, minMs);
        return maxMs > minMs ? random.Next(minMs, maxMs + 1) : minMs;
    }

    public DownloadThrottleService(AppSettings settings, ILoggerService logger)
    {
        if (settings == null)
            throw new ArgumentNullException(nameof(settings));

        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _settings = settings;

        _logger.LogInformation(
            "DownloadThrottleService initialized: PerDomainLimit={PerDomainLimit}, DelayBetweenDownloads={Delay}ms",
            PerDomainLimit,
            DelayBetweenDownloadsMs);
    }

    /// <inheritdoc/>
    public TimeSpan RemainingPause
    {
        get
        {
            if (_lastDownloadStartTime == DateTime.MinValue)
                return TimeSpan.Zero;
            var left = TimeSpan.FromMilliseconds(_pauseMs) - (DateTime.UtcNow - _lastDownloadStartTime);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Attempts to acquire a download slot for the specified domain with rate limiting
    /// Thread-safe implementation using SemaphoreSlim
    /// </summary>
    public async Task<bool> TryAcquireSlotAsync(string domain, Guid queueId)
    {
        if (string.IsNullOrWhiteSpace(domain))
            throw new ArgumentException("Domain cannot be null or empty", nameof(domain));

        await _lock.WaitAsync();
        try
        {
            // Enforce delay between downloads
            var timeSinceLastDownload = DateTime.UtcNow - _lastDownloadStartTime;
            if (timeSinceLastDownload.TotalMilliseconds < _pauseMs && _lastDownloadStartTime != DateTime.MinValue)
            {
                var remainingDelay = _pauseMs - (int)timeSinceLastDownload.TotalMilliseconds;
                _logger.LogDebug(
                    "Delaying download start: Domain={Domain}, QueueId={QueueId}, Delay={Delay}ms",
                    domain,
                    queueId,
                    remainingDelay);

                await Task.Delay(remainingDelay);
            }

            // Check per-domain limit
            var currentCount = GetActiveDownloads(domain);
            if (currentCount >= PerDomainLimit)
            {
                _logger.LogDebug(
                    "Domain at limit: Domain={Domain}, CurrentCount={CurrentCount}, Limit={Limit}",
                    domain,
                    currentCount,
                    PerDomainLimit);
                return false;
            }

            // Acquire slot
            var downloads = _activeDownloadsByDomain.GetOrAdd(domain, _ => new ConcurrentDictionary<Guid, byte>());
            downloads.TryAdd(queueId, 0);
            _lastDownloadStartTime = DateTime.UtcNow;
            _pauseMs = PickPauseMs(DelayBetweenDownloadsMs, DelayBetweenDownloadsMaxMs, Random);
            if (DelayBetweenDownloadsMaxMs > DelayBetweenDownloadsMs)
                _logger.LogInformation("Next download starts at least {Pause}ms after this one (random pause of {Min}-{Max}ms)",
                    _pauseMs, DelayBetweenDownloadsMs, DelayBetweenDownloadsMaxMs);

            _logger.LogDebug(
                "Slot acquired: Domain={Domain}, QueueId={QueueId}, ActiveCount={ActiveCount}",
                domain,
                queueId,
                downloads.Count);

            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Releases a download slot for the specified domain
    /// Thread-safe implementation
    /// </summary>
    public async Task ReleaseSlotAsync(string domain, Guid queueId)
    {
        if (string.IsNullOrWhiteSpace(domain))
            throw new ArgumentException("Domain cannot be null or empty", nameof(domain));

        await _lock.WaitAsync();
        try
        {
            if (_activeDownloadsByDomain.TryGetValue(domain, out var downloads))
            {
                downloads.TryRemove(queueId, out _);

                // Clean up empty domain entries
                if (downloads.Count == 0)
                {
                    _activeDownloadsByDomain.TryRemove(domain, out _);
                }

                _logger.LogDebug(
                    "Slot released: Domain={Domain}, QueueId={QueueId}, RemainingCount={RemainingCount}",
                    domain,
                    queueId,
                    downloads.Count);
            }
            else
            {
                _logger.LogWarning(
                    "Attempted to release slot for unknown domain: Domain={Domain}, QueueId={QueueId}",
                    domain,
                    queueId);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Gets the number of active downloads for a specific domain
    /// </summary>
    public int GetActiveDownloads(string domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
            return 0;

        return _activeDownloadsByDomain.TryGetValue(domain, out var downloads)
            ? downloads.Count
            : 0;
    }

    /// <summary>
    /// Gets all domains that currently have active downloads
    /// </summary>
    public IReadOnlyList<string> GetActiveDownloadDomains()
    {
        return _activeDownloadsByDomain.Keys.ToList();
    }

    /// <summary>
    /// Gets per-domain download statistics
    /// </summary>
    public IReadOnlyDictionary<string, int> GetDomainStatistics()
    {
        return _activeDownloadsByDomain
            .ToDictionary(kvp => kvp.Key, kvp => kvp.Value.Count);
    }

    /// <summary>
    /// Checks if a domain has reached its concurrent download limit
    /// </summary>
    public bool IsDomainAtLimit(string domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
            return false;

        return GetActiveDownloads(domain) >= PerDomainLimit;
    }
}
