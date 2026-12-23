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
        text = HeaderPattern().Replace(DownloadService.HideSecrets(text), $"${{name}}{LoginConfigFiles.Mask}");
        return PathTokenPattern().Replace(TokenPattern().Replace(text, $"${{name}}{LoginConfigFiles.Mask}"), $"${{name}}{LoginConfigFiles.Mask}");
    }

    [GeneratedRegex(@"^\[download\]\s+(?:[\d.]+%\s+of\s.*\sat\s|[\d.]+\s*[KMGT]?i?B\s+at\s)")]
    private static partial Regex ProgressPattern();

    // As a header line, in a printed request (ends at the \r\n written out) or as a JSON value (ends at its quote)
    [GeneratedRegex("""(?<name>(?:\b|(?<=\\n))(?:(?:set-)?cookies?|(?:proxy-)?authorization|x-[\w-]*(?:token|key|auth)[\w-]*)["']?\s*:\s*["']?)(?!\s)(?:\\["'\\]|[^"'\\\r\n])+""", RegexOptions.IgnoreCase)]
    private static partial Regex HeaderPattern();

    [GeneratedRegex("""(?<name>\b(?:sig|lsig|signature|[\w-]*token|pot|visitor_data|data_sync_id|auth|authorization|hdnea|hdnts|hdntl|policy|key-pair-id|x-amz-(?:credential|signature)|api_?key|key|jwt|password|passwd|pwd|session_?id)=)[^&;,\s"'\\]+""", RegexOptions.IgnoreCase)]
    private static partial Regex TokenPattern();

    [GeneratedRegex("""(?<name>/(?:sig|lsig|signature|pot)/)[^/\s"'\\]+""", RegexOptions.IgnoreCase)]
    private static partial Regex PathTokenPattern();
}
