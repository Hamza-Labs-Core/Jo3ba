using System;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What a download going through a VPN route should do about the time since its last progress.</summary>
public enum StallDecision
{
    /// <summary>Progress is recent enough, or the download is post-processing.</summary>
    Continue,

    /// <summary>No progress for a while: check that the route still reaches the internet.</summary>
    CheckRoute,

    /// <summary>No progress for too long: stop and continue on another route.</summary>
    SwitchRoute
}

/// <summary>
/// Watches a download through a VPN route for progress. A route that stops passing data, or passes only a
/// trickle, is checked after <see cref="CheckAfter"/> and abandoned after <see cref="StallLimit"/>, so the
/// download moves to another route instead of waiting out yt-dlp's own timeouts. Not thread-safe: report and
/// evaluate from one place (the caller locks).
/// </summary>
public sealed class RouteStallWatchdog
{
    /// <summary>No progress for this long ends the attempt on this route.</summary>
    public static readonly TimeSpan DefaultStallLimit = TimeSpan.FromMinutes(3);

    /// <summary>No progress for this long checks the route, and again at the same interval.</summary>
    public static readonly TimeSpan DefaultCheckAfter = TimeSpan.FromSeconds(60);

    /// <summary>Less new data than this is a trickle, not progress.</summary>
    public const long MinimumProgressBytes = 256 * 1024;

    private DateTime _lastProgress;
    private DateTime? _lastCheck;
    private long _mark;
    private bool _postProcessing;
    private readonly long _minimumProgressBytes;

    /// <param name="minimumProgressBytes">
    /// Less new data than this is not progress. Routes use <see cref="MinimumProgressBytes"/>; the stall restart of
    /// any download (Settings → Downloads) counts every byte, so only a download that receives nothing stalls.
    /// </param>
    public RouteStallWatchdog(DateTime startUtc, TimeSpan? stallLimit = null, TimeSpan? checkAfter = null,
        long minimumProgressBytes = MinimumProgressBytes)
    {
        _lastProgress = startUtc;
        StallLimit = stallLimit ?? DefaultStallLimit;
        CheckAfter = checkAfter ?? DefaultCheckAfter;
        _minimumProgressBytes = Math.Max(1, minimumProgressBytes);
    }

    public TimeSpan StallLimit { get; }

    public TimeSpan CheckAfter { get; }

    /// <summary>The bytes of the current stream so far. A smaller number starts the next stream (the audio).</summary>
    public void ReportBytes(long downloadedBytes, DateTime nowUtc)
    {
        if (downloadedBytes < _mark || downloadedBytes - _mark >= _minimumProgressBytes)
        {
            _mark = downloadedBytes;
            _lastProgress = nowUtc;
            _lastCheck = null;
        }
    }

    /// <summary>Merging or converting prints no progress and needs no network: stop watching.</summary>
    public void ReportPostProcessing() => _postProcessing = true;

    public TimeSpan SinceProgress(DateTime nowUtc) => nowUtc - _lastProgress;

    public StallDecision Evaluate(DateTime nowUtc)
    {
        if (_postProcessing)
            return StallDecision.Continue;
        var quiet = SinceProgress(nowUtc);
        if (quiet >= StallLimit)
            return StallDecision.SwitchRoute;
        if (quiet >= CheckAfter && (_lastCheck == null || nowUtc - _lastCheck.Value >= CheckAfter))
        {
            _lastCheck = nowUtc;
            return StallDecision.CheckRoute;
        }

        return StallDecision.Continue;
    }
}
