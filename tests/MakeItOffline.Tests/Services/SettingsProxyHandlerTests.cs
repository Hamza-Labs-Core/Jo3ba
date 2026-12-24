using System;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The app's own web requests through the proxy of Settings → Network, with real connections to a proxy on this computer.
/// The site's name cannot be looked up, so a request past the proxy fails.
/// </summary>
public sealed class SettingsProxyHandlerTests : IDisposable
{
    private const string Picture = "http://pictures.invalid/a.jpg";
    private readonly FakeProxyServer _server = new();
    private readonly AppSettings _settings = new() { VpnGateways = string.Empty };
    private readonly ProxyRotator _rotator = new();
    private readonly HttpClient _client;

    public SettingsProxyHandlerTests() => _client = new HttpClient(new SettingsProxyHandler(() => _settings, () => _rotator)) { Timeout = TimeSpan.FromSeconds(20) };

    public void Dispose()
    {
        _client.Dispose();
        _server.Dispose();
    }

    private string Address(string scheme, string login = FakeProxyServer.Login + "@") => $"{scheme}://{login}127.0.0.1:{_server.Port}";

    private void UseList(string list) => _settings.Proxy = new ProxySettings { IsEnabled = true, UseList = true, ProxyList = list };

    [Theory]
    [InlineData(ProxyType.Http, "http " + Picture)]
    [InlineData(ProxyType.Socks5, "socks5 pictures.invalid")]
    [InlineData(ProxyType.Socks5h, "socks5 pictures.invalid")]
    public async Task ARequest_ShouldGoThroughTheProxyWithItsLogin(ProxyType type, string request)
    {
        _settings.Proxy = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = type,
            Host = "127.0.0.1",
            Port = _server.Port,
            Username = "user",
            Password = "p@ss"
        };

        (await _client.GetStringAsync(Picture)).Should().Be(FakeProxyServer.Body);

        _server.Requests.Should().Equal(request);
    }

    [Theory]
    [InlineData("https", 0x16)]
    [InlineData("socks4a", 4)]
    public async Task TheOtherKinds_ShouldReachTheProxyInTheirOwnProtocol_NeverTheSite(string scheme, int firstByte)
    {
        UseList(Address(scheme));

        // The test's proxy does not speak them: it hangs up
        await _client.Invoking(c => c.GetStringAsync(Picture)).Should().ThrowAsync<HttpRequestException>();

        _server.FirstBytes.Should().NotBeEmpty().And.OnlyContain(b => b == firstByte);
    }

    [Fact]
    public async Task AListWithoutAProxyThatCanBeUsed_ShouldFailTheRequest()
    {
        UseList("nothing usable");
        (await _client.Invoking(c => c.GetStringAsync(Picture)).Should().ThrowAsync<HttpRequestException>())
            .WithMessage(Loc.T("Download.ProxyListNoUsableProxy"));

        UseList(Address("http"));
        _rotator.Rest(Address("http"), "RateLimited");
        (await _client.Invoking(c => c.GetStringAsync(Picture)).Should().ThrowAsync<HttpRequestException>())
            .WithMessage(Loc.T("Download.EveryProxyRestingNoCount"));

        _server.FirstBytes.Should().BeEmpty();
    }

    [Fact]
    public async Task AWebPictureOfAWindow_ShouldGoThroughTheProxy()
    {
        UseList(Address("http"));
        var before = AsyncImageLoader.ImageLoader.AsyncImageLoader;
        try
        {
            SettingsProxyHandler.UseForWindows(new SettingsProxyHandler(() => _settings, () => _rotator));
            try
            {
                await AsyncImageLoader.ImageLoader.AsyncImageLoader.ProvideImageAsync(Picture);
            }
            catch (Exception)
            {
                // What the proxy sends is no picture
            }
        }
        finally
        {
            AsyncImageLoader.ImageLoader.AsyncImageLoader = before;
        }

        _server.Requests.Should().Equal("http " + Picture);
    }

    [Fact]
    public async Task AChangeInSettings_ShouldCountForTheNextRequest()
    {
        UseList(Address("http"));
        await _client.GetStringAsync(Picture);
        UseList(Address("socks5"));
        await _client.GetStringAsync(Picture);

        _server.Requests.Should().Equal("http " + Picture, "socks5 pictures.invalid");
    }
}
