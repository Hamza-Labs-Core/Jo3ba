using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Settings → Downloads → "Audio tracks" (Tartube issue 773): a video a site offers with several audio languages is
/// saved with every language, or with the chosen ones, as audio tracks of the one video file. The video's formats
/// (read before the download) give the best audio format of each language; the format selector becomes
/// "video+audio1+audio2/…the usual selector" with yt-dlp's <c>--audio-multistreams</c>, so when those formats cannot
/// be had the download falls back to the usual one track.
/// </summary>
public static partial class MultiAudio
{
    /// <summary>Language codes that name no language.</summary>
    private static readonly HashSet<string> NoLanguage = new(StringComparer.OrdinalIgnoreCase) { "und", "zxx", "mul", "none" };

    /// <summary>Format IDs that can be written in a format selector as they are (yt-dlp cleans IDs to these).</summary>
    [GeneratedRegex(@"^[A-Za-z0-9_.\-]+$")]
    private static partial Regex PlainFormatId();

    /// <summary>"en, de;fr" → ["en", "de", "fr"], lower case, without repeats.</summary>
    public static IReadOnlyList<string> ParseLanguages(string? languages) =>
        (languages ?? string.Empty)
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(language => language.ToLowerInvariant())
            .Distinct()
            .ToList();

    /// <summary>Whether a format's language is the wanted one: "en" takes "en", "en-US" and "en_GB".</summary>
    public static bool IsLanguage(string? language, string wanted)
    {
        if (string.IsNullOrWhiteSpace(language))
            return false;
        var code = language.Trim();
        return code.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
               code.Length > wanted.Length && code.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) &&
               code[wanted.Length] is '-' or '_';
    }

    /// <summary>
    /// The audio formats to merge into the video, in track order: for <see cref="AudioTrackChoice.All"/> the best
    /// format of each language (the original language first), only when there are at least two languages; for
    /// <see cref="AudioTrackChoice.Languages"/> the best format of each chosen language the video has, in the order
    /// given. Empty when there is nothing to change. <paramref name="smallest"/> picks the smallest format of each
    /// language instead (a "worst quality" choice).
    /// </summary>
    public static IReadOnlyList<FormatData> PickTracks(IEnumerable<FormatData>? formats, AudioTrackChoice choice, string? languages, bool smallest = false)
    {
        if (choice == AudioTrackChoice.Best)
            return [];

        var audio = (formats ?? [])
            .Where(format => string.Equals(format.VideoCodec, "none", StringComparison.OrdinalIgnoreCase) &&
                             !string.Equals(format.AudioCodec, "none", StringComparison.OrdinalIgnoreCase) &&
                             !string.IsNullOrWhiteSpace(format.Language) && !NoLanguage.Contains(format.Language.Trim()) &&
                             !string.IsNullOrEmpty(format.FormatId) && PlainFormatId().IsMatch(format.FormatId))
            .ToList();

        FormatData Best(IEnumerable<FormatData> candidates)
        {
            // YouTube's "drc" formats are the same sound with its loudness squeezed: the plain one is preferred
            var ordered = candidates.OrderBy(f => f.FormatId!.Contains("drc", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
            return smallest
                ? ordered.ThenBy(Bitrate).First()
                : ordered.ThenByDescending(Bitrate).First();
        }

        if (choice == AudioTrackChoice.All)
        {
            var byLanguage = audio
                .GroupBy(format => format.Language!.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(group => Best(group))
                .ToList();
            if (byLanguage.Count < 2)
                return [];
            return byLanguage
                .OrderByDescending(IsOriginal)
                .ThenByDescending(f => f.LanguagePreference ?? 0)
                .ThenBy(f => f.Language, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var picked = new List<FormatData>();
        foreach (var wanted in ParseLanguages(languages))
        {
            var matching = audio.Where(f => IsLanguage(f.Language, wanted) && !picked.Contains(f)).ToList();
            if (matching.Count > 0)
                picked.Add(Best(matching));
        }

        return picked;
    }

    private static double Bitrate(FormatData format) => format.AudioBitrate ?? format.Bitrate ?? 0;

    /// <summary>YouTube marks the creator's own track "original".</summary>
    private static bool IsOriginal(FormatData format) =>
        format.FormatNote?.Contains("original", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// The format selector that merges the chosen audio formats with the video of <paramref name="format"/>'s first
    /// choice, falling back to <paramref name="format"/> itself; null when its first choice is a single file
    /// (no "video+audio" to replace the audio of) or no formats are given.
    /// </summary>
    public static string? WithTracks(string? format, IReadOnlyList<string> audioFormatIds)
    {
        if (audioFormatIds.Count == 0)
            return null;

        var selector = string.IsNullOrWhiteSpace(format) ? "bestvideo+bestaudio/best" : format.Trim();
        var firstChoice = SplitOutside(selector, '/')[0];
        var parts = SplitOutside(firstChoice, '+');
        if (parts.Count < 2 || parts[0].Length == 0)
            return null;

        return $"{parts[0]}+{string.Join("+", audioFormatIds)}/{selector}";
    }

    /// <summary>Whether the first choice of a format selector takes its audio at the lowest quality.</summary>
    public static bool WantsSmallestAudio(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
            return false;
        var parts = SplitOutside(SplitOutside(format.Trim(), '/')[0], '+');
        return parts.Count > 1 && parts[1].StartsWith("worst", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Changes the download's options to merge the chosen audio tracks, and returns the formats it merges (empty
    /// when nothing changed: one track is wanted, the video has no other languages, or the selector is a single file).
    /// </summary>
    public static IReadOnlyList<FormatData> Apply(OptionSet options, VideoData? video, DownloadSettings? settings)
    {
        if (settings == null || settings.AudioTracks == AudioTrackChoice.Best || video?.Formats == null)
            return [];

        var tracks = PickTracks(video.Formats, settings.AudioTracks, settings.AudioLanguages, WantsSmallestAudio(options.Format));
        var selector = WithTracks(options.Format, tracks.Select(t => t.FormatId!).ToList());
        if (selector == null)
            return [];

        options.Format = selector;
        options.AudioMultistreams = true;
        return tracks;
    }

    /// <summary>Splits a format selector at a character that is not inside brackets or parentheses.</summary>
    internal static List<string> SplitOutside(string selector, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < selector.Length; i++)
        {
            switch (selector[i])
            {
                case '[' or '(':
                    depth++;
                    break;
                case ']' or ')':
                    depth = Math.Max(0, depth - 1);
                    break;
                default:
                    if (selector[i] == separator && depth == 0)
                    {
                        parts.Add(selector[start..i].Trim());
                        start = i + 1;
                    }

                    break;
            }
        }

        parts.Add(selector[start..].Trim());
        return parts;
    }
}
