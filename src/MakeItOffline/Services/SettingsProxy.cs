using System;
using System.Collections.Generic;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The proxy of Settings → Network, for every run of yt-dlp that reads from a site: downloads, checks of channels and
/// playlists, playlist lists, comments and metadata. A VPN route replaces it (<see cref="VpnRoutes.Apply"/>); the Direct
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
        if (!string.IsNullOrWhiteSpace(route) && !VpnRoutes.IsDirect(route))
            return;

        if (List(settings) is not { } proxies)
        {
            ApplySingle(options, settings, logger);
            return;
        }

        var proxy = rotator.Next(proxies)
            ?? throw new InvalidOperationException(proxies.Count == 0
                ? Loc.T("Download.ProxyListNoUsableProxy")
                : Loc.T("Download.EveryProxyRestingNoCount"));
        options.Proxy = proxy;
        logger.LogInformation("Fetching through a proxy from the list: Proxy={Proxy}", ProxyList.Redact(proxy));
    }

    /// <summary>The one proxy of Settings; nothing in list mode or when it is off or not valid.</summary>
    public static void ApplySingle(OptionSet options, AppSettings settings, ILoggerService logger)
    {
        if (settings.Proxy is not { UsesSingleProxy: true } proxy)
            return;

        var validation = proxy.Validate();
        if (!validation.IsValid)
        {
            logger.LogWarning("Proxy settings are invalid and will not be applied: {Errors}", string.Join(", ", validation.Errors));
            return;
        }

        if (proxy.GetProxyUrl() is not { } address)
            return;
        options.Proxy = address;
        logger.LogDebug("Applying proxy settings: {ProxyDescription}", proxy.GetDescription());
    }

    /// <summary>
    /// The proxies of the proxy list when it is used, else null. Empty when the list is on but has no usable proxy:
    /// nothing may then go out without a proxy.
    /// </summary>
    public static IReadOnlyList<string>? List(AppSettings settings) =>
        settings.Proxy is { RotatesList: true } proxy ? ProxyList.Parse(proxy.ProxyList) : null;
}
