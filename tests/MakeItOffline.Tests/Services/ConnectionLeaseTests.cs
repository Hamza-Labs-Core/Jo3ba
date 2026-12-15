using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// One job per VPN connection: each connection is one server, so no two downloads share an IP.
/// </summary>
public sealed class ConnectionLeaseTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Leases", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Lease_ShouldGiveEachJobItsOwnConnection()
    {
        using var manager = CreateManager();

        using var first = await manager.LeaseRouteAsync(["Proton 1", "Proton 2"]);
        using var second = await manager.LeaseRouteAsync(["Proton 1", "Proton 2"]);

        first.Route.Should().Be("Proton 1");
        second.Route.Should().Be("Proton 2", "Proton 1 is already in use");
        manager.LeasedRouteCount.Should().Be(2);
    }

    [Fact]
    public async Task Lease_WhenEveryConnectionIsBusy_ShouldWaitUntilOneIsFreed()
    {
        using var manager = CreateManager();
        var first = await manager.LeaseRouteAsync(["Proton 1"]);

        var waiting = manager.LeaseRouteAsync(["Proton 1"]);
        // A lease that must not be granted has no signal to wait for: give a wrong one time to show
        await Task.Delay(200);
        waiting.IsCompleted.Should().BeFalse("the only connection is busy");

        first.Dispose();
        using var second = await TestWait.ForAsync(waiting);
        second.Route.Should().Be("Proton 1");
    }

    [Fact]
    public async Task Lease_ShouldStopWaitingWhenCancelled()
    {
        using var manager = CreateManager();
        using var busy = await manager.LeaseRouteAsync(["Proton 1"]);
        using var cancel = new CancellationTokenSource(200);

        var act = () => manager.LeaseRouteAsync(["Proton 1"], cancel.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ReleasingTwice_ShouldNotFreeSomeoneElsesConnection()
    {
        using var manager = CreateManager();
        var first = await manager.LeaseRouteAsync(["Proton 1"]);
        first.Dispose();
        using var second = await manager.LeaseRouteAsync(["Proton 1"]);

        first.Dispose();

        manager.LeasedRouteCount.Should().Be(1, "the second job still holds the connection");
    }

    [Fact]
    public void PerSiteLimit_WithVpnConnections_ShouldAllowOneDownloadPerConnection()
    {
        var settings = new AppSettings
        {
            PerDomainConcurrentLimit = 2,
            VpnGateways = string.Join('\n', Enumerable.Range(1, 9).Select(i => $"Proton {i}=socks5h://127.0.0.1:{18120 + i}"))
        };

        new DownloadThrottleService(settings, new Mock<ILoggerService>().Object).PerDomainLimit.Should().Be(9);
        settings.VpnGateways = string.Empty;
        new DownloadThrottleService(settings, new Mock<ILoggerService>().Object).PerDomainLimit.Should().Be(2);
    }

    private VpnGatewayManager CreateManager()
    {
        Directory.CreateDirectory(_root);
        return new VpnGatewayManager(new AppSettings(), new SettingsService(Path.Combine(_root, "settings.json")),
            new Mock<ILoggerService>().Object, storageRoot: Path.Combine(_root, "vpn"), searchSystemPath: false);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }
}
