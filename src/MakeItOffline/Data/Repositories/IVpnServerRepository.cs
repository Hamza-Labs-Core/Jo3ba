using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// Stores the VPN server catalog and remembers which servers are blocked.
/// </summary>
public interface IVpnServerRepository
{
    /// <summary>
    /// Inserts new servers and refreshes the address, key, score and load of known ones.
    /// Servers missing from <paramref name="servers"/> are marked unavailable; block marks are kept.
    /// </summary>
    Task<VpnServerSyncResult> SyncAsync(string provider, IReadOnlyList<VpnServer> servers, CancellationToken cancellationToken = default);

    /// <summary>
    /// Picks a usable server: available, not blocked, in one of <paramref name="countries"/> (empty means any),
    /// and not in <paramref name="excludedNames"/>. Chooses at random among the best-ranked candidates
    /// (<see cref="VpnServerRanking"/>) so parallel connections spread across different exit IPs, and says why.
    /// </summary>
    Task<VpnServerPick?> PickAsync(
        string provider,
        IReadOnlyCollection<string> countries,
        IReadOnlyCollection<string> excludedNames,
        CancellationToken cancellationToken = default);

    Task<VpnServer?> GetAsync(string provider, string name, CancellationToken cancellationToken = default);

    Task MarkBlockedAsync(string provider, string name, string reason, CancellationToken cancellationToken = default);

    Task MarkUsedAsync(string provider, string name, CancellationToken cancellationToken = default);

    /// <summary>Clears every block mark for the provider. Returns how many servers were unblocked.</summary>
    Task<int> UnblockAllAsync(string provider, CancellationToken cancellationToken = default);

    Task<VpnServerCounts> GetCountsAsync(string provider, CancellationToken cancellationToken = default);
}

public sealed record VpnServerSyncResult(int Added, int Updated, int Removed);

public sealed record VpnServerCounts(int Usable, int Blocked);
