using System;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>The proxy list in turn, with blocked proxies resting like failed VPN servers.</summary>
public class ProxyRotatorTests
{
    private static readonly string[] Proxies = ["http://a:1", "http://b:2", "http://c:3"];
    private DateTime _now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    private ProxyRotator Create() => new(() => _now);

    [Fact]
    public void Next_HandsOutTheProxiesInTurn_AndStartsOverAfterTheLast()
    {
        var rotator = Create();

        new[] { rotator.Next(Proxies), rotator.Next(Proxies), rotator.Next(Proxies), rotator.Next(Proxies) }
            .Should().Equal("http://a:1", "http://b:2", "http://c:3", "http://a:1");
    }

    [Fact]
    public void Next_SkipsTheProxiesThisDownloadAlreadyTried()
    {
        var rotator = Create();

        rotator.Next(Proxies, ["http://a:1", "HTTP://B:2"]).Should().Be("http://c:3");
        rotator.Next(Proxies, Proxies).Should().BeNull();
    }

    [Fact]
    public void Next_SkipsARestingProxy_UntilItsRestIsOver()
    {
        var rotator = Create();
        rotator.Rest("http://a:1", "RateLimited").Should().Be(TimeSpan.FromMinutes(10));

        rotator.Next(Proxies).Should().Be("http://b:2");
        rotator.Next(Proxies).Should().Be("http://c:3");
        rotator.Next(Proxies).Should().Be("http://b:2", "a is still resting");

        _now += TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1);
        rotator.IsResting("http://a:1").Should().BeFalse();
        rotator.Next(Proxies).Should().Be("http://c:3");
        rotator.Next(Proxies).Should().Be("http://a:1");
    }

    [Fact]
    public void Rest_GrowsWithEachFailure_LikeAFailedVpnServer()
    {
        var rotator = Create();

        rotator.Rest("http://a:1", "AccessBlocked").Should().Be(TimeSpan.FromMinutes(10));
        rotator.Rest("http://a:1", "AccessBlocked").Should().Be(TimeSpan.FromMinutes(30));
        rotator.Rest("http://a:1", "AccessBlocked").Should().Be(TimeSpan.FromHours(2));
        rotator.Rest("http://a:1", "AccessBlocked").Should().Be(TimeSpan.FromHours(2));
    }

    [Fact]
    public void Next_IsNull_WhenEveryProxyRests_AndClearEndsTheRests()
    {
        var rotator = Create();
        foreach (var proxy in Proxies)
            rotator.Rest(proxy, "BotDetection");

        rotator.Next(Proxies).Should().BeNull();
        rotator.RestingCount(Proxies).Should().Be(3);

        rotator.Clear();
        rotator.Next(Proxies).Should().NotBeNull();
    }

    [Fact]
    public void Next_IsNull_ForAnEmptyList()
    {
        Create().Next([]).Should().BeNull();
    }
}
