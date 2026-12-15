using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services.Proton;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Manages imported WireGuard configurations (e.g. from Proton VPN) and local WireProxy SOCKS5 gateways.
/// </summary>
public interface IVpnGatewayManager : IDisposable
{
    /// <summary>
    /// Raised whenever a managed route starts, stops, changes status, or is added/removed.
    /// </summary>
    event EventHandler? RoutesChanged;

    /// <summary>
    /// Returns the path to the wireproxy executable if installed locally or on PATH; otherwise null.
    /// </summary>
    string? FindWireProxyExecutable();

    /// <summary>
    /// Whether wireproxy is currently available to launch managed tunnels.
    /// </summary>
    bool IsWireProxyAvailable { get; }

    /// <summary>
    /// Returns the configured managed VPN routes with live runtime status.
    /// </summary>
    IReadOnlyList<ManagedVpnRoute> GetRoutes();

    /// <summary>
    /// Validates and imports a WireGuard .conf file, assigns a free local SOCKS5 port,
    /// syncs Settings.VpnGateways, and persists settings.
    /// </summary>
    Task<VpnImportResult> ImportWireGuardConfigAsync(string sourceFilePath, string? customName = null);

    Task<VpnBulkImportResult> ImportWireGuardConfigsAsync(
        IEnumerable<string> sourceFilePaths,
        CancellationToken cancellationToken = default);

    Task<VpnBulkImportResult> ImportWireGuardConfigsFromFolderAsync(
        string sourceFolder,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops and removes a managed VPN route and its stored configuration file.
    /// </summary>
    Task<bool> RemoveRouteAsync(string routeName);

    /// <summary>
    /// Downloads, verifies SHA-256, and installs the official wireproxy binary for the current OS/architecture.
    /// </summary>
    Task<(bool Success, string Message)> InstallWireProxyAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ensures the named route's local WireProxy gateway is running (if it is a managed route).
    /// Returns true if the route is running or is an external manual gateway; false with error if startup failed.
    /// </summary>
    Task<(bool Success, string? ErrorMessage)> EnsureRouteRunningAsync(string? routeName, CancellationToken cancellationToken = default);

    /// <summary>
    /// As <see cref="EnsureRouteRunningAsync(string?, CancellationToken)"/>, and a Proton pool connection is not put on
    /// (or kept on) any of <paramref name="avoidServers"/>: the servers this download already failed on.
    /// </summary>
    Task<(bool Success, string? ErrorMessage)> EnsureRouteRunningAsync(string? routeName, IReadOnlyCollection<string> avoidServers, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops a running managed VPN route gateway.
    /// </summary>
    void StopRoute(string routeName);

    /// <summary>
    /// Stops all managed VPN route gateways (called on app shutdown).
    /// </summary>
    void StopAll();

    /// <summary>
    /// Starts (if needed) and tests SOCKS5 connectivity and public exit IP for a managed route.
    /// </summary>
    Task<VpnTestResult> TestRouteAsync(string routeName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a Proton WireGuard key is stored, so setup can refresh the server list without creating another key.
    /// </summary>
    bool HasProtonKey { get; }

    /// <summary>
    /// Stores the Proton key (when given), syncs the full server list into the database, and creates up to
    /// <see cref="VpnGatewayManager.MaxConnections"/> pool connections, limited by the plan's device count.
    /// </summary>
    Task<ProtonPoolResult> ConfigureProtonPoolAsync(
        string? privateKey,
        IReadOnlyList<ProtonServer> servers,
        int planConnections,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a pool connection off its current server. With <paramref name="blocked"/> the server is marked
    /// blocked in the database and never picked again; otherwise it is only skipped for this session.
    /// Does nothing for routes that are not pool connections.
    /// </summary>
    Task RotateRouteAsync(string routeName, bool blocked, string reason, CancellationToken cancellationToken = default);

    Task<VpnServerCounts> GetProtonServerCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes the first of <paramref name="candidates"/> that no other job is using, waiting until one is free.
    /// One job per connection: each connection is one server and one IP.
    /// </summary>
    Task<RouteLease> LeaseRouteAsync(IReadOnlyList<string> candidates, CancellationToken cancellationToken = default);

    /// <summary>Connections currently in use by a job.</summary>
    int LeasedRouteCount { get; }

    /// <summary>
    /// Checks that a route passes traffic, with one HTTPS request through its SOCKS gateway that must answer within
    /// seconds. Returns null when it does, and for Direct, unknown and manual gateways (only the routes the app runs
    /// are checked); otherwise what failed. A route that passed is not checked again for a short while, unless
    /// <paramref name="fresh"/> asks for a new check (a download that stopped making progress). A result from
    /// before the route stopped or moved to another server is never used.
    /// </summary>
    Task<string?> CheckRouteHealthAsync(string? routeName, bool fresh, CancellationToken cancellationToken = default);

    /// <summary>Clears every blocked mark so those servers can be picked again. Returns how many were cleared.</summary>
    Task<int> UnblockProtonServersAsync(CancellationToken cancellationToken = default);
}
