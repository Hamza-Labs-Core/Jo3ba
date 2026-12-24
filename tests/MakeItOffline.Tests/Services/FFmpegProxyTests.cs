using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Options;
using static MakeItOffline.Tests.Helpers.DownloadHarness;
using DownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// FFmpeg connects directly when it is given a proxy it does not know (anything but http://), and yt-dlp has it fetch some
/// formats: with such a proxy FFmpeg must not reach the network at all.
/// </summary>
public sealed class FFmpegProxyTests : IAsyncLifetime
{
    private const string Socks = "socks5h://proxy.invalid:1080";
    private const string Lock = "ffmpeg_i:-protocol_whitelist file,pipe,crypto,data";
    private DownloadHarness _harness = null!;

    public async Task InitializeAsync() => _harness = await CreateAsync();

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private void SetProxy(ProxyType type) =>
        _harness.Settings.Proxy = new ProxySettings { IsEnabled = true, ProxyType = type, Host = "proxy.invalid", Port = 1080 };

    private static DownloadProfile Own(string arguments) => new() { Name = "Own", CustomArguments = arguments };

    private static IReadOnlyList<string> Downloaders(IReadOnlyList<string> run) => All(run, "--downloader", "--external-downloader");

    [Theory]
    [InlineData(ProxyType.Socks4)]
    [InlineData(ProxyType.Socks4a)]
    [InlineData(ProxyType.Socks5)]
    [InlineData(ProxyType.Socks5h)]
    [InlineData(ProxyType.Https)]
    public async Task AProxyFFmpegIgnores_ShouldKeepFFmpegOffTheNetwork(ProxyType type)
    {
        SetProxy(type);

        await _harness.RunAsync();

        var run = _harness.Downloads.Single();
        All(run, "--downloader-args").Should().Equal(Lock);
        Downloaders(run).Should().Equal("m3u8:native", "rtmp:ffmpeg");
        run.Should().NotContain(a => a.Contains("[protocol", StringComparison.Ordinal), "yt-dlp downloads HLS itself");
        All(_harness.Fetches.Single(), "--downloader-args").Should().Equal(Lock);
    }

    [Theory]
    [InlineData("http://proxy.invalid:8080")]
    [InlineData("proxy.invalid:8080")]
    [InlineData("\"\"")]
    public async Task AProxyFFmpegUses_ShouldChangeNothing(string proxy)
    {
        await _harness.RunAsync(Own($"--proxy {proxy}"));

        _harness.Downloads.Single().Should().NotContain("--downloader-args").And.NotContain("--downloader");
    }

    [Fact]
    public async Task AnHttpProxyOfSettings_AndNoProxy_ShouldChangeNothing()
    {
        await _harness.RunAsync();
        SetProxy(ProxyType.Http);
        await _harness.RunAsync();

        _harness.Downloads.Should().HaveCount(2).And.OnlyContain(run => !run.Contains("--downloader-args") && !run.Contains("--downloader"));
    }

    [Theory]
    [InlineData("--proxy socks5://own.invalid:1080")]
    [InlineData("--prox=socks4://own.invalid:1080")]
    [InlineData("--proxy http://first.invalid:80 --proxy HTTP://own.invalid:80")]
    public async Task AProxyOfTheProfile_ShouldCount(string arguments)
    {
        SetProxy(ProxyType.Http);

        await _harness.RunAsync(Own(arguments));

        All(_harness.Downloads.Single(), "--downloader-args").Should().Equal(Lock);
    }

    [Fact]
    public async Task AnHttpProxyOfTheProfile_ShouldWinOverTheSocksProxyOfSettings()
    {
        SetProxy(ProxyType.Socks5);

        await _harness.RunAsync(Own("--proxy http://own.invalid:80"));

        _harness.Downloads.Single().Should().NotContain("--downloader-args");
    }

    [Fact]
    public async Task AProxyFromTheList_ShouldCount()
    {
        _harness.Settings.Proxy = new ProxySettings { IsEnabled = true, UseList = true, ProxyList = Socks };

        await _harness.RunAsync();

        Last(_harness.Downloads.Single(), "--proxy").Should().Be(Socks);
        All(_harness.Downloads.Single(), "--downloader-args").Should().Equal(Lock);
    }

