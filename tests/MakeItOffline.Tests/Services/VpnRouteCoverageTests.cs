using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;
using static MakeItOffline.Tests.Helpers.DownloadHarness;

namespace MakeItOffline.Tests.Services;

/// <summary>Everything besides the video itself that is fetched for a download, or for a source, with a VPN route.</summary>
public sealed class VpnRouteCoverageTests : IAsyncLifetime
{
    private const string Lock = "ffmpeg_i:-protocol_whitelist file,pipe,crypto,data";
    private DownloadHarness _harness = null!;

    public async Task InitializeAsync() => _harness = await CreateAsync();

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task ADubbedTrack_ShouldKeepToTheRoute()
    {
        _harness.Settings.Download.DownloadDubs = true;
        _harness.Details.Formats =
        [
            new FormatData { FormatId = "1", VideoCodec = "none", AudioCodec = "opus", Language = "en", FormatNote = "original" },
            new FormatData { FormatId = "2", VideoCodec = "none", AudioCodec = "opus", Language = "es", FormatNote = "dubbed" }
        ];

        await _harness.RunAsync(route: Route);

        _harness.Downloads.Should().HaveCount(2);
        var dub = _harness.Downloads[1];
        All(dub, "-f", "--format").Should().Equal("(ba[language=es])" + VpnRoutes.ProxiedProtocols);
        Last(dub, "--proxy").Should().Be(RouteAddress);
        Last(dub, "--downloader", "--external-downloader").Should().Be("native");
        Last(dub, "--downloader-args").Should().Be(Lock);

        _harness.Downloads.Clear();
        await _harness.RunAsync(url: "https://www.youtube.com/watch?v=bbbbbbbbbbb");
        All(_harness.Downloads[1], "-f", "--format").Should().Equal("ba[language=es]");
    }

    [Fact]
    public async Task EveryRun_ShouldKeepYtDlpsFFmpegOffTheNetwork()
    {
        await _harness.RunAsync(route: Route);

        _harness.Fetches.Concat(_harness.Downloads).Should().NotBeEmpty().And.OnlyContain(run => Last(run, "--downloader-args") == Lock);

        _harness.Fetches.Clear();
        _harness.Downloads.Clear();
        await _harness.RunAsync();
        _harness.Fetches.Concat(_harness.Downloads).Should().NotBeEmpty().And.OnlyContain(run => !run.Contains("--downloader-args"));
    }

    [Fact]
    public async Task YoutubeDl_ShouldNotGetArgumentsItDoesNotKnow()
    {
        var options = new OptionSet();
        VpnRoutes.ApplyToDownload(options, _harness.Settings.VpnGateways, Route);

        using var prepared = YoutubeDlOptions.Prepare(options);

        prepared.Options.ToString().Should().NotContain("protocol_whitelist");
        prepared.LeftOut.Should().NotContain(o => o.Contains("downloader-args"));
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData("--check-all-formats")]
    [InlineData("--check-a")]
    public async Task CheckingAllFormats_ShouldBeLeftOut(string argument)
    {
        // It opens every format, also those only FFmpeg reads
        await _harness.RunAsync(new DownloadProfile { Name = "Own", CustomArguments = argument + " --no-mtime" }, Route);

        _harness.Downloads.Single().Should().Contain("--no-mtime").And.NotContain(argument);
        _harness.Terminal.Output.Should().Contain("--check-all-formats");
    }

