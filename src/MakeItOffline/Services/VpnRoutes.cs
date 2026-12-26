using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

internal sealed record VpnRouteEndpoint(string Name, string Endpoint);

internal static class VpnRoutes
{
    // Values, compared and saved; DescribeChoice is what is shown
    public const string Default = "App default";
    public const string Direct = "Direct";

    public static List<FormChoice<string>> Choices(string? configuration) =>
        [.. new[] { Default, Direct }.Concat(Read(configuration).Select(route => route.Name).Distinct(StringComparer.OrdinalIgnoreCase))
            .Select(route => new FormChoice<string>(route, DescribeChoice(route)))];

    /// <summary>A route as the window names it: "App default" and "Direct" in the interface language, a server by its name.</summary>
    public static string DescribeChoice(string? route) => route switch
    {
        null or "" or Default => Loc.T("VpnRoutes.Default"),
        Direct => Loc.T("ChannelPlaylist.Direct"),
        _ => route
    };

    /// <summary>The imported servers, as lines of the gateway list ("name=address").</summary>
    public static string ManagedGateways(Models.AppSettings settings) => ManagedGateways(settings.ManagedVpnRoutes);

    public static string ManagedGateways(IEnumerable<ManagedVpnRoute> routes) =>
        string.Join('\n', routes.Select(route => $"{route.Name}={route.Endpoint}"));

    public static string? Selection(string? choice) => choice == Default ? null : choice;

    public static bool IsDirect(string? route) => route?.Equals(Direct, StringComparison.OrdinalIgnoreCase) == true;

    public static bool UsesVpn(string? route, string? configuration) =>
        !IsDirect(route) && (!string.IsNullOrWhiteSpace(route) || Automatic(configuration, Guid.Empty).Count > 0);

