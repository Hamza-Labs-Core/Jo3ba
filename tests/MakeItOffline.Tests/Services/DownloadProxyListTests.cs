using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using YoutubeDLSharp;
using UiDownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Downloads through the proxy list of Settings → Network: each new download takes the next proxy, a blocked proxy
/// rests and the download moves on, and VPN routes never go through a proxy. No network and no real yt-dlp.
/// </summary>
public sealed class DownloadProxyListTests : IDisposable
{
    private const string Url = "https://www.youtube.com/watch?v=wZDwbsrpICA";
    private const string First = "http://user:secret@one.invalid:8001";
    private const string Second = "socks5://two.invalid:1080";
    private readonly string _folder;
    private readonly AppSettings _settings;

    public DownloadProxyListTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "ProxyList", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        _settings = new AppSettings
        {
            DownloadFolder = _folder,
            YtDlpPath = "yt-dlp",
            FFmpegPath = "ffmpeg",
            KeepPartialDownloads = true,
            AutoResumeEnabled = true,
            Proxy = new ProxySettings { IsEnabled = true, UseList = true, ProxyList = $"{First}\n{Second}" }
        };
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }

    private DownloadService CreateService(FakeYtDlpRunner runner)
    {
        var repository = new Mock<IVideoRepository>();
        repository.Setup(x => x.GetByUrlAsync(It.IsAny<string>())).ReturnsAsync((Video?)null);
        repository.Setup(x => x.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video v) =>
        {
            v.Id = 1;
            return v;
        });
        repository.Setup(x => x.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => v);
        return new DownloadService(_settings, repository.Object, new Mock<ILoggerService>().Object, null, runner)
        {
            TartubeLibraryFolder = () => null
        };
    }

    private RunResult<string> Done() => new(true, [], Path.Combine(_folder, "Talk.mp4"));

    private static RunResult<string> Failed(params string[] lines) => new(false, lines, null!);

    [Fact]
    public async Task EachNewDownload_TakesTheNextProxy()
    {
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(Done()) };
        var service = CreateService(runner);

        (await service.DownloadVideoAsync(new DownloadItem { Url = Url })).Should().BeTrue();
        (await service.DownloadVideoAsync(new DownloadItem { Url = Url + "2" })).Should().BeTrue();
        (await service.DownloadVideoAsync(new DownloadItem { Url = Url + "3" })).Should().BeTrue();

        runner.DownloadCalls.Select(call => call.Options!.Proxy).Should().Equal(First, Second, First);
        runner.FetchCalls.Select(call => call.Options!.Proxy).Distinct().Should().Equal(First, Second);
        runner.FetchCalls[0].Options!.Proxy.Should().Be(First, "the page is loaded through the same proxy");
    }

    [Theory]
    [InlineData("ERROR: [youtube] wZDwbsrpICA: HTTP Error 429: Too Many Requests")]
    [InlineData("ERROR: [youtube] wZDwbsrpICA: Sign in to confirm you're not a bot")]
    [InlineData("ERROR: [youtube] wZDwbsrpICA: Unable to download video data: HTTP Error 403: Forbidden")]
    public async Task ABlockedProxy_Rests_AndTheDownloadMovesToTheNextProxy(string block)
    {
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) => Task.FromResult(options!.Proxy == First ? Failed(block) : Done())
        };
        var service = CreateService(runner);
        var item = new DownloadItem { Url = Url };

        (await service.DownloadVideoAsync(item)).Should().BeTrue();

        // A 403 first tries YouTube's fallback client through the same proxy
        runner.DownloadCalls.Select(call => call.Options!.Proxy).Distinct().Should().Equal(First, Second);
        runner.DownloadCalls[^1].Options!.Proxy.Should().Be(Second);
        item.Status.Should().Be(UiDownloadStatus.Complete);
        item.ActiveProxy.Should().BeNull("the proxy is only known while the download runs");
        service.ProxyRotator.IsResting(First).Should().BeTrue();
        service.ProxyRotator.IsResting(Second).Should().BeFalse();
    }

    [Fact]
    public async Task AFailureAnotherProxyWouldNotFix_EndsTheDownload_WithoutRestingTheProxy()
    {
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(Failed("ERROR: [youtube] wZDwbsrpICA: Video unavailable"))
        };
        var service = CreateService(runner);

        (await service.DownloadVideoAsync(new DownloadItem { Url = Url })).Should().BeFalse();

        runner.DownloadCalls.Select(call => call.Options!.Proxy).Distinct().Should().Equal(First);
        service.ProxyRotator.IsResting(First).Should().BeFalse();
    }

    [Fact]
    public async Task WhenEveryProxyIsBlocked_TheDownloadFails_AndNoPasswordIsShown()
    {
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) => Task.FromResult(
                Failed($"ERROR: [youtube] wZDwbsrpICA: HTTP Error 429: Too Many Requests via {options!.Proxy}"))
        };
        var service = CreateService(runner);
        var item = new DownloadItem { Url = Url };

        (await service.DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Select(call => call.Options!.Proxy).Distinct().Should().Equal(First, Second);
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.ErrorMessage.Should().StartWith("No proxy from the list worked: 2 were tried.");
        item.ErrorMessage.Should().NotContain("secret");
    }

    [Fact]
    public async Task WhenEveryProxyRests_NothingIsDownloaded_AndTheMessageSaysTryLater()
    {
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(Done()) };
        var service = CreateService(runner);
        service.ProxyRotator.Rest(First, "RateLimited");
        service.ProxyRotator.Rest(Second, "RateLimited");
        var item = new DownloadItem { Url = Url };

        (await service.DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().BeEmpty();
        item.ErrorMessage.Should().Contain("is resting").And.Contain("Try again later");
        item.ErrorType.Should().Be(YtDlpErrorType.NetworkError);
    }

    [Fact]
    public async Task AListWithoutAUsableProxy_FailsTheDownload_InsteadOfGoingOutWithoutAProxy()
    {
        _settings.Proxy.ProxyList = "not a proxy";
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(Done()) };
        var item = new DownloadItem { Url = Url };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().BeEmpty();
        item.ErrorMessage.Should().Contain("no usable proxy");
    }

    [Fact]
    public async Task ADownloadOnAVpnRoute_IgnoresTheProxyList()
    {
        _settings.VpnGateways = "Route=socks5h://127.0.0.1:18101";
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(Done()) };

        (await CreateService(runner).DownloadVideoAsync(new DownloadItem { Url = Url })).Should().BeTrue();

        runner.DownloadCalls.Single().Options!.Proxy.Should().Be("socks5h://127.0.0.1:18101");
    }

    [Fact]
    public async Task OneProxyMode_StillUsesTheOneProxy()
    {
        _settings.Proxy = new ProxySettings
        {
            IsEnabled = true,
            ProxyType = ProxyType.Socks5,
            Host = "single.invalid",
            Port = 1080,
            ProxyList = $"{First}\n{Second}"
        };
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(Done()) };

        (await CreateService(runner).DownloadVideoAsync(new DownloadItem { Url = Url })).Should().BeTrue();

        runner.DownloadCalls.Single().Options!.Proxy.Should().Be("socks5://single.invalid:1080");
    }

    [Fact]
    public async Task ListMode_DoesNotFallBackToTheOneProxy()
    {
        _settings.Proxy.ProxyType = ProxyType.Socks5;
        _settings.Proxy.Host = "single.invalid";
        _settings.Proxy.Port = 1080;
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(Done()) };

        (await CreateService(runner).DownloadVideoAsync(new DownloadItem { Url = Url })).Should().BeTrue();

        runner.DownloadCalls.Single().Options!.Proxy.Should().Be(First);
    }

    [Fact]
    public async Task NetworkOptions_ReachYtDlp_AndAProfilesExtraArgumentsWin()
    {
        _settings.Proxy = new ProxySettings();
        _settings.Network.SocketTimeoutSeconds = 30;
        _settings.Network.Retries = 4;
        _settings.Network.IpVersion = IpVersion.IPv4;
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(Done()) };
        var profile = new DownloadProfile { Name = "Own retries", CustomArguments = "--retries 7" };

        (await CreateService(runner).DownloadVideoAsync(new DownloadItem { Url = Url }, profile)).Should().BeTrue();

        var options = runner.DownloadCalls.Single().Options!;
        YtDlpArgs.Values(options, YtDlpArgs.SocketTimeout).Should().Equal("30");
        YtDlpArgs.Count(options, YtDlpArgs.ForceIpv4).Should().Be(1);
        YtDlpArgs.Values(options, YtDlpArgs.Retries).Should().Equal(new[] { "7" }, "the profile's own retries win and Settings adds none");
        YtDlpArgs.Values(runner.FetchCalls[0].Options!, YtDlpArgs.SocketTimeout).Should().Equal("30");
    }

    [Theory]
    [InlineData(YtDlpErrorType.RateLimited, true)]
    [InlineData(YtDlpErrorType.BotDetection, true)]
    [InlineData(YtDlpErrorType.AccessBlocked, true)]
    [InlineData(YtDlpErrorType.NetworkError, true)]
    [InlineData(YtDlpErrorType.VpnRouteUnavailable, true)]
    [InlineData(YtDlpErrorType.VideoUnavailable, false)]
    [InlineData(YtDlpErrorType.GeoBlocked, false)]
    [InlineData(YtDlpErrorType.FormatUnavailable, false)]
    public void ShouldRotateProxy_OnBlocksAndFailedConnectionsOnly(YtDlpErrorType errorType, bool rotates)
    {
        DownloadService.ShouldRotateProxy(errorType).Should().Be(rotates);
    }
}
