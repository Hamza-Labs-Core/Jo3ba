using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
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
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;
using UiDownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Downloads through VPN routes that fail: moving to another route without using up an attempt, failing fast,
/// keeping part files, and deciding success from the finished file instead of from what yt-dlp printed.
/// No network, no real VPN, no real yt-dlp or ffprobe: a fake runner and a fake media tool, files in a temp folder.
/// </summary>
public sealed class DownloadRouteFailureTests : IDisposable
{
    private const string Url = "https://www.youtube.com/watch?v=wZDwbsrpICA";
    private readonly string _folder;
    private readonly AppSettings _settings;
    private readonly Mock<ILoggerService> _logger = new();

    public DownloadRouteFailureTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "RouteFailures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        _settings = new AppSettings
        {
            DownloadFolder = _folder,
            MaxConcurrentDownloads = 3,
            YtDlpPath = "yt-dlp",
            FFmpegPath = "ffmpeg",
            KeepPartialDownloads = true,
            AutoResumeEnabled = true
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

    private static RunResult<string> Failed(params string[] lines) => new(false, lines, null!);

    private static readonly string[] SocksFailure =
    [
        YtDlpDiagnosticsTests.HostUnreachableWarning,
        YtDlpDiagnosticsTests.GaveUpError
    ];

    private DownloadService CreateService(FakeYtDlpRunner runner, IVpnGatewayManager? manager = null, Video? known = null)
    {
        var repository = new Mock<IVideoRepository>();
        repository.Setup(x => x.GetByUrlAsync(It.IsAny<string>())).ReturnsAsync(known);
        repository.Setup(x => x.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video v) =>
        {
            v.Id = 1;
            return v;
        });
        repository.Setup(x => x.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => v);
        return new DownloadService(_settings, repository.Object, _logger.Object, null, runner, manager)
        {
            TartubeLibraryFolder = () => null
        };
    }

    private string Gateways(int count)
    {
        _settings.VpnGateways = string.Join('\n', Enumerable.Range(1, count)
            .Select(index => $"Route {index}=socks5h://127.0.0.1:{18120 + index}"));
        return _settings.VpnGateways;
    }

    /// <summary>The file yt-dlp writes the final path into (--print-to-file after_move:filepath FILE).</summary>
    private static string FinalPathFile(OptionSet options) =>
        Regex.Match(options.ToString(), "--print-to-file after_move:filepath \"(?<file>[^\"]+)\"").Groups["file"].Value;

    private static RunResult<VideoData> Metadata(double seconds) =>
        new(true, [], new VideoData { Title = "Talk", Duration = (float)seconds });

