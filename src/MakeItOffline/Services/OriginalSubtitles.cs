using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// "All languages" with auto-generated subtitles. YouTube offers its speech recognition machine-translated into more
/// than a hundred languages, and yt-dlp's "all" asks for every one of them: slow, and YouTube soon answers "Too many
/// requests". The languages are named instead: all the creator made, and the auto-generated ones of the spoken language.
/// </summary>
internal static partial class OriginalSubtitles
{
    /// <summary>yt-dlp lists the recognised speech twice: under its language, and with this marker beside the translations.</summary>
    private const string OriginalMarker = "-orig";

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.\-]*$")]
    private static partial Regex PlainCode();

    /// <summary>
    /// Names the languages in <paramref name="options"/> when they ask for all of them with auto-generated ones. Changes
    /// nothing for chosen languages, or when the site did not say which there are. Returns what is asked for, or null.
    /// </summary>
    public static string? Apply(OptionSet options, VideoData? video)
    {
        if (!options.WriteAutoSubs || video?.AutomaticCaptions is not { Count: > 0 } automatic ||
            options.SubLangs is not (SubtitleArgs.AllLanguages or SubtitleArgs.AllLanguagesWithLiveChat))
            return null;

        var originals = automatic.Keys
            .Where(code => code.EndsWith(OriginalMarker, StringComparison.Ordinal))
            .Select(code => code[..^OriginalMarker.Length])
            .ToList();
        // Another site has no translations, so all it has is original
        if (originals.Count == 0 && !IsYouTube(video))
            return null;

        var withLiveChat = options.SubLangs == SubtitleArgs.AllLanguagesWithLiveChat;
        var made = (video.Subtitles?.Keys ?? Enumerable.Empty<string>())
            .Where(code => withLiveChat || code != SubtitleArgs.LiveChatLanguage)
            .ToList();
        var added = originals.Where(code => automatic.ContainsKey(code) && !made.Contains(code)).ToList();
        if (added.Count == 0)
        {
            // Every auto-generated one is a translation, or the creator made that language: "all" is right without them
            options.WriteAutoSubs = false;
            return options.SubLangs;
        }

        var wanted = made.Concat(added).Where(code => PlainCode().IsMatch(code)).Distinct(StringComparer.Ordinal).ToList();
        options.SubLangs = string.Join(",", wanted.Select(Regex.Escape));
        return options.SubLangs;
    }

    private static bool IsYouTube(VideoData video) =>
        string.Equals(video.ExtractorKey, "Youtube", StringComparison.OrdinalIgnoreCase);
}
