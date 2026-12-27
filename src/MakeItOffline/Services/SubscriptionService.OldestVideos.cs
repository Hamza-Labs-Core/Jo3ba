using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

public partial class SubscriptionService
{
    /// <summary>Makes the web client that reads a channel's oldest videos, for a proxy address or a direct one.</summary>
    internal Func<Uri?, HttpMessageHandler> OldestVideosHandler { get; set; } = proxy => SettingsProxyHandler.CreateHandler(proxy);

    /// <summary>
    /// Adds the oldest videos YouTube left out of the lists in <paramref name="result"/>, through the channel's route.
    /// When they cannot be read, the check goes on with an error in the output, so nothing takes the list as complete.
    /// </summary>
    private async Task<RunResult<VideoData>> AddOldestVideosAsync(
        RunResult<VideoData> result, string url, Channel channel, PlaylistRange range, PlaylistOrder order,
        CheckCommandLog? command, CancellationToken cancellationToken)
    {
        if (!result.Success || result.Data == null || ReadsPart(range))
            return result;
        var channelId = SubscriptionUrls.IsChannelId(result.Data.ChannelID) ? result.Data.ChannelID : SubscriptionUrls.ChannelIdOf(url);
        if (channelId == null)
            return result;

        var lists = ChannelTabLists.HasTabs(result.Data)
            ? result.Data.Entries.Where(entry => entry?.Entries != null).Select(entry => (List: entry, Tab: ChannelTabs.TabOf(entry.WebpageUrl)))
            : [(List: result.Data, Tab: ChannelTabs.TabOf(url))];
        var errors = new List<string>();
        foreach (var (list, found) in lists.ToList())
        {
            if (found is not { } tab || list.Entries is not { Length: >= OldestVideos.MinListed } entries)
                continue;
            var older = new List<VideoData>();
            try
            {
                await ReadOldestAsync(channelId, tab, entries.Select(entry => entry.ID).OfType<string>().ToHashSet(StringComparer.Ordinal), older,
                    channel.VpnRoute, command, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
            {
                _logger.LogWarning("The oldest videos of a channel could not all be read: Channel={Channel}, Found={Count}, Error={Error}",
                    channel.Name, older.Count, ex.Message);
                // The warning is kept with the channel; the error keeps the list from counting as complete
                errors.Add("WARNING: " + Loc.Saved("Check.OldestFailed", ex.Message));
                errors.Add("ERROR: " + ex.Message);
            }

            if (older.Count == 0)
                continue;
            command?.Note(Loc.F("Check.OldestFound", entries.Length, older.Count));
            if (order != PlaylistOrder.Reverse)
                older.Reverse();
            list.Entries = order == PlaylistOrder.Reverse ? [.. older, .. entries] : [.. entries, .. older];
        }

        return errors.Count == 0 ? result : new RunResult<VideoData>(true, [.. result.ErrorOutput ?? [], .. errors], result.Data);
    }

    /// <summary>
    /// Whether this is an old video that earlier checks of the channel could not see. It is listed, but not downloaded on
    /// its own: an update must not start thousands of downloads.
    /// </summary>
    private static bool IsLateFind(Channel channel, VideoData entry, bool isNew) =>
        isNew && channel.LastChecked != null && OldestVideos.IsFrom(entry);

    private async Task ReadOldestAsync(string channelId, ChannelSourceKind tab, HashSet<string> known, List<VideoData> found,
        string? vpnRoute, CheckCommandLog? command, CancellationToken cancellationToken)
    {
        var routes = CheckRoutes(vpnRoute, _settings.VpnGateways);
        if (routes[0] == null || VpnRoutes.IsDirect(routes[0]))
        {
            await ReadAsync(SettingsProxy.WebAddress(SettingsProxy.AddressForFetch(_settings, ProxyRotator, routes[0], _logger)));
            return;
        }

        using var session = new CheckRouteSession(_vpnGatewayManager, _settings, routes.OfType<string>(), channelId, _logger);
        if (await session.NextAsync(cancellationToken) is not { } route)
            throw new HttpRequestException(session.Problem ?? "No route available for the check.");
        await using var relay = session.StartRelay(moved => command?.Note(moved), cancellationToken);
        // Never without the VPN the channel asks for
        await ReadAsync((relay != null ? SettingsProxy.WebAddress(relay.Endpoint) : VpnRoutes.ProxyAddress(_settings.VpnGateways, route))
                        ?? throw new HttpRequestException($"The VPN connection '{route}' has no usable address."));

        async Task ReadAsync(Uri? proxy)
        {
            // Longer than the relay takes to find a silent server and move to another one
            using var client = new HttpClient(OldestVideosHandler(proxy)) { Timeout = TimeSpan.FromSeconds(VpnRoutes.ProxiedSocketTimeoutSeconds * 6) };
            await new OldestVideos(client, _logger).ReadAsync(channelId, tab, known, found,
                count => command?.Note(Loc.F("Check.OldestProgress", count)), cancellationToken);
        }
    }
}
