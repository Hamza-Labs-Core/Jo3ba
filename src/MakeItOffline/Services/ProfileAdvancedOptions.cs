using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The yt-dlp options under "Advanced yt-dlp options" of a download profile that act while one video is read and
/// downloaded. The others there act on a whole channel or playlist, which Jo3ba reads in a check and downloads video by
/// video: --break-on-existing and --break-on-reject in <see cref="CheckStops"/>, --write-playlist-metafiles in the
/// check's list, --skip-playlist-after-errors in the queue, and --force-write-archive where "Always simulate" checks.
/// </summary>
internal static partial class ProfileAdvancedOptions
{
    public const int MaxErrors = 1000;

    [GeneratedRegex(@"^\d+(\.\d+)?[KMG]?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RatePattern();

    /// <summary>Why the speed or the number of errors cannot be used, or null.</summary>
    public static string? DescribeProblem(string? throttledRate, int? skipPlaylistAfterErrors)
    {
        if (!string.IsNullOrWhiteSpace(throttledRate) && !IsRate(throttledRate))
            return Loc.T("Profile.ThrottledRateNotValid");
        return skipPlaylistAfterErrors is < 1 or > MaxErrors ? Loc.F("Profile.SkipAfterErrorsNotValid", MaxErrors) : null;
    }

    private static bool IsRate(string rate) => rate.Trim().Length <= 20 && RatePattern().IsMatch(rate.Trim());

    /// <summary>The arguments the profile adds to a video's download, in order.</summary>
    public static IEnumerable<string> ForDownload(DownloadProfile profile) =>
        Options(profile).SelectMany(o => o.Value == null ? [o.Flag] : new[] { o.Flag, o.Value });

    private static IEnumerable<(string Flag, string? Value, string Opposite)> Options(DownloadProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.ThrottledRate) && IsRate(profile.ThrottledRate))
            yield return ("--throttled-rate", profile.ThrottledRate.Trim().ToUpperInvariant(), string.Empty);
        if (profile.VideoMultistreams)
            yield return ("--video-multistreams", null, "--no-video-multistreams");
        if (profile.PreferFreeFormats)
            yield return ("--prefer-free-formats", null, "--no-prefer-free-formats");
        if (profile.AllowUnplayableFormats)
            yield return ("--allow-unplayable-formats", null, "--no-allow-unplayable-formats");
        if (profile.KeepFullInfoJson)
            yield return ("--no-clean-info-json", null, "--clean-info-json");
        if (profile.HlsSplitDiscontinuity)
            yield return ("--hls-split-discontinuity", null, "--no-hls-split-discontinuity");
    }

    /// <summary>Adds them to a video's download. One the profile's extra arguments set, or turn off, is left to them.</summary>
    public static void ApplyToDownload(OptionSet options, DownloadProfile profile, Func<string, bool> inExtraArguments, ILoggerService logger)
    {
        foreach (var (flag, value, opposite) in Options(profile))
        {
            if (inExtraArguments(flag) || (opposite.Length > 0 && inExtraArguments(opposite)))
            {
                logger.LogInformation("Profile '{ProfileName}': {Flag} is left to its extra arguments", profile.Name, flag);
                continue;
            }

            if (value == null)
                options.AddCustomOption(flag, true);
            else
                options.AddCustomOption(flag, value);
            logger.LogInformation("Profile '{ProfileName}': {Flag} {Value}", profile.Name, flag, value ?? string.Empty);
        }
    }

    /// <summary>
    /// Adds what the video's details need too: a video with only unplayable formats, or formats that are only there once
    /// an HLS stream is split, would fail before its download.
    /// </summary>
    public static void ApplyToFetch(OptionSet options, DownloadProfile? profile)
    {
        if (profile?.AllowUnplayableFormats == true)
            options.AddCustomOption("--allow-unplayable-formats", true);
        if (profile?.HlsSplitDiscontinuity == true)
            options.AddCustomOption("--hls-split-discontinuity", true);
        ApplyExtractorArguments(options, profile);
    }

    /// <summary>
    /// The profile's extractor arguments (--extractor-args), one for each line. Lines that are not allowed (any more)
    /// are left out as a whole. Returns the lines added.
    /// </summary>
    public static IReadOnlyList<string> ApplyExtractorArguments(OptionSet options, DownloadProfile? profile)
    {
        if (profile == null || ProfileValidator.ValidateExtractorArguments(profile.ExtractorArguments) != null)
            return [];
        var lines = ProfileValidator.PostProcessorLines(profile.ExtractorArguments);
        foreach (var line in lines)
            options.AddCustomOption("--extractor-args", line);
        return lines;
    }

    /// <summary>The profile's own number of errors; null when it has none or it is not usable.</summary>
    public static int? ErrorsBeforeSkipping(DownloadProfile? profile) =>
        profile?.SkipPlaylistAfterErrors is int errors and >= 1 and <= MaxErrors ? errors : null;

    /// <summary>The advanced options that are on, for the log, e.g. "BreakOnExisting, ThrottledRate=100K".</summary>
    public static string Describe(DownloadProfile profile)
    {
        (string Name, object? Value)[] all =
        [
            (nameof(profile.BreakOnExisting), profile.BreakOnExisting), (nameof(profile.BreakOnReject), profile.BreakOnReject),
            (nameof(profile.SkipPlaylistAfterErrors), profile.SkipPlaylistAfterErrors),
            (nameof(profile.WritePlaylistMetafiles), profile.WritePlaylistMetafiles), (nameof(profile.ThrottledRate), profile.ThrottledRate),
            (nameof(profile.VideoMultistreams), profile.VideoMultistreams), (nameof(profile.PreferFreeFormats), profile.PreferFreeFormats),
            (nameof(profile.AllowUnplayableFormats), profile.AllowUnplayableFormats), (nameof(profile.KeepFullInfoJson), profile.KeepFullInfoJson),
            (nameof(profile.HlsSplitDiscontinuity), profile.HlsSplitDiscontinuity), (nameof(profile.ForceWriteArchive), profile.ForceWriteArchive)
        ];
        var on = all.Where(o => o.Value is not null and not false)
            .Select(o => o.Value is true ? o.Name : $"{o.Name}={Convert.ToString(o.Value, CultureInfo.InvariantCulture)}").ToList();
        return on.Count == 0 ? "(none)" : string.Join(", ", on);
    }
}
