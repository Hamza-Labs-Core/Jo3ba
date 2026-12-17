using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Services;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Helpers;

/// <summary>
/// The arguments an <see cref="OptionSet"/> gives yt-dlp, read the way yt-dlp reads them: quotes removed, and an
/// option found by any of its spellings (YoutubeDLSharp writes <c>-R</c> for <c>--retries</c> and <c>-4</c> for
/// <c>--force-ipv4</c>; a profile's extra arguments keep the spelling the user typed).
/// </summary>
internal static class YtDlpArgs
{
    public static IReadOnlyList<string> Tokens(OptionSet options) => ProfileValidator.Tokenize(options.ToString());

    /// <summary>The value after each appearance of the option, in order. "--opt=value" counts too.</summary>
    public static IReadOnlyList<string> Values(OptionSet options, params string[] spellings)
    {
        var tokens = Tokens(options);
        var values = new List<string>();
        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            var equals = token.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0 && spellings.Contains(token[..equals], StringComparer.Ordinal))
                values.Add(token[(equals + 1)..]);
            else if (spellings.Contains(token, StringComparer.Ordinal) && index + 1 < tokens.Count)
                values.Add(tokens[index + 1]);
        }

        return values;
    }

    /// <summary>How often a switch (an option without a value) appears, by any of its spellings.</summary>
    public static int Count(OptionSet options, params string[] spellings) =>
        Tokens(options).Count(token => spellings.Contains(token, StringComparer.Ordinal));

    public static readonly string[] SocketTimeout = ["--socket-timeout"];
    public static readonly string[] Retries = ["-R", "--retries"];
    public static readonly string[] ExtractorRetries = ["--extractor-retries"];
    public static readonly string[] SourceAddress = ["--source-address"];
    public static readonly string[] ForceIpv4 = ["-4", "--force-ipv4"];
    public static readonly string[] ForceIpv6 = ["-6", "--force-ipv6"];
}
