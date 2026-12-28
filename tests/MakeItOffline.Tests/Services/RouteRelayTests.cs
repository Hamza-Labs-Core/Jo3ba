using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>The relay a check reads its list through, with gateways on this computer that answer, refuse or go silent.</summary>
public sealed class RouteRelayTests : IAsyncDisposable
{
    private readonly List<FakeGateway> _gateways = [];

    private FakeGateway Gateway(string name, GatewayMode mode = GatewayMode.Answers)
    {
        var gateway = new FakeGateway(name) { Mode = mode };
        _gateways.Add(gateway);
        return gateway;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var gateway in _gateways)
            await gateway.DisposeAsync();
    }

    private static HttpClient ClientThrough(string endpoint) => new(new SocketsHttpHandler
    {
        Proxy = new WebProxy(endpoint.Replace("socks5h", "socks5")),
        UseProxy = true
    })
    { Timeout = TimeSpan.FromSeconds(20) };

    private static RouteRelay Relay(FakeGateway first, Func<bool, FakeGateway?> move) =>
        new(first.Address, (answered, _) => Task.FromResult(move(answered)?.Address), new Mock<ILoggerService>().Object, CancellationToken.None)
        {
            ConnectTimeout = TimeSpan.FromSeconds(1),
            SilenceTimeout = TimeSpan.FromMilliseconds(400)
        };

    [Fact]
    public async Task HandsConnectionsOnToTheRoute()
    {
        var one = Gateway("one");
        await using var relay = Relay(one, _ => throw new InvalidOperationException("must not move"));
        using var client = ClientThrough(relay.Endpoint);

        (await client.GetStringAsync("http://site.test/page1")).Should().Be("one:/page1");
        (await client.GetStringAsync("http://site.test/page2")).Should().Be("one:/page2");

        one.Targets.Should().OnlyContain(t => t == "site.test:80", "the name is looked up behind the VPN");
        relay.Moves.Should().Be(0);
    }

    [Fact]
    public async Task ARefusedConnectionContinuesOnTheNextRoute()
    {
        var one = Gateway("one");
        var two = Gateway("two");
        var answered = new List<bool>();
        await using var relay = Relay(one, a => { answered.Add(a); return two; });
        using (var client = ClientThrough(relay.Endpoint))
            (await client.GetStringAsync("http://site.test/page1")).Should().Be("one:/page1");

        one.Mode = GatewayMode.Refuses;
        using (var client = ClientThrough(relay.Endpoint))
            (await client.GetStringAsync("http://site.test/page2")).Should().Be("two:/page2", "the client never sees the failure");

        answered.Should().Equal(true);
        relay.Moves.Should().Be(1);
    }

    [Fact]
    public async Task OneRefusalIsTriedAgainOnTheSameRoute()
    {
        var one = Gateway("one");
        one.RefuseNext = 1;
        await using var relay = Relay(one, _ => throw new InvalidOperationException("must not move"));
        using var client = ClientThrough(relay.Endpoint);

        (await client.GetStringAsync("http://site.test/page1")).Should().Be("one:/page1");
    }

    [Fact]
    public async Task ASilentRouteIsLeftAndTheNextRequestIsAnswered()
    {
        var one = Gateway("one", GatewayMode.Silent);
        var two = Gateway("two");
        await using var relay = Relay(one, _ => two);
        using var client = ClientThrough(relay.Endpoint);

        // The connection is closed on the client, which asks again, as yt-dlp does
        (await client.GetStringAsync("http://site.test/page1")).Should().Be("two:/page1");
        relay.Moves.Should().Be(1);
    }

    [Fact]
    public async Task AQuietConnectionBetweenTwoPagesDoesNotLeaveTheRoute()
    {
        var one = Gateway("one");
        await using var relay = Relay(one, _ => throw new InvalidOperationException("must not move"));
        using var client = ClientThrough(relay.Endpoint);

        await client.GetStringAsync("http://site.test/page1");
        await Task.Delay(1000);
        (await client.GetStringAsync("http://site.test/page2")).Should().Be("one:/page2");

        relay.Moves.Should().Be(0);
    }

    [Fact]
    public async Task APageCutOffInTheMiddleEndsSoonSoThatItIsAskedForAgain()
    {
        var one = Gateway("one", GatewayMode.StopsMidway);
        await using var relay = Relay(one, _ => throw new InvalidOperationException("must not move"));
        using var client = ClientThrough(relay.Endpoint);

        await client.Invoking(c => c.GetStringAsync("http://site.test/page1")).Should().ThrowAsync<HttpRequestException>();
        one.Mode = GatewayMode.Answers;

        (await client.GetStringAsync("http://site.test/page1")).Should().Be("one:/page1");
    }

    [Fact]
    public async Task SeveralConnectionsFailingTogetherLeaveTheRouteOnce()
    {
        var one = Gateway("one", GatewayMode.Refuses);
        var two = Gateway("two");
        var moves = 0;
        await using var relay = Relay(one, _ => { Interlocked.Increment(ref moves); return two; });

        var pages = await Task.WhenAll(Enumerable.Range(1, 5).Select(async page =>
        {
            using var client = ClientThrough(relay.Endpoint);
            return await client.GetStringAsync($"http://site.test/{page}");
        }));

        pages.Should().OnlyContain(text => text.StartsWith("two:"));
        moves.Should().Be(1);
    }

    [Fact]
    public async Task WithNoRouteLeftConnectionsAreRefusedAndNothingGoesDirect()
    {
        var one = Gateway("one", GatewayMode.Refuses);
        var moves = 0;
        await using var relay = Relay(one, _ => { moves++; return null; });
        using var client = ClientThrough(relay.Endpoint);

        for (var attempt = 0; attempt < 3; attempt++)
            await client.Invoking(c => c.GetStringAsync("http://site.test/page1")).Should().ThrowAsync<HttpRequestException>();

        moves.Should().Be(1);
    }

    [Fact]
    public async Task DisposingTwiceIsHarmlessAndClosesTheAddress()
    {
        var relay = Relay(Gateway("one"), _ => null);
        await relay.DisposeAsync();
        await relay.DisposeAsync();

        using var client = ClientThrough(relay.Endpoint);
        await client.Invoking(c => c.GetStringAsync("http://site.test/page1")).Should().ThrowAsync<HttpRequestException>();
    }

    private (CheckRouteSession Session, Mock<IVpnGatewayManager> Vpn, AppSettings Settings, List<string[]> Leases) Session(
        bool proton, params (string Name, FakeGateway Gateway)[] routes)
    {
        var settings = new AppSettings
        {
            VpnGateways = string.Join("\n", routes.Select(r => $"{r.Name}=socks5h://127.0.0.1:{r.Gateway.Address.Port}")),
            ManagedVpnRoutes = routes.Select(r => new ManagedVpnRoute { Name = r.Name, IsProtonPool = proton }).ToList()
        };
        var leases = new List<string[]>();
        var vpn = new Mock<IVpnGatewayManager>();
        vpn.Setup(v => v.LeaseRouteAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<string> candidates, CancellationToken _) =>
            {
                leases.Add([.. candidates]);
                return new RouteLease(candidates[0], () => { });
            });
        vpn.Setup(v => v.EnsureRouteRunningAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((true, (string?)null));
        return (new CheckRouteSession(vpn.Object, settings, routes.Select(r => r.Name), "https://site.test", new Mock<ILoggerService>().Object), vpn, settings, leases);
    }

    [Fact]
    public async Task WhenNoConnectionWorksTheReasonNamesThemAndSaysWhatToDo()
    {
        var (session, vpn, settings, _) = Session(true, ("Proton 1", Gateway("one")), ("Proton 2", Gateway("two")));
        settings.ManagedVpnRoutes[0].CurrentServer = "GL#4";
        vpn.Setup(v => v.CheckRouteHealthAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("No answer through the route within 10 seconds.");

        (await session.NextAsync(CancellationToken.None)).Should().BeNull();

        session.GaveUp.Should().StartWith("ERROR: VPN route unavailable: 4 connections in a row did not work (Proton 1 (GL#4), Proton 2, ")
            .And.Contain("The last one: No answer through the route within 10 seconds.").And.Contain("internet connection");
    }

    [Fact]
    public async Task AConnectionThatWorksLeavesNoReasonToStop()
    {
        var (session, vpn, _, _) = Session(true, ("Proton 1", Gateway("one")), ("Proton 2", Gateway("two")));
        vpn.Setup(v => v.CheckRouteHealthAsync("Proton 1", It.IsAny<bool>(), It.IsAny<CancellationToken>())).ReturnsAsync("No answer.");

        (await session.NextAsync(CancellationToken.None)).Should().Be("Proton 2");

        session.GaveUp.Should().BeNull();
    }

    [Fact]
    public async Task AProtonConnectionThatWorkedTakesAnotherServerInsteadOfWaitingForABusyConnection()
    {
        var one = Gateway("one");
        var (session, vpn, settings, leases) = Session(true, ("Proton 1", one), ("Proton 2", Gateway("two")));
        settings.ManagedVpnRoutes[0].CurrentServer = "GL#4";
        vpn.Setup(v => v.RotateRouteAsync("Proton 1", false, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                one.Mode = GatewayMode.Answers;
                settings.ManagedVpnRoutes[0].CurrentServer = "SV#2";
            }).Returns(Task.CompletedTask);
        var notes = new List<string>();
        (await session.NextAsync(CancellationToken.None)).Should().Be("Proton 1");
        await using var relay = session.StartRelay(notes.Add, CancellationToken.None)!;
        using (var client = ClientThrough(relay.Endpoint))
            await client.GetStringAsync("http://site.test/page1");
        one.Mode = GatewayMode.Refuses;

        using (var client = ClientThrough(relay.Endpoint))
            (await client.GetStringAsync("http://site.test/page2")).Should().Be("one:/page2");

        leases.Should().HaveCount(2);
        leases[1].Should().Equal("Proton 1", "Proton 2");
        notes.Should().ContainSingle().Which.Should().Contain("Proton 1 (GL#4)").And.Contain("Proton 1 (SV#2)", "the connection keeps its name when its server changes");
    }

    [Fact]
    public async Task AWireGuardConnectionThatFailedGivesWayToAnother()
    {
        var (session, _, _, _) = Session(false, ("Home", Gateway("one", GatewayMode.Refuses)), ("Office", Gateway("two")));
        var notes = new List<string>();
        await session.NextAsync(CancellationToken.None);
        await using var relay = session.StartRelay(notes.Add, CancellationToken.None)!;
        using var client = ClientThrough(relay.Endpoint);

        (await client.GetStringAsync("http://site.test/page1")).Should().Be("two:/page1");

        session.Route.Should().Be("Office");
        notes.Should().ContainSingle().Which.Should().Contain("Home").And.Contain("on Office");
    }

    [Fact]
    public async Task ConnectionsThatNeverAnswerEndTheCheckAfterTheLimit()
    {
        var (session, vpn, _, leases) = Session(true, ("Proton 1", Gateway("one", GatewayMode.Refuses)));
        await session.NextAsync(CancellationToken.None);
        var notes = new List<string>();
        await using var relay = session.StartRelay(notes.Add, CancellationToken.None)!;
        using var client = ClientThrough(relay.Endpoint);

        await client.Invoking(c => c.GetStringAsync("http://site.test/page1")).Should().ThrowAsync<HttpRequestException>();

        leases.Should().HaveCount(session.MaxTries).And.HaveCount(3);
        vpn.Verify(v => v.RotateRouteAsync("Proton 1", false, nameof(YtDlpErrorType.VpnRouteUnavailable), It.IsAny<CancellationToken>()), Times.Exactly(3));
        notes[^1].Should().Contain("no other connection works");
        (await session.NextAsync(CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task AManualGatewayIsUsedAsItIs()
    {
        var (session, _, settings, _) = Session(false, ("Mine", Gateway("one")));
        settings.ManagedVpnRoutes = [];
        await session.NextAsync(CancellationToken.None);

        session.StartRelay(_ => { }, CancellationToken.None).Should().BeNull();
    }

    private enum GatewayMode
    {
        Answers,
        Refuses,
        Silent,
        StopsMidway
    }

    /// <summary>A SOCKS5 gateway that is also the site behind it: it answers a GET with its name and the path.</summary>
    private sealed class FakeGateway : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly string _name;
        private readonly Task _accepting;
        private int _refuseNext;

        public FakeGateway(string name)
        {
            _name = name;
            _listener.Start();
            _accepting = AcceptAsync();
        }

        public volatile GatewayMode Mode;

        public int RefuseNext { set => _refuseNext = value; }

        public ConcurrentQueue<string> Targets { get; } = new();

        public Uri Address => new($"socks5://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                    _ = ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token));
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var _ = client;
            try
            {
                var stream = client.GetStream();
                var head = new byte[2];
                await stream.ReadExactlyAsync(head, _stop.Token);
                await stream.ReadExactlyAsync(new byte[head[1]], _stop.Token);
                await stream.WriteAsync(new byte[] { 5, 0 }, _stop.Token);
                var request = new byte[5];
                await stream.ReadExactlyAsync(request, _stop.Token);
                var host = new byte[request[4] + 2];
                await stream.ReadExactlyAsync(host, _stop.Token);
                if (Mode == GatewayMode.Refuses || Interlocked.Decrement(ref _refuseNext) >= 0)
                {
                    await stream.WriteAsync(new byte[] { 5, 4, 0, 1, 0, 0, 0, 0, 0, 0 }, _stop.Token);
                    return;
                }

                Targets.Enqueue($"{Encoding.ASCII.GetString(host, 0, host.Length - 2)}:{host[^2] * 256 + host[^1]}");
                await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, _stop.Token);
                using var reader = new StreamReader(stream, Encoding.ASCII);
                while (await reader.ReadLineAsync(_stop.Token) is { } line)
                {
                    var path = line.Split(' ')[1];
                    while (!string.IsNullOrEmpty(await reader.ReadLineAsync(_stop.Token)))
                    {
                    }

                    if (Mode == GatewayMode.Silent)
                        continue;
                    var body = $"{_name}:{path}";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {(Mode == GatewayMode.StopsMidway ? 5000 : body.Length)}\r\n\r\n{body}"), _stop.Token);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _accepting;
        }
    }
}
