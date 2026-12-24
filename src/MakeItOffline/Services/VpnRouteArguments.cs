using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Exceptions;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The options a profile has of its own (its extra arguments) in a download through a VPN route. They come after
/// Jo3ba's on the command line and would win: another proxy is left out, a format keeps to what yt-dlp downloads itself,
/// and what cannot be kept on the route stops the download.
/// </summary>
internal static class VpnRouteArguments
{
    /// <summary>The proxies, each with the shortest start of its name yt-dlp takes for it.</summary>
    private static readonly (string Name, string Shortest)[] Proxies =
        [("--proxy", "--prox"), ("--geo-verification-proxy", "--geo-v"), ("--cn-verification-proxy", "--cn")];

    /// <summary>Opens every format, also those that are not limited to the route.</summary>
    private const string AllFormatsCheck = "--check-all-formats";

    /// <summary>yt-dlp's --preset-alias values that choose a format, and the conversion that is left of each without it.</summary>
    private static readonly Dictionary<string, string> AudioPresets = new(StringComparer.Ordinal)
    {
        ["mp3"] = "ba[acodec^=mp3]/ba/b",
        ["aac"] = "ba[acodec^=aac]/ba[acodec^=mp4a.40.]/ba/b"
    };

    /// <summary>Those that only choose a container, a sorting or waits.</summary>
    private static readonly string[] HarmlessPresets = ["mp4", "mkv", "sleep"];

    /// <summary>What was taken out of a download's options.</summary>
    /// <param name="Notes">For the download's log: what the route does not allow.</param>
    /// <param name="Format">The profile's own format selector, not filtered yet; null when it has none.</param>
    /// <param name="ExtractsAudio">Whether the profile's own options make an audio file (-x).</param>
    internal sealed record Taken(IReadOnlyList<string> Notes, string? Format, bool ExtractsAudio);

    /// <summary>
    /// Takes the proxies and the format out of the profile's own options. Throws a <see cref="DownloadException"/> for one
    /// that would leave the route.
    /// </summary>
    public static Taken Take(OptionSet options, string route)
    {
        var kept = new List<IOption>();
        var leftOut = new List<string>();
        string? format = null;
        var extractsAudio = false;

        foreach (var option in options.CustomOptions ?? [])
        {
            var flag = option.OptionStrings[^1];
            var value = (option as Option<string>)?.Value;
            if (!flag.StartsWith("--", StringComparison.Ordinal))
            {
                TakeShort(option, flag, value);
                continue;
            }

            if (Proxies.FirstOrDefault(p => Means(flag, p.Name, p.Shortest)).Name is { } proxy)
                leftOut.Add($"{proxy} of the profile is left out, the route's proxy is used");
            else if (Means(flag, AllFormatsCheck, "--check-a"))
                leftOut.Add($"{AllFormatsCheck} of the profile is left out, it opens formats that do not use the route");
            else if (flag == "--format")
                format = value ?? string.Empty;
            else if (Means(flag, "--all-formats", "--all-f"))
                format = "all";
            else if (Means(flag, "--preset-alias", "--pres"))
                TakePreset(option, value);
            else if (Means(flag, "--download-sections", "--download-s"))
                throw Refused(route, "--download-sections has FFmpeg download, which does not use the route");
            else
            {
                extractsAudio |= Means(flag, "--extract-audio", "--extract-");
                kept.Add(option);
            }
        }

        options.CustomOptions = [.. kept];
        if (format != null && Problem(format) is { } problem)
            throw Refused(route, $"its format \"{format}\" {problem}");
        return new Taken(leftOut.Distinct(StringComparer.Ordinal)
            .Select(what => $"VPN route {route}: {what}").ToList(), format, extractsAudio);

        // Short options can be joined ("-4x") and carry their value ("-f18")
        void TakeShort(IOption option, string flag, string? value)
        {
            for (var index = 1; index < flag.Length; index++)
            {
                extractsAudio |= flag[index] == 'x';
                if (!ProfileValidator.TakesValue(flag[index]))
                    continue;
                if (flag[index] is not ('f' or 't'))
                    break;

                if (index > 1)
                    kept.Add(Switch(flag[..index]));
                var given = index < flag.Length - 1 ? flag[(index + 1)..] : value;
                if (flag[index] == 'f')
                    format = given ?? string.Empty;
                else
                    TakePreset(new Option<string>(true, "-t") { Value = given! }, given);
                return;
            }

            kept.Add(option);
        }

        void TakePreset(IOption option, string? preset)
        {
            if (preset != null && AudioPresets.TryGetValue(preset, out var selector))
            {
                format = selector;
                extractsAudio = true;
                kept.Add(Switch("-x"));
                kept.Add(new Option<string>(true, "--audio-format") { Value = preset });
            }
            else if (HarmlessPresets.Contains(preset, StringComparer.Ordinal))
            {
                kept.Add(option);
            }
            else
            {
                throw Refused(route, $"what the preset \"{preset}\" does is not known to Jo3ba");
            }
        }
    }

