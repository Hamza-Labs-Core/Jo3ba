using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Reads what a failed yt-dlp run printed: the fatal <c>ERROR:</c> lines apart from the warnings that came
/// before them, whether the failure was the proxy (a VPN route) rather than the site, and a plain-words
/// summary of it. yt-dlp prints warnings for requests it retried and recovered from, so a warning is never
/// the reason a download failed.
/// </summary>
public static partial class YtDlpDiagnostics
{
    /// <summary>Library badges describe the source itself. Keep connection and individual video
    /// failures in the check details. For multiple addresses require all failures to agree.</summary>
    public static bool IsMissingSource(string? lastCheckError)
    {
        if (string.IsNullOrWhiteSpace(lastCheckError))
            return false;

        var errors = NonWarnings([lastCheckError]);
        return errors.Count > 0 && errors.All(line =>
        {
            if (IsSideFileError(line) || IsProxyFailure(line))
                return false;
            var text = line.ToLowerInvariant();
            if (text.Contains("channel does not exist") || text.Contains("playlist does not exist") ||
                text.Contains("channel not found") || text.Contains("playlist not found") ||
                text.Contains("channel has been deleted") || text.Contains("playlist has been deleted") ||
                text.Contains("channel was deleted") || text.Contains("channel has been terminated") ||
                text.Contains("channel has been removed") || text.Contains("playlist has been removed"))
                return true;

            // A 404 on an individual video, thumbnail or fragment says nothing about its parent.
            return text.Contains("[youtube:tab]") &&
                (text.Contains("http error 404") || text.Contains("http error 410") ||
                 text.Contains("requested entity was not found"));
        });
    }

