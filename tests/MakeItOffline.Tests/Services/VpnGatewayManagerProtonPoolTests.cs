using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Proton;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Proton pool connections: one stored key, the full server list in the database, at most 9 connections,
/// and blocked servers never used again.
/// </summary>
[Collection("VPN gateway ports")]
public sealed class VpnGatewayManagerProtonPoolTests : IDisposable
{
    private const string PrivateKey = "pool-private-key";
    private readonly string _root;
    private readonly string _storage;
    private readonly string _wireProxyPath;
    private readonly AppSettings _settings = new();
    private readonly SettingsService _settingsService;
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly VpnServerRepository _servers;

    public VpnGatewayManagerProtonPoolTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "VpnProtonPool", Guid.NewGuid().ToString("N"));
        _storage = Path.Combine(_root, "vpn");
        Directory.CreateDirectory(_root);
        _wireProxyPath = Path.Combine(_root, "wireproxy.exe");
        File.WriteAllText(_wireProxyPath, "test double");
        _settingsService = new SettingsService(Path.Combine(_root, "settings.json"));

        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _servers = new VpnServerRepository(new TestDbContextFactory(options));
    }

    [Theory]
    [InlineData(10, 9)]
    [InlineData(5, 5)]
    [InlineData(1, 1)]
    public async Task ConfigurePool_ShouldCreateConnectionsUpToNineAndThePlanLimit(int planConnections, int expected)
    {
        using var manager = CreateManager();

        var result = await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(30), planConnections);

        result.Connections.Should().Be(expected);
        result.UsableServers.Should().Be(30);
        _settings.ManagedVpnRoutes.Should().HaveCount(expected).And.OnlyContain(route => route.IsProtonPool);
        _settings.ManagedVpnRoutes.Select(route => route.Port).Should().OnlyHaveUniqueItems();
        _settings.VpnGateways.Should().Contain("Proton 1=socks5h://127.0.0.1:");
    }

    [Fact]
    public async Task ConfigurePool_ShouldKeepTheKeyOutOfSettingsAndReuseItOnRefresh()
    {
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(3), 10);

        var refreshed = await manager.ConfigureProtonPoolAsync(null, Servers(5), 10);

        manager.HasProtonKey.Should().BeTrue();
        File.ReadAllText(Path.Combine(_storage, "configs", "proton-wireguard.key")).Should().Be(PrivateKey);
        File.ReadAllText(Path.Combine(_root, "settings.json")).Should().NotContain(PrivateKey);
        refreshed.ServersAdded.Should().Be(2);
        refreshed.Connections.Should().Be(9);
        _settings.ManagedVpnRoutes.Should().HaveCount(9);
    }

    [Fact]
    public void Startup_ShouldDiscardAKeySavedInTheOldUnusableFormat()
    {
        var configs = Path.Combine(_storage, "configs");
        Directory.CreateDirectory(configs);
        File.WriteAllText(Path.Combine(configs, "proton.key"), "wrongly-converted-key");

        using var manager = CreateManager();

        File.Exists(Path.Combine(configs, "proton.key")).Should().BeFalse();
        manager.HasProtonKey.Should().BeFalse();
    }

    [Fact]
    public async Task ConfigurePool_WithoutAStoredKey_ShouldRefuseToRefresh()
    {
        using var manager = CreateManager();

        var act = () => manager.ConfigureProtonPoolAsync(null, Servers(3), 10);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*No Proton WireGuard key*");
    }

    [Fact]
    public async Task ConfigurePool_ShouldLeaveRoomForOtherImportedRoutesWithinNineConnections()
    {
        _settings.ManagedVpnRoutes.Add(new ManagedVpnRoute { Name = "Manual 1", ConfigFileName = "a.conf", Port = 18200 });
        _settings.ManagedVpnRoutes.Add(new ManagedVpnRoute { Name = "Manual 2", ConfigFileName = "b.conf", Port = 18201 });
        using var manager = CreateManager();

        var result = await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(30), 10);

        result.Connections.Should().Be(7);
        _settings.ManagedVpnRoutes.Should().HaveCount(VpnGatewayManager.MaxConnections);
    }

    [Fact]
    public async Task StartingAPoolConnection_ShouldWriteAConfigForAPickedServerWithTheStoredKey()
    {
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(3), 1);
        var route = _settings.ManagedVpnRoutes.Single();

        await manager.EnsureRouteRunningAsync(route.Name);

        route.CurrentServer.Should().StartWith("US#");
        var config = File.ReadAllText(Path.Combine(_storage, "configs", route.ConfigFileName));
        var server = await _servers.GetAsync(VpnGatewayManager.ProtonProvider, route.CurrentServer!);
        config.Should().Contain($"PrivateKey = {PrivateKey}")
            .And.Contain($"Endpoint = {server!.EntryIp}:51820")
            .And.Contain($"PublicKey = {server.PublicKey}")
            .And.Contain("Address = 10.2.0.2/32");
        server.LastUsedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task PoolConnections_ShouldNotShareAServer()
    {
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(2), 2);

        foreach (var route in _settings.ManagedVpnRoutes.ToList())
            await manager.EnsureRouteRunningAsync(route.Name);

        _settings.ManagedVpnRoutes.Select(route => route.CurrentServer).Should().OnlyHaveUniqueItems()
            .And.NotContainNulls();
    }

    [Fact]
    public async Task RotateBlocked_ShouldMarkTheServerBlockedAndNeverPickItAgain()
    {
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(2), 1);
        var route = _settings.ManagedVpnRoutes.Single();
        await manager.EnsureRouteRunningAsync(route.Name);
        var blockedServer = route.CurrentServer!;

        await manager.RotateRouteAsync(route.Name, blocked: true, reason: "BotDetection");
        for (var restart = 0; restart < 5; restart++)
        {
            await manager.EnsureRouteRunningAsync(route.Name);
            route.CurrentServer.Should().NotBe(blockedServer);
        }

        var row = await _servers.GetAsync(VpnGatewayManager.ProtonProvider, blockedServer);
        row!.IsBlocked.Should().BeTrue();
        row.BlockReason.Should().Be("BotDetection");
        (await manager.GetProtonServerCountsAsync()).Should().Be(new VpnServerCounts(Usable: 1, Blocked: 1));
    }

    [Fact]
    public async Task RotateAfterTunnelFailure_ShouldSkipTheServerWithoutBlockingIt()
    {
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(2), 1);
        var route = _settings.ManagedVpnRoutes.Single();
        await manager.EnsureRouteRunningAsync(route.Name);
        var failedServer = route.CurrentServer!;

        await manager.RotateRouteAsync(route.Name, blocked: false, reason: "NetworkError");
        await manager.EnsureRouteRunningAsync(route.Name);

        route.CurrentServer.Should().NotBe(failedServer);
        (await _servers.GetAsync(VpnGatewayManager.ProtonProvider, failedServer))!.IsBlocked.Should().BeFalse();
    }

    [Fact]
    public async Task WhenEveryServerIsBlocked_StartingShouldFailWithAClearMessage()
    {
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(1), 1);
        var route = _settings.ManagedVpnRoutes.Single();
        await manager.EnsureRouteRunningAsync(route.Name);
        await manager.RotateRouteAsync(route.Name, blocked: true, reason: "AccessBlocked");

        var result = await manager.EnsureRouteRunningAsync(route.Name);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("No unblocked Proton servers are left");
    }

    [Fact]
    public async Task UnblockAll_ShouldLetBlockedServersBeUsedAgain()
    {
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(1), 1);
        var route = _settings.ManagedVpnRoutes.Single();
        await manager.EnsureRouteRunningAsync(route.Name);
        await manager.RotateRouteAsync(route.Name, blocked: true, reason: "AccessBlocked");

        (await manager.UnblockProtonServersAsync()).Should().Be(1);
        await manager.EnsureRouteRunningAsync(route.Name);

        route.CurrentServer.Should().Be("US#1");
    }

    [Fact]
    public async Task CountryFilter_ShouldOnlyPickServersInTheChosenCountries()
    {
        _settings.VpnCountries = "gb";
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey,
        [
            Server("US#1", "US", 1),
            Server("UK#1", "UK", 50),
            Server("CA#1", "CA", 2)
        ], 1);
        var route = _settings.ManagedVpnRoutes.Single();

        await manager.EnsureRouteRunningAsync(route.Name);

        route.CurrentServer.Should().Be("UK#1");
    }

    [Theory]
    [InlineData("US, CA, GB", new[] { "US", "CA", "UK" })]
    [InlineData("us ca;uk", new[] { "US", "CA", "UK" })]
    [InlineData("", new string[0])]
    [InlineData(null, new string[0])]
    public void ParseCountries_ShouldNormaliseCodesAndMapGbToUk(string? text, string[] expected)
    {
        VpnGatewayManager.ParseCountries(text).Should().Equal(expected);
    }

    [Fact]
    public async Task RotateRoute_ShouldIgnoreRoutesThatAreNotPoolConnections()
    {
        _settings.ManagedVpnRoutes.Add(new ManagedVpnRoute { Name = "Manual", ConfigFileName = "a.conf", Port = 18200, CurrentServer = "X" });
        using var manager = CreateManager();

        await manager.RotateRouteAsync("Manual", blocked: true, reason: "AccessBlocked");

        _settings.ManagedVpnRoutes.Single().CurrentServer.Should().Be("X");
    }

    [Fact]
    public async Task ServersThisDownloadAlreadyTried_AreNotPickedAgain()
    {
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(3), 1);
        var route = _settings.ManagedVpnRoutes.Single();
        await manager.EnsureRouteRunningAsync(route.Name);
        var first = route.CurrentServer!;

        await manager.EnsureRouteRunningAsync(route.Name, [first]);
        var second = route.CurrentServer!;
        await manager.EnsureRouteRunningAsync(route.Name, [first, second]);

        new[] { first, second, route.CurrentServer }.Should().OnlyHaveUniqueItems();
        var none = await manager.EnsureRouteRunningAsync(route.Name, [first, second, route.CurrentServer!]);
        none.Success.Should().BeFalse();
        none.ErrorMessage.Should().Contain("already tried every usable Proton server");
    }

    [Fact]
    public async Task AKeptServer_IsCheckedAgainstTheCountriesChosenSinceItWasPicked()
    {
        using var manager = CreateManager();
        _settings.VpnCountries = "us";
        await manager.ConfigureProtonPoolAsync(PrivateKey, [Server("US#1", "US", 1), Server("CA#1", "CA", 50)], 1);
        var route = _settings.ManagedVpnRoutes.Single();
        await manager.EnsureRouteRunningAsync(route.Name);
        route.CurrentServer.Should().Be("US#1");

        manager.StopRoute(route.Name);
        _settings.VpnCountries = "ca";
        await manager.EnsureRouteRunningAsync(route.Name);

        route.CurrentServer.Should().Be("CA#1");
    }

    [Fact]
    public async Task WhenEveryServerIsCoolingDown_NoneIsReused_AndTheDownloadStops()
    {
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(2), 1);
        var route = _settings.ManagedVpnRoutes.Single();
        await manager.EnsureRouteRunningAsync(route.Name);
        await manager.RotateRouteAsync(route.Name, blocked: false, reason: nameof(YtDlpErrorType.VpnRouteUnavailable));
        await manager.EnsureRouteRunningAsync(route.Name);
        await manager.RotateRouteAsync(route.Name, blocked: false, reason: nameof(YtDlpErrorType.VpnRouteUnavailable));

        // Both failed a moment ago: another download does not get either of them
        var result = await manager.EnsureRouteRunningAsync(route.Name);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Every usable Proton server failed in the last minutes");
        route.CurrentServer.Should().BeNull();
    }

    [Fact]
    public async Task AConnectionsServer_IsLeftWhenItNoLongerQualifies()
    {
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey, [Server("US#1", "US", 1)], 1);
        var route = _settings.ManagedVpnRoutes.Single();
        await manager.EnsureRouteRunningAsync(route.Name);
        route.CurrentServer.Should().Be("US#1");
        var none = new HashSet<string>();

        (await manager.WhyNotKeepServerAsync(route, none, default)).Should().BeNull();
        (await manager.WhyNotKeepServerAsync(route, new HashSet<string> { "US#1" }, default)).Should().Contain("already tried");
        _settings.VpnCountries = "ca";
        (await manager.WhyNotKeepServerAsync(route, none, default)).Should().Contain("outside the VPN countries");
        _settings.VpnCountries = "";
        manager.Cooldown.Add("US#1", nameof(YtDlpErrorType.VpnRouteUnavailable));
        (await manager.WhyNotKeepServerAsync(route, none, default)).Should().Contain("cooling down");
    }

    [Fact]
    public async Task StartingARoute_WhoseLocalPortAnotherProgramUses_ShouldMoveToAFreePort()
    {
        // A gateway left by an earlier session answers on the port: it must not pass for the new one
        var starts = 0;
        using var manager = CreateManager(_ =>
        {
            starts++;
            return null;
        });
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(3), 2);
        var route = _settings.ManagedVpnRoutes[0];
        var other = _settings.ManagedVpnRoutes[1].Port;
        var taken = route.Port;
        using var leftover = new TcpListener(IPAddress.Loopback, taken);
        leftover.Start();

        await manager.EnsureRouteRunningAsync(route.Name);

        route.Port.Should().NotBe(taken).And.NotBe(other);
        ProxyFile(route).Should().Contain($"127.0.0.1:{route.Port}").And.NotContain($":{taken}");
        _settings.VpnGateways.Should().Contain($"{route.Name}=socks5h://127.0.0.1:{route.Port}").And.NotContain($":{taken}");
        File.ReadAllText(Path.Combine(_root, "settings.json")).Should().Contain($"127.0.0.1:{route.Port}").And.NotContain($":{taken}");
        route.IsRunning.Should().BeFalse("the program on the old port must not pass for the gateway");
        starts.Should().Be(1);

        var moved = route.Port;
        await manager.EnsureRouteRunningAsync(route.Name);
        route.Port.Should().Be(moved, "a free port is kept");
        starts.Should().Be(2);
    }

    [Fact]
    public async Task StartingARoute_ShouldRunAndKeepItsPortWhenItIsStartedAgain()
    {
        // The gateway's port has just been in use when the route moves to another server: that is no other program
        if (OperatingSystem.IsMacOS())
            return;
        TcpListener? gateway = null;
        ManagedVpnRoute? route = null;
        using var manager = CreateManager(_ =>
        {
            gateway = new TcpListener(IPAddress.Loopback, route!.Port);
            gateway.Start();
            return StartWaitingProgram();
        });
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(3), 1);
        route = _settings.ManagedVpnRoutes.Single();
        var port = route.Port;
        File.WriteAllText(Path.Combine(_storage, "configs", route.ConfigFileName + ".proxy"), "left from another port");
        try
        {
            for (var start = 0; start < 3; start++)
            {
                (await manager.EnsureRouteRunningAsync(route.Name)).Success.Should().BeTrue();
                route.IsRunning.Should().BeTrue();
                route.Port.Should().Be(port);
                ProxyFile(route).Should().Contain($"127.0.0.1:{port}");
                manager.StopRoute(route.Name);
                gateway!.Stop();
            }
        }
        finally
        {
            manager.StopAll();
            gateway?.Stop();
        }
    }

    [Fact]
    public async Task AStartThatFailsOnThisComputer_ShouldKeepTheServer()
    {
        using var manager = CreateManager();
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(3), 1);
        var route = _settings.ManagedVpnRoutes.Single();
        await manager.EnsureRouteRunningAsync(route.Name);
        var server = route.CurrentServer;
        server.Should().NotBeNull();
        // A folder in its place: the proxy file cannot be written
        var proxyFile = Path.Combine(_storage, "configs", route.ConfigFileName + ".proxy");
        File.Delete(proxyFile);
        Directory.CreateDirectory(proxyFile);

        (await manager.EnsureRouteRunningAsync(route.Name)).Success.Should().BeFalse();
        await manager.RotateRouteAsync(route.Name, blocked: false, reason: nameof(YtDlpErrorType.VpnRouteUnavailable));

        route.ServerUntried.Should().BeTrue();
        route.CurrentServer.Should().Be(server);
        manager.Cooldown.IsCooling(server!).Should().BeFalse();

        // Once a start reaches the server, its failures count again
        Directory.Delete(proxyFile);
        await manager.EnsureRouteRunningAsync(route.Name);
        await manager.RotateRouteAsync(route.Name, blocked: false, reason: nameof(YtDlpErrorType.VpnRouteUnavailable));
        manager.Cooldown.IsCooling(server!).Should().BeTrue();
    }

    [Fact]
    public async Task AddingAndRemovingRoutes_ShouldNeverShowAnAddressWithoutItsRoute()
    {
        // Such an address passes for a gateway the user typed in, which is neither started nor checked
        var changes = 0;
        var orphans = new List<string>();
        _settings.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not (nameof(AppSettings.ManagedVpnRoutes) or nameof(AppSettings.VpnGateways)))
                return;
            changes++;
            orphans.AddRange(_settings.VpnGateways.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split('=')[0])
                .Except(_settings.ManagedVpnRoutes.Select(route => route.Name)));
        };
        using var manager = CreateManager();

        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(3), 3);
        await manager.RemoveRouteAsync(_settings.ManagedVpnRoutes[0].Name);
        await manager.ConfigureProtonPoolAsync(null, Servers(3), 1);

        _settings.ManagedVpnRoutes.Should().ContainSingle();
        changes.Should().BeGreaterThan(0);
        orphans.Should().BeEmpty();
    }

    [Fact]
    public async Task RemovingARouteWhileItStarts_ShouldLeaveNoGatewayAndNoFiles()
    {
        VpnGatewayManager? manager = null;
        Task<bool>? removal = null;
        Process? gateway = null;
        string? addressesDuringStart = null;
        using var created = manager = CreateManager(_ =>
        {
            removal = manager!.RemoveRouteAsync(_settings.ManagedVpnRoutes.Single().Name);
            addressesDuringStart = _settings.VpnGateways;
            var program = StartWaitingProgram();
            gateway = Process.GetProcessById(program.Id);
            return program;
        });
        await manager.ConfigureProtonPoolAsync(PrivateKey, Servers(3), 1);
        var route = _settings.ManagedVpnRoutes.Single();

        (await manager.EnsureRouteRunningAsync(route.Name)).Success.Should().BeFalse();
        (await removal!).Should().BeTrue();
        addressesDuringStart.Should().NotContain(route.Name, "the address of a removed route must not pass for a typed gateway while its start ends");

        using (gateway)
            gateway!.WaitForExit(5000).Should().BeTrue("a removed route leaves no gateway running");
        _settings.ManagedVpnRoutes.Should().BeEmpty();
        _settings.VpnGateways.Should().NotContain(route.Name);
        Directory.GetFiles(Path.Combine(_storage, "configs"), route.ConfigFileName + "*").Should().BeEmpty();
    }

    private string ProxyFile(ManagedVpnRoute route) =>
        File.ReadAllText(Path.Combine(_storage, "configs", route.ConfigFileName + ".proxy"));

    /// <summary>A program that does nothing for a minute, in WireProxy's place.</summary>
    private static Process StartWaitingProgram()
    {
        var windows = OperatingSystem.IsWindows();
        var start = new ProcessStartInfo(windows ? "ping" : "sleep")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in windows ? new[] { "-n", "60", "127.0.0.1" } : ["60"])
            start.ArgumentList.Add(argument);
        return Process.Start(start)!;
    }

    private VpnGatewayManager CreateManager(Func<ProcessStartInfo, Process?>? starter = null) => new(
        _settings,
        _settingsService,
        new Mock<ILoggerService>().Object,
        httpClient: null,
        storageRoot: _storage,
        wireProxyPath: _wireProxyPath,
        processStarter: starter ?? (_ => null),
        searchSystemPath: false,
        servers: _servers);

    private static ProtonServer[] Servers(int count) =>
        Enumerable.Range(1, count).Select(index => Server($"US#{index}", "US", index)).ToArray();

    private static ProtonServer Server(string name, string country, double score) =>
        new(name, country, "City", $"192.0.2.{(int)score % 250 + 1}", $"{name}-public", 0, score, 10);

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }
}
