using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Turns the waits of Settings → Downloads into yt-dlp options (<c>--sleep-requests</c>, <c>--sleep-interval</c>,
/// <c>--max-sleep-interval</c>, <c>--sleep-subtitles</c>), like Tartube's sleep_requests, min_sleep_interval,
/// max_sleep_interval and sleep_subtitles.
/// A profile's extra arguments win: an option written there is not added again. Empty or 0 adds nothing.
/// </summary>
public static class PacingArguments
{
    private static readonly string[] SleepRequestsFlags = ["--sleep-requests"];
    private static readonly string[] SleepIntervalFlags = ["--sleep-interval", "--min-sleep-interval"];
    private static readonly string[] MaxSleepIntervalFlags = ["--max-sleep-interval"];
    private static readonly string[] SleepSubtitlesFlags = ["--sleep-subtitles"];

    /// <summary>Adds the waits that are set; returns what was added, for the log.</summary>
    public static IReadOnlyList<string> Apply(OptionSet options, DownloadPacing? pacing, string? profileArguments = null)
    {
        var applied = new List<string>();
        if (pacing == null)
            return applied;

        var own = ProfileFlags(profileArguments);
        bool Free(string[] flags) => !flags.Any(own.Contains);

        if (pacing.SleepRequestsSeconds is int requests && IsValidWait(requests) && requests > 0 && Free(SleepRequestsFlags))
        {
            options.SleepRequests = requests;
            applied.Add($"--sleep-requests {requests}");
        }

        // The longest wait only goes with the shortest one, and only when it is longer (yt-dlp refuses it otherwise)
        if (pacing.SleepIntervalSeconds is int interval && IsValidWait(interval) && interval > 0 &&
            Free(SleepIntervalFlags) && Free(MaxSleepIntervalFlags))
        {
            options.SleepInterval = interval;
            applied.Add($"--sleep-interval {interval}");
            if (pacing.MaxSleepIntervalSeconds is int max && IsValidWait(max) && max > interval)
            {
                options.MaxSleepInterval = max;
                applied.Add($"--max-sleep-interval {max}");
            }
        }

        if (pacing.SleepSubtitlesSeconds is int subtitles && IsValidWait(subtitles) && subtitles > 0 && Free(SleepSubtitlesFlags))
        {
            options.SleepSubtitles = subtitles;
            applied.Add($"--sleep-subtitles {subtitles}");
        }

        return applied;
    }

    public static bool IsValidWait(int seconds) => seconds is >= 0 and <= DownloadPacing.MaxWaitSeconds;

    /// <summary>What is wrong with the waits, in plain words, or null.</summary>
    public static string? Describe(DownloadPacing? pacing)
    {
        if (pacing == null)
            return null;
        if (pacing.SleepRequestsSeconds is int r && !IsValidWait(r) ||
            pacing.SleepIntervalSeconds is int i && !IsValidWait(i) ||
            pacing.MaxSleepIntervalSeconds is int m && !IsValidWait(m) ||
            pacing.SleepSubtitlesSeconds is int s && !IsValidWait(s))
            return Loc.F("SettingsValidator.WaitRange", DownloadPacing.MaxWaitSeconds);
        if (pacing.MaxSleepIntervalSeconds is > 0 && pacing.SleepIntervalSeconds is not > 0)
            return Loc.T("SettingsValidator.LongestWaitNeedsShortest");
        if (pacing.MaxSleepIntervalSeconds is int longest && pacing.SleepIntervalSeconds is int shortest && longest > 0 && longest < shortest)
            return Loc.T("SettingsValidator.LongestWaitBelowShortest");
        return null;
    }

    /// <summary>What is wrong with the stall restart values, or null.</summary>
    public static string? DescribeStall(DownloadPacing? pacing)
    {
        if (pacing == null)
            return null;
        if (pacing.StallMinutes is < DownloadPacing.MinStallMinutes or > DownloadPacing.MaxStallMinutes)
            return Loc.F("SettingsValidator.StallMinutesRange", DownloadPacing.MinStallMinutes, DownloadPacing.MaxStallMinutes);
        if (pacing.MaxStallRestarts is < 1 or > DownloadPacing.MaxRestartsLimit)
            return Loc.F("SettingsValidator.StallRestartsRange", DownloadPacing.MaxRestartsLimit);
        return null;
    }

    /// <summary>The options a profile's extra arguments set, like "--sleep-interval" from "--sleep-interval=5".</summary>
    private static HashSet<string> ProfileFlags(string? profileArguments)
    {
        var flags = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(profileArguments))
            return flags;

        try
        {
            foreach (var (flag, _) in ProfileValidator.ParseArguments(profileArguments))
                flags.Add(flag.Split('=', 2)[0]);
        }
        catch (FormatException)
        {
            // Unusable extra arguments are not passed to yt-dlp (DownloadService logs why), so Settings apply
        }

        return flags;
    }
}