    /// <summary>
    /// The lines without colour codes and surrounding spaces, empty lines dropped. yt-dlp starts the text of a download
    /// that gave up with a carriage return ("ERROR: \r[download] Got error: ..."), which splits it into a bare
    /// <c>ERROR:</c> and its reason: the two are put together again.
    /// </summary>
    public static IReadOnlyList<string> Clean(IEnumerable<string>? lines)
    {
        var cleaned = new List<string>();
        foreach (var line in (lines ?? [])
                     .SelectMany(line => (line ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                     .Select(line => AnsiPattern().Replace(line, string.Empty).Trim())
                     .Where(line => line.Length > 0))
        {
            if (cleaned.Count > 0 && cleaned[^1] == "ERROR:" && line.StartsWith("[download] Got error:", StringComparison.Ordinal))
                cleaned[^1] = $"ERROR: {line}";
            else
                cleaned.Add(line);
        }

        return cleaned;
    }

    /// <summary>The lines yt-dlp marked <c>ERROR:</c>, in order.</summary>
    public static IReadOnlyList<string> FatalErrors(IEnumerable<string>? lines) =>
        Clean(lines).Where(IsError).ToList();

    /// <summary>
    /// Everything that is not a fatal error: <c>WARNING:</c> lines, retried requests and JS challenge notes.
    /// </summary>
    public static IReadOnlyList<string> Warnings(IEnumerable<string>? lines) =>
        Clean(lines).Where(line => !IsError(line)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// What was printed without the <c>WARNING:</c> lines: what decides when no line is marked <c>ERROR:</c>.
    /// A warning is about something yt-dlp retried or worked around, never the reason a run failed.
    /// </summary>
    public static IReadOnlyList<string> NonWarnings(IEnumerable<string>? lines) =>
        Clean(lines).Where(line => !line.StartsWith("WARNING", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// The error that ended the run: the last <c>ERROR:</c> line that is not about a companion file
    /// (subtitles, thumbnail, description), else the last <c>ERROR:</c> line, else null.
    /// </summary>
    public static string? FatalLine(IEnumerable<string>? lines)
    {
        var errors = FatalErrors(lines);
        return errors.LastOrDefault(line => !IsSideFileError(line)) ?? errors.LastOrDefault();
    }

    /// <summary>Whether every <c>ERROR:</c> line is about a companion file, so the video itself was not the problem.</summary>
    public static bool OnlySideFileErrors(IEnumerable<string>? lines)
    {
        var errors = FatalErrors(lines);
        return errors.Count > 0 && errors.All(IsSideFileError);
    }

    /// <summary>A failure to fetch or write subtitles, a thumbnail, a description, comments or the info file.</summary>
    public static bool IsSideFileError(string line) => SideFilePattern().IsMatch(line);

    /// <summary>
    /// Whether the text describes the proxy failing rather than the site: a SOCKS error ("Socks5Error", "General
    /// SOCKS server failure"), a proxy error, or a connection through SOCKS that failed in transport (timed out,
    /// refused, reset, unreachable). A SOCKS connection pool named in an error that is not a transport failure
    /// (an HTTP 404 it relayed, say) is the site's answer, not the route failing.
    /// </summary>
    public static bool IsProxyFailure(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        var lower = text.ToLowerInvariant();
        if (lower.Contains("socks5error") || lower.Contains("socks4error") || lower.Contains("sockserror") ||
            lower.Contains("general socks server failure") || lower.Contains("[errno 4] host unreachable") ||
            lower.Contains("proxyerror") || lower.Contains("cannot connect to proxy") ||
            lower.Contains("unable to connect to proxy") || lower.Contains("tunnel connection failed"))
        {
            return true;
        }

        return lower.Contains("socks") && TransportFailures.Any(lower.Contains);
    }

    private static readonly string[] TransportFailures =
    [
        "timed out", "timeout", "unreachable", "connection refused", "connection reset", "connection aborted",
        "remote end closed connection", "newconnectionerror", "eof occurred"
    ];

    /// <summary>
    /// Whether the run failed because of the proxy: the fatal line is a proxy failure, or (with no fatal line)
    /// what was printed is.
    /// </summary>
    public static bool IsProxyRunFailure(IEnumerable<string>? lines)
    {
        var fatal = FatalLine(lines);
        return fatal != null ? IsProxyFailure(fatal) : NonWarnings(lines).Any(IsProxyFailure);
    }

    /// <summary>How many retries yt-dlp made before giving up ("Giving up after 10 retries"), or null.</summary>
    public static int? GaveUpAfter(string? line)
    {
        var match = GaveUpPattern().Match(line ?? string.Empty);
        return match.Success && int.TryParse(match.Groups["count"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            ? count
            : null;
    }

    /// <summary>
    /// One sentence for a proxy failure, e.g. "Connection through VPN route Proton 1 timed out while downloading
    /// the video (gave up after 10 retries). 229 MB kept for resume."
    /// </summary>
    public static string DescribeProxyFailure(string? fatalLine, string? route, long keptBytes = 0)
    {
        var line = fatalLine ?? string.Empty;
        var lower = line.ToLowerInvariant();
        var through = string.IsNullOrWhiteSpace(route) || VpnRoutes.IsDirect(route)
            ? "Connection through the proxy"
            : $"Connection through VPN route {route}";
        var what = lower.Contains("timed out") || lower.Contains("timeout") ? "timed out"
            : lower.Contains("host unreachable") || lower.Contains("network unreachable") ? "could not reach the site (host unreachable)"
            : lower.Contains("connection refused") ? "was refused"
            : lower.Contains("general socks server failure") ? "failed (the VPN server reported a failure)"
            : "failed";
        var stage = lower.Contains("[download]") ? " while downloading the video"
            : lower.Contains("[jsc]") || lower.Contains("challenge") ? " while solving YouTube's JS challenge"
            : lower.Contains("webpage") || lower.Contains("player") || lower.Contains("[youtube]") ? " while loading the video page"
            : string.Empty;
        var retries = GaveUpAfter(line) is { } count ? $" (gave up after {count} retries)" : string.Empty;
        var kept = keptBytes > 0 ? $" {FormatBytes(keptBytes)} kept for resume." : string.Empty;
        return $"{through} {what}{stage}{retries}.{kept}";
    }

    /// <summary>
    /// A short note for each warning worth showing beside a completed download, e.g.
    /// "subtitles for 'en' couldn't be downloaded (HTTP 429)". Retried requests are left out.
    /// </summary>
    public static IReadOnlyList<string> DescribeSideFileProblems(IEnumerable<string>? lines)
    {
        var notes = new List<string>();
        foreach (var line in Clean(lines).Where(IsSideFileError))
        {
            var subtitles = SubtitleLanguagePattern().Match(line);
            var http = HttpErrorPattern().Match(line);
            var reason = http.Success ? $" (HTTP {http.Groups["code"].Value})" : string.Empty;
            var lower = line.ToLowerInvariant();
            var note = subtitles.Success ? $"subtitles for '{subtitles.Groups["lang"].Value}' couldn't be downloaded{reason}"
                : lower.Contains("thumbnail") ? $"the thumbnail couldn't be downloaded{reason}"
                : lower.Contains("description") ? $"the description couldn't be saved{reason}"
                : lower.Contains("comment") ? $"the comments couldn't be downloaded{reason}"
                : $"a companion file couldn't be saved{reason}";
            if (!notes.Contains(note))
                notes.Add(note);
        }

        return notes;
    }

    internal static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit >= 2 && value >= 100
            ? string.Create(CultureInfo.InvariantCulture, $"{value:0} {units[unit]}")
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }

    private static bool IsError(string line) => line.StartsWith("ERROR", StringComparison.Ordinal);

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiPattern();

    [GeneratedRegex(@"Giving up after (?<count>\d+) retries", RegexOptions.IgnoreCase)]
    private static partial Regex GaveUpPattern();

    [GeneratedRegex(@"(unable to (download|write|save|embed)|could not (download|write|save)|cannot (download|write)|failed to (download|write))[^:]*\b(subtitles?|thumbnails?|description|comments?|annotations|info ?json|video metadata|playlist metadata)\b|\b(subtitles?|thumbnails?)\b[^:]*\b(could not|couldn't|cannot|unable to) be (downloaded|written|saved)", RegexOptions.IgnoreCase)]
    private static partial Regex SideFilePattern();

    [GeneratedRegex(@"subtitles for '(?<lang>[^']+)'", RegexOptions.IgnoreCase)]
    private static partial Regex SubtitleLanguagePattern();

    [GeneratedRegex(@"HTTP Error (?<code>\d{3})", RegexOptions.IgnoreCase)]
    private static partial Regex HttpErrorPattern();
}
