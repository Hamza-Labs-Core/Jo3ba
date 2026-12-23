using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The lines yt-dlp prints: which of them the Terminal tab shows (Settings → Advanced → Terminal), and their secrets
/// hidden, for the terminal and the downloader log.
/// </summary>
internal static partial class YtDlpText
{
    /// <summary>YoutubeDLSharp starts the output of a download with the arguments it ran yt-dlp with.</summary>
    public static bool IsCommand(string line) => line.StartsWith("Arguments: ", StringComparison.Ordinal);

    public static bool IsJson(string line) => line.StartsWith('{');

    public static bool IsProgress(string line) => ProgressPattern().IsMatch(line);

    /// <summary>Whether the Terminal tab shows this line of yt-dlp's output.</summary>
    public static bool ShownInTerminal(string line, AppSettings settings) =>
        IsCommand(line)
            ? settings.TerminalCommands
            : settings.TerminalOutput
              && !(settings.TerminalLeaveOutJson && IsJson(line))
              && !(settings.TerminalLeaveOutProgress && IsProgress(line));

    /// <summary>Writes the errors and warnings of a check to its output, when the Terminal tab shows them.</summary>
    public static void ShowCheckErrors(IReadOnlyCollection<string>? errors, AppSettings settings, Action<string> log)
    {
        if (errors is not { Count: > 0 } || !settings.TerminalCheckErrors)
            return;
        log($"[{DateTime.Now:HH:mm:ss}] yt-dlp stderr:");
        foreach (var line in errors)
            log($"  {Hide(line)}");
    }

    /// <summary>
    /// The text with the values of secret options, logins in addresses, cookies, tokens and the signatures of media
    /// addresses replaced by ***.
    /// </summary>
    public static string Hide(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        text = DownloadService.HideSecrets(text);
        foreach (var pattern in Secrets)
            text = pattern.Replace(text, $"${{name}}{LoginConfigFiles.Mask}");
        return WebAddress().Replace(text, address => PathToken().Replace(address.Value, $"${{name}}{LoginConfigFiles.Mask}"));
    }

    private static readonly Regex[] Secrets = [CookieHeader(), CredentialHeader(), OwnHeader(), PoToken(), NamedToken(), ShortNamedToken(), JsonToken()];

    // "2: " before the lines of several formats downloaded at once
    [GeneratedRegex(@"^(?:\d+: )?\[download\]\s+(?:[\d.]+%\s+of\s.*\sat\s|[\d.]+\s*[KMGT]?i?B\s+at\s)")]
    private static partial Regex ProgressPattern();

    // Every pattern starts with fixed text or has a limit where it could start anywhere: a line can be megabytes long.
    // A header's value ends at its quote, or at the \r\n written out in a printed request.

    // A cookie is always name=value, which "Cookies: the best recipe" is not
    [GeneratedRegex("""(?<name>cookies?\\?["']?\s{0,5}:\s{0,5}\\?["']?)(?=[^\s=;"'\\]{1,256}=)(?:\\["'\\]|[^"'\\\r\n])+""", RegexOptions.IgnoreCase)]
    private static partial Regex CookieHeader();

    // "Authorization: <scheme> ..." anywhere
    [GeneratedRegex("""(?<name>authorization\\?["']?\s{0,5}:\s{0,5}\\?["']?)(?=(?:basic|bearer|digest|oauth|token|negotiate|ntlm|hawk|apikey|googlelogin|aws4-[\w-]{1,30}|sapisid\w{0,10})\s)(?:\\["'\\]|[^"'\\\r\n])+""", RegexOptions.IgnoreCase)]
    private static partial Regex CredentialHeader();

    // Any value where a header stands: at the start of a line, after a written out \n or "header:", as a quoted name, or
    // as a text of its own that is not the value of a field (a title)
    [GeneratedRegex("""(?<name>(?:^\s{0,20}|\\n|header:\s?|(?<!:\s?\\?)["'])(?:(?:proxy-)?authorization|x-[\w-]{0,40}?(?:token|key|auth)(?:-[\w-]{0,20})?)\\?["']?\s{0,5}:\s{0,5}\\?["']?)(?![\s*])(?:\\["'\\]|[^"'\\\r\n])+""", RegexOptions.IgnoreCase)]
    private static partial Regex OwnHeader();

    // Several, each with its client: web.gvs+AAA,mweb.player+BBB
    [GeneratedRegex("""(?<name>po_token=)[^;\s"'\\]+""", RegexOptions.IgnoreCase)]
    private static partial Regex PoToken();

    [GeneratedRegex("""(?<name>(?:token|signature|(?<![\w\\/])l?sig|visitor_data|data_sync_id|hdnea|hdnts|hdntl|key-pair-id|x-amz-credential|api[_-]?key|jwt|password|passwd|secret|session_?id)=)(?!\*\*\*)[^&;,\s"'\\]+""", RegexOptions.IgnoreCase)]
    private static partial Regex NamedToken();

    // Names that are also ordinary words: only as a field of an address or of an argument
    [GeneratedRegex("""(?<name>(?<=[?&;:"']|\\u0026)(?:l?sig|key|policy|pot|auth|authorization|pwd)=)[^&;,\s"'\\]+""", RegexOptions.IgnoreCase)]
    private static partial Regex ShortNamedToken();

    [GeneratedRegex("""(?<name>(?:token|signature|visitor_?data|data_?sync_?id|api[_-]?key|jwt|password|passwd|secret|session_?id)\\?["']\s{0,5}:\s{0,5}\\?["'])(?:\\["'\\]|[^"'\\\r\n])+""", RegexOptions.IgnoreCase)]
    private static partial Regex JsonToken();

    [GeneratedRegex("""https?://[^\s"'\\]+""", RegexOptions.IgnoreCase)]
    private static partial Regex WebAddress();

    [GeneratedRegex("(?<name>/(?:l?sig|signature|pot)/)[^/]+", RegexOptions.IgnoreCase)]
    private static partial Regex PathToken();
}
