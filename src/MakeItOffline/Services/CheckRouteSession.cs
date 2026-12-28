using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The VPN connections one check goes through, one at a time. A connection is a slot, not a server: after it is left,
/// starting it again picks a new server. Untried connections come first, then two more attempts on Proton slots.
/// Manual gateways never rotate, a pinned connection stays pinned, and a check never falls back to Direct.
/// </summary>
internal sealed class CheckRouteSession : IDisposable
{
    private readonly IVpnGatewayManager? _manager;
    private readonly AppSettings _settings;
    private readonly string _url;
    private readonly ILoggerService _logger;
    private readonly List<string> _all;
    private readonly List<string> _rotating;
    private readonly List<string> _candidates;
    private RouteLease? _lease;
    private readonly List<string> _failed = [];
    private int _tries;

    public CheckRouteSession(IVpnGatewayManager? manager, AppSettings settings, IEnumerable<string> routes, string url, ILoggerService logger)
    {
        _manager = manager;
        _settings = settings;
        _url = url;
        _logger = logger;
        _all = routes.ToList();
        _candidates = [.. _all];
        _rotating = manager == null ? [] : _all.Where(name => Managed(name) is { IsProtonPool: true }).ToList();
        MaxTries = _all.Count + (_rotating.Count > 0 ? 2 : 0);
    }

    /// <summary>How many connections in a row may fail before the check gives up.</summary>
    public int MaxTries { get; }

    /// <summary>The connection in use, or the last one when none is left.</summary>
    public string? Route { get; private set; }

    /// <summary>Why the last connection could not be used, as an error line of yt-dlp's kind.</summary>
    public string? Problem { get; private set; }

    /// <summary>Why the check has to stop, once no connection is left; null while there is one to use.</summary>
    public string? GaveUp { get; private set; }

    /// <summary>Gives back the connection in use and takes the next one that works, or null when none is left.</summary>
    public async Task<string?> NextAsync(CancellationToken cancellationToken)
    {
        while (_tries < MaxTries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _tries++;
            // Before waiting for another one: two checks must not wait for each other's connection
            Release();
            if (_candidates.Count == 0)
                _candidates.AddRange(_rotating);
            if (_candidates.Count == 0)
                break;
            _lease = _manager == null ? null : await _manager.LeaseRouteAsync(_candidates.ToArray(), cancellationToken);
            Route = _lease?.Route ?? _candidates[0];
            _candidates.Remove(Route);
            if (_manager == null)
                return Route;

            var started = await _manager.EnsureRouteRunningAsync(Route, cancellationToken);
            var problem = started.Success ? null : started.ErrorMessage ?? string.Empty;
            if (problem != null)
                _logger.LogWarning("Check route unavailable: Route={Route}, URL={Url}, Error={Error}", Route, _url, problem);
            else if ((problem = await _manager.CheckRouteHealthAsync(Route, fresh: false, cancellationToken)) != null)
                _logger.LogWarning("Check route does not answer: Route={Route}, URL={Url}, Error={Error}", Route, _url, problem);
            if (problem == null)
            {
                _failed.Clear();
                return Route;
            }

            _failed.Add(NameWithServer(Route));
            Problem = $"ERROR: VPN route unavailable: '{Route}'. {problem}";
            await LeaveAsync(blocked: false, nameof(YtDlpErrorType.VpnRouteUnavailable), cancellationToken);
        }

        Release();
        GaveUp = Problem;
        if (_failed.Count > 1)
        {
            GaveUp = $"ERROR: VPN route unavailable: {_failed.Count} connections in a row did not work ({string.Join(", ", _failed)}). " +
                $"The last one: {Problem!.Split(". ", 2)[1]} Check this computer's internet connection first. If it works, try again later or allow more countries in the VPN settings.";
        }

        if (GaveUp != null)
            _logger.LogWarning("No VPN connection is left for the check: URL={Url}, Failed={Failed}", _url, string.Join(", ", _failed));
        return null;
    }

    /// <summary>Takes the server off the connection in use; its next start picks another one.</summary>
    public async Task LeaveAsync(bool blocked, string reason, CancellationToken cancellationToken)
    {
        // A connection given back may already be another job's
        if (_manager != null && _lease != null && Route != null)
            await _manager.RotateRouteAsync(Route, blocked, reason, cancellationToken);
    }

    /// <summary>
    /// The relay for a fetch through the connection in use, which changes connections while yt-dlp runs. Null for a
    /// manual gateway: Jo3ba does not run it, and yt-dlp uses it as it is.
    /// </summary>
    public RouteRelay? StartRelay(Action<string> note, CancellationToken cancellationToken)
    {
        if (_manager == null || Route == null || Managed(Route) == null || Gateway(Route) is not { } gateway)
            return null;
        return new RouteRelay(gateway, async (answered, token) =>
        {
            var failed = Route;
            var failedName = NameWithServer(failed);
            var rotates = _rotating.Contains(failed);
            // It worked until now, so the limit on tries starts again: a long list may need many servers
            if (answered)
            {
                _tries = 0;
                _candidates.Clear();
                _candidates.AddRange(_all.Where(name => name != failed));
            }

            // A Proton slot takes another server at once, while the other slots can be busy for hours. A connection
            // with one server gets another chance only when it worked before.
            _candidates.Remove(failed);
            if (rotates && answered)
                _candidates.Insert(0, failed);
            else if (rotates || answered)
                _candidates.Add(failed);

            await LeaveAsync(blocked: false, nameof(YtDlpErrorType.VpnRouteUnavailable), token);
            var next = await NextAsync(token);
            note(next == null
                ? Loc.F("CheckRoute.NoneLeft", failedName)
                : next == failed && !rotates
                    ? Loc.F("CheckRoute.SameServer", failedName)
                    : Loc.F("CheckRoute.OtherConnection", failedName, NameWithServer(next)));
            return next == null ? null : Gateway(next);
        }, _logger, cancellationToken);
    }

    /// <summary>"Proton 5 (GL#4)": the connection keeps its name when it takes another server.</summary>
    private string NameWithServer(string route) =>
        Managed(route)?.CurrentServer is { Length: > 0 } server ? $"{route} ({server})" : route;

    private Uri? Gateway(string route) => VpnRoutes.ProxyAddress(_settings.VpnGateways, route);

    private ManagedVpnRoute? Managed(string name) =>
        _settings.ManagedVpnRoutes.FirstOrDefault(route => route.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private void Release()
    {
        _lease?.Dispose();
        _lease = null;
    }

    public void Dispose() => Release();
}
