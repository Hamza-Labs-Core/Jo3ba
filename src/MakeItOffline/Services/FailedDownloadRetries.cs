using System;
using System.Globalization;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Settings → Downloads → "Advanced: failed downloads": how often the queue tries a failed download again, how long
/// it waits before each retry (longer when the site limited downloads), and how long no new download starts after a
/// download failed. Values out of range are brought into range here, so a hand-edited settings file cannot make a
/// download wait for days or retry without end.
/// </summary>
public static class FailedDownloadRetries
{
    /// <summary>The longest single wait before a retry, however often it doubled.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromHours(6);

    /// <summary>Retries when no settings say otherwise: two, so three attempts in all (as before the setting).</summary>
    public const int DefaultRetries = 2;

    /// <summary>All the attempts of one download: the first one and the retries.</summary>
    public static int Attempts(DownloadPacing? pacing) =>
        1 + Math.Clamp(pacing?.MaxRetries ?? DefaultRetries, 0, DownloadPacing.MaxRetriesLimit);

    /// <summary>
    /// The wait before the retry that follows the <paramref name="failedAttempts"/>-th failed attempt (1 for the
    /// first failure). It doubles for each next retry. After a rate limit (HTTP 429) it is the rate-limit wait in
    /// minutes when that is set. <paramref name="firstWait"/> replaces the setting's first wait (tests).
    /// </summary>
    public static TimeSpan WaitBeforeRetry(DownloadPacing? pacing, int failedAttempts, YtDlpErrorType error, TimeSpan? firstWait = null)
    {
        var first = RateLimitWait(pacing, error) ??
                    firstWait ??
                    TimeSpan.FromSeconds(Math.Clamp(pacing?.RetryWaitSeconds ?? 5, 0, DownloadPacing.MaxWaitSeconds));
        var doublings = Math.Clamp(failedAttempts - 1, 0, 30);
        var ticks = first.Ticks * Math.Pow(2, doublings);
        return ticks >= LongestWait.Ticks ? LongestWait : TimeSpan.FromTicks((long)ticks);
    }

    /// <summary>The first wait after a rate limit, or null when the error is not one or the setting is 0.</summary>
    public static TimeSpan? RateLimitWait(DownloadPacing? pacing, YtDlpErrorType error)
    {
        var minutes = Math.Clamp(pacing?.RateLimitWaitMinutes ?? 0, 0, DownloadPacing.MaxRateLimitWaitMinutes);
        return error == YtDlpErrorType.RateLimited && minutes > 0 ? TimeSpan.FromMinutes(minutes) : null;
    }

    /// <summary>How long no new download starts after one failed; zero when the setting is off.</summary>
    public static TimeSpan WaitAfterFailure(DownloadPacing? pacing) =>
        TimeSpan.FromSeconds(Math.Clamp(pacing?.WaitAfterFailedSeconds ?? 0, 0, DownloadPacing.MaxWaitSeconds));

    /// <summary>"12 seconds", "1 minute", "15 minutes", "2 hours" for the queue's "Trying again in …".</summary>
    public static string Describe(TimeSpan wait)
    {
        if (wait.TotalSeconds < 120)
        {
            var seconds = (int)Math.Round(wait.TotalSeconds);
            return seconds == 1 ? "1 second" : $"{seconds} seconds";
        }

        if (wait.TotalMinutes < 120)
        {
            var minutes = (int)Math.Round(wait.TotalMinutes);
            return $"{minutes} minutes";
        }

        var hours = Math.Round(wait.TotalHours, 1);
        return $"{hours.ToString("0.#", CultureInfo.InvariantCulture)} hours";
    }
}
