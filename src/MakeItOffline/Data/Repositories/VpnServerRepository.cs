using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data.Repositories;

/// <summary>
/// EF Core implementation of <see cref="IVpnServerRepository"/>. Uses a short-lived DbContext per operation.
/// </summary>
public class VpnServerRepository : IVpnServerRepository
{
    // Random choice among this many best-scored servers spreads parallel connections over different IPs.
    private const int PickPoolSize = 20;

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;

    public VpnServerRepository(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        _contextFactory = contextFactory;
    }

    public async Task<VpnServerSyncResult> SyncAsync(
        string provider,
        IReadOnlyList<VpnServer> servers,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var existing = await context.VpnServers
            .Where(s => s.Provider == provider)
            .ToDictionaryAsync(s => s.Name, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var now = DateTime.UtcNow;
        int added = 0, updated = 0, removed = 0;

        foreach (var server in servers)
        {
            if (!seen.Add(server.Name))
                continue;
            if (existing.TryGetValue(server.Name, out var row))
            {
                row.ExitCountry = server.ExitCountry;
                row.City = server.City;
                row.EntryIp = server.EntryIp;
                row.PublicKey = server.PublicKey;
                row.Tier = server.Tier;
                row.Score = server.Score;
                row.Load = server.Load;
                row.IsAvailable = true;
                row.UpdatedAt = now;
                updated++;
            }
            else
            {
                server.Provider = provider;
                server.IsAvailable = true;
                server.UpdatedAt = now;
                context.VpnServers.Add(server);
                added++;
            }
        }

        foreach (var row in existing.Values.Where(row => row.IsAvailable && !seen.Contains(row.Name)))
        {
            row.IsAvailable = false;
            row.UpdatedAt = now;
            removed++;
        }

        await context.SaveChangesAsync(cancellationToken);
        return new VpnServerSyncResult(added, updated, removed);
    }

    public async Task<VpnServerPick?> PickAsync(
        string provider,
        IReadOnlyCollection<string> countries,
        IReadOnlyCollection<string> excludedNames,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var query = context.VpnServers.AsNoTracking()
            .Where(s => s.Provider == provider && s.IsAvailable && !s.IsBlocked);
        if (countries.Count > 0)
            query = query.Where(s => countries.Contains(s.ExitCountry));
        var usable = await query.ToListAsync(cancellationToken);
        var excluded = new HashSet<string>(excludedNames, StringComparer.OrdinalIgnoreCase);
        var candidates = usable.Where(s => !excluded.Contains(s.Name)).ToList();
        if (candidates.Count == 0)
            return null;

        // Large locations first, then quiet servers, then the provider's score (see VpnServerRanking)
        var best = VpnServerRanking.Rank(candidates).Take(PickPoolSize).ToList();
        var server = best[Random.Shared.Next(best.Count)];
        return new VpnServerPick(server, VpnServerRanking.Explain(server, candidates, countries, usable.Count - candidates.Count));
    }

    public async Task<VpnServer?> GetAsync(string provider, string name, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.VpnServers.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Provider == provider && s.Name == name, cancellationToken);
    }

    public async Task MarkBlockedAsync(string provider, string name, string reason, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var row = await context.VpnServers.FirstOrDefaultAsync(s => s.Provider == provider && s.Name == name, cancellationToken);
        if (row == null || row.IsBlocked)
            return;
        row.IsBlocked = true;
        row.BlockedAt = DateTime.UtcNow;
        row.BlockReason = reason.Length > 200 ? reason[..200] : reason;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task MarkUsedAsync(string provider, string name, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var row = await context.VpnServers.FirstOrDefaultAsync(s => s.Provider == provider && s.Name == name, cancellationToken);
        if (row == null)
            return;
        row.LastUsedAt = DateTime.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> UnblockAllAsync(string provider, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await context.VpnServers.Where(s => s.Provider == provider && s.IsBlocked).ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            row.IsBlocked = false;
            row.BlockedAt = null;
            row.BlockReason = null;
        }
        await context.SaveChangesAsync(cancellationToken);
        return rows.Count;
    }

    public async Task<VpnServerCounts> GetCountsAsync(string provider, CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var usable = await context.VpnServers.CountAsync(s => s.Provider == provider && s.IsAvailable && !s.IsBlocked, cancellationToken);
        var blocked = await context.VpnServers.CountAsync(s => s.Provider == provider && s.IsBlocked, cancellationToken);
        return new VpnServerCounts(usable, blocked);
    }
}
