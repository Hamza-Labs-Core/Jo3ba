using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Data.Repositories;

public sealed class VpnServerRepositoryTests : IDisposable
{
    private const string Proton = "Proton";
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly VpnServerRepository _repository;

    public VpnServerRepositoryTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _repository = new VpnServerRepository(new TestDbContextFactory(options));
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Sync_ShouldAddNewServersAndRefreshKnownOnes()
    {
        await _repository.SyncAsync(Proton, [Server("US-NY#1", "US", "192.0.2.1"), Server("CA#1", "CA", "192.0.2.2")]);

        var result = await _repository.SyncAsync(Proton, [Server("US-NY#1", "US", "192.0.2.99"), Server("UK#1", "UK", "192.0.2.3")]);

        result.Should().Be(new VpnServerSyncResult(Added: 1, Updated: 1, Removed: 1));
        (await _repository.GetAsync(Proton, "US-NY#1"))!.EntryIp.Should().Be("192.0.2.99");
        (await _repository.GetAsync(Proton, "CA#1"))!.IsAvailable.Should().BeFalse();
        (await _repository.GetCountsAsync(Proton)).Should().Be(new VpnServerCounts(Usable: 2, Blocked: 0));
    }

    [Fact]
    public async Task Sync_ShouldKeepBlockMarksWhenTheServerListIsRefreshed()
    {
        await _repository.SyncAsync(Proton, [Server("US-NY#1", "US", "192.0.2.1")]);
        await _repository.MarkBlockedAsync(Proton, "US-NY#1", "BotDetection");

        await _repository.SyncAsync(Proton, [Server("US-NY#1", "US", "192.0.2.50")]);

        var row = await _repository.GetAsync(Proton, "US-NY#1");
        row!.IsBlocked.Should().BeTrue();
        row.BlockReason.Should().Be("BotDetection");
        row.BlockedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Pick_ShouldNeverReturnBlockedUnavailableExcludedOrOtherCountryServers()
    {
        await _repository.SyncAsync(Proton,
        [
            Server("US#blocked", "US", "192.0.2.1"),
            Server("US#busy", "US", "192.0.2.2"),
            Server("CA#other", "CA", "192.0.2.3"),
            Server("US#gone", "US", "192.0.2.4"),
            Server("US#free", "US", "192.0.2.5")
        ]);
        await _repository.MarkBlockedAsync(Proton, "US#blocked", "AccessBlocked");
        await _repository.SyncAsync(Proton,
        [
            Server("US#blocked", "US", "192.0.2.1"),
            Server("US#busy", "US", "192.0.2.2"),
            Server("CA#other", "CA", "192.0.2.3"),
            Server("US#free", "US", "192.0.2.5")
        ]);

        for (var attempt = 0; attempt < 20; attempt++)
        {
            var picked = await _repository.PickAsync(Proton, ["US"], ["US#busy"]);
            picked!.Server.Name.Should().Be("US#free");
        }
    }

    [Fact]
    public async Task Pick_WithNoCountries_ShouldConsiderEveryCountry()
    {
        await _repository.SyncAsync(Proton, [Server("CA#1", "CA", "192.0.2.1")]);

        (await _repository.PickAsync(Proton, [], []))!.Server.Name.Should().Be("CA#1");
    }

    [Fact]
    public async Task Pick_WhenEveryServerIsBlocked_ShouldReturnNull()
    {
        await _repository.SyncAsync(Proton, [Server("US#1", "US", "192.0.2.1")]);
        await _repository.MarkBlockedAsync(Proton, "US#1", "RateLimited");

        (await _repository.PickAsync(Proton, [], [])).Should().BeNull();
    }

    [Fact]
    public async Task UnblockAll_ShouldMakeBlockedServersPickableAgain()
    {
        await _repository.SyncAsync(Proton, [Server("US#1", "US", "192.0.2.1"), Server("US#2", "US", "192.0.2.2")]);
        await _repository.MarkBlockedAsync(Proton, "US#1", "BotDetection");
        await _repository.MarkBlockedAsync(Proton, "US#2", "BotDetection");

        var cleared = await _repository.UnblockAllAsync(Proton);

        cleared.Should().Be(2);
        (await _repository.GetCountsAsync(Proton)).Should().Be(new VpnServerCounts(Usable: 2, Blocked: 0));
        (await _repository.GetAsync(Proton, "US#1"))!.BlockReason.Should().BeNull();
    }

    [Fact]
    public async Task MarkUsed_ShouldRecordWhenTheServerWasLastUsed()
    {
        await _repository.SyncAsync(Proton, [Server("US#1", "US", "192.0.2.1")]);

        await _repository.MarkUsedAsync(Proton, "US#1");

        (await _repository.GetAsync(Proton, "US#1"))!.LastUsedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    private static VpnServer Server(string name, string country, string ip) => new()
    {
        Provider = Proton,
        Name = name,
        ExitCountry = country,
        EntryIp = ip,
        PublicKey = $"{name}-public",
        Score = 1
    };
}