    /// <summary>
    /// The extra arguments of Settings for listing formats come after the route's and would win: another proxy is taken
    /// out, and so are the tests of formats, which open them. Returns their names.
    /// </summary>
    public static IReadOnlyList<string> LeaveOutOfListing(OptionSet options)
    {
        var all = options.CustomOptions ?? [];
        var leaving = all.Where(o => o.OptionStrings.Any(flag => Proxies.Any(p => Means(flag, p.Name, p.Shortest)) ||
            Means(flag, AllFormatsCheck, "--check-a") || Means(flag, "--check-formats", "--check-f"))).ToList();
        if (leaving.Count > 0)
            options.CustomOptions = all.Except(leaving).ToArray();
        return leaving.Select(o => o.OptionStrings[^1]).ToList();
    }

    /// <summary>
    /// yt-dlp's own config file (Settings → Network) could name another proxy or an external downloader. The files Jo3ba
    /// writes for logins stay.
    /// </summary>
    public static bool LeaveOutConfigFile(OptionSet options)
    {
        var all = options.CustomOptions ?? [];
        var kept = all.Where(o => !(o.OptionStrings.Contains("--config-locations", StringComparer.Ordinal) &&
                                    o is Option<string> { Value: { } file } && !LoginConfigFiles.IsOwn(file))).ToArray();
        if (kept.Length == all.Length)
            return false;
        options.CustomOptions = kept;
        return true;
    }

    /// <summary>
    /// The selector with only the formats yt-dlp downloads itself. A filter on a group holds for every alternative and
    /// every merged part in it.
    /// </summary>
    public static string Filtered(string selector, string route) =>
        Problem(selector) is { } problem
            ? throw Refused(route, $"the format \"{selector}\" {problem}")
            : $"({selector}){VpnRoutes.ProxiedProtocols}";

    /// <summary>Why a filter around the selector could be escaped or lost, or null.</summary>
    private static string? Problem(string selector)
    {
        if (string.IsNullOrWhiteSpace(selector) || selector.Trim() == "-")
            return "is not a format selector";

        const string unreadable = "cannot be limited to the route";
        var groups = 0;
        for (var index = 0; index < selector.Length; index++)
        {
            switch (selector[index])
            {
                case '(':
                    groups++;
                    break;
                case ')' when --groups < 0:
                    return "closes a parenthesis it did not open";
                case '[':
                    index = FilterEnd(selector, index + 1);
                    if (index < 0)
                        return unreadable;
                    break;
                // Not part of a selector: yt-dlp's tokenizer would read them, and what follows, in another way
                case ']' or '#' or '\\' or '"' or '\'' or '`' or '{' or '}':
                case var c when char.IsControl(c):
                    return unreadable;
            }
        }

        return groups == 0 ? null : "has a parenthesis that is not closed";
    }

    /// <summary>Where the filter in brackets ends; -1 when that is not certain. Its quoted text may hold brackets.</summary>
    private static int FilterEnd(string selector, int index)
    {
        for (; index < selector.Length; index++)
        {
            var c = selector[index];
            if (c == ']')
                return index;
            if (c is '[' or '#' or '\\' or '`' or '{' or '}' || char.IsControl(c))
                return -1;
            if (c is not ('"' or '\''))
                continue;

            var close = selector.IndexOf(c, index + 1);
            // Three quotes, a letter before the quote (an f-string) or a backslash before the closing one make the text
            // end somewhere else
            if (close < 0 || char.IsLetterOrDigit(selector[index - 1]) || (close + 1 < selector.Length && selector[close + 1] == c) || selector[close - 1] == '\\' ||
                selector[(index + 1)..close].Any(char.IsControl))
                return -1;
            index = close;
        }

        return -1;
    }

    /// <summary>yt-dlp takes the start of a long option's name, as long as no other option starts with it.</summary>
    internal static bool Means(string flag, string name, string shortest) =>
        flag.Length >= shortest.Length && name.StartsWith(flag, StringComparison.Ordinal);

    /// <summary>Whether a short option, or several joined ones ("-xk"), has this switch.</summary>
    internal static bool HasShort(string flag, char wanted)
    {
        if (flag.StartsWith("--", StringComparison.Ordinal))
            return false;
        foreach (var letter in flag.Skip(1))
        {
            if (letter == wanted)
                return true;
            // What follows is its value
            if (ProfileValidator.TakesValue(letter))
                return false;
        }

        return false;
    }

    private static Option<bool> Switch(string flag) => new(true, flag) { Value = true };

    private static DownloadException Refused(string route, string why)
    {
        var message = $"Not downloaded: the options of its profile would leave the VPN route {route} ({why}). Change the profile, or download without a VPN route.";
        return new DownloadException(message, message, string.Empty, DownloadErrorType.OptionLeavesRoute, isRetryable: false);
    }
}