    public static IReadOnlyList<VpnRouteEndpoint> Automatic(string? configuration, Guid queueId)
    {
        var routes = Read(configuration)
            .Where(route => IsValidEndpoint(route.Endpoint))
            .DistinctBy(route => route.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (routes.Count < 2)
            return routes;

        var start = (int)((uint)queueId.GetHashCode() % routes.Count);
        return [.. routes.Skip(start), .. routes.Take(start)];
    }

    public static string? Endpoint(string? configuration, string? name) =>
        Read(configuration).FirstOrDefault(route => route.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Endpoint;

    /// <summary>
    /// The proxy address of a route for the app's own web requests, or null when the route is not one valid local
    /// gateway. .NET knows socks5 (which already resolves names at the proxy), not yt-dlp's socks5h.
    /// </summary>
    public static Uri? ProxyAddress(string? configuration, string? name)
    {
        var matches = Read(configuration).Where(route => route.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1 && IsValidEndpoint(matches[0].Endpoint)
            ? new UriBuilder(matches[0].Endpoint) { Scheme = "socks5" }.Uri
            : null;
    }

    public static string DescribeError(string? route, string error)
    {
        if (!string.IsNullOrWhiteSpace(route) && !IsDirect(route) &&
            (error.Contains("SOCKS", StringComparison.OrdinalIgnoreCase) ||
             error.Contains("ProxyError", StringComparison.OrdinalIgnoreCase) ||
             error.Contains("cannot connect to proxy", StringComparison.OrdinalIgnoreCase)))
        {
            return $"VPN route unavailable: '{route}'. {error}";
        }

        return error;
    }

    /// <returns>What was left out because of the route, for the download's log.</returns>
    public static IReadOnlyList<string> Apply(OptionSet options, string? configuration, string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || IsDirect(name))
        {
            if (IsDirect(name))
                options.IgnoreConfig = true;
            if (FFmpegProxy.Ignored(options) != null)
                KeepFFmpegOffTheNetwork(options);
            return [];
        }

        var matches = Read(configuration).Where(route => route.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count != 1 || !IsValidEndpoint(matches[0].Endpoint))
        {
            throw new InvalidOperationException(
                $"VPN route unavailable: '{name}' needs one SOCKS5 gateway bound to 127.0.0.1 or ::1.");
        }

        options.Proxy = matches[0].Endpoint;
        // A user or system yt-dlp config could specify a different proxy or an external downloader.
        options.IgnoreConfig = true;
        ApplyFailFast(options);
        KeepFFmpegOffTheNetwork(options);
        // Settings → Network's source address or IP version could not reach the gateway on this computer
        NetworkArguments.ClearForLocalGateway(options);
        return VpnRouteArguments.LeaveOutConfigFile(options)
            ? [$"VPN route {name}: yt-dlp's own config file (Settings) is left out, it could name another proxy"]
            : [];
    }

    /// <summary>
    /// FFmpeg cannot use a SOCKS proxy. yt-dlp hands it some formats and tests by itself, so FFmpeg may read only files
    /// there: anything on the network fails instead of leaving the route. Merging and converting are not touched.
    /// </summary>
    internal const string FFmpegReadsOnlyFiles = "ffmpeg_i:-protocol_whitelist file,pipe,crypto,data";

    internal static void KeepFFmpegOffTheNetwork(OptionSet options) => options.AddCustomOption("--downloader-args", FFmpegReadsOnlyFiles);

    /// <summary>Seconds a proxied socket may stay silent before yt-dlp gives up on it (yt-dlp's default is 20).</summary>
    public const int ProxiedSocketTimeoutSeconds = 15;

    /// <summary>HTTP retries through a proxy (yt-dlp's default is 10).</summary>
    public const int ProxiedRetries = 3;

    /// <summary>Retries of one fragment through a proxy (yt-dlp's default is 10).</summary>
    public const int ProxiedFragmentRetries = 3;

    /// <summary>Retries of the page, player and JS challenge requests through a proxy (yt-dlp's default is 3).</summary>
    public const int ProxiedExtractorRetries = 1;

    /// <summary>
    /// A dead VPN route made yt-dlp wait 20 s per read and retry 10 times per stream and 3 times per page request,
    /// so one attempt took 20 to 30 minutes to fail. Through a route, fail within a minute or two instead: the
    /// download then moves to another route and resumes from the part files.
    /// </summary>
    public static void ApplyFailFast(OptionSet options)
    {
        options.SocketTimeout = ProxiedSocketTimeoutSeconds;
        options.Retries = ProxiedRetries;
        options.FragmentRetries = ProxiedFragmentRetries;
        options.ExtractorRetries = ProxiedExtractorRetries;
    }

    /// <summary>
    /// Reads a list through a <see cref="RouteRelay"/>: it leaves a dead route by itself, within its own time limits, so
    /// yt-dlp waits for that and asks for the page again. Giving up would lose every page read so far.
    /// </summary>
    internal static void ApplyRelay(OptionSet options, string endpoint)
    {
        options.Proxy = endpoint;
        options.SocketTimeout = RelayedSocketTimeoutSeconds;
        options.ExtractorRetries = RelayedExtractorRetries;
    }

    /// <summary>Longer than the relay needs to leave a route and start a few others.</summary>
    internal const int RelayedSocketTimeoutSeconds = 90;

    internal const int RelayedExtractorRetries = 10;

    /// <returns>What was left out because of the route, or of a proxy FFmpeg cannot use, for the download's log.</returns>
    /// <exception cref="Exceptions.DownloadException">An option of the profile would leave the route.</exception>
    public static IReadOnlyList<string> ApplyToDownload(OptionSet options, string? configuration, string? name)
    {
        var notes = Apply(options, configuration, name);
        if (string.IsNullOrWhiteSpace(name) || IsDirect(name))
            return FFmpegProxy.KeepTo(options);

        // The profile's own options come later on the command line and would be used instead of the route's
        var own = VpnRouteArguments.Take(options, name);

        // Select protocols handled by yt-dlp itself. External media downloaders
        // can ignore a SOCKS proxy even when yt-dlp used it to fetch metadata.
        options.Downloader = "native";
        // The one chosen in Settings or the profile comes later on the command line and would be used instead
        options.DeleteCustomOption("--downloader");
        options.DeleteCustomOption("--downloader-args");
        KeepFFmpegOffTheNetwork(options);
        options.AddCustomOption("--match-filter", "!is_live");
        var defaultFormat = options.ExtractAudio == true || own.ExtractsAudio ? DownloadService.FormatForAudio(options) : DownloadService.BestFormat;
        options.Format = VpnRouteArguments.Filtered(own.Format ?? (string.IsNullOrWhiteSpace(options.Format) ? defaultFormat : options.Format), name);
        return [.. notes, .. own.Notes];
    }

    /// <summary>Only formats yt-dlp downloads itself, which keeps to the proxy.</summary>
    internal const string ProxiedProtocols = "[protocol~='^(https?|http_dash_segments(_generator)?)$']";

    /// <summary>
    /// What is wrong with one line of the manual gateways, in plain words, or null when downloads can use it.
    /// </summary>
    public static string? DescribeLineProblem(string line)
    {
        var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
        if (pair.Length != 2 || pair[0].Length == 0)
            return "write it as Name=socks5h://127.0.0.1:port.";
        if (pair[0].Equals(Default, StringComparison.OrdinalIgnoreCase) || pair[0].Equals(Direct, StringComparison.OrdinalIgnoreCase))
            return $"\"{pair[0]}\" is a reserved name; choose another.";
        return IsValidEndpoint(pair[1])
            ? null
            : "the address must be socks5h://127.0.0.1:port or socks5h://[::1]:port.";
    }

    private static bool IsValidEndpoint(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) &&
        uri.Scheme == "socks5h" && (uri.Host is "127.0.0.1" or "[::1]") &&
        uri.Port > 0 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 &&
        uri.Fragment.Length == 0 && (uri.AbsolutePath is "" or "/");

    private static IEnumerable<VpnRouteEndpoint> Read(string? configuration)
    {
        foreach (var line in (configuration ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length == 2 && pair[0].Length > 0 &&
                !pair[0].Equals(Default, StringComparison.OrdinalIgnoreCase) &&
                !pair[0].Equals(Direct, StringComparison.OrdinalIgnoreCase))
            {
                yield return new VpnRouteEndpoint(pair[0], pair[1]);
            }
        }
    }
}
