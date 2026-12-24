using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Downloads through an ordinary proxy that FFmpeg cannot use. FFmpeg takes only an address that starts with "http://"; any
/// other (socks4, socks5, https) it ignores without a word and connects directly. yt-dlp has it fetch parts, livestreams and
/// some HLS formats, so with such a proxy it may read only files.
/// </summary>
internal static class FFmpegProxy
{
    private const string NativeHls = "m3u8:native";

    /// <summary>yt-dlp's program for RTMP knows no proxy at all; FFmpeg, which is stopped, takes its place.</summary>
    internal const string RtmpByFFmpeg = "rtmp:ffmpeg";

    /// <summary>The proxy yt-dlp uses for these options: the last one, a profile's own argument before the one of Settings.</summary>
    public static string? Of(OptionSet options) =>
        (options.CustomOptions ?? []).OfType<Option<string>>()
            .LastOrDefault(o => o.Value != null && VpnRouteArguments.Means(o.OptionStrings[^1], "--proxy", "--prox"))?.Value ?? options.Proxy;

    /// <summary>The proxy of these options when FFmpeg would not use it, or null.</summary>
    public static string? Ignored(OptionSet options) =>
        Of(options)?.Trim() is { Length: > 0 } proxy && proxy.Contains("://", StringComparison.Ordinal) && !proxy.StartsWith("http://", StringComparison.Ordinal)
            ? proxy
            : null;

    /// <summary>
    /// Keeps a download to a proxy FFmpeg ignores: yt-dlp downloads HLS itself, FFmpeg stays off the network, and another
    /// downloader is used only when it takes such a proxy. Changes nothing with any other proxy, or none.
    /// </summary>
    /// <returns>What was left out, for the download's log.</returns>
    public static IReadOnlyList<string> KeepTo(OptionSet options)
    {
        if (Ignored(options) is not { } proxy)
            return [];

        var notes = new List<string>();
        var chosen = (options.CustomOptions ?? []).OfType<Option<string>>().LastOrDefault(o => o.OptionStrings.Contains("--downloader", StringComparer.Ordinal))?.Value;
        if (chosen == null || !Path.GetFileNameWithoutExtension(chosen).Equals("curl", StringComparison.OrdinalIgnoreCase))
        {
            if (chosen != null)
                notes.Add($"Proxy {ProxyList.Redact(proxy)}: the downloader {Path.GetFileNameWithoutExtension(chosen)} is left out, it cannot use this proxy");
            options.DeleteCustomOption("--downloader");
            options.DeleteCustomOption("--downloader-args");
        }

        // Once is enough: VpnRoutes.Apply may have set it already
        options.CustomOptions = (options.CustomOptions ?? []).Where(o => o is not Option<string> { Value: VpnRoutes.FFmpegReadsOnlyFiles }).ToArray();
        options.AddCustomOption("--downloader", NativeHls);
        options.AddCustomOption("--downloader", RtmpByFFmpeg);
        VpnRoutes.KeepFFmpegOffTheNetwork(options);
        return notes;
    }

    /// <summary>
    /// Whether a run through such a proxy failed because FFmpeg was kept off the network. FFmpeg's own line about it is not
    /// among the errors; yt-dlp says this only of a download, not of merging or converting.
    /// </summary>
    public static bool WasStopped(IEnumerable<string>? errorOutput) =>
        (errorOutput ?? []).Any(line => line.Contains("ERROR: ffmpeg exited with code", StringComparison.Ordinal));

    /// <summary>Why such a run failed and what to do.</summary>
    public static string Explain(string proxy, bool live) =>
        (live
            ? $"Not downloaded: only FFmpeg can download this livestream, and it cannot use the proxy {ProxyList.Redact(proxy)}."
            : $"Not downloaded: only FFmpeg can download this format, and it cannot use the proxy {ProxyList.Redact(proxy)}.") +
        " It would connect without the proxy. " +
        (live
            ? "Choose Streamlink as the downloader, which can use it, use an http:// proxy, or download without a proxy. A YouTube livestream can also be recorded from its start."
            : "Choose another format, use an http:// proxy, or download without a proxy.");
}