    [Theory]
    [InlineData("--http-proxy http://1.2.3.4:80")]
    [InlineData("--http-proxy=http://1.2.3.4:80")]
    [InlineData("--https-proxy http://1.2.3.4:80")]
    [InlineData("--http-pro http://1.2.3.4:80")]
    [InlineData("--config 1.2.3.4")]
    public void StreamlinksOwnProxy_ShouldBeLeftOut(string argument)
    {
        var streamlink = new ExternalDownloader("streamlink", $"streamlink:{argument} --retry-streams 3", IsStreamlink: true);

        var (onRoute, leftOut) = streamlink.ForRoute();

        onRoute.StreamlinkCommand("https://example.org/live", RouteAddress).ArgumentList
            .Should().Equal("--http-proxy", RouteAddress, "--retry-streams", "3", "--stdout", "--", "https://example.org/live", "best");
        leftOut.Should().ContainSingle().Which.Should().StartWith("--");
        streamlink.StreamlinkCommand("https://example.org/live").ArgumentList.Should().Contain(a => a.Contains("1.2.3.4"), "without a route it is the user's choice");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ListingFormats_ShouldNotTakeAnotherProxy(bool subtitles)
    {
        var seen = Path.Combine(_harness.Folder, "arguments.txt");
        var ytDlp = Path.Combine(_harness.Folder, OperatingSystem.IsWindows() ? "yt-dlp.cmd" : "yt-dlp");
        await File.WriteAllTextAsync(ytDlp, OperatingSystem.IsWindows()
            ? $"@echo off\r\n>> \"{seen}\" echo %*\r\necho {{\"formats\":[]}}\r\n"
            : $"#!/bin/sh\necho \"$@\" >> '{seen}'\necho '{{\"formats\":[]}}'\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(ytDlp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _harness.Settings.YtDlpPath = ytDlp;
        const string Arguments = "--proxy http://1.2.3.4:80 --check-all-formats --no-mtime";
        if (subtitles)
            _harness.Settings.Download.SubtitleListingArguments = Arguments;
        else
            _harness.Settings.Download.FormatListingArguments = Arguments;

        await _harness.Service().ListFormatsAsync(new DownloadItem { Url = Url, VpnRoute = Route }, CancellationToken.None);

        (await File.ReadAllTextAsync(seen)).Should().Contain(RouteAddress).And.Contain("--no-mtime").And.NotContain("1.2.3.4").And.NotContain("--check-all-formats");
    }

    [Fact]
    public async Task Comments_ShouldUseTheRouteOfAppDefault()
    {
        var video = await VideoWithFileAsync();
        var runner = new FakeYtDlpRunner();

        await new VideoCommentsService(_harness.Videos, _harness.Settings, runner, null).FetchAsync(video);

        runner.DownloadCalls.Single().Options!.Proxy.Should().Be(RouteAddress);
    }

    [Fact]
    public async Task ARefresh_ShouldWriteItsFilesThroughTheRouteOfAppDefault_AndFetchNoPictureDirectly()
    {
        var downloaded = await VideoWithFileAsync();
        var picture = Path.Combine(_harness.Folder, "kept.jpg");
        var checkedOnly = new Video { Url = "https://www.youtube.com/watch?v=ccccccccccc", Title = "Checked", ThumbnailFilePath = picture, CreatedAt = DateTime.UtcNow };
        await _harness.Videos.AddAsync(checkedOnly);
        var subscriptions = new Mock<ISubscriptionService>();
        subscriptions.Setup(s => s.FetchVideoAsync(It.IsAny<string>(), It.IsAny<string?>()))
            .ReturnsAsync(new RunResult<VideoData>(true, [], new VideoData { Title = "New", Thumbnail = "https://example.com/a.jpg" }));
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, [], string.Empty)) };
        var direct = new List<string>();
        var service = new MetadataRefreshService(_harness.Videos, subscriptions.Object, _harness.Settings, runner, null,
            _ => Mock.Of<IOperationLog>(), (url, _) =>
            {
                direct.Add(url);
                return Task.FromResult(true);
            }, null);

        (await service.RefreshAsync([downloaded.Id, checkedOnly.Id], "Test")).Refreshed.Should().Be(2);

        runner.DownloadCalls.Single().Options!.Proxy.Should().Be(RouteAddress);
        direct.Should().BeEmpty();
        (await _harness.Videos.GetByIdAsync(checkedOnly.Id))!.ThumbnailUrl.Should().BeNull();
    }

    [Theory]
    [InlineData(null, RouteAddress)]
    [InlineData(VpnRoutes.Direct, null)]
    public async Task APlaylistsList_ShouldUseTheRouteOfAppDefault(string? route, string? proxy)
    {
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [],
                new VideoData { Title = "List", Entries = [new VideoData { ID = "a", Title = "One", Url = "https://www.youtube.com/watch?v=a" }] }))
        };
        var service = new PlaylistInfoService(runner, _harness.Logger, _harness.Settings);

        await service.GetPlaylistInfoAsync("https://www.youtube.com/playlist?list=PL1", route);
        await service.GetPlaylistVideosAsync("https://www.youtube.com/playlist?list=PL1", route);

        runner.FetchCalls.Should().HaveCount(2).And.OnlyContain(call => call.Options!.Proxy == proxy);
    }

    [Fact]
    public async Task ARouteThatDoesNotStart_ShouldNotBeLeft()
    {
        var gateways = new Mock<IVpnGatewayManager>();
        gateways.Setup(g => g.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync((false, "no key"));
        var service = new DownloadService(_harness.Settings, _harness.Videos, _harness.Logger, null, _harness.Runner, gateways.Object);

        (await service.UseRouteAsync(VpnRoutes.Direct, CancellationToken.None)).Should().Be(VpnRoutes.Direct);
        await service.Invoking(s => s.UseRouteAsync(null, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*VPN route unavailable*no key*");
    }

    private async Task<Video> VideoWithFileAsync()
    {
        var file = Path.Combine(_harness.Folder, "Talk.mp4");
        await File.WriteAllTextAsync(file, "video");
        var video = new Video { Url = Url, Title = "Talk", FilePath = file, Status = Avalonia.Models.Data.DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
        await _harness.Videos.AddAsync(video);
        return video;
    }
}
