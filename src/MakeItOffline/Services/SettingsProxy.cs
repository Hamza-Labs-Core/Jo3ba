using System;
using System.Collections.Generic;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The proxy of Settings → Network, for everything that reads from a site: downloads, checks of channels and playlists with
/// their feeds and pictures, playlist lists, comments and metadata. A VPN route replaces it (<see cref="VpnRoutes.Apply"/>); the Direct
/// route and App default without a VPN pool use it.
/// </summary>
internal static class SettingsProxy
{
    /// <summary>
    /// The proxy a fetch on <paramref name="route"/> uses: the one of Settings, or the next free one of the proxy list.
    /// None on a VPN route. Call it before <see cref="VpnRoutes.Apply"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The list is on but has no usable proxy, or all are resting.</exception>
    public static void ApplyToFetch(OptionSet options, AppSettings settings, ProxyRotator rotator, string? route, ILoggerService logger)
    {
        if (AddressForFetch(settings, rotator, route, logger) is { } address)
            options.Proxy = address;
    }

    /// <summary>
    /// The address <see cref="ApplyToFetch"/> uses, for the app's own web requests too; null for none: on a VPN route, or when
    /// the proxy is off or not valid.
    /// </summary>
    /// <exception cref="InvalidOperationException">The list is on but has no usable proxy, or all are resting.</exception>
    public static string? AddressForFetch(AppSettings settings, ProxyRotator rotator, string? route, ILoggerService logger)
    {
        if (!string.IsNullOrWhiteSpace(route) && !VpnRoutes.IsDirect(route))
            return null;

        if (List(settings) is not { } proxies)
            return Single(settings, logger);

        var proxy = rotator.Next(proxies)
            ?? throw new InvalidOperationException(proxies.Count == 0
                ? Loc.Saved("Download.ProxyListNoUsableProxy")
                : Loc.Saved("Download.EveryProxyRestingNoCount"));
        logger.LogInformation("Fetching through a proxy from the list: Proxy={Proxy}", ProxyList.Redact(proxy));
        return proxy;
    }

    /// <summary>
    /// A proxy's address for .NET's web client, with its login. .NET knows socks5, which already resolves names at the
    /// proxy, not yt-dlp's socks5h.
    /// </summary>
    public static Uri? WebAddress(string? address)
    {
        if (address == null)
            return null;
        var uri = new Uri(address);
        return uri.Scheme.Equals("socks5h", StringComparison.OrdinalIgnoreCase) ? new UriBuilder(uri) { Scheme = "socks5" }.Uri : uri;
    }

    /// <summary>The one proxy of Settings; nothing in list mode or when it is off or not valid.</summary>
    public static void ApplySingle(OptionSet options, AppSettings settings, ILoggerService logger)
    {
        if (Single(settings, logger) is { } address)
            options.Proxy = address;
    }

    private static string? Single(AppSettings settings, ILoggerService logger)
    {
        if (settings.Proxy is not { UsesSingleProxy: true } proxy)
            return null;

        var validation = proxy.Validate();
        if (!validation.IsValid)
        {
            logger.LogWarning("Proxy settings are invalid and will not be applied: {Errors}", string.Join(", ", validation.Errors));
            return null;
        }

        if (proxy.GetProxyUrl() is not { } address)
            return null;
        logger.LogDebug("Applying proxy settings: {ProxyDescription}", proxy.GetDescription());
        return address;
    }

    /// <summary>
    /// The proxies of the proxy list when it is used, else null. Empty when the list is on but has no usable proxy:
    /// nothing may then go out without a proxy.
    /// </summary>
    public static IReadOnlyList<string>? List(AppSettings settings) =>
        settings.Proxy is { RotatesList: true } proxy ? ProxyList.Parse(proxy.ProxyList) : null;
}
