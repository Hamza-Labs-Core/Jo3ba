using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>The stall watchdog, the server cooldown, server ranking and the route health check. No network.</summary>
[Collection("VPN gateway ports")]
public sealed class VpnRouteHealthTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "VpnRouteHealth", Guid.NewGuid().ToString("N"));

    private readonly List<VpnGatewayManager> _managers = new();

    public void Dispose()
    {
        foreach (var manager in _managers)
            manager.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    [Fact]
    public void Watchdog_ChecksTheRouteAfterAMinute_AndSwitchesAfterTheLimit()
    {
        var dog = new RouteStallWatchdog(Start, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(60));

        dog.Evaluate(Start.AddSeconds(30)).Should().Be(StallDecision.Continue);
        dog.Evaluate(Start.AddSeconds(61)).Should().Be(StallDecision.CheckRoute);
        dog.Evaluate(Start.AddSeconds(75)).Should().Be(StallDecision.Continue, "one check per minute");
        dog.Evaluate(Start.AddSeconds(122)).Should().Be(StallDecision.CheckRoute);
        dog.Evaluate(Start.AddMinutes(3)).Should().Be(StallDecision.SwitchRoute);
    }

    [Fact]
    public void Watchdog_ProgressResetsTheClock_ButATrickleDoesNot()
    {
        var dog = new RouteStallWatchdog(Start, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(60));

        dog.ReportBytes(10 * 1024 * 1024, Start.AddMinutes(2));
        dog.Evaluate(Start.AddMinutes(4)).Should().Be(StallDecision.CheckRoute);

        // 10 KB in two minutes is not progress
        dog.ReportBytes(10 * 1024 * 1024 + 10 * 1024, Start.AddMinutes(4));
        dog.Evaluate(Start.AddMinutes(5)).Should().Be(StallDecision.SwitchRoute);
    }

    [Fact]
    public void Watchdog_TheNextStreamStartingAtZero_IsProgress()
    {
        var dog = new RouteStallWatchdog(Start, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(60));
        dog.ReportBytes(50 * 1024 * 1024, Start.AddMinutes(1));

        dog.ReportBytes(0, Start.AddMinutes(3));

        dog.Evaluate(Start.AddMinutes(3).AddSeconds(30)).Should().Be(StallDecision.Continue);
    }

    [Fact]
    public void Watchdog_StopsWatchingWhilePostProcessing()
    {
        var dog = new RouteStallWatchdog(Start, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(60));

        dog.ReportPostProcessing();

        dog.Evaluate(Start.AddMinutes(30)).Should().Be(StallDecision.Continue);
    }

    [Fact]
    public void Cooldown_KeepsAFailedServerOutForLongerEachTime()
    {
        var now = Start;
        var cooldown = new VpnServerCooldown(() => now);

        cooldown.Add("HT#20", "VpnRouteUnavailable").Should().Be(TimeSpan.FromMinutes(10));
        cooldown.IsCooling("HT#20").Should().BeTrue();
        cooldown.Cooling().Should().Equal("HT#20");

        now = Start.AddMinutes(11);
        cooldown.IsCooling("HT#20").Should().BeFalse("the first cooldown is over");
        cooldown.Add("HT#20", "VpnRouteUnavailable").Should().Be(TimeSpan.FromMinutes(30));
        cooldown.Add("HT#20", "VpnRouteUnavailable").Should().Be(TimeSpan.FromHours(2));
        cooldown.Add("HT#20", "VpnRouteUnavailable").Should().Be(TimeSpan.FromHours(2));
        cooldown.Failures("HT#20").Should().Be(4);

        now = Start.AddMinutes(11).AddHours(1);
        cooldown.IsCooling("HT#20").Should().BeTrue();
        cooldown.IsCooling("CA#1212").Should().BeFalse();

        cooldown.Clear();
        cooldown.IsCooling("HT#20").Should().BeFalse();
    }

    [Fact]
    public void Ranking_PrefersLargeLocations_OverLightlyLoadedServersFarAway()
    {
        var servers = new List<VpnServer>
        {
            Server("HT#20", "HT", score: 0.5, load: 3),
            Server("JM#24", "JM", score: 0.6, load: 5),
            Server("PR#97", "PR", score: 0.7, load: 4)
        };
        servers.AddRange(Enumerable.Range(1, 12).Select(index => Server($"CA#{1200 + index}", "CA", score: 2 + index, load: 40)));
        servers.Add(Server("CA#1300", "CA", score: 1, load: 95));

        var ranked = VpnServerRanking.Rank(servers);

        ranked.Take(12).Should().OnlyContain(server => server.ExitCountry == "CA" && server.Load < VpnServerRanking.HighLoadPercent);
        ranked[12].Name.Should().Be("CA#1300", "a busy server in a large location comes after the quiet ones");
        ranked.TakeLast(3).Select(server => server.Name).Should().Equal("HT#20", "JM#24", "PR#97");
    }

    [Fact]
    public void Ranking_ExplainsTheChoice()
    {
        var servers = Enumerable.Range(1, 10).Select(index => Server($"US#{index}", "US", index, 30)).ToList();

        var reason = VpnServerRanking.Explain(servers[0], servers, ["US"], excluded: 2);

        reason.Should().Contain("large location (10 usable servers in US)").And.Contain("load 30%")
            .And.Contain("countries chosen in Settings: US").And.Contain("2 in use or cooling down");
    }

    [Fact]
    public async Task HealthCheck_PassesWhenTheRouteAnswers_AndIsRememberedForAWhile()
    {
        var (manager, probes) = CreateManager(_ => Task.CompletedTask);

        (await manager.CheckRouteHealthAsync("Proton 1", fresh: false)).Should().BeNull();
        (await manager.CheckRouteHealthAsync("Proton 1", fresh: false)).Should().BeNull();

        probes.Should().ContainSingle().Which.Should().Be(new Uri("socks5h://127.0.0.1:18121"));
    }

    [Fact]
    public async Task HealthCheck_FailsWhenTheRouteGivesNoAnswerInTime()
    {
        var (manager, _) = CreateManager(async token => await Task.Delay(Timeout.Infinite, token));
        manager.HealthTimeout = TimeSpan.FromMilliseconds(200);

        var error = await manager.CheckRouteHealthAsync("Proton 1", fresh: false).WaitAsync(TimeSpan.FromSeconds(30));

        error.Should().StartWith("No answer through the route within");
    }

    [Fact]
    public async Task HealthCheck_FailsWhenTheRouteCannotReachTheInternet()
    {
        var (manager, _) = CreateManager(_ => throw new HttpRequestException("Host unreachable"));

        (await manager.CheckRouteHealthAsync("Proton 1", fresh: false)).Should().Contain("Host unreachable");
    }

    [Fact]
    public async Task HealthCheck_IgnoresDirectAndUnknownRoutes()
    {
        var (manager, probes) = CreateManager(_ => throw new HttpRequestException("never called"));

        (await manager.CheckRouteHealthAsync(VpnRoutes.Direct, fresh: true)).Should().BeNull();
        (await manager.CheckRouteHealthAsync("Nowhere", fresh: true)).Should().BeNull();
        (await manager.CheckRouteHealthAsync(null, fresh: true)).Should().BeNull();
        probes.Should().BeEmpty();
    }

    [Fact]
    public async Task HealthCheck_LeavesManualGatewaysAlone()
    {
        var (manager, probes) = CreateManager(_ => throw new HttpRequestException("nothing listens there"));

        (await manager.CheckRouteHealthAsync("Office", fresh: true)).Should().BeNull("a manual gateway is someone else's proxy");
        probes.Should().BeEmpty();
    }

    [Fact]
    public async Task AFreshCheck_AsksTheRouteAgain_EvenRightAfterItPassed()
    {
        var (manager, probes) = CreateManager(_ => Task.CompletedTask);

        (await manager.CheckRouteHealthAsync("Proton 1", fresh: false)).Should().BeNull();
        (await manager.CheckRouteHealthAsync("Proton 1", fresh: true)).Should().BeNull();

        probes.Should().HaveCount(2);
    }

    [Fact]
    public async Task APassFromBeforeTheRouteStopped_IsNotUsedForTheServerAfter()
    {
        var (manager, probes) = CreateManager(_ => Task.CompletedTask);
        (await manager.CheckRouteHealthAsync("Proton 1", fresh: false)).Should().BeNull();

        manager.StopRoute("Proton 1");
        (await manager.CheckRouteHealthAsync("Proton 1", fresh: false)).Should().BeNull();

        probes.Should().HaveCount(2, "the route was stopped, so the old pass says nothing about it now");
    }

    [Fact]
    public async Task ARouteThatMovesWhileItIsChecked_DoesNotPassTheCheck()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (manager, probes) = CreateManager(async _ =>
        {
            entered.TrySetResult();
            // The probe for the old server ignores cancellation and answers late
            await release.Task;
        });

        var check = manager.CheckRouteHealthAsync("Proton 1", fresh: true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await manager.RotateRouteAsync("Proton 1", blocked: false, nameof(YtDlpErrorType.VpnRouteUnavailable));
        release.SetResult();

        (await check.WaitAsync(TimeSpan.FromSeconds(30))).Should().Be(VpnGatewayManager.MovedDuringCheck);
        // And the late answer was not remembered as a pass for the next server
        (await manager.CheckRouteHealthAsync("Proton 1", fresh: false)).Should().BeNull();
        probes.Should().HaveCount(2);
    }

    [Fact]
    public async Task ARotationCancelsACheckStillWaitingOnTheOldServer()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (manager, _) = CreateManager(async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        });
        manager.HealthTimeout = TimeSpan.FromMinutes(5);

        var check = manager.CheckRouteHealthAsync("Proton 1", fresh: true);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await manager.RotateRouteAsync("Proton 1", blocked: false, nameof(YtDlpErrorType.VpnRouteUnavailable));

        (await check.WaitAsync(TimeSpan.FromSeconds(30))).Should().Be(VpnGatewayManager.MovedDuringCheck);
    }

    [Fact]
    public async Task PausingDuringACheck_EndsTheCheckWithoutCallingTheRouteBroken()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (manager, _) = CreateManager(async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        });
        manager.HealthTimeout = TimeSpan.FromMinutes(5);
        using var pause = new CancellationTokenSource();

        var check = manager.CheckRouteHealthAsync("Proton 1", fresh: true, pause.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        pause.Cancel();

        await FluentActions.Awaiting(() => check.WaitAsync(TimeSpan.FromSeconds(30))).Should().ThrowAsync<OperationCanceledException>();
        manager.GetRoutes().Single().CurrentServer.Should().Be("CA#1", "a pause is not a route failure");
    }

    [Fact]
    public async Task APassIsOnlyUsedForTheServerItWasMadeOn()
    {
        var (manager, probes) = CreateManager(_ => Task.CompletedTask);
        (await manager.CheckRouteHealthAsync("Proton 1", fresh: false)).Should().BeNull();

        // The connection is on another server now, however it got there
        manager.GetRoutes().Single().CurrentServer = "CA#2";
        (await manager.CheckRouteHealthAsync("Proton 1", fresh: false)).Should().BeNull();

        probes.Should().HaveCount(2);
    }

    private (VpnGatewayManager Manager, List<Uri> Probes) CreateManager(Func<CancellationToken, Task> answer)
    {
        Directory.CreateDirectory(_root);
        var settings = new AppSettings
        {
            VpnGateways = "Proton 1=socks5h://127.0.0.1:18121\nOffice=socks5h://127.0.0.1:18199",
            ManagedVpnRoutes = [new ManagedVpnRoute { Name = "Proton 1", ConfigFileName = "proton-1.conf", Port = 18121, IsProtonPool = true, CurrentServer = "CA#1" }]
        };
        var probes = new List<Uri>();
        var manager = new VpnGatewayManager(
            settings,
            new SettingsService(Path.Combine(_root, "settings.json")),
            new Mock<ILoggerService>().Object,
            httpClient: null,
            storageRoot: Path.Combine(_root, "vpn"),
            wireProxyPath: Path.Combine(_root, "wireproxy.exe"),
            processStarter: _ => null,
            searchSystemPath: false)
        {
            HealthProbe = (proxy, token) =>
            {
                lock (probes)
                    probes.Add(proxy);
                return answer(token);
            }
        };
        _managers.Add(manager);
        return (manager, probes);
    }

    private static VpnServer Server(string name, string country, double score, int load) => new()
    {
        Provider = "Proton",
        Name = name,
        ExitCountry = country,
        EntryIp = "192.0.2.1",
        PublicKey = name + "-key",
        Score = score,
        Load = load
    };
}