    private static (IReadOnlyList<string> Arguments, IReadOnlyList<string> Notes) WithDownloader(string program, string? arguments, string proxy = "socks5h://me:secret@proxy.invalid:1080")
    {
        var options = new OptionSet { Proxy = proxy };
        new ExternalDownloader(program, arguments, IsStreamlink: false).Apply(options);
        var notes = VpnRoutes.ApplyToDownload(options, null, VpnRoutes.Direct);
        return (ProfileValidator.Tokenize(options.ToString()), notes);
    }

    [Theory]
    [InlineData("ffmpeg", "ffmpeg_i1:-re")]
    [InlineData("axel", null)]
    [InlineData("aria2c", "aria2c:-x 8")]
    public void AnotherDownloader_ShouldBeLeftOut_AndTheLogSaySo(string program, string? arguments)
    {
        var (run, notes) = WithDownloader(program, arguments);

        Downloaders(run).Should().Equal("m3u8:native", "rtmp:ffmpeg");
        All(run, "--downloader-args").Should().Equal(Lock);
        notes.Should().ContainSingle().Which.Should().Contain("socks5h://***@proxy.invalid:1080").And.Contain($"downloader {program} is left out").And.NotContain("secret");
    }

    [Fact]
    public void Curl_WhichUsesTheProxy_ShouldStay()
    {
        var (run, notes) = WithDownloader(Path.Combine("tools", "curl.exe"), "curl:--limit-rate 1M");

        Downloaders(run).Should().Equal(Path.Combine("tools", "curl.exe"), "m3u8:native", "rtmp:ffmpeg");
        All(run, "--downloader-args").Should().Equal("curl:--limit-rate 1M", Lock);
        notes.Should().BeEmpty();
    }

    [Fact]
    public void WithAnHttpProxy_AnyDownloaderShouldStay()
    {
        var (run, notes) = WithDownloader("aria2c", "aria2c:-x 8", "http://proxy.invalid:8080");

        Downloaders(run).Should().Equal("aria2c");
        All(run, "--downloader-args").Should().Equal("aria2c:-x 8");
        notes.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ProxyType.Socks5, "")]
    [InlineData(ProxyType.Http, "--proxy socks5://proxy.invalid:1080")]
    public async Task ADubbedTrack_ShouldKeepToTheProxyToo(ProxyType type, string arguments)
    {
        SetProxy(type);
        await _harness.RunAsync(Own(arguments));
        var main = _harness.Runner.DownloadCalls.Single().Options!;

        var dub = ProfileValidator.Tokenize(DownloadService.BuildDubOptions(main, "es", "Video.es.%(ext)s").ToString());

        Last(dub, "--proxy").Should().Be("socks5://proxy.invalid:1080");
        All(dub, "--downloader-args").Should().Equal(Lock);
        Downloaders(dub).Should().Equal("m3u8:native", "rtmp:ffmpeg");
    }

    [Theory]
    [InlineData("--format 22", "(22)[protocol^=http]")]
    [InlineData("-x", "(bestaudio/best)[protocol^=http]")]
    public async Task YoutubeDl_WhichHasNoSuchLimit_ShouldTakeOnlyFormatsItFetchesItself(string arguments, string format)
    {
        SetProxy(ProxyType.Socks5);
        await _harness.RunAsync(Own(arguments));

        var given = ProfileValidator.Tokenize(YoutubeDlOptions.Translate(_harness.Runner.DownloadCalls.Single().Options!, out var leftOut).ToString());

        Last(given, "--format", "-f").Should().Be(format);
        given.Should().NotContain("--external-downloader").And.NotContain("--external-downloader-args");
        leftOut.Should().NotContain(o => o.Contains("downloader", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFormatOnlyFFmpegCanFetch_ShouldFailWithWhatHelps(bool live)
    {
        SetProxy(ProxyType.Socks5);
        _harness.Details.IsLive = live;
        _harness.Download = (_, _, _) => new RunResult<string>(false,
            ["WARNING: ffmpeg does not support SOCKS proxies. Downloading is likely to fail.", "ERROR: ffmpeg exited with code 4294967274"], null!);

        var item = await _harness.RunAsync();

        item.Status.Should().Be(DownloadStatus.Failed);
        DownloadService.IsRetryableError(item.ErrorType).Should().BeFalse();
        item.ErrorMessage.Should().Contain("FFmpeg").And.Contain("socks5://proxy.invalid:1080").And.Contain("http://");
        item.ErrorMessage.Contains("Streamlink", StringComparison.Ordinal).Should().Be(live);
    }
}