    [Fact]
    public async Task RouteFailures_MoveToAnotherRoute_WithoutUsingUpTheThreeAttempts()
    {
        Gateways(5);
        var item = new DownloadItem { Url = Url };
        var order = VpnRoutes.Automatic(_settings.VpnGateways, item.QueueId);
        var good = order[3].Endpoint;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) => Task.FromResult(options!.Proxy == good
                ? new RunResult<string>(true, [], Path.Combine(_folder, "Talk.mp4"))
                : Failed(SocksFailure))
        };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeTrue();

        runner.DownloadCalls.Select(call => call.Options!.Proxy).Should().Equal(order.Take(4).Select(route => route.Endpoint));
        item.ActiveVpnRoute.Should().Be(order[3].Name);
        item.Status.Should().Be(UiDownloadStatus.Complete);
    }

    [Fact]
    public async Task WhenNoRouteWorks_ItFailsWithAClearMessage_AndDoesNotGoDirect()
    {
        Gateways(2);
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(Failed(SocksFailure)) };
        var item = new DownloadItem { Url = Url };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().HaveCount(2).And.OnlyContain(call => !string.IsNullOrEmpty(call.Options!.Proxy));
        item.ErrorType.Should().Be(YtDlpErrorType.VpnRouteUnavailable);
        DownloadService.IsRetryableError(item.ErrorType).Should().BeFalse("every route was already tried");
        item.ErrorMessage.Should().StartWith("No VPN route worked: Route ")
            .And.Contain("Not falling back to a direct connection")
            .And.Contain("timed out while downloading the video (gave up after 10 retries)");
        item.Status.Should().Be(UiDownloadStatus.Failed);
    }

    [Fact]
    public async Task ARouteFailure_KeepsThePartFiles_AndShowsTheFatalLineNotTheWarning()
    {
        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:18121";
        var part = Path.Combine(_folder, "Talk.f401.mp4");
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, output, _, _) =>
            {
                output!.Report($"[download] Destination: {part}");
                File.WriteAllBytes(part + ".part", new byte[300 * 1024]);
                return Task.FromResult(Failed(
                    YtDlpDiagnosticsTests.HostUnreachableWarning,
                    "WARNING: [youtube] " + YtDlpDiagnosticsTests.JsChallengeWarning,
                    YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = "Proton 1" };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeFalse();

        File.Exists(part + ".part").Should().BeTrue("the next route resumes it");
        item.PartialBytes.Should().Be(300 * 1024);
        item.PartialSummary.Should().StartWith("Partial: 300 KB");
        item.ErrorType.Should().Be(YtDlpErrorType.VpnRouteUnavailable);
        item.ErrorMessage.Should().NotStartWith("WARNING")
            .And.Contain("Connection through VPN route Proton 1 timed out while downloading the video (gave up after 10 retries). 300 KB kept for resume.")
            .And.Contain(YtDlpDiagnosticsTests.GaveUpError)
            .And.NotContain("Host unreachable', Socks5Error");
        item.Warnings.Should().Contain(YtDlpDiagnosticsTests.HostUnreachableWarning);
    }

    /// <summary>As in Tartube, the video keeps what the last download printed, not what one before it did.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailedDownload_ReplacesTheWarningsKeptOnTheVideo(bool warns)
    {
        var video = new Video { Id = 1, Url = Url, Title = "Talk", WarningMessage = "From an earlier download" };
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(warns
                ? Failed("WARNING: [generic] The page is slow", "ERROR: [generic] Unsupported page")
                : Failed("ERROR: [generic] Unsupported page"))
        };

        (await CreateService(runner, known: video).DownloadVideoAsync(new DownloadItem { Url = Url })).Should().BeFalse();

        video.ErrorMessage.Should().Contain("Unsupported page");
        if (warns)
            video.WarningMessage.Should().Contain("The page is slow").And.NotContain("Unsupported page").And.NotContain("earlier");
        else
            video.WarningMessage.Should().BeNull();
    }

    [Fact]
    public async Task TheNextRoute_ResumesFromThePartFiles()
    {
        Gateways(2);
        var item = new DownloadItem { Url = Url };
        var order = VpnRoutes.Automatic(_settings.VpnGateways, item.QueueId);
        var part = Path.Combine(_folder, "Talk.f401.mp4.part");
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) =>
            {
                if (options!.Proxy == order[0].Endpoint)
                {
                    File.WriteAllText(part, "half");
                    return Task.FromResult(Failed(SocksFailure));
                }

                // The second route sees the part file and is asked to continue it
                File.Exists(part).Should().BeTrue();
                options.ToString().Should().Contain("--continue");
                File.WriteAllText(final, "video");
                File.Delete(part);
                return Task.FromResult(new RunResult<string>(true, [], final));
            }
        };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeTrue();

        runner.DownloadCalls.Should().HaveCount(2);
    }

    [Fact]
    public void FailFastOptions_ArePassedToYtDlp_OnlyThroughARoute()
    {
        var routed = new OptionSet();
        VpnRoutes.Apply(routed, "Office=socks5h://127.0.0.1:18121", "Office");
        var direct = new OptionSet();
        VpnRoutes.Apply(direct, "Office=socks5h://127.0.0.1:18121", VpnRoutes.Direct);

        var text = routed.ToString();
        text.Should().Contain($"--socket-timeout {VpnRoutes.ProxiedSocketTimeoutSeconds}")
            .And.Contain($"-R {VpnRoutes.ProxiedRetries}")
            .And.Contain($"--fragment-retries {VpnRoutes.ProxiedFragmentRetries}")
            .And.Contain($"--extractor-retries {VpnRoutes.ProxiedExtractorRetries}");
        VpnRoutes.ProxiedSocketTimeoutSeconds.Should().BeLessThan(20, "yt-dlp's default of 20 s per read is what made dead routes slow");
        VpnRoutes.ProxiedRetries.Should().BeLessThan(10);
        direct.ToString().Should().NotContain("--socket-timeout").And.NotContain("-R ").And.NotContain("--fragment-retries");
    }

    [Fact]
    public async Task FailFastOptions_ReachBothTheMetadataFetchAndTheDownload()
    {
        Gateways(1);
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, [], Path.Combine(_folder, "Talk.mp4")))
        };

        await CreateService(runner).DownloadVideoAsync(new DownloadItem { Url = Url });

        runner.FetchCalls.Should().NotBeEmpty();
        runner.FetchCalls.Concat(runner.DownloadCalls).Should().OnlyContain(call =>
            call.Options!.ToString().Contains("--socket-timeout 15") && call.Options.ToString().Contains("--extractor-retries 1"));
    }

    [Fact]
    public async Task OnlyPartFilesLeft_IsAFailure_ClassifiedByTheFatalLine()
    {
        var part = Path.Combine(_folder, "Talk.f401.mp4");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata(100)),
            DownloadHandler = (_, _, output, _, _) =>
            {
                output!.Report($"[download] Destination: {part}");
                File.WriteAllBytes(part + ".part", new byte[1024]);
                return Task.FromResult(Failed(
                    YtDlpDiagnosticsTests.HostUnreachableWarning,
                    "[download] Got error: HTTP Error 503. Retrying fragment 12 (1/10)...",
                    "ERROR: [download] Got error: HTTP Error 503: Service Unavailable. Giving up after 10 retries"));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeFalse();

        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.ErrorType.Should().Be(YtDlpErrorType.YouTubeError);
        item.ErrorMessage.Should().StartWith("ERROR: [download] Got error: HTTP Error 503");
        File.Exists(part + ".part").Should().BeTrue();
    }

    [Fact]
    public async Task AFinalPathThatIsStillAPartFile_IsAFailure()
    {
        var part = Path.Combine(_folder, "Talk.f401.mp4.part");
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) =>
            {
                File.WriteAllText(part, "half");
                File.WriteAllText(FinalPathFile(options!), part);
                return Task.FromResult(Failed(YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeFalse();

        item.Status.Should().Be(UiDownloadStatus.Failed);
    }

    [Fact]
    public async Task ASubtitleFailureAlone_DownloadsTheVideoWithoutSubtitles()
    {
        _settings.Subtitle.AutoDownload = true;
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) => Task.FromResult(options!.ToString().Contains("--no-write-subs")
                ? new RunResult<string>(true, [], final)
                : Failed(YtDlpDiagnosticsTests.HostUnreachableWarning, YtDlpDiagnosticsTests.SubtitlesRateLimited))
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeTrue();

        runner.DownloadCalls.Should().HaveCount(2);
        item.Status.Should().Be(UiDownloadStatus.Complete);
        item.Warnings.Should().Contain("subtitles for 'en' couldn't be downloaded (HTTP 429)");
        item.ProgressInfo.Should().Be("Complete with warnings");
    }

    [Fact]
    public async Task ARouteThatStopsPassingData_IsLeftForAnotherRoute()
    {
        Gateways(2);
        var item = new DownloadItem { Url = Url };
        var order = VpnRoutes.Automatic(_settings.VpnGateways, item.QueueId);
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, ct, options) =>
            {
                if (options!.Proxy == order[0].Endpoint)
                    await Task.Delay(Timeout.Infinite, ct);
                return new RunResult<string>(true, [], Path.Combine(_folder, "Talk.mp4"));
            }
        };
        var service = CreateService(runner);
        service.StallLimit = TimeSpan.FromMilliseconds(300);
        service.StallCheckAfter = TimeSpan.FromMinutes(5);
        service.StallCheckInterval = TimeSpan.FromMilliseconds(50);

        var download = service.DownloadVideoAsync(item);
        (await download.WaitAsync(TimeSpan.FromSeconds(30))).Should().BeTrue();

        runner.DownloadCalls.Select(call => call.Options!.Proxy).Should().Equal(order[0].Endpoint, order[1].Endpoint);
        item.ActiveVpnRoute.Should().Be(order[1].Name);
    }

    [Fact]
    public async Task ARouteThatStopsAnsweringDuringTheDownload_IsLeftBeforeTheStallLimit()
    {
        Gateways(2);
        var item = new DownloadItem { Url = Url };
        var order = VpnRoutes.Automatic(_settings.VpnGateways, item.QueueId);
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(m => m.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync((true, null));
        var checks = 0;
        manager.Setup(m => m.CheckRouteHealthAsync(order[0].Name, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Interlocked.Increment(ref checks) == 1 ? null : "No answer through the route within 10 seconds.");
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, ct, options) =>
            {
                if (options!.Proxy == order[0].Endpoint)
                    await Task.Delay(Timeout.Infinite, ct);
                return new RunResult<string>(true, [], Path.Combine(_folder, "Talk.mp4"));
            }
        };
        var service = CreateService(runner, manager.Object);
        service.StallLimit = TimeSpan.FromMinutes(5);
        service.StallCheckAfter = TimeSpan.FromMilliseconds(100);
        service.StallCheckInterval = TimeSpan.FromMilliseconds(50);

        (await service.DownloadVideoAsync(item).WaitAsync(TimeSpan.FromSeconds(30))).Should().BeTrue();

        item.ActiveVpnRoute.Should().Be(order[1].Name);
        manager.Verify(m => m.RotateRouteAsync(order[0].Name, false, nameof(YtDlpErrorType.VpnRouteUnavailable), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ARouteThatFailsItsCheck_IsSkippedBeforeYtDlpRuns()
    {
        Gateways(2);
        var item = new DownloadItem { Url = Url };
        var order = VpnRoutes.Automatic(_settings.VpnGateways, item.QueueId);
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(m => m.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync((true, null));
        manager.Setup(m => m.CheckRouteHealthAsync(order[0].Name, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("No answer through the route within 10 seconds.");
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, [], Path.Combine(_folder, "Talk.mp4")))
        };

        (await CreateService(runner, manager.Object).DownloadVideoAsync(item)).Should().BeTrue();

        runner.FetchCalls.Concat(runner.DownloadCalls).Should().OnlyContain(call => call.Options!.Proxy == order[1].Endpoint);
        manager.Verify(m => m.RotateRouteAsync(order[0].Name, false, nameof(YtDlpErrorType.VpnRouteUnavailable), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ARouteThatCannotLoadTheVideoPage_DoesNotStartTheDownload()
    {
        Gateways(2);
        var item = new DownloadItem { Url = Url };
        var order = VpnRoutes.Automatic(_settings.VpnGateways, item.QueueId);
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, options, _) => Task.FromResult(options!.Proxy == order[0].Endpoint
                ? new RunResult<VideoData>(false, ["ERROR: [youtube] wZDwbsrpICA: Unable to download API page: " + YtDlpDiagnosticsTests.PageReadTimeout], null!)
                : Metadata(100)),
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, [], Path.Combine(_folder, "Talk.mp4")))
        };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeTrue();

        runner.DownloadCalls.Should().ContainSingle().Which.Options!.Proxy.Should().Be(order[1].Endpoint);
    }

    [Fact]
    public async Task APinnedProtonConnection_MovesToAnotherServer_WhenItsServerFails()
    {
        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:18121";
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(m => m.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync((true, null));
        manager.Setup(m => m.GetRoutes()).Returns([new ManagedVpnRoute { Name = "Proton 1", IsProtonPool = true, Port = 18121 }]);
        var calls = 0;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(Interlocked.Increment(ref calls) == 1
                ? Failed(SocksFailure)
                : new RunResult<string>(true, [], Path.Combine(_folder, "Talk.mp4")))
        };
        var item = new DownloadItem { Url = Url, VpnRoute = "Proton 1" };

        (await CreateService(runner, manager.Object).DownloadVideoAsync(item)).Should().BeTrue();

        runner.DownloadCalls.Should().HaveCount(2);
        manager.Verify(m => m.RotateRouteAsync("Proton 1", false, nameof(YtDlpErrorType.VpnRouteUnavailable), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("Proton 1")]
    [InlineData(null)]
    public async Task ATimeoutThatSettingsIgnore_ShouldSkipTheDownload_AndNotMoveTheRoute(string? pinned)
    {
        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:18121\nProton 2=socks5h://127.0.0.1:18122";
        _settings.Download.IgnoredMessages = "Read timed out";
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(m => m.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync((true, null));
        manager.Setup(m => m.LeaseRouteAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<string> routes, CancellationToken _) => new RouteLease(routes[0], () => { }));
        manager.Setup(m => m.GetRoutes()).Returns([new ManagedVpnRoute { Name = "Proton 1", IsProtonPool = true, Port = 18121 }]);
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(Failed(SocksFailure)) };
        var item = new DownloadItem { Url = Url, VpnRoute = pinned };

        (await CreateService(runner, manager.Object).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().ContainSingle();
        item.IgnoredError.Should().Contain("Read timed out");
        manager.Verify(m => m.RotateRouteAsync(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ARetryAfterAnIgnoredError_ShouldTryTheNextRoute_WhenTheFirstDoesNotStart()
    {
        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:18121\nProton 2=socks5h://127.0.0.1:18122";
        _settings.Download.IgnoredMessages = "Read timed out";
        var starts = 0;
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(m => m.LeaseRouteAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<string> routes, CancellationToken _) => new RouteLease(routes[0], () => { }));
        // The first run's route starts, the retry's first route does not
        manager.Setup(m => m.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++starts == 2 ? (false, "down") : (true, (string?)null));
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(Failed(SocksFailure)) };
        var item = new DownloadItem { Url = Url };
        var service = CreateService(runner, manager.Object);
        await service.DownloadVideoAsync(item);
        item.IgnoredError.Should().NotBeNull();

        await service.DownloadVideoAsync(item);

        starts.Should().Be(3, "a route that does not start is no ignored error");
        runner.DownloadCalls.Should().HaveCount(2);
    }

    [Fact]
    public async Task APinnedProtonConnection_StopsAtOnce_WhenItsStartFailsOnThisComputer()
    {
        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:18121";
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(m => m.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync((false, "The disk is full."));
        manager.Setup(m => m.GetRoutes()).Returns([new ManagedVpnRoute { Name = "Proton 1", IsProtonPool = true, Port = 18121, ServerUntried = true }]);
        var item = new DownloadItem { Url = Url, VpnRoute = "Proton 1" };

        (await CreateService(new FakeYtDlpRunner(), manager.Object).DownloadVideoAsync(item)).Should().BeFalse();

        manager.Verify(m => m.EnsureRouteRunningAsync("Proton 1", It.IsAny<CancellationToken>()), Times.Once);
        item.ErrorType.Should().Be(YtDlpErrorType.VpnRouteUnavailable);
    }

    [Fact]
    public async Task APinnedProtonConnection_StopsAtOnce_WhenItsStartFailsOnThisComputer()
    {
        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:18121";
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(m => m.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync((false, "The disk is full."));
        manager.Setup(m => m.GetRoutes()).Returns([new ManagedVpnRoute { Name = "Proton 1", IsProtonPool = true, Port = 18121, ServerUntried = true }]);
        var item = new DownloadItem { Url = Url, VpnRoute = "Proton 1" };

        (await CreateService(new FakeYtDlpRunner(), manager.Object).DownloadVideoAsync(item)).Should().BeFalse();

        manager.Verify(m => m.EnsureRouteRunningAsync("Proton 1", It.IsAny<CancellationToken>()), Times.Once);
        item.ErrorType.Should().Be(YtDlpErrorType.VpnRouteUnavailable);
    }

    [Fact]
    public async Task APinnedProtonConnection_StopsAfterThreeServers()
    {
        _settings.VpnGateways = "Proton 1=socks5h://127.0.0.1:18121";
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(m => m.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync((true, null));
        manager.Setup(m => m.GetRoutes()).Returns([new ManagedVpnRoute { Name = "Proton 1", IsProtonPool = true, Port = 18121 }]);
        var runner = new FakeYtDlpRunner { DownloadHandler = (_, _, _, _, _) => Task.FromResult(Failed(SocksFailure)) };
        var item = new DownloadItem { Url = Url, VpnRoute = "Proton 1" };

        (await CreateService(runner, manager.Object).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().HaveCount(DownloadService.MaxServersPerPinnedRoute);
        item.ErrorType.Should().Be(YtDlpErrorType.VpnRouteUnavailable);
        item.ErrorMessage.Should().Contain("Not falling back to a direct connection");
    }

    [Fact]
    public async Task OtherFailures_StillStopAfterThreeAttempts()
    {
        Gateways(5);
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(Failed("ERROR: [youtube] Sign in to confirm you're not a bot"))
        };
        var item = new DownloadItem { Url = Url };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().HaveCount(DownloadService.MaxAttemptsAcrossRoutes);
        item.ErrorType.Should().Be(YtDlpErrorType.BotDetection);
    }

    private static RunResult<VideoData> Offered(long bytes) => new(true, [], new VideoData
    {
        ID = "wZDwbsrpICA",
        Title = "Talk",
        Duration = 100,
        FormatID = "401",
        Formats = [new FormatData { FormatId = "401", FileSize = bytes }]
    });

    [Fact]
    public async Task AResumeOnTheNextRoute_AppendsToThePartFile_AndTheFileIsWhole()
    {
        Gateways(2);
        var item = new DownloadItem { Url = Url };
        var order = VpnRoutes.Automatic(_settings.VpnGateways, item.QueueId);
        var piece = Path.Combine(_folder, "Talk.f401.mp4");
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Offered(10)),
            DownloadHandler = (_, _, output, _, options) =>
            {
                output!.Report($"[download] Destination: {piece}");
                if (options!.Proxy == order[0].Endpoint)
                {
                    File.WriteAllText(piece + ".part", "01234");
                    return Task.FromResult(Failed(SocksFailure));
                }

                // Like yt-dlp's --continue: append what is missing to the part file, then rename it
                options.ToString().Should().Contain("--continue");
                var have = File.ReadAllText(piece + ".part");
                File.AppendAllText(piece + ".part", "0123456789"[have.Length..]);
                File.Move(piece + ".part", final);
                return Task.FromResult(new RunResult<string>(true, [], final));
            }
        };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeTrue();

        File.ReadAllText(final).Should().Be("0123456789");
    }

    [Fact]
    public async Task AFailedRun_StaysFailed_EvenWithAFinishedLookingFileOnDisk_AndKeepsItsPartFiles()
    {
        // yt-dlp exited with an error. Whatever it wrote, the download is not called complete from the file alone
        var final = Path.Combine(_folder, "Talk.mp4");
        var part = Path.Combine(_folder, "Talk.f251.webm.part");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata(100)),
            DownloadHandler = (_, _, output, _, options) =>
            {
                output!.Report($"[download] Destination: {part[..^".part".Length]}");
                File.WriteAllText(part, "audio piece");
                File.WriteAllText(final, "video");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(Failed(YtDlpDiagnosticsTests.HostUnreachableWarning, YtDlpDiagnosticsTests.SubtitlesRateLimited, YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner).DownloadVideoAsync(item)).Should().BeFalse();

        item.Status.Should().Be(UiDownloadStatus.Failed);
        File.Exists(part).Should().BeTrue("a failed download keeps its part files for the next attempt");
        File.Exists(final).Should().BeTrue();
    }
}
