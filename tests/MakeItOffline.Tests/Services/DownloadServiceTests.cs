using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
using DataDownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

public class DownloadServiceTests : IDisposable
{
    private readonly string _testDownloadFolder;
    private readonly AppSettings _testSettings;
    private readonly Mock<ILoggerService> _mockLogger;

    public DownloadServiceTests()
    {
        _testDownloadFolder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "DownloadService", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDownloadFolder);

        _testSettings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            MaxConcurrentDownloads = 3,
            YtDlpPath = "yt-dlp",
            FFmpegPath = "ffmpeg"
        };

        _mockLogger = new Mock<ILoggerService>();
    }

    [Fact]
    public void ExternalDownloader_UsesResolvedPathAndOneArgumentValue()
    {
        var path = Path.Combine(_testDownloadFolder, "my tools", "aria2c.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Environment.ProcessPath!, path);
        _testSettings.Download.ExternalDownloader = "aria2c";
        _testSettings.Download.Aria2Path = path;
        _testSettings.Download.ExternalDownloaderArgs = "aria2c:-x 8 -s 8";
        var service = CreateService();
        service.BuildOptionsFromProfile(null, null).ToString().Should()
            .Contain($"--downloader \"{path}\"").And.Contain("--downloader-args \"aria2c:-x 8 -s 8\"");
        var profile = new DownloadProfile { Name = "test", ExternalDownloader = "native" };
        service.BuildOptionsFromProfile(profile, null).ToString().Should().NotContain("--downloader");
        profile.ExternalDownloader = path;
        profile.ExternalDownloaderArgs = "aria2c:-x 4";
        service.BuildOptionsFromProfile(profile, null).ToString().Should()
            .Contain("aria2c:-x 4").And.NotContain("-s 8");
    }

    [Fact]
    public void ExternalDownloader_MissingOverrideFallsBackWithoutLeakingArguments()
    {
        _testSettings.Download.ExternalDownloader = Environment.ProcessPath;
        var profile = new DownloadProfile
        {
            Name = "test",
            ExternalDownloader = Path.Combine(_testDownloadFolder, "missing.exe"),
            ExternalDownloaderArgs = "secret-token"
        };
        CreateService().BuildOptionsFromProfile(profile, null).ToString().Should().NotContain("--downloader");
        _mockLogger.Invocations.Should().Contain(i => i.Method.Name == "LogWarning");
        _mockLogger.Invocations.SelectMany(i => i.Arguments).OfType<object[]>()
            .SelectMany(a => a).Should().NotContain("secret-token");
    }

    [Fact]
    public async Task LibraryFormats_UnavailableInheritedRouteShouldStopBeforeListing()
    {
        var repo = new Mock<IVideoRepository>();
        var item = new DownloadItem { Url = "https://example.invalid/library" };
        repo.Setup(r => r.GetDownloadDefaultsAsync(item.Url)).ReturnsAsync(new LibraryDownloadDefaults("Channel", "Unavailable", null, null));
        var service = CreateService(videoRepository: repo.Object);

        var (choices, error) = await service.ListFormatsAsync(item, CancellationToken.None);

        choices.Formats.Should().BeEmpty();
        error.Should().Contain("Unavailable");
        item.ActiveVpnRoute.Should().Be("Unavailable");
    }

    [Fact]
    public async Task LibraryFormats_ShouldUseTheNetworkSettingsAndTheSiteLogin()
    {
        var folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"formats-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var cookies = Path.Combine(folder, "site cookies.txt");
            await File.WriteAllTextAsync(cookies, "# Netscape HTTP Cookie File");
            var seen = Path.Combine(folder, "arguments.txt");
            var ytDlp = Path.Combine(folder, OperatingSystem.IsWindows() ? "yt-dlp.cmd" : "yt-dlp");
            await File.WriteAllTextAsync(ytDlp, OperatingSystem.IsWindows()
                ? $"@echo off\r\n> \"{seen}\" echo %*\r\necho {{\"formats\":[]}}\r\n"
                : $"#!/bin/sh\nfor a in \"$@\"; do echo \"$a\"; done > '{seen}'\necho '{{\"formats\":[]}}'\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(ytDlp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _testSettings.YtDlpPath = ytDlp;
            _testSettings.Network.Referer = "https://example.com/page";
            var logins = new Mock<ICredentialService>();
            logins.Setup(c => c.ExtractDomain(It.IsAny<string>())).Returns("example.com");
            logins.Setup(c => c.GetCredentialForDomainAsync("example.com"))
                .ReturnsAsync(new SiteCredential { SiteDomain = "example.com", Username = "", EncryptedPassword = "", UseCookies = true, CookiesFilePath = cookies });

            await CreateService(credentialService: logins.Object)
                .ListFormatsAsync(new DownloadItem { Url = "https://example.com/watch", VpnRoute = VpnRoutes.Direct }, CancellationToken.None);

            var arguments = await File.ReadAllTextAsync(seen);
            arguments.Should().Contain("site cookies.txt").And.Contain("--referer").And.Contain("-J").And.Contain("https://example.com/watch");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Each list is asked for with its own arguments; one run is enough when both have the same.</summary>
    [Theory]
    [InlineData("--geo-bypass", "--force-ipv4", 2)]
    [InlineData("--geo-bypass", " --geo-bypass ", 1)]
    [InlineData(null, "", 1)]
    [InlineData(null, "--force-ipv4", 2)]
    public async Task ListFormats_ShouldUseTheArgumentsOfEachList(string? forFormats, string? forSubtitles, int runs)
    {
        var folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"lists-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var seen = Path.Combine(folder, "arguments.txt");
            const string json = "{\"formats\":[{\"format_id\":\"22\",\"ext\":\"mp4\"}],\"subtitles\":{\"en\":[{\"ext\":\"vtt\"}]}}";
            var ytDlp = Path.Combine(folder, OperatingSystem.IsWindows() ? "yt-dlp.cmd" : "yt-dlp");
            await File.WriteAllTextAsync(ytDlp, OperatingSystem.IsWindows()
                ? $"@echo off\r\n>> \"{seen}\" echo %*\r\necho {json}\r\n"
                : $"#!/bin/sh\necho \"$*\" >> '{seen}'\necho '{json}'\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(ytDlp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _testSettings.YtDlpPath = ytDlp;
            _testSettings.Download.FormatListingArguments = forFormats;
            _testSettings.Download.SubtitleListingArguments = forSubtitles;

            var (choices, error) = await CreateService()
                .ListFormatsAsync(new DownloadItem { Url = "https://example.com/watch", VpnRoute = VpnRoutes.Direct }, CancellationToken.None);

            error.Should().BeNull();
            choices.Formats.Should().ContainSingle().Which.FormatId.Should().Be("22");
            choices.Subtitles.Should().ContainSingle().Which.LanguageCode.Should().Be("en");
            var lines = await File.ReadAllLinesAsync(seen);
            lines.Should().HaveCount(runs);
            if (runs == 2)
            {
                lines[0].Contains("--geo-bypass").Should().Be(forFormats != null);
                lines[0].Should().NotContain("--force-ipv4");
                lines[1].Should().Contain("--force-ipv4").And.NotContain("--geo-bypass");
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("https://example.com/a\" --exec \"calc", "-J --no-playlist --no-warnings -- \"https://example.com/a%22 --exec %22calc\"")]
    [InlineData("https://example.com/a\\", "-J --no-playlist --no-warnings -- \"https://example.com/a\"")]
    public void FormatListing_AddressCannotAddOptions(string url, string expected) =>
        FormatListingService.BuildArguments(url, null).Should().Be(expected);

    [Fact]
    public async Task ClassicDownload_FailureNeverReadsOrWritesLibrary()
    {
        var repo = new Mock<IVideoRepository>(MockBehavior.Strict);
        var service = CreateService(videoRepository: repo.Object);
        var item = new DownloadItem { Url = "https://example.org/one", SkipLibrary = true };
        await service.FillSourceAsync(item);
        (await service.DownloadVideoAsync(item)).Should().BeFalse();
        repo.VerifyNoOtherCalls();
    }

    [Fact]
    public void ExternalDownloader_StreamlinkUsesSeparateArgumentsAndNoShell()
    {
        _testSettings.Download.ExternalDownloader = "streamlink";
        _testSettings.Download.StreamlinkPath = Environment.ProcessPath;
        _testSettings.Download.ExternalDownloaderArgs = "streamlink:--http-header 'X-Test=hello world'";
        var resolved = ExternalDownloaderDetector.Resolve(_testSettings, null)!;
        resolved.IsStreamlink.Should().BeTrue();
        var start = resolved.StreamlinkCommand("https://example.org/?a=1&b=2");
        start.UseShellExecute.Should().BeFalse();
        start.ArgumentList.Should().Equal("--http-header", "X-Test=hello world", "--stdout", "--", "https://example.org/?a=1&b=2", "best");
    }

    [Fact]
    public void ExternalDownloader_RejectsArgumentsThatEscapeOptionQuoting()
    {
        _testSettings.Download.ExternalDownloader = Environment.ProcessPath;
        _testSettings.Download.ExternalDownloaderArgs = "value\" --exec unwanted";
        CreateService().BuildOptionsFromProfile(null, null).ToString().Should().NotContain("--exec").And.NotContain("--downloader-args");
    }

    [Fact]
    public void ExternalDownloader_ProfileOverridesAreCaseInsensitiveAndWhitespaceAware()
    {
        _testSettings.Download.ExternalDownloader = "aria2c";
        _testSettings.Download.Aria2Path = Environment.ProcessPath;
        _testSettings.Download.ExternalDownloaderArgs = "aria2c:-x 8";

        var nativeProfile = new DownloadProfile { Name = "Native", ExternalDownloader = "  Native  " };
        ExternalDownloaderDetector.Resolve(_testSettings, nativeProfile).Should().BeNull();

        var whitespaceProfile = new DownloadProfile { Name = "Inherit", ExternalDownloader = "   ", Aria2Path = "  ", ExternalDownloaderArgs = " " };
        var inherited = ExternalDownloaderDetector.Resolve(_testSettings, whitespaceProfile)!;
        inherited.Executable.Should().Be(Environment.ProcessPath);
        inherited.Arguments.Should().Be("aria2c:-x 8");

        var mixedCaseProfile = new DownloadProfile { Name = "Aria", ExternalDownloader = "Aria2c" };
        ExternalDownloaderDetector.Resolve(_testSettings, mixedCaseProfile)!.Executable.Should().Be(Environment.ProcessPath);
    }

    [Fact]
    public void ExternalDownloader_StreamlinkPropagatesProxyAndRejectsForbiddenArgsOrUnclosedQuotes()
    {
        _testSettings.Download.ExternalDownloader = "streamlink";
        _testSettings.Download.StreamlinkPath = Environment.ProcessPath;
        _testSettings.Download.ExternalDownloaderArgs = "streamlink:--retry-streams 3";

        var resolved = ExternalDownloaderDetector.Resolve(_testSettings, null)!;
        var cmd = resolved.StreamlinkCommand("https://example.org/live", "socks5h://127.0.0.1:1080");
        cmd.ArgumentList.Should().Equal("--http-proxy", "socks5h://127.0.0.1:1080", "--retry-streams", "3", "--stdout", "--", "https://example.org/live", "best");

        ProfileValidator.ValidateExternalDownloaderArgs("'unclosed", "streamlink").Should().NotBeNull();
        ProfileValidator.ValidateExternalDownloaderArgs("--output evil.ts", "streamlink").Should().NotBeNull();
        ProfileValidator.ValidateExternalDownloaderArgs("-- --bad", "streamlink").Should().NotBeNull();

        _testSettings.Download.ExternalDownloaderArgs = "streamlink:--output evil.ts";
        ExternalDownloaderDetector.Resolve(_testSettings, null)!.Arguments.Should().BeNull();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDownloadFolder))
        {
            try
            {
                Directory.Delete(_testDownloadFolder, true);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }

    private static Mock<IVideoRepository> CreateDefaultVideoRepositoryMock(Video? existingVideo = null)
    {
        var mock = new Mock<IVideoRepository>();
        mock.Setup(x => x.GetByUrlAsync(It.IsAny<string>()))
            .ReturnsAsync(existingVideo);
        mock.Setup(x => x.AddAsync(It.IsAny<Video>()))
            .ReturnsAsync((Video v) =>
            {
                if (v.Id == 0) v.Id = 1;
                return v;
            });
        mock.Setup(x => x.UpdateAsync(It.IsAny<Video>()))
            .ReturnsAsync((Video v) => v);
        return mock;
    }

    private DownloadService CreateService(
        AppSettings? settings = null,
        IVideoRepository? videoRepository = null,
        ICredentialService? credentialService = null,
        FakeYtDlpRunner? runner = null,
        IVpnGatewayManager? vpnGatewayManager = null,
        IProfileRepository? profileRepository = null)
    {
        return new DownloadService(
            settings ?? _testSettings,
            videoRepository ?? CreateDefaultVideoRepositoryMock().Object,
            _mockLogger.Object,
            credentialService,
            runner ?? new FakeYtDlpRunner(),
            vpnGatewayManager,
            profileRepository)
        {
            TartubeLibraryFolder = () => TartubeLibrary
        };
    }

    private static readonly string TartubeLibrary = Path.Combine(Path.GetTempPath(), "FakeTartubeLibrary");

    [Fact]
    public void VpnRoute_ShouldPreserveAudioOnlyFormatSelection()
    {
        var options = new OptionSet { ExtractAudio = true };

        VpnRoutes.ApplyToDownload(options, "Office=socks5h://127.0.0.1:1080", "Office");

        options.Format.Should().StartWith("(bestaudio/best)[protocol");
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenYouTubeBlocksRoute_ShouldCycleToAnotherGateway()
    {
        _testSettings.VpnGateways = "One=socks5h://127.0.0.1:18101\nTwo=socks5h://127.0.0.1:18102";
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc" };
        var routes = VpnRoutes.Automatic(_testSettings.VpnGateways, item.QueueId);
        var first = routes[0];
        var second = routes[1];
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) => Task.FromResult(options!.Proxy == first.Endpoint
                ? new RunResult<string>(false, ["ERROR: [youtube] Unable to download video data: HTTP Error 403: Forbidden"], null!)
                : new RunResult<string>(true, [], "video.mp4"))
        };

        (await CreateService(runner: runner).DownloadVideoAsync(item)).Should().BeTrue();

        runner.DownloadCalls.Select(call => call.Options!.Proxy).Should().Equal(first.Endpoint, first.Endpoint, second.Endpoint);
        item.ActiveVpnRoute.Should().Be(second.Name);
        item.Status.Should().Be(UiDownloadStatus.Complete);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenManagedRouteCannotStart_ShouldTryTheNextRoute()
    {
        _testSettings.VpnGateways = "One=socks5h://127.0.0.1:18101\nTwo=socks5h://127.0.0.1:18102";
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc" };
        var routes = VpnRoutes.Automatic(_testSettings.VpnGateways, item.QueueId);
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(service => service.EnsureRouteRunningAsync(routes[0].Name, It.IsAny<CancellationToken>()))
            .ReturnsAsync((false, "Gateway is down"));
        manager.Setup(service => service.EnsureRouteRunningAsync(routes[1].Name, It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, null));
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, [], "video.mp4"))
        };

        (await CreateService(runner: runner, vpnGatewayManager: manager.Object).DownloadVideoAsync(item)).Should().BeTrue();

        runner.DownloadCalls.Should().ContainSingle().Which.Options!.Proxy.Should().Be(routes[1].Endpoint);
        item.ActiveVpnRoute.Should().Be(routes[1].Name);
        manager.Verify(service => service.EnsureRouteRunningAsync(routes[0].Name, It.IsAny<CancellationToken>()), Times.Once);
        manager.Verify(service => service.EnsureRouteRunningAsync(routes[1].Name, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenYouTubeBlocksRoute_ShouldMarkItsServerBlocked()
    {
        _testSettings.VpnGateways = "One=socks5h://127.0.0.1:18101\nTwo=socks5h://127.0.0.1:18102";
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc" };
        var routes = VpnRoutes.Automatic(_testSettings.VpnGateways, item.QueueId);
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(service => service.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, null));
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) => Task.FromResult(options!.Proxy == routes[0].Endpoint
                ? new RunResult<string>(false, ["ERROR: [youtube] Sign in to confirm you're not a bot"], null!)
                : new RunResult<string>(true, [], "video.mp4"))
        };

        (await CreateService(runner: runner, vpnGatewayManager: manager.Object).DownloadVideoAsync(item)).Should().BeTrue();

        manager.Verify(service => service.RotateRouteAsync(
            routes[0].Name, true, nameof(YtDlpErrorType.BotDetection), It.IsAny<CancellationToken>()), Times.Once);
        manager.Verify(service => service.RotateRouteAsync(
            routes[1].Name, It.IsAny<bool>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenRouteCannotStart_ShouldSkipItsServerWithoutBlocking()
    {
        _testSettings.VpnGateways = "One=socks5h://127.0.0.1:18101\nTwo=socks5h://127.0.0.1:18102";
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc" };
        var routes = VpnRoutes.Automatic(_testSettings.VpnGateways, item.QueueId);
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(service => service.EnsureRouteRunningAsync(routes[0].Name, It.IsAny<CancellationToken>()))
            .ReturnsAsync((false, "Gateway is down"));
        manager.Setup(service => service.EnsureRouteRunningAsync(routes[1].Name, It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, null));
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, [], "video.mp4"))
        };

        (await CreateService(runner: runner, vpnGatewayManager: manager.Object).DownloadVideoAsync(item)).Should().BeTrue();

        manager.Verify(service => service.RotateRouteAsync(
            routes[0].Name, false, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenAPinnedRouteIsBlocked_ShouldStillMarkItsServerBlocked()
    {
        _testSettings.VpnGateways = "Pinned=socks5h://127.0.0.1:18101";
        var manager = new Mock<IVpnGatewayManager>();
        manager.Setup(service => service.EnsureRouteRunningAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((true, null));
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(
                false, ["ERROR: [youtube] Sign in to confirm you're not a bot"], null!))
        };
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = "Pinned" };

        (await CreateService(runner: runner, vpnGatewayManager: manager.Object).DownloadVideoAsync(item)).Should().BeFalse();

        manager.Verify(service => service.RotateRouteAsync(
            "Pinned", true, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=abc", YtDlpErrorType.BotDetection, true)]
    [InlineData("https://www.youtube.com/watch?v=abc", YtDlpErrorType.AccessBlocked, true)]
    [InlineData("https://www.youtube.com/watch?v=abc", YtDlpErrorType.RateLimited, true)]
    [InlineData("https://www.youtube.com/watch?v=abc", YtDlpErrorType.NetworkError, false)]
    [InlineData("https://www.youtube.com/watch?v=abc", YtDlpErrorType.VpnRouteUnavailable, false)]
    [InlineData("https://example.com/video", YtDlpErrorType.AccessBlocked, false)]
    public void IsServerBlock_ShouldOnlyCountYouTubeIpBlocks(string url, YtDlpErrorType errorType, bool expected)
    {
        DownloadService.IsServerBlock(url, errorType).Should().Be(expected);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenNamedRouteIsBlocked_ShouldKeepItPinned()
    {
        _testSettings.VpnGateways = "Pinned=socks5h://127.0.0.1:18101\nOther=socks5h://127.0.0.1:18102";
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(
                false, ["ERROR: [youtube] Sign in to confirm you're not a bot"], null!))
        };
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = "Pinned" };

        (await CreateService(runner: runner).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().ContainSingle().Which.Options!.Proxy.Should().Be("socks5h://127.0.0.1:18101");
        item.ActiveVpnRoute.Should().Be("Pinned");
        item.ErrorType.Should().Be(YtDlpErrorType.BotDetection);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenDirectIsSelected_ShouldNotUseTheAutomaticPool()
    {
        _testSettings.VpnGateways = "One=socks5h://127.0.0.1:18101";
        var runner = new FakeYtDlpRunner();
        var item = new DownloadItem { Url = "https://example.com/video", VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner: runner).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().ContainSingle().Which.Options!.Proxy.Should().BeNullOrEmpty();
        item.ActiveVpnRoute.Should().Be(VpnRoutes.Direct);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenAnotherSiteIsForbidden_ShouldNotCycleGateways()
    {
        _testSettings.VpnGateways = "One=socks5h://127.0.0.1:18101\nTwo=socks5h://127.0.0.1:18102";
        var runner = CreateRunnerThatIsRefused();
        var item = new DownloadItem { Url = "https://example.com/video" };

        (await CreateService(runner: runner).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().ContainSingle();
        item.ErrorType.Should().Be(YtDlpErrorType.AccessBlocked);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenEveryAutomaticRouteIsBlocked_ShouldStopAfterThree()
    {
        _testSettings.VpnGateways = string.Join('\n', Enumerable.Range(1, 4)
            .Select(index => $"Server {index}=socks5h://127.0.0.1:{18100 + index}"));
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(
                false, ["ERROR: [youtube] Sign in to confirm you're not a bot"], null!))
        };
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc" };

        (await CreateService(runner: runner).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().HaveCount(3);
        runner.DownloadCalls.Select(call => call.Options!.Proxy).Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Office=socks5h://192.0.2.1:1080")]
    [InlineData("Office=socks5h://127.0.0.1:1080\noffice=socks5h://127.0.0.1:1081")]
    public async Task DownloadVideoAsync_WithInvalidAssignedGateway_ShouldNotLaunchYtDlp(string gateways)
    {
        _testSettings.VpnGateways = gateways;
        var runner = new FakeYtDlpRunner();
        var item = new DownloadItem { Url = "https://example.com/video", VpnRoute = "Office" };

        (await CreateService(runner: runner).DownloadVideoAsync(item)).Should().BeFalse();

        runner.FetchCalls.Should().BeEmpty();
        runner.DownloadCalls.Should().BeEmpty();
        item.ErrorType.Should().Be(YtDlpErrorType.VpnRouteUnavailable);
    }

    #region Constructor & Configuration Tests

    [Fact]
    public void Constructor_ShouldCreateDownloadFolder()
    {
        var runner = new FakeYtDlpRunner();
        var service = CreateService(runner: runner);

        service.Should().NotBeNull();
        Directory.Exists(_testDownloadFolder).Should().BeTrue();
        runner.OutputFolder.Should().Be(_testDownloadFolder);
        runner.OutputFileTemplate.Should().Be("%(title)s.%(ext)s");
    }

    [Fact]
    public void Constructor_ShouldInitializeWithCorrectSettings()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            MaxConcurrentDownloads = 5,
            YtDlpPath = "/custom/yt-dlp",
            FFmpegPath = "/custom/ffmpeg"
        };
        var runner = new FakeYtDlpRunner();

        var service = CreateService(settings: settings, runner: runner);

        service.Should().NotBeNull();
        runner.YoutubeDLPath.Should().Be("/custom/yt-dlp");
        runner.FFmpegPath.Should().Be("/custom/ffmpeg");
    }

    [Fact]
    public void DownloadService_ShouldCreateDownloadFolderIfNotExists()
    {
        var nonExistentFolder = Path.Combine(_testDownloadFolder, "subfolder");
        var settings = new AppSettings { DownloadFolder = nonExistentFolder, MaxConcurrentDownloads = 3 };

        var service = CreateService(settings: settings);

        service.Should().NotBeNull();
        Directory.Exists(nonExistentFolder).Should().BeTrue();
    }

    [Fact]
    public void DownloadService_WithNestedPath_ShouldCreateFolderHierarchy()
    {
        var nestedFolder = Path.Combine(_testDownloadFolder, "subfolder", "nested");
        var settings = new AppSettings { DownloadFolder = nestedFolder, MaxConcurrentDownloads = 1 };

        var service = CreateService(settings: settings);

        service.Should().NotBeNull();
        Directory.Exists(nestedFolder).Should().BeTrue();
    }

    [Fact]
    public void Constructor_WithSubtitleSettings_ShouldInitializeCorrectly()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            Subtitle = new SubtitleSettings
            {
                AutoDownload = true,
                PreferredLanguages = new List<string> { "en", "es" },
                Format = SubtitleFormat.SRT,
                IncludeAutoGenerated = true,
                EmbedInVideo = true
            }
        };

        var service = CreateService(settings: settings);

        service.Should().NotBeNull();
        _mockLogger.Verify(x => x.LogInformation(
            It.Is<string>(s => s.Contains("Initializing DownloadService")),
            It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public void Constructor_WithSubtitleSettingsDisabled_ShouldInitializeCorrectly()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            Subtitle = new SubtitleSettings { AutoDownload = false }
        };

        var service = CreateService(settings: settings);

        service.Should().NotBeNull();
    }

    [Fact]
    public void Constructor_WithComplexSubtitleConfiguration_ShouldHandleAllOptions()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            Subtitle = new SubtitleSettings
            {
                AutoDownload = true,
                PreferredLanguages = new List<string> { "en", "es", "fr" },
                Format = SubtitleFormat.VTT,
                IncludeAutoGenerated = true,
                EmbedInVideo = true,
                ConvertToPreferredFormat = true,
                DownloadAllLanguages = false
            }
        };

        var service = CreateService(settings: settings);

        service.Should().NotBeNull();
    }

    [Fact]
    public void Constructor_WithDownloadAllLanguages_ShouldInitializeCorrectly()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            Subtitle = new SubtitleSettings
            {
                AutoDownload = true,
                DownloadAllLanguages = true,
                PreferredLanguages = new List<string> { "en" }
            }
        };

        var service = CreateService(settings: settings);

        service.Should().NotBeNull();
    }

    #endregion

    #region FetchVideoInfoAsync & CheckYtDlpAvailableAsync Tests

    [Fact]
    public async Task FetchVideoInfoAsync_WhenSuccessful_ShouldPopulateItemMetadata()
    {
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (url, opts, ct) => Task.FromResult(new RunResult<VideoData>(
                true,
                Array.Empty<string>(),
                new VideoData
                {
                    Title = "Awesome Video",
                    Thumbnail = "https://img.example.com/thumb.jpg",
                    Duration = 123,
                    Uploader = "Test Channel",
                    ViewCount = 999
                }))
        };
        var service = CreateService(runner: runner);
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc" };

        var result = await service.FetchVideoInfoAsync(item);

        result.Should().NotBeNull();
        item.Title.Should().Be("Awesome Video");
        item.ThumbnailUrl.Should().Be("https://img.example.com/thumb.jpg");
        item.Status.Should().Be(UiDownloadStatus.Queued);
        runner.FetchCalls.Should().ContainSingle(c => c.Options != null && !c.Options.ToString().Contains("player_client"));
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenYouTubeRefuses_ShouldUseTheFallbackClient()
    {
        var runner = CreateRunnerThatIsRefused();
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=abc" };

        (await CreateService(runner: runner).DownloadVideoAsync(item)).Should().BeTrue();

        runner.DownloadCalls.Should().HaveCount(2);
        item.Status.Should().Be(UiDownloadStatus.Complete);
        item.ProgressInfo.Should().Contain("low quality");
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenAnotherSiteRefuses_ShouldFail()
    {
        var runner = CreateRunnerThatIsRefused();
        var item = new DownloadItem { Url = "https://notyoutube.com/watch?v=abc" };

        (await CreateService(runner: runner).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().ContainSingle();
        item.ErrorMessage.Should().Be("ERROR: unable to download video data: HTTP Error 403: Forbidden");
        item.ErrorType.Should().Be(YtDlpErrorType.AccessBlocked);
    }

    [Theory]
    [InlineData(true, true, 2)]
    [InlineData(true, false, 2)]
    [InlineData(false, false, 2)]
    public async Task DownloadVideoAsync_RangeRejectedRestartsOnceWithoutResume(bool resume, bool recovers, int expectedAttempts)
    {
        _testSettings.AutoResumeEnabled = resume;
        var arguments = new List<string>();
        var finished = Path.Combine(_testDownloadFolder, "finished.mp4");
        await File.WriteAllTextAsync(finished, "keep");
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) =>
            {
                arguments.Add(options!.ToString());
                return Task.FromResult(arguments.Count == 2 && recovers
                    ? new RunResult<string>(true, [], finished)
                    : new RunResult<string>(false, ["WARNING: [youtube] Host unreachable",
                        "ERROR: unable to download video data: HTTP Error 416: Requested range not satisfiable"], null!));
            }
        };
        var service = CreateService(runner: runner);
        var result = await service.DownloadVideoAsync(new DownloadItem { Url = "https://example.com/range" });

        result.Should().Be(recovers);
        arguments.Should().HaveCount(expectedAttempts);
        arguments[0].Should().Contain("--continue", "the setting is only about what happens when the app starts");
        arguments.Last().Should().Contain("--no-continue").And.NotContain("--continue");
        (await File.ReadAllTextAsync(finished)).Should().Be("keep");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task DownloadVideoAsync_WhenStopped_ShouldHonorPartialFileSettings(
        bool keepPartialDownloads, bool autoResume)
    {
        _testSettings.KeepPartialDownloads = keepPartialDownloads;
        _testSettings.AutoResumeEnabled = autoResume;
        var video = new Video { Id = 1, Url = "https://example.com/video", Title = "Video" };
        var picture = Path.Combine(_testDownloadFolder, "Video.f401.mp4");
        var sound = Path.Combine(_testDownloadFolder, "Video.f258.m4a");
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, output, _, _) =>
            {
                File.WriteAllText(picture, "finished");
                File.WriteAllText(sound + ".part", "half");
                output!.Report($"[download] Destination: {picture}");
                output.Report($"[download] Destination: {sound}");
                throw new OperationCanceledException();
            }
        };
        var service = CreateService(runner: runner, videoRepository: CreateDefaultVideoRepositoryMock(video).Object);

        await service.DownloadVideoAsync(new DownloadItem { Url = video.Url });

        File.Exists(picture).Should().Be(keepPartialDownloads);
        File.Exists(sound + ".part").Should().Be(keepPartialDownloads);
        video.PartialFilePath.Should().Be(keepPartialDownloads ? sound + ".part" : null);

        await service.DownloadVideoAsync(new DownloadItem { Url = video.Url });

        var options = runner.DownloadCalls.Select(c => c.Options!.ToString()).ToList();
        options.Should().AllSatisfy(arguments =>
        {
            arguments.Should().Contain("--part").And.Contain("--progress");
            arguments.Should().Contain("--continue", "the setting is only about what happens when the app starts");
            arguments.Should().NotContain("--no-continue");
        });
    }

    private static FakeYtDlpRunner CreateRunnerThatIsRefused() => new()
    {
        DownloadHandler = (_, _, _, _, options) => Task.FromResult(options!.ToString().Contains("player_client=android")
            ? new RunResult<string>(true, [], "video.mp4")
            : new RunResult<string>(false, ["WARNING: old", "ERROR: unable to download video data: HTTP Error 403: Forbidden"], null!))
    };

    [Theory]
    [InlineData(null, false)]
    [InlineData("2025.10.22", false)]
    [InlineData("2025.11.12", true)]
    [InlineData("2026.11.23", true)]
    public async Task DownloadVideoAsync_ShouldOfferNodeWhenYtDlpKnowsTheOption(string? version, bool expected)
    {
        var runner = new FakeYtDlpRunner();
        _testSettings.Update.InstalledYtDlpVersion = version;

        await CreateService(runner: runner).DownloadVideoAsync(new DownloadItem { Url = "https://www.youtube.com/watch?v=abc" });

        runner.DownloadCalls.Single().Options!.ToString().Contains("--js-runtimes").Should().Be(expected);
        runner.FetchCalls.Single().Options!.ToString().Contains("--js-runtimes").Should().Be(expected);
    }

    [Fact]
    public async Task DownloadVideoAsync_ShouldShowSizeAndTheMeasuredSpeedAndRemainingTime()
    {
        var item = new DownloadItem { Url = "https://example.com/video" };
        var shown = new List<(double Speed, TimeSpan? Remaining)>();
        // The speed is measured on this clock, so a busy machine cannot stretch the half second between the reports
        var clock = new ManualClock();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, progress, _, _, _) =>
            {
                // yt-dlp claims 50 MiB/s (its average since the start), but 2 MiB arrive in half a second. On the
                // inline context each report is handled before Report returns, so the clock moves between them.
                progress!.Report(new DownloadProgress(DownloadState.Downloading, 0.25f, "40.00MiB", "50.00MiB/s", "00:01"));
                clock.Advance(TimeSpan.FromMilliseconds(500));
                progress.Report(new DownloadProgress(DownloadState.Downloading, 0.30f, "40.00MiB", "50.00MiB/s", "00:01"));
                lock (shown)
                    shown.Add((item.DownloadSpeedBytesPerSecond, item.EstimatedTimeRemaining));
                await Task.Yield();
                return new RunResult<string>(false, ["ERROR: stop"], null!);
            }
        };

        var service = CreateService(runner: runner);
        service.Time = clock;
        await InlineSynchronizationContext.RunAsync(() => service.DownloadVideoAsync(item));

        item.TotalBytes.Should().Be(40 * 1024 * 1024);
        var (speed, remaining) = shown.Should().ContainSingle().Subject;
        var arrived = 0.05 * 40 * 1024 * 1024;
        speed.Should().BeApproximately(arrived / 0.5, 1, "it is what arrived, not what yt-dlp claims");
        remaining.Should().NotBeNull();
        remaining!.Value.TotalSeconds.Should().BeApproximately(0.70 * 40 * 1024 * 1024 / speed, 1);
        item.DownloadSpeedBytesPerSecond.Should().Be(0, "a download that ended receives nothing");
    }

    [Fact]
    public void ParseYtDlpError_ShouldIgnoreWarnings()
    {
        DownloadService.ParseYtDlpError(["WARNING: connection 404 429", "ERROR: [vimeo] 1: The web client only works when logged-in."])
            .Should().Be(YtDlpErrorType.AuthRequired);
    }

    [Fact]
    public async Task FetchVideoInfoAsync_WhenFailed_ShouldSetFailedStatusAndReturnNull()
    {
        var service = CreateService();
        var item = new DownloadItem { Url = "https://invalid-test-url.example.com/video", Title = "Test" };

        var result = await service.FetchVideoInfoAsync(item);

        result.Should().BeNull();
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.ErrorMessage.Should().Be("Failed to fetch video info");
    }

    [Fact]
    public async Task FetchVideoInfoAsync_WhenCancelled_ShouldHandleCancellationGracefully()
    {
        var service = CreateService();
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=test", Title = "Test Video" };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await service.FetchVideoInfoAsync(item, cts.Token);

        result.Should().BeNull();
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task FetchVideoInfoAsync_WithNullUrl_ShouldHandleGracefully()
    {
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (url, _, _) =>
            {
                if (url == null) throw new ArgumentNullException(nameof(url));
                return Task.FromResult(new RunResult<VideoData>(false, Array.Empty<string>(), null!));
            }
        };
        var service = CreateService(runner: runner);
        var item = new DownloadItem { Url = null!, Title = "Test" };

        var result = await service.FetchVideoInfoAsync(item);

        result.Should().BeNull();
        item.Status.Should().Be(UiDownloadStatus.Failed);
    }

    [Fact]
    public async Task CheckYtDlpAvailableAsync_WhenRunnerReturnsResult_ShouldReturnTrue()
    {
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, Array.Empty<string>(), new VideoData()))
        };
        var service = CreateService(runner: runner);

        var result = await service.CheckYtDlpAvailableAsync();

        result.Should().BeTrue();
    }

    [Fact]
    public async Task CheckYtDlpAvailableAsync_WhenRunnerThrows_ShouldReturnFalse()
    {
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => throw new InvalidOperationException("yt-dlp not found")
        };
        var service = CreateService(runner: runner);

        var result = await service.CheckYtDlpAvailableAsync();

        result.Should().BeFalse();
    }

    #endregion

    #region DownloadVideoAsync Core Flow Tests

    [Fact]
    public async Task DownloadVideoAsync_WhenSuccessful_ShouldUpdateVideoEntityAndReportProgress()
    {
        var outputFile = Path.Combine(_testDownloadFolder, "Great Video.mp4");
        await File.WriteAllBytesAsync(outputFile, new byte[2048]);

        var mockRepo = CreateDefaultVideoRepositoryMock();
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(
                true,
                Array.Empty<string>(),
                new VideoData
                {
                    Title = "Great Video",
                    Extension = "mp4",
                    Format = "1080p",
                    Duration = 300,
                    Uploader = "Creator",
                    ViewCount = 12345,
                    LikeCount = 678,
                    Description = "Desc"
                })),
            DownloadHandler = (_, progress, output, _, _) =>
            {
                output?.Report("[download] 50.0%");
                progress?.Report(new DownloadProgress(DownloadState.Downloading, 0.5f, downloadSpeed: "2.0MiB/s"));
                return Task.FromResult(new RunResult<string>(true, Array.Empty<string>(), outputFile));
            }
        };

        var service = CreateService(videoRepository: mockRepo.Object, runner: runner);
        var item = new DownloadItem { Url = "https://example.com/great", Title = "Pending" };

        var success = await service.DownloadVideoAsync(item);

        success.Should().BeTrue();
        item.Title.Should().Be("Great Video");
        item.Status.Should().Be(UiDownloadStatus.Complete);
        item.Progress.Should().Be(100);
        item.ProgressInfo.Should().Be("Complete");
        item.CompletedDate.Should().NotBeNull();

        mockRepo.Verify(r => r.UpdateAsync(It.Is<Video>(v =>
            v.Status == DataDownloadStatus.Complete &&
            v.FilePath == outputFile &&
            v.FileSizeBytes == 2048 &&
            v.Title == "Great Video" &&
            v.Uploader == "Creator")), Times.AtLeastOnce);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenComplete_ShouldMarkTheVideoNew()
    {
        var outputFile = Path.Combine(_testDownloadFolder, "Fresh Video.mp4");
        await File.WriteAllBytesAsync(outputFile, new byte[16]);
        var mockRepo = CreateDefaultVideoRepositoryMock();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, Array.Empty<string>(), outputFile))
        };

        (await CreateService(videoRepository: mockRepo.Object, runner: runner)
            .DownloadVideoAsync(new DownloadItem { Url = "https://example.com/fresh" })).Should().BeTrue();

        mockRepo.Verify(r => r.UpdateAsync(It.Is<Video>(v =>
            v.Status == DataDownloadStatus.Complete && v.IsNew && v.NewSince != null)), Times.AtLeastOnce);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenItFails_ShouldNotMarkTheVideoNew()
    {
        var mockRepo = CreateDefaultVideoRepositoryMock();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(false, ["ERROR: Video unavailable"], null!))
        };

        await CreateService(videoRepository: mockRepo.Object, runner: runner)
            .DownloadVideoAsync(new DownloadItem { Url = "https://example.com/gone" });

        mockRepo.Verify(r => r.UpdateAsync(It.Is<Video>(v => v.IsNew)), Times.Never);
        mockRepo.Verify(r => r.UpdateAsync(It.Is<Video>(v =>
            v.Status == DataDownloadStatus.Failed && v.IsMissing && v.MissingDetectedAt != null &&
            v.MissingReason == MissingVideoDetector.UnavailableOnlineReason)), Times.AtLeastOnce);
    }

    [Fact]
    public async Task DownloadVideoAsync_SuccessfulRetryClearsMissingStateAndFailure()
    {
        var video = new Video
        {
            Id = 5,
            Url = "https://example.com/restored",
            Title = "Restored",
            Status = DataDownloadStatus.Failed,
            ErrorMessage = "[VideoUnavailable] Removed",
            IsMissing = true,
            MissingDetectedAt = DateTime.UtcNow,
            MissingReason = MissingVideoDetector.UnavailableOnlineReason
        };
        var output = Path.Combine(_testDownloadFolder, "Restored.mp4");
        await File.WriteAllBytesAsync(output, new byte[16]);
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, [], output))
        };
        var repo = CreateDefaultVideoRepositoryMock(video);
        var service = CreateService(videoRepository: repo.Object, runner: runner);

        (await service.DownloadVideoAsync(new DownloadItem { Url = video.Url })).Should().BeTrue();

        repo.Verify(r => r.UpdateAsync(It.Is<Video>(v =>
            v.Status == DataDownloadStatus.Complete && !v.IsMissing && v.MissingDetectedAt == null &&
            v.MissingReason == null && v.ErrorMessage == null)), Times.AtLeastOnce);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenCancelledBeforeAcquire_ShouldThrowOrReturnFalse()
    {
        var service = CreateService();
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=test", Title = "Test Video", Status = UiDownloadStatus.Queued };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        try
        {
            var result = await service.DownloadVideoAsync(item, cts.Token);
            result.Should().BeFalse();
        }
        catch (OperationCanceledException)
        {
            // SemaphoreSlim.WaitAsync throws OperationCanceledException when pre-cancelled
        }

        item.Status.Should().BeOneOf(UiDownloadStatus.Cancelled, UiDownloadStatus.Queued);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenCancelledMidDownload_ShouldSetCancelledStatusAndRespectKeepPartial()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            KeepPartialDownloads = false
        };
        var partialFile = Path.Combine(_testDownloadFolder, "cancelled.mp4.part");
        await File.WriteAllTextAsync(partialFile, "partial");

        var existingVideo = new Video
        {
            Id = 5,
            Url = "https://example.com/cancel-mid",
            Title = "Cancel Mid",
            PartialFilePath = partialFile,
            Status = DataDownloadStatus.Failed
        };
        var mockRepo = CreateDefaultVideoRepositoryMock(existingVideo);

        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, ct, _) => Task.FromException<RunResult<string>>(new OperationCanceledException(ct))
        };

        var service = CreateService(settings: settings, videoRepository: mockRepo.Object, runner: runner);
        var item = new DownloadItem { Url = existingVideo.Url, Title = existingVideo.Title };

        var result = await service.DownloadVideoAsync(item);

        result.Should().BeFalse();
        item.Status.Should().Be(UiDownloadStatus.Cancelled);
        item.ProgressInfo.Should().Be("Cancelled");
        File.Exists(partialFile).Should().BeFalse();
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenFailed_ShouldSetErrorMessageAndClassifyError()
    {
        var mockRepo = CreateDefaultVideoRepositoryMock();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(
                false,
                new[] { "ERROR: HTTP Error 429: Too Many Requests" },
                null!))
        };
        var service = CreateService(videoRepository: mockRepo.Object, runner: runner);
        var item = new DownloadItem { Url = "https://example.com/rate-limited", Title = "Test Video" };

        var result = await service.DownloadVideoAsync(item);

        result.Should().BeFalse();
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.ErrorMessage.Should().Contain("429");
        mockRepo.Verify(r => r.UpdateAsync(It.Is<Video>(v =>
            v.Status == DataDownloadStatus.Failed &&
            v.ErrorMessage != null &&
            v.ErrorMessage.Contains("[RateLimited]"))), Times.AtLeastOnce);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenRunnerThrowsException_ShouldCatchAndMarkFailed()
    {
        var mockRepo = CreateDefaultVideoRepositoryMock();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => throw new IOException("Disk full")
        };
        var service = CreateService(videoRepository: mockRepo.Object, runner: runner);
        var item = new DownloadItem { Url = "https://example.com/io-fail", Title = "IO Fail" };

        var result = await service.DownloadVideoAsync(item);

        result.Should().BeFalse();
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.ErrorMessage.Should().Contain("Disk full");
        item.ProgressInfo.Should().Be("Failed");
    }

    [Fact]
    public async Task DownloadVideoAsync_WithEmptyUrl_ShouldFail()
    {
        var service = CreateService();
        var item = new DownloadItem { Url = "", Title = "Test" };

        var result = await service.DownloadVideoAsync(item);

        result.Should().BeFalse();
        item.Status.Should().Be(UiDownloadStatus.Failed);
    }

    [Fact]
    public async Task DownloadVideoAsync_ConcurrentDownloads_ShouldRespectThrottle()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            MaxConcurrentDownloads = 2
        };

        int activeCount = 0;
        int maxObserved = 0;
        var twoActive = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, _, _) =>
            {
                var current = Interlocked.Increment(ref activeCount);
                int prevMax;
                do
                {
                    prevMax = maxObserved;
                    if (current <= prevMax) break;
                }
                while (Interlocked.CompareExchange(ref maxObserved, current, prevMax) != prevMax);

                if (current == 2)
                {
                    twoActive.TrySetResult(true);
                }

                await releaseGate.Task;
                Interlocked.Decrement(ref activeCount);
                return new RunResult<string>(false, new[] { "done" }, null!);
            }
        };

        var service = CreateService(settings: settings, runner: runner);
        var items = Enumerable.Range(1, 5)
            .Select(i => new DownloadItem { Url = $"https://example{i}.com/video", Title = $"Video {i}" })
            .ToArray();

        var tasks = items.Select(item => service.DownloadVideoAsync(item)).ToArray();

        // Wait until 2 downloads are concurrently executing inside the runner
        await TestWait.ForAsync(twoActive.Task);

        // Release all downloads
        releaseGate.TrySetResult(true);
        await Task.WhenAll(tasks);

        maxObserved.Should().Be(2, "throttle must limit concurrency to MaxConcurrentDownloads=2");
        items.Should().OnlyContain(i => i.Status == UiDownloadStatus.Failed);
    }

    #endregion

    #region Profile, Channel Organization & Authentication Tests

    [Fact]
    public async Task DownloadVideoAsync_WithChannel_ShouldOrganizeOutputIntoSanitizedChannelSubfolder()
    {
        var existingVideo = new Video
        {
            Id = 10,
            Url = "https://example.com/ch-video",
            Title = "Channel Video",
            Channel = new Channel { Id = 2, Name = "My:Bad/Channel*Name", Url = "https://example.com/@mychannel" }
        };
        var mockRepo = CreateDefaultVideoRepositoryMock(existingVideo);
        var runner = new FakeYtDlpRunner();
        var service = CreateService(videoRepository: mockRepo.Object, runner: runner);

        await service.DownloadVideoAsync(new DownloadItem { Url = existingVideo.Url, Title = existingVideo.Title });

        runner.DownloadCalls.Should().ContainSingle();
        var output = runner.DownloadCalls[0].Options?.Output;
        output.Should().NotBeNull();
        output.Should().Contain("My_Bad_Channel_Name");
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenChannelHasNoFolder_ShouldGoWhereItsOtherVideosAre()
    {
        var existingFolder = Path.Combine(_testDownloadFolder, "..", $"library-{Guid.NewGuid():N}", "Some Channel");
        var existingVideo = new Video
        {
            Id = 11,
            Url = "https://example.com/new-channel-video",
            Title = "New Channel Video",
            ChannelId = 4,
            Channel = new Channel { Id = 4, Name = "Some Channel", Url = "https://example.com/@some" }
        };
        var mockRepo = CreateDefaultVideoRepositoryMock(existingVideo);
        mockRepo.Setup(r => r.GetChannelFolderAsync(4, It.IsAny<string?>(), TartubeLibrary)).ReturnsAsync(existingFolder);
        var runner = new FakeYtDlpRunner();
        var service = CreateService(videoRepository: mockRepo.Object, runner: runner);

        await service.DownloadVideoAsync(new DownloadItem { Url = existingVideo.Url, Title = existingVideo.Title });

        runner.DownloadCalls.Should().ContainSingle();
        Path.GetDirectoryName(runner.DownloadCalls[0].Options?.Output).Should().Be(existingFolder);
    }

    [Fact]
    public async Task DownloadVideoAsync_WithVideoProfileAndCredentials_ShouldConfigureOptionSet()
    {
        var cookieFile = Path.Combine(_testDownloadFolder, "cookies.txt");
        await File.WriteAllTextAsync(cookieFile, "# Netscape HTTP Cookie File");

        var mockCreds = new Mock<ICredentialService>();
        mockCreds.Setup(c => c.ExtractDomain(It.IsAny<string>())).Returns("example.com");
        mockCreds.Setup(c => c.GetCredentialForDomainAsync("example.com")).ReturnsAsync(new SiteCredential
        {
            SiteDomain = "example.com",
            Username = "cookie-user",
            EncryptedPassword = string.Empty,
            UseCookies = true,
            CookiesFilePath = cookieFile
        });

        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            Download = new DownloadSettings { CookiesFromBrowser = "chrome", BrowserProfile = "Default" },
            Subtitle = new SubtitleSettings { AutoDownload = true, PreferredLanguages = new List<string> { "en" }, EmbedInVideo = true },
            Bandwidth = new BandwidthSettings { LimitEnabled = true, LimitKbps = 1024 }
        };

        var profile = new DownloadProfile
        {
            Id = 3,
            Name = "HD MP4",
            VideoQuality = "1080p",
            Format = "mp4",
            EmbedSubtitles = true,
            EmbedThumbnail = true,
            EmbedMetadata = true,
            OutputTemplate = "%(uploader)s/%(title)s.%(ext)s"
        };

        var runner = new FakeYtDlpRunner();
        var service = CreateService(settings: settings, credentialService: mockCreds.Object, runner: runner);

        await service.DownloadVideoAsync(new DownloadItem { Url = "https://example.com/hd", Title = "HD" }, profile);

        runner.DownloadCalls.Should().ContainSingle();
        var opts = runner.DownloadCalls[0].Options!;
        opts.Format.Should().Be("bestvideo[height<=1080]+bestaudio/best[height<=1080]");
        opts.MergeOutputFormat.Should().Be(DownloadMergeFormat.Mp4);
        opts.EmbedSubs.Should().BeTrue();
        opts.EmbedThumbnail.Should().BeTrue();
        opts.EmbedMetadata.Should().BeTrue();
        opts.CookiesFromBrowser.Should().BeNull("the login's cookies file wins over browser cookies for its site");
        opts.Cookies.Should().Be(cookieFile);
    }

    [Fact]
    public async Task DownloadVideoAsync_WithAudioOnlyProfileAndUserPassCredentials_ShouldConfigureAudioAndAuth()
    {
        var mockCreds = new Mock<ICredentialService>();
        mockCreds.Setup(c => c.ExtractDomain(It.IsAny<string>())).Returns("members.example.com");
        mockCreds.Setup(c => c.GetCredentialForDomainAsync("members.example.com")).ReturnsAsync(new SiteCredential
        {
            SiteDomain = "members.example.com",
            UseCookies = false,
            Username = "alice",
            EncryptedPassword = "enc"
        });
        mockCreds.Setup(c => c.DecryptPassword("enc")).Returns("secret123");

        var profile = new DownloadProfile
        {
            Id = 4,
            Name = "Audio Only",
            AudioOnly = true,
            AudioFormat = "mp3"
        };

        var runner = new FakeYtDlpRunner();
        var service = CreateService(credentialService: mockCreds.Object, runner: runner);

        await service.DownloadVideoAsync(new DownloadItem { Url = "https://members.example.com/pod", Title = "Podcast" }, profile);

        var opts = runner.DownloadCalls[0].Options!;
        opts.ExtractAudio.Should().BeTrue();
        opts.Username.Should().BeNull("the login goes in a config file, not on the command line");
        opts.Password.Should().BeNull();
        opts.ToString().Should().Contain("--config-locations").And.NotContain("secret123");
    }

    #endregion

    #region Which profile a download uses, and what it changes

    private static DownloadProfile Mp3Profile(int id = 50) => new()
    {
        Id = id,
        Name = "Audio Only (MP3)",
        AudioOnly = true,
        AudioFormat = "mp3",
        AudioQuality = "192",
        IsBuiltIn = true
    };

    private static DownloadProfile HdProfile(int id = 51) => new()
    {
        Id = id,
        Name = "720p",
        VideoQuality = "720",
        Format = "mkv",
        IsBuiltIn = true
    };

    private Video ExistingVideo(int id, Channel? channel = null) => new()
    {
        Id = id,
        Url = $"https://www.youtube.com/watch?v=profile{id:0000}",
        Title = $"Profile video {id}",
        ChannelId = channel?.Id,
        Channel = channel
    };

    private async Task<OptionSet> DownloadAsync(
        Video video,
        Mock<IVideoRepository>? repository = null,
        IProfileRepository? profiles = null,
        DownloadItem? item = null,
        AppSettings? settings = null)
    {
        var runner = new FakeYtDlpRunner();
        var service = CreateService(settings: settings, videoRepository: (repository ?? CreateDefaultVideoRepositoryMock(video)).Object,
            runner: runner, profileRepository: profiles);

        await service.DownloadVideoAsync(item ?? new DownloadItem { Url = video.Url, Title = video.Title });

        runner.DownloadCalls.Should().ContainSingle();
        return runner.DownloadCalls[0].Options!;
    }

    [Theory]
    [InlineData("https://www.youtube.com/@someone", false, false)]
    [InlineData("https://www.youtube.com/playlist?list=PL1", false, false)]
    [InlineData("https://www.youtube.com/@someone", true, true)]
    public async Task Download_OfAChannelOrPlaylistPage_ShouldNotMakeItAVideoOfTheLibrary(string url, bool outsideLibrary, bool downloads)
    {
        var runner = new FakeYtDlpRunner();
        var repository = CreateDefaultVideoRepositoryMock(ExistingVideo(65));
        repository.Setup(r => r.GetByUrlAsync(url)).ReturnsAsync((Video?)null);
        var item = new DownloadItem { Url = url, Title = "List", SkipLibrary = outsideLibrary };

        await CreateService(videoRepository: repository.Object, runner: runner).DownloadVideoAsync(item);

        runner.DownloadCalls.Should().HaveCount(downloads ? 1 : 0);
        repository.Verify(r => r.AddAsync(It.IsAny<Video>()), Times.Never());
        if (!downloads)
        {
            item.Status.Should().Be(MakeItOffline.Avalonia.Models.DownloadStatus.Failed);
            item.ErrorMessage.Should().Contain("Add it in Subscriptions");
        }
    }

    [Fact]
    public async Task Download_ShouldUseInheritedOptionsWithoutPinningTheFolderProfileToTheVideo()
    {
        var video = ExistingVideo(64);
        var repository = CreateDefaultVideoRepositoryMock(video);
        var profile = Mp3Profile();
        repository.Setup(r => r.GetDownloadDefaultsAsync(video.Url))
            .ReturnsAsync(new LibraryDownloadDefaults(null, "Direct", profile.Name, profile));
        var item = new DownloadItem { Url = video.Url, Title = video.Title };

        var options = await DownloadAsync(video, repository, item: item);

        options.ExtractAudio.Should().BeTrue();
        item.VpnRoute.Should().Be("Direct");
        item.ProfileName.Should().Be(profile.Name);
        video.DownloadProfileId.Should().BeNull();

        var explicitItem = new DownloadItem { Url = video.Url, VpnRoute = "My choice" };
        await CreateService(videoRepository: repository.Object).FillSourceAsync(explicitItem);
        explicitItem.VpnRoute.Should().Be("My choice");
    }

    [Fact]
    public async Task Download_WhenOnlyItsPlaylistHasAProfile_ShouldUseThePlaylistsProfile()
    {
        var video = ExistingVideo(20, new Channel { Id = 8, Name = "No profile", Url = "https://www.youtube.com/@noprofile" });
        var repository = CreateDefaultVideoRepositoryMock(video);
        repository.Setup(r => r.GetPlaylistProfileAsync(20)).ReturnsAsync(new PlaylistProfile("Lectures", Mp3Profile()));

        var options = await DownloadAsync(video, repository);

        options.ExtractAudio.Should().BeTrue();
        options.AudioFormat.Should().Be(AudioConversionFormat.Mp3);
    }

    [Fact]
    public async Task DescribeCommand_WithOnlyTheProfilesOptions_ShouldShowOnlyThem()
    {
        var profile = HdProfile();
        profile.CustomArguments = "-f 18";
        profile.OnlyCustomArguments = true;
        var video = ExistingVideo(31, new Channel { Id = 9, Name = "HD channel", Url = "https://www.youtube.com/@hd", DownloadProfile = profile });

        var command = await CreateService(videoRepository: CreateDefaultVideoRepositoryMock(video).Object).DescribeCommandAsync(video);

        command.Options.Should().Contain("-f \"18\"").And.Contain("HD channel").And.NotContain("height<=").And.NotContain("--write-thumbnail")
            .And.NotContain("--sub-langs");
    }

    [Fact]
    public async Task DescribeCommand_ShouldShowTheDownloadsOptions_WithSecretsHidden()
    {
        var profile = HdProfile();
        profile.CustomArguments = "--password hunter2 --add-headers \"Authorization: Bearer abc\" --no-simulate";
        var video = ExistingVideo(30, new Channel { Id = 9, Name = "HD channel", Url = "https://www.youtube.com/@hd", DownloadProfile = profile });
        var service = CreateService(videoRepository: CreateDefaultVideoRepositoryMock(video).Object);

        var command = await service.DescribeCommandAsync(video);

        command.ProfileName.Should().Be("720p");
        command.TestLeaks.Should().BeFalse();
        command.Options.Should().Contain("height<=720").And.Contain("hunter2");
        command.Shown.Should().Contain("--password ***").And.Contain("--add-headers ***").And.Contain("HD channel")
            .And.EndWith($"-- \"{video.Url}\"").And.NotContain("hunter2").And.NotContain("Bearer");
        command.TestArguments.Should().EndWith($"--simulate --no-download-archive -- \"{video.Url}\"");
        command.TestArguments.LastIndexOf(" --simulate", StringComparison.Ordinal)
            .Should().BeGreaterThan(command.TestArguments.IndexOf("--no-simulate", StringComparison.Ordinal), "yt-dlp uses the last of the two");
    }

    [Fact]
    public async Task DescribeSourceCommand_ShouldDownloadTheWholeChannel_WithItsProfileAndFolder()
    {
        var repository = CreateDefaultVideoRepositoryMock(ExistingVideo(33));
        repository.Setup(r => r.GetSourceDefaultsAsync(true, 9))
            .ReturnsAsync(new SourceDownloadDefaults("HD channel", "https://www.youtube.com/@hd", null, null, HdProfile(), null));
        var service = CreateService(videoRepository: repository.Object);

        var command = await service.DescribeSourceCommandAsync(isChannel: true, 9);

        command.ProfileName.Should().Be("720p");
        command.Shown.Should().Contain("height<=720").And.Contain("HD channel").And.EndWith("-- \"https://www.youtube.com/@hd\"");
        await FluentActions.Awaiting(() => service.DescribeSourceCommandAsync(isChannel: false, 1)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task DescribeCommand_WithYoutubeDl_ShouldShowWhatItIsGiven()
    {
        var video = ExistingVideo(32);
        var settings = new AppSettings { DownloadFolder = Path.GetTempPath(), YtDlpPath = "youtube-dl" };

        var command = await CreateService(settings, CreateDefaultVideoRepositoryMock(video).Object).DescribeCommandAsync(video);

        command.Program.Should().Be("youtube-dl");
        command.Options.Should().NotContain("--js-runtimes").And.NotContain("--print");
        command.TestArguments.Should().EndWith($"--simulate --download-archive \"\" -- \"{video.Url}\"");
    }

    [Fact]
    public async Task DescribeCommand_OnAVpnRouteOrAProxyList_ShouldNotAllowATest()
    {
        var video = ExistingVideo(31);
        var repository = CreateDefaultVideoRepositoryMock(video);
        repository.Setup(r => r.GetDownloadDefaultsAsync(video.Url)).ReturnsAsync(new LibraryDownloadDefaults(null, "Sweden", null, null));
        (await CreateService(videoRepository: repository.Object).DescribeCommandAsync(video)).TestLeaks.Should().BeTrue();

        var settings = new AppSettings { DownloadFolder = Path.GetTempPath(), Proxy = new ProxySettings { IsEnabled = true, UseList = true } };
        (await CreateService(settings, CreateDefaultVideoRepositoryMock(video).Object).DescribeCommandAsync(video)).TestLeaks.Should().BeTrue();
    }

    [Theory]
    [InlineData("--password a", "--password ***")]
    [InlineData("--passw \"a b\" -k", "--passw *** -k")]
    [InlineData("-p 'a b'", "-p ***")]
    [InlineData("--video-password=a", "--video-password=***")]
    [InlineData("--proxy http://me:secret@host:1", "--proxy http://***@host:1")]
    [InlineData("--format best -P x", "--format best -P x")]
    public void HideSecrets_ShouldReplaceOnlySecretValues(string arguments, string shown) =>
        DownloadService.HideSecrets(arguments).Should().Be(shown);

    [Fact]
    public async Task Download_WhenItsChannelAndPlaylistHaveProfiles_ShouldUseTheChannelsProfile()
    {
        var video = ExistingVideo(21, new Channel { Id = 9, Name = "HD channel", Url = "https://www.youtube.com/@hd", DownloadProfile = HdProfile() });
        var repository = CreateDefaultVideoRepositoryMock(video);
        repository.Setup(r => r.GetPlaylistProfileAsync(21)).ReturnsAsync(new PlaylistProfile("Lectures", Mp3Profile()));

        var options = await DownloadAsync(video, repository);

        options.ExtractAudio.Should().NotBe(true);
        options.Format.Should().Be("bestvideo[height<=720]+bestaudio/best[height<=720]");
        options.MergeOutputFormat.Should().Be(DownloadMergeFormat.Mkv);
    }

    [Fact]
    public async Task Download_WithAProfileChosenForTheItem_ShouldBeatTheChannelsProfile()
    {
        var video = ExistingVideo(22, new Channel { Id = 10, Name = "HD channel", Url = "https://www.youtube.com/@hd2", DownloadProfile = HdProfile() });
        var profiles = new Mock<IProfileRepository>();
        profiles.Setup(p => p.GetByIdAsync(50)).ReturnsAsync(Mp3Profile());

        var options = await DownloadAsync(video, profiles: profiles.Object,
            item: new DownloadItem { Url = video.Url, Title = video.Title, ProfileId = 50 });

        options.ExtractAudio.Should().BeTrue();
        options.AudioFormat.Should().Be(AudioConversionFormat.Mp3);
        options.ToString().Should().Contain("--audio-quality \"192K\"");
    }

    [Fact]
    public async Task Download_WhenTheChosenProfileWasDeleted_ShouldUseSettingsAndStillDownload()
    {
        var video = ExistingVideo(23);
        var profiles = new Mock<IProfileRepository>();
        profiles.Setup(p => p.GetByIdAsync(77)).ReturnsAsync((DownloadProfile?)null);
        var settings = new AppSettings { DownloadFolder = _testDownloadFolder, PreferredQuality = "480p" };

        var options = await DownloadAsync(video, profiles: profiles.Object, settings: settings,
            item: new DownloadItem { Url = video.Url, Title = video.Title, ProfileId = 77 });

        options.ExtractAudio.Should().NotBe(true);
        options.Format.Should().Be("bestvideo[height<=480]+bestaudio/best[height<=480]");
    }

    [Fact]
    public async Task Download_WithoutAChosenProfile_ShouldFollowSettingsEvenWhenADefaultProfileExists()
    {
        var video = ExistingVideo(24);
        var profiles = new Mock<IProfileRepository>();
        profiles.Setup(p => p.GetDefaultProfileAsync()).ReturnsAsync(new DownloadProfile
        {
            Id = 1,
            Name = "Best Quality",
            VideoQuality = "best",
            Format = "mp4",
            EmbedMetadata = true,
            IsBuiltIn = true,
            IsDefault = true
        });
        var settings = new AppSettings { DownloadFolder = _testDownloadFolder, PreferredQuality = "720p" };

        var options = await DownloadAsync(video, profiles: profiles.Object, settings: settings);

        options.Format.Should().Be("bestvideo[height<=720]+bestaudio/best[height<=720]");
        options.MergeOutputFormat.Should().NotBe(DownloadMergeFormat.Mp4);
        options.EmbedMetadata.Should().NotBe(true);
        profiles.Verify(p => p.GetDefaultProfileAsync(), Times.Never);
    }

    [Fact]
    public async Task Download_WithExtraArguments_ShouldPassThemToYtDlpButNeverForbiddenOnes()
    {
        var profile = new DownloadProfile
        {
            Id = 60,
            Name = "Mine",
            // Saved before the rules existed: the forbidden ones are left out with a warning
            CustomArguments = "--no-mtime --limit-rate 2M --exec \"rm x\" --sponsorblock-remove \"sponsor,intro\" -o x.%(ext)s"
        };
        var video = ExistingVideo(25, new Channel { Id = 11, Name = "Args", Url = "https://www.youtube.com/@args", DownloadProfile = profile });

        var arguments = (await DownloadAsync(video)).ToString();

        arguments.Should().Contain("--no-mtime").And.Contain("--limit-rate \"2M\"").And.Contain("--sponsorblock-remove \"sponsor,intro\"");
        arguments.Should().NotContain("--exec").And.NotContain("-o x.");
    }

    [Fact]
    public async Task Download_WithAProfileFileNameTemplate_ShouldStillGoIntoTheChannelsFolder()
    {
        var channelFolder = Path.Combine(_testDownloadFolder, "Library", "Lectures channel");
        var profile = new DownloadProfile { Id = 61, Name = "Dated", OutputTemplate = "%(upload_date)s %(title)s.%(ext)s" };
        var video = ExistingVideo(26, new Channel
        {
            Id = 12,
            Name = "Lectures channel",
            Url = "https://www.youtube.com/@lectures",
            DownloadFolder = channelFolder,
            DownloadProfile = profile
        });

        var options = await DownloadAsync(video);

        options.Output.Should().Be(Path.Combine(channelFolder, "%(upload_date)s %(title)s.%(ext)s"));
    }

    [Fact]
    public async Task Download_WithASavedTemplateThatHasFolders_ShouldIgnoreItAndUseTheChannelsFolder()
    {
        var channelFolder = Path.Combine(_testDownloadFolder, "Library", "Old profile channel");
        var profile = new DownloadProfile { Id = 62, Name = "Old", OutputTemplate = "%(uploader)s/%(title)s.%(ext)s" };
        var video = ExistingVideo(27, new Channel
        {
            Id = 13,
            Name = "Old profile channel",
            Url = "https://www.youtube.com/@old",
            DownloadFolder = channelFolder,
            DownloadProfile = profile
        });

        var options = await DownloadAsync(video);

        options.Output.Should().Be(Path.Combine(channelFolder, "%(title)s.%(ext)s"));
    }

    private Channel FolderChannel(int id, string name, DownloadProfile? profile = null, FileNameRules? fileNames = null) => new()
    {
        Id = id,
        Name = name,
        Url = $"https://www.youtube.com/@names{id}",
        DownloadFolder = Path.Combine(_testDownloadFolder, "Library", name),
        DownloadProfile = profile,
        FileNames = fileNames?.ToJson()
    };

    [Fact]
    public async Task Download_WithFileNamesInSettings_ShouldNameTheFileThatWay()
    {
        _testSettings.Download.FileNames = new FileNameRules { Template = "%(upload_date)s - %(title)s.%(ext)s", RestrictToAscii = true };
        var channel = FolderChannel(30, "Settings names");

        var options = await DownloadAsync(ExistingVideo(30, channel));

        options.Output.Should().Be(Path.Combine(channel.DownloadFolder!, "%(upload_date)s - %(title)s.%(ext)s"));
        YtDlpArgs.Count(options, "--restrict-filenames").Should().Be(1);
    }

    [Fact]
    public async Task Download_WithAProfileThatSetsFileNames_ShouldUseItsRulesInsteadOfSettings()
    {
        _testSettings.Download.FileNames = new FileNameRules { Template = "%(id)s.%(ext)s", WindowsSafe = true };
        var profile = new DownloadProfile { Id = 63, Name = "Short names", MaxFileNameLength = 40 };
        var channel = FolderChannel(31, "Profile names", profile);

        var options = await DownloadAsync(ExistingVideo(31, channel));

        options.Output.Should().Be(Path.Combine(channel.DownloadFolder!, FileNameTemplate.Default),
            "the profile's rules are used as a whole: its template is the default one");
        YtDlpArgs.Values(options, "--trim-filenames").Should().Equal("40");
        YtDlpArgs.Count(options, "--windows-filenames").Should().Be(0);
    }

    [Fact]
    public async Task Download_WithAChannelThatSetsFileNames_ShouldUseThemBeforeTheProfile()
    {
        var profile = new DownloadProfile { Id = 64, Name = "Dated", OutputTemplate = "%(upload_date)s %(title)s.%(ext)s" };
        var channel = FolderChannel(32, "Channel names", profile, new FileNameRules { Template = "%(channel)s - %(title)s.%(ext)s" });

        var options = await DownloadAsync(ExistingVideo(32, channel));

        options.Output.Should().Be(Path.Combine(channel.DownloadFolder!, "%(channel)s - %(title)s.%(ext)s"));
    }

    [Fact]
    public async Task Download_WithAPlaylistThatSetsFileNames_ShouldUseThemAndGiveYtDlpTheIndex()
    {
        var video = ExistingVideo(33, FolderChannel(33, "No names"));
        var repository = CreateDefaultVideoRepositoryMock(video);
        repository.Setup(r => r.GetPlaylistPlaceAsync(33)).ReturnsAsync(new PlaylistPlace(5, "Lectures", 4,
            new FileNameRules { Template = "%(playlist_index)03d - %(title)s.%(ext)s" }));

        var options = await DownloadAsync(video, repository);

        options.Output.Should().EndWith("%(playlist_index)03d - %(title)s.%(ext)s");
        YtDlpArgs.Values(options, "--parse-metadata").Should().Contain("4:%(playlist_index)s");
    }

    [Fact]
    public async Task Download_WithoutAnyFileNames_ShouldStillUseTheTitle()
    {
        var channel = FolderChannel(34, "Default names");

        var options = await DownloadAsync(ExistingVideo(34, channel));

        options.Output.Should().Be(Path.Combine(channel.DownloadFolder!, "%(title)s.%(ext)s"));
        var arguments = options.ToString();
        arguments.Should().NotContain("--restrict-filenames").And.NotContain("--trim-filenames").And.NotContain("--replace-in-metadata");
    }

    [Theory]
    [InlineData("mp3", AudioConversionFormat.Mp3)]
    [InlineData("m4a", AudioConversionFormat.M4a)]
    [InlineData("opus", AudioConversionFormat.Opus)]
    [InlineData("best", AudioConversionFormat.Best)]
    public async Task Download_WithAnAudioOnlyProfile_ShouldAskForItsAudioFormat(string format, AudioConversionFormat expected)
    {
        var profile = new DownloadProfile { Id = 63, Name = "Audio", AudioOnly = true, AudioFormat = format };
        var video = ExistingVideo(28, new Channel { Id = 14, Name = "Audio", Url = "https://www.youtube.com/@audio", DownloadProfile = profile });

        var options = await DownloadAsync(video);

        options.ExtractAudio.Should().BeTrue();
        options.AudioFormat.Should().Be(expected);
    }

    #endregion

    #region Error Classification Tests

    [Theory]
    [InlineData("Sign in to confirm you're not a bot", YtDlpErrorType.BotDetection, false)]
    [InlineData("HTTP Error 429: Too Many Requests", YtDlpErrorType.RateLimited, true)]
    [InlineData("This is a private video", YtDlpErrorType.AuthRequired, false)]
    [InlineData("Video is not available in your country", YtDlpErrorType.GeoBlocked, false)]
    [InlineData("Video unavailable: removed by uploader", YtDlpErrorType.VideoUnavailable, false)]
    [InlineData("ERROR: [youtube] This video has been removed by the channel owner", YtDlpErrorType.VideoUnavailable, false)]
    [InlineData("ERROR: [youtube:tab] This channel does not exist", YtDlpErrorType.ChannelUnavailable, false)]
    [InlineData("ERROR: [youtube:tab] Playlist does not exist", YtDlpErrorType.PlaylistUnavailable, false)]
    [InlineData("ERROR: [youtube] Unable to download video data: HTTP Error 403: Forbidden", YtDlpErrorType.AccessBlocked, false)]
    [InlineData("ERROR: [youtube] Your IP address has been banned", YtDlpErrorType.AccessBlocked, false)]
    [InlineData("ERROR: [youtube] Unable to download video data: HTTP Error 404: Not Found", YtDlpErrorType.YouTubeError, true)]
    [InlineData("ERROR: [youtube] Unable to download video data: HTTP Error 503: Service Unavailable", YtDlpErrorType.YouTubeError, true)]
    [InlineData("Connection timed out while reading socket", YtDlpErrorType.NetworkError, true)]
    [InlineData("Requested format is not available", YtDlpErrorType.FormatUnavailable, false)]
    [InlineData("Unsupported URL: bad://link", YtDlpErrorType.ExtractorError, false)]
    [InlineData("Something completely unexpected", YtDlpErrorType.Unknown, true)]
    [InlineData("ERROR: [youtube] abc: This video is unavailable", YtDlpErrorType.VideoUnavailable, false)]
    [InlineData("ERROR: [youtube] abc: This video isn't available anymore", YtDlpErrorType.VideoUnavailable, false)]
    [InlineData("ERROR: [youtube] abc: This video isn’t available anymore", YtDlpErrorType.VideoUnavailable, false)]
    [InlineData("ERROR: [youtube] abc: Video unavailable. This content isn't available.", YtDlpErrorType.VideoUnavailable, false)]
    [InlineData("ERROR: [youtube] abc: This video is not available", YtDlpErrorType.VideoUnavailable, false)]
    [InlineData("ERROR: [youtube] abc: The uploader has not made this video available in your country", YtDlpErrorType.GeoBlocked, false)]
    [InlineData("ERROR: Conversion failed!", YtDlpErrorType.ConversionFailed, false)]
    [InlineData("ERROR: Postprocessing: Error opening output files", YtDlpErrorType.ConversionFailed, false)]
    public void ParseYtDlpError_AndIsRetryableError_ShouldClassifyAccurately(
        string message,
        YtDlpErrorType expectedType,
        bool expectedRetryable)
    {
        var errorType = DownloadService.ParseYtDlpError(new[] { message });

        errorType.Should().Be(expectedType);
        DownloadService.IsRetryableError(errorType).Should().Be(expectedRetryable);
    }

    [Theory]
    [InlineData("ERROR: Conversion failed!", @"O:\Talk.webm", true)]
    [InlineData("ERROR: Conversion failed!", @"O:\Talk.mp4", true)]
    [InlineData("ERROR: Conversion failed!", @"O:\Talk.mkv", false)]
    [InlineData("ERROR: Conversion failed!", null, false)]
    [InlineData("ERROR: [youtube] HTTP Error 403", @"O:\Talk.webm", false)]
    public void IsMergeFailure_ShouldBeAFailedMergeNotYetIntoMkv(string error, string? mergedInto, bool expected)
    {
        DownloadService.IsMergeFailure([error], mergedInto).Should().Be(expected);
    }

    [Theory]
    [InlineData("ERROR: Conversion failed!", @"O:\Talk.mkv", true)]
    [InlineData("ERROR: Conversion failed!", @"O:\Talk.webm", true)]
    [InlineData("ERROR: Conversion failed!", null, false)]
    [InlineData("ERROR: [youtube] HTTP Error 403", @"O:\Talk.mkv", false)]
    public void IsMergeFailure_WithReusedParts_ShouldRetryEvenIntoMkv(string error, string? mergedInto, bool expected)
    {
        // Parts left by an unfinished download are cut short and fail in every container, MKV too
        DownloadService.IsMergeFailure([error], mergedInto, reusedParts: true).Should().Be(expected);
    }

    [Theory]
    [InlineData(@"O:\Talk ｜ حلقة 29.f401.mp4", true)]
    [InlineData(@"O:\Talk.f251-3.webm", true)]
    [InlineData(@"O:\Talk.f137.mp4", true)]
    [InlineData(@"O:\Talk.mp4", false)]
    [InlineData(@"O:\Talk.en.srt", false)]
    [InlineData(@"O:\Talk.info.json", false)]
    public void IsFormatPart_ShouldOnlyMatchPerFormatParts(string path, bool expected)
    {
        DownloadService.IsFormatPart(path).Should().Be(expected);
    }

    [Fact]
    public void ParseYtDlpError_WhenNullOrEmpty_ShouldReturnUnknown()
    {
        DownloadService.ParseYtDlpError(null).Should().Be(YtDlpErrorType.Unknown);
        DownloadService.ParseYtDlpError(Array.Empty<string>()).Should().Be(YtDlpErrorType.Unknown);
    }

    [Theory]
    [InlineData("My Video", "https://www.youtube.com/watch?v=abc123", "My Video")]
    [InlineData("Loading...", "https://www.youtube.com/watch?v=abc123&list=PL1", "www.youtube.com/abc123")]
    [InlineData("Fetching video info...", "https://vimeo.com/123456", "vimeo.com/123456")]
    [InlineData("", "", "Download")]
    public void GetInitialTerminalTitle_ShouldAvoidLoadingPlaceholder(string title, string url, string expected)
    {
        var item = new DownloadItem { Title = title, Url = url };
        DownloadService.GetInitialTerminalTitle(item).Should().Be(expected);
    }

    #endregion

    #region Resume Capability Tests

    [Fact]
    public async Task DownloadVideoAsync_WithPartialFile_ShouldDetectAndResume()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            AutoResumeEnabled = true,
            KeepPartialDownloads = true
        };
        var partialFilePath = Path.Combine(_testDownloadFolder, "test-video.mp4.part");
        await File.WriteAllTextAsync(partialFilePath, "partial content");

        var existingVideo = new Video
        {
            Id = 1,
            Url = "https://example.com/test-video",
            Title = "Test Video",
            Status = DataDownloadStatus.Failed,
            PartialFilePath = partialFilePath,
            CreatedAt = DateTime.UtcNow
        };
        var mockVideoRepository = CreateDefaultVideoRepositoryMock(existingVideo);

        var service = CreateService(settings: settings, videoRepository: mockVideoRepository.Object);
        var item = new DownloadItem { Url = existingVideo.Url, Title = existingVideo.Title, Status = UiDownloadStatus.Queued };

        await service.DownloadVideoAsync(item);

        mockVideoRepository.Verify(x => x.UpdateAsync(
            It.Is<Video>(v => v.Status == DataDownloadStatus.Downloading || v.Status == DataDownloadStatus.Failed)),
            Times.AtLeastOnce);
        _mockLogger.Verify(x => x.LogInformation(
            It.Is<string>(s => s.Contains("Resuming download from partial file")),
            It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public async Task DownloadVideoAsync_OnSuccess_ShouldCleanupPartialFile()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            KeepPartialDownloads = true
        };
        var partialFilePath = Path.Combine(_testDownloadFolder, "test.mp4.part");
        var outputFilePath = Path.Combine(_testDownloadFolder, "test.mp4");
        await File.WriteAllTextAsync(partialFilePath, "partial");
        await File.WriteAllTextAsync(outputFilePath, "completed");

        var video = new Video
        {
            Id = 1,
            Url = "https://example.com/test",
            Title = "Test",
            PartialFilePath = partialFilePath,
            Status = DataDownloadStatus.Downloading,
            CreatedAt = DateTime.UtcNow
        };
        var mockVideoRepository = CreateDefaultVideoRepositoryMock(video);
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, Array.Empty<string>(), outputFilePath))
        };

        var service = CreateService(settings: settings, videoRepository: mockVideoRepository.Object, runner: runner);
        var item = new DownloadItem { Url = video.Url, Title = video.Title };

        var success = await service.DownloadVideoAsync(item);

        success.Should().BeTrue();
        File.Exists(partialFilePath).Should().BeFalse();
        video.PartialFilePath.Should().BeNull();
    }

    [Fact]
    public async Task DownloadVideoAsync_OnFailureWithKeepPartialDownloadsFalse_ShouldCleanupPartialFile()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            KeepPartialDownloads = false
        };
        var partialFilePath = Path.Combine(_testDownloadFolder, "cleanup-on-fail.mp4.part");
        await File.WriteAllTextAsync(partialFilePath, "partial");

        var video = new Video
        {
            Id = 1,
            Url = "https://example.com/cleanup-fail",
            Title = "Test",
            PartialFilePath = partialFilePath,
            Status = DataDownloadStatus.Downloading,
            CreatedAt = DateTime.UtcNow
        };
        var mockVideoRepository = CreateDefaultVideoRepositoryMock(video);
        var service = CreateService(settings: settings, videoRepository: mockVideoRepository.Object);

        var success = await service.DownloadVideoAsync(new DownloadItem { Url = video.Url, Title = video.Title });

        success.Should().BeFalse();
        File.Exists(partialFilePath).Should().BeFalse();
    }

    [Fact]
    public async Task DownloadVideoAsync_WithKeepPartialDownloads_ShouldPreservePartialFile()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            KeepPartialDownloads = true,
            AutoResumeEnabled = true
        };
        var partialFilePath = Path.Combine(_testDownloadFolder, "video.mp4.part");
        await File.WriteAllTextAsync(partialFilePath, "partial data");

        var video = new Video
        {
            Id = 1,
            Url = "https://example.com/video",
            Title = "Video",
            PartialFilePath = partialFilePath,
            Status = DataDownloadStatus.Failed,
            CreatedAt = DateTime.UtcNow
        };
        var mockVideoRepository = CreateDefaultVideoRepositoryMock(video);
        var service = CreateService(settings: settings, videoRepository: mockVideoRepository.Object);

        await service.DownloadVideoAsync(new DownloadItem { Url = video.Url, Title = video.Title });

        File.Exists(partialFilePath).Should().BeTrue();
    }

    [Fact]
    public async Task DownloadVideoAsync_WithNoPartialFile_ShouldStartFreshDownload()
    {
        var mockVideoRepository = CreateDefaultVideoRepositoryMock();
        var service = CreateService(videoRepository: mockVideoRepository.Object);
        var item = new DownloadItem { Url = "https://example.com/fresh-video", Title = "Fresh Video" };

        await service.DownloadVideoAsync(item);

        mockVideoRepository.Verify(x => x.AddAsync(
            It.Is<Video>(v => v.Url == "https://example.com/fresh-video")),
            Times.Once);
    }

    [Fact]
    public async Task DownloadVideoAsync_WithCorruptedPartialFile_ShouldHandleGracefully()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            AutoResumeEnabled = true
        };
        var partialFilePath = Path.Combine(_testDownloadFolder, "corrupted.mp4.part");
        await File.WriteAllTextAsync(partialFilePath, "");

        var video = new Video
        {
            Id = 1,
            Url = "https://example.com/corrupted",
            Title = "Corrupted",
            PartialFilePath = partialFilePath,
            Status = DataDownloadStatus.Failed,
            CreatedAt = DateTime.UtcNow
        };
        var mockVideoRepository = CreateDefaultVideoRepositoryMock(video);
        var service = CreateService(settings: settings, videoRepository: mockVideoRepository.Object);
        var item = new DownloadItem { Url = video.Url, Title = video.Title };

        await service.DownloadVideoAsync(item);

        File.Exists(partialFilePath).Should().BeFalse("empty partial file should be deleted");
        item.Status.Should().Be(UiDownloadStatus.Failed);
    }

    [Fact]
    public void AppSettings_ShouldHaveResumeProperties()
    {
        var settings = new AppSettings
        {
            AutoResumeEnabled = true,
            KeepPartialDownloads = false
        };

        settings.AutoResumeEnabled.Should().BeTrue();
        settings.KeepPartialDownloads.Should().BeFalse();
    }

    [Fact]
    public async Task DownloadVideoAsync_PausedWhileGettingReady_ShouldStayPausedAndNotStartYtDlp()
    {
        // The queue shows the row as downloading (with Pause) before the download looks up its video
        var item = new DownloadItem { Url = "https://example.com/paused-early", Title = "Paused early", Status = UiDownloadStatus.Downloading };
        using var cts = new CancellationTokenSource();
        var video = new Video { Id = 1, Url = item.Url, Title = item.Title, Status = DataDownloadStatus.Queued, CreatedAt = DateTime.UtcNow };
        var repository = CreateDefaultVideoRepositoryMock(video);
        repository.Setup(x => x.GetByUrlAsync(It.IsAny<string>()))
            .ReturnsAsync(() =>
            {
                // Pause, as the queue does it: the status first, then the run is stopped
                item.Status = UiDownloadStatus.Paused;
                cts.Cancel();
                return video;
            });
        var runner = new FakeYtDlpRunner();
        var service = CreateService(videoRepository: repository.Object, runner: runner);

        var result = await service.DownloadVideoAsync(item, cts.Token);

        result.Should().BeFalse();
        item.Status.Should().Be(UiDownloadStatus.Paused);
        runner.DownloadCalls.Should().BeEmpty();
        video.Status.Should().Be(DataDownloadStatus.Paused);
    }

    [Fact]
    public async Task ResumeDownloadAsync_ShouldLogResumeAction()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            AutoResumeEnabled = true
        };
        var partialFilePath = Path.Combine(_testDownloadFolder, "resume-test.mp4.part");
        await File.WriteAllTextAsync(partialFilePath, "partial content");

        var video = new Video
        {
            Id = 1,
            Url = "https://example.com/resume-test",
            Title = "Resume Test",
            PartialFilePath = partialFilePath,
            Status = DataDownloadStatus.Paused,
            CreatedAt = DateTime.UtcNow
        };
        var mockVideoRepository = CreateDefaultVideoRepositoryMock(video);
        var service = CreateService(settings: settings, videoRepository: mockVideoRepository.Object);
        var item = new DownloadItem { Url = video.Url, Title = video.Title, Status = UiDownloadStatus.Paused };

        await service.DownloadVideoAsync(item);

        _mockLogger.Verify(x => x.LogInformation(
            It.Is<string>(s => s.Contains("partial") || s.Contains("Resume") || s.Contains("continue")),
            It.IsAny<object[]>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task ResumeDownloadAsync_WithValidPartialFile_ShouldLogResumeAttempt()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            AutoResumeEnabled = true,
            KeepPartialDownloads = true
        };
        var partialFilePath = Path.Combine(_testDownloadFolder, "test-resume.mp4.part");
        await File.WriteAllTextAsync(partialFilePath, "partial download content");

        var video = new Video
        {
            Id = 1,
            Url = "https://example.com/test-resume",
            Title = "Test Resume",
            PartialFilePath = partialFilePath,
            Status = DataDownloadStatus.Failed,
            CreatedAt = DateTime.UtcNow
        };
        var mockVideoRepository = CreateDefaultVideoRepositoryMock(video);
        var service = CreateService(settings: settings, videoRepository: mockVideoRepository.Object);

        await service.ResumeDownloadAsync(new DownloadItem { Url = video.Url, Title = video.Title });

        _mockLogger.Verify(x => x.LogInformation(
            It.Is<string>(s => s.Contains("Resuming download")),
            It.IsAny<object[]>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task ResumeDownloadAsync_WithNoVideoInDatabase_ShouldStartFreshDownload()
    {
        var mockVideoRepository = CreateDefaultVideoRepositoryMock();
        var service = CreateService(videoRepository: mockVideoRepository.Object);

        await service.ResumeDownloadAsync(new DownloadItem { Url = "https://example.com/new-video", Title = "New Video" });

        _mockLogger.Verify(x => x.LogWarning(
            It.Is<string>(s => s.Contains("Cannot resume") && s.Contains("not found")),
            It.IsAny<object[]>()), Times.Once);
        mockVideoRepository.Verify(x => x.AddAsync(
            It.Is<Video>(v => v.Url == "https://example.com/new-video")),
            Times.Once);
    }

    [Fact]
    public async Task ResumeDownloadAsync_WithMissingPartialFile_ShouldStartFreshDownload()
    {
        var partialFilePath = Path.Combine(_testDownloadFolder, "nonexistent.mp4.part");
        var video = new Video
        {
            Id = 1,
            Url = "https://example.com/test",
            Title = "Test",
            PartialFilePath = partialFilePath,
            Status = DataDownloadStatus.Failed,
            CreatedAt = DateTime.UtcNow
        };
        var mockVideoRepository = CreateDefaultVideoRepositoryMock(video);
        var service = CreateService(videoRepository: mockVideoRepository.Object);

        await service.ResumeDownloadAsync(new DownloadItem { Url = video.Url, Title = video.Title });

        _mockLogger.Verify(x => x.LogWarning(
            It.Is<string>(s => s.Contains("Cannot resume") && s.Contains("No valid partial file")),
            It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public async Task ResumeDownloadAsync_WithEmptyPartialFile_ShouldDeleteAndStartFresh()
    {
        var partialFilePath = Path.Combine(_testDownloadFolder, "empty.mp4.part");
        await File.WriteAllTextAsync(partialFilePath, "");

        var video = new Video
        {
            Id = 1,
            Url = "https://example.com/empty-test",
            Title = "Empty Test",
            PartialFilePath = partialFilePath,
            Status = DataDownloadStatus.Failed,
            CreatedAt = DateTime.UtcNow
        };
        var mockVideoRepository = CreateDefaultVideoRepositoryMock(video);
        var service = CreateService(videoRepository: mockVideoRepository.Object);

        await service.ResumeDownloadAsync(new DownloadItem { Url = video.Url, Title = video.Title });

        _mockLogger.Verify(x => x.LogWarning(
            It.Is<string>(s => s.Contains("Cannot resume") && s.Contains("empty")),
            It.IsAny<object[]>()), Times.Once);
        File.Exists(partialFilePath).Should().BeFalse();
        mockVideoRepository.Verify(x => x.UpdateAsync(
            It.Is<Video>(v => v.PartialFilePath == null)),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task ResumeDownloadAsync_WithNullPartialFilePath_ShouldStartFreshDownload()
    {
        var video = new Video
        {
            Id = 1,
            Url = "https://example.com/no-partial",
            Title = "No Partial",
            PartialFilePath = null,
            Status = DataDownloadStatus.Failed,
            CreatedAt = DateTime.UtcNow
        };
        var mockVideoRepository = CreateDefaultVideoRepositoryMock(video);
        var service = CreateService(videoRepository: mockVideoRepository.Object);

        await service.ResumeDownloadAsync(new DownloadItem { Url = video.Url, Title = video.Title });

        _mockLogger.Verify(x => x.LogWarning(
            It.Is<string>(s => s.Contains("Cannot resume") && s.Contains("No valid partial file")),
            It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public async Task ResumeDownloadAsync_ShouldCallDownloadVideoAsync()
    {
        var partialFilePath = Path.Combine(_testDownloadFolder, "resume-call-test.mp4.part");
        await File.WriteAllTextAsync(partialFilePath, "partial content for resume");

        var video = new Video
        {
            Id = 1,
            Url = "https://example.com/resume-call-test",
            Title = "Resume Call Test",
            PartialFilePath = partialFilePath,
            Status = DataDownloadStatus.Failed,
            CreatedAt = DateTime.UtcNow
        };
        var mockVideoRepository = CreateDefaultVideoRepositoryMock(video);
        var service = CreateService(videoRepository: mockVideoRepository.Object);

        await service.ResumeDownloadAsync(new DownloadItem { Url = video.Url, Title = video.Title });

        mockVideoRepository.Verify(x => x.UpdateAsync(It.IsAny<Video>()), Times.AtLeastOnce);
    }

    #endregion

    #region Bandwidth Limiting Tests

    [Fact]
    public void Constructor_WithBandwidthSettings_ShouldInitializeCorrectly()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            Bandwidth = new BandwidthSettings { LimitEnabled = true, LimitKbps = 2048 }
        };

        var service = CreateService(settings: settings);

        service.Should().NotBeNull();
        _mockLogger.Verify(x => x.LogInformation(
            It.Is<string>(s => s.Contains("Initializing DownloadService")),
            It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public void Constructor_WithBandwidthScheduling_ShouldInitializeCorrectly()
    {
        var settings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            Bandwidth = new BandwidthSettings
            {
                LimitEnabled = true,
                LimitKbps = 1024,
                ScheduleEnabled = true,
                ScheduleStart = new TimeSpan(9, 0, 0),
                ScheduleEnd = new TimeSpan(17, 0, 0)
            }
        };

        var service = CreateService(settings: settings);

        service.Should().NotBeNull();
    }

    [Fact]
    public void AppSettings_ShouldHaveBandwidthProperty()
    {
        var settings = new AppSettings
        {
            Bandwidth = new BandwidthSettings { LimitEnabled = true, LimitKbps = 5120 }
        };

        settings.Bandwidth.Should().NotBeNull();
        settings.Bandwidth.LimitEnabled.Should().BeTrue();
        settings.Bandwidth.LimitKbps.Should().Be(5120);
    }

    #endregion

    #region Preferred Quality Tests

    private const string BestFormat = "bestvideo+bestaudio/best";

    [Theory]
    [InlineData("best", BestFormat)]
    [InlineData("Best Available", BestFormat)]
    [InlineData("", BestFormat)]
    [InlineData(null, BestFormat)]
    [InlineData("something else", BestFormat)]
    [InlineData("1080p", "bestvideo[height<=1080]+bestaudio/best[height<=1080]")]
    [InlineData("360p", "bestvideo[height<=360]+bestaudio/best[height<=360]")]
    [InlineData("1080p60", "bestvideo[height<=1080][fps<=?60]+bestaudio/best[height<=1080]")]
    public async Task DownloadVideoAsync_WithoutProfile_ShouldUsePreferredQuality(string? quality, string expectedFormat)
    {
        _testSettings.PreferredQuality = quality!;
        var runner = new FakeYtDlpRunner();

        await CreateService(runner: runner).DownloadVideoAsync(new DownloadItem { Url = "https://example.com/q", Title = "Q" });

        runner.DownloadCalls.Should().NotBeEmpty();
        runner.DownloadCalls[0].Options!.Format.ToString().Should().Be(expectedFormat);
    }

    private const string Within = "[height<=?1080]";
    private const string BestWithin = $"bestvideo{Within}+bestaudio/best{Within}";

    [Theory]
    [InlineData("best", null, null, $"{BestWithin}/{BestWithin}")]
    [InlineData("best", "2160", null, $"bestvideo[height<=2160]{Within}+bestaudio/best[height<=2160]{Within}/{BestWithin}")]
    [InlineData("best", "2160", "313+140", $"313{Within}+140{Within}/{BestWithin}")]
    [InlineData("best", null, "(137+140/22),bestaudio[ext=m4a]", $"(137+140/22){Within}/{BestWithin},bestaudio[ext=m4a]")]
    public async Task HighestResolution_ShouldHoldForEveryDownload(string quality, string? profileQuality, string? picked, string expected)
    {
        _testSettings.PreferredQuality = quality;
        _testSettings.Download.HighestResolution = "1080p";
        var runner = new FakeYtDlpRunner();
        var profile = profileQuality == null ? null : new DownloadProfile { Name = "Own", VideoQuality = profileQuality };

        await CreateService(runner: runner).DownloadVideoAsync(new DownloadItem { Url = "https://example.com/limit", Title = "Limit", FormatSelector = picked }, profile);

        runner.DownloadCalls[0].Options!.Format.ToString().Should().Be(expected);
    }

    [Fact]
    public async Task HighestResolution_ShouldLeaveSoundAndNoLimitAlone()
    {
        DownloadFormats.Limited("313+140", "none").Should().Be("313+140");
        DownloadFormats.Limited(null, "720p").Should().Be("bestvideo[height<=720]+bestaudio/best[height<=720]");
        _testSettings.Download.Clone().HighestResolution.Should().Be("none");
        _testSettings.Download.HighestResolution = "720p";
        _testSettings.Download.Clone().HighestResolution.Should().Be("720p");

        var runner = new FakeYtDlpRunner();
        await CreateService(runner: runner).DownloadVideoAsync(new DownloadItem { Url = "https://example.com/sound", Title = "Sound" },
            new DownloadProfile { Name = "Audio", AudioOnly = true, AudioFormat = "mp3" });

        runner.DownloadCalls[0].Options!.Format.ToString().Should().NotContain("720");
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenQualityChangesLater_ShouldUseTheNewQuality()
    {
        var runner = new FakeYtDlpRunner();
        var service = CreateService(runner: runner);

        _testSettings.PreferredQuality = "480p";
        await service.DownloadVideoAsync(new DownloadItem { Url = "https://example.com/later", Title = "Later" });

        runner.DownloadCalls[0].Options!.Format.ToString().Should().Contain("height<=480");
    }

    [Theory]
    [InlineData("aac", AudioConversionFormat.M4a, true, "192K")]
    [InlineData("vorbis", AudioConversionFormat.Vorbis, true, "4")]
    [InlineData("flac", AudioConversionFormat.Flac, true, "192K")]
    [InlineData("wav", AudioConversionFormat.Wav, false, "192K")]
    public async Task DownloadVideoAsync_WithAnAudioFormat_ShouldEmbedTheThumbnailOnlyWhereItFits(string format, AudioConversionFormat expected, bool embedded, string quality)
    {
        var runner = new FakeYtDlpRunner();
        var profile = new DownloadProfile { Name = "Audio", AudioOnly = true, AudioFormat = format, AudioQuality = "192", EmbedThumbnail = true, EmbedMetadata = true };

        await CreateService(runner: runner).DownloadVideoAsync(new DownloadItem { Url = "https://example.com/audio", Title = "Audio" }, profile);

        var options = runner.DownloadCalls[0].Options!;
        options.AudioFormat.Should().Be(expected);
        options.EmbedThumbnail.Should().Be(embedded, "yt-dlp fails a WAV download whose thumbnail is to be embedded");
        options.EmbedMetadata.Should().BeTrue();
        options.ToString().Should().Contain($"--audio-quality \"{quality}\"").And.Contain($"--audio-format \"{(format == "aac" ? "m4a" : format)}\"");
    }

    #endregion

    #region Live DownloadFolder Sync, Encoding & Sidecar Tests

    [Fact]
    public async Task DownloadVideoAsync_WhenDownloadFolderChangesAfterConstruction_ShouldRouteToNewFolderAndUpdateRunner()
    {
        var runner = new FakeYtDlpRunner();
        var service = CreateService(runner: runner);

        var updatedFolder = Path.Combine(_testDownloadFolder, "moved-library");
        _testSettings.DownloadFolder = updatedFolder;
        _testSettings.YtDlpPath = "/updated/yt-dlp";
        _testSettings.FFmpegPath = "/updated/ffmpeg";

        await service.DownloadVideoAsync(new DownloadItem { Url = "https://example.com/moved", Title = "Moved Video" });

        Directory.Exists(updatedFolder).Should().BeTrue();
        runner.OutputFolder.Should().Be(updatedFolder);
        runner.YoutubeDLPath.Should().Be("/updated/yt-dlp");
        runner.FFmpegPath.Should().Be("/updated/ffmpeg");
        runner.DownloadCalls.Should().ContainSingle();
        runner.DownloadCalls[0].Options!.Output.Should().Be(Path.Combine(updatedFolder, "%(title)s.%(ext)s"));
    }

    [Fact]
    public async Task DownloadAndFetchOptions_ByDefault_ShouldIncludeSidecarsAndUtf8Encoding()
    {
        var runner = new FakeYtDlpRunner();
        var service = CreateService(runner: runner);

        await service.DownloadVideoAsync(new DownloadItem { Url = "https://example.com/defaults", Title = "Defaults" });

        runner.FetchCalls.Should().ContainSingle();
        runner.FetchCalls[0].Options!.ToString().Should().Contain("--encoding \"utf-8\"");

        runner.DownloadCalls.Should().ContainSingle();
        var downloadOptions = runner.DownloadCalls[0].Options!;
        downloadOptions.WriteThumbnail.Should().BeTrue();
        downloadOptions.WriteInfoJson.Should().BeTrue();
        downloadOptions.ToString().Should().Contain("--encoding \"utf-8\"");
    }

    [Fact]
    public async Task DownloadOptions_WhenSidecarsDisabledInSettings_ShouldOmitWriteThumbnailAndWriteInfoJson()
    {
        _testSettings.Download.WriteThumbnail = false;
        _testSettings.Download.WriteInfoJson = false;
        var runner = new FakeYtDlpRunner();
        var service = CreateService(runner: runner);

        await service.DownloadVideoAsync(new DownloadItem { Url = "https://example.com/no-sidecars", Title = "No Sidecars" });

        runner.DownloadCalls.Should().ContainSingle();
        var downloadOptions = runner.DownloadCalls[0].Options!;
        downloadOptions.WriteThumbnail.Should().BeFalse();
        downloadOptions.WriteInfoJson.Should().BeFalse();
        downloadOptions.ToString().Should().NotContain("--write-thumbnail");
        downloadOptions.ToString().Should().NotContain("--write-info-json");
        downloadOptions.ToString().Should().Contain("--encoding \"utf-8\"");
    }

    [Theory]
    [InlineData(".webp")]
    [InlineData(".jpg")]
    public async Task DownloadVideoAsync_OnCompletion_ShouldPopulateThumbnailFilePathAndInfoJsonPath(string thumbExt)
    {
        var baseName = "Sidecar Video";
        var videoPath = Path.Combine(_testDownloadFolder, $"{baseName}.mp4");
        var thumbPath = Path.Combine(_testDownloadFolder, $"{baseName}{thumbExt}");
        var infoJsonPath = Path.Combine(_testDownloadFolder, $"{baseName}.info.json");
        await File.WriteAllBytesAsync(videoPath, new byte[1024]);
        await File.WriteAllBytesAsync(thumbPath, new byte[128]);
        await File.WriteAllTextAsync(infoJsonPath, "{\"id\":\"abc\"}");

        Video? savedVideo = null;
        var mockRepo = CreateDefaultVideoRepositoryMock();
        mockRepo.Setup(x => x.UpdateAsync(It.IsAny<Video>()))
            .Callback<Video>(v => savedVideo = v)
            .ReturnsAsync((Video v) => v);

        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, Array.Empty<string>(), videoPath))
        };

        var service = CreateService(videoRepository: mockRepo.Object, runner: runner);
        var success = await service.DownloadVideoAsync(new DownloadItem { Url = $"https://example.com/sidecar-{thumbExt}", Title = baseName });

        success.Should().BeTrue();
        savedVideo.Should().NotBeNull();
        savedVideo!.FilePath.Should().Be(videoPath);
        savedVideo.ThumbnailFilePath.Should().Be(thumbPath);
        savedVideo.InfoJsonPath.Should().Be(infoJsonPath);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenReportedOutputPathMissingOnDisk_ShouldRecoverRealUnicodeFileAndSidecars()
    {
        var realVideoPath = Path.Combine(_testDownloadFolder, "فيديو عربي.mp4");
        var realThumbPath = Path.Combine(_testDownloadFolder, "فيديو عربي.webp");
        var realInfoJsonPath = Path.Combine(_testDownloadFolder, "فيديو عربي.info.json");
        var mangledPath = Path.Combine(_testDownloadFolder, "_____ _____.mp4");

        Video? savedVideo = null;
        var mockRepo = CreateDefaultVideoRepositoryMock();
        mockRepo.Setup(x => x.UpdateAsync(It.IsAny<Video>()))
            .Callback<Video>(v => savedVideo = v)
            .ReturnsAsync((Video v) => v);

        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, _, _) =>
            {
                await File.WriteAllBytesAsync(realVideoPath, new byte[4096]);
                await File.WriteAllBytesAsync(realThumbPath, new byte[256]);
                await File.WriteAllTextAsync(realInfoJsonPath, "{\"title\":\"فيديو عربي\"}");
                return new RunResult<string>(true, Array.Empty<string>(), mangledPath);
            }
        };

        var service = CreateService(videoRepository: mockRepo.Object, runner: runner);
        var success = await service.DownloadVideoAsync(new DownloadItem { Url = "https://example.com/arabic", Title = "فيديو عربي" });

        success.Should().BeTrue();
        savedVideo.Should().NotBeNull();
        savedVideo!.FilePath.Should().Be(realVideoPath);
        savedVideo.FileSizeBytes.Should().Be(4096);
        savedVideo.ThumbnailFilePath.Should().Be(realThumbPath);
        savedVideo.InfoJsonPath.Should().Be(realInfoJsonPath);
    }

    #endregion

    #region Disk space (issue plan 02, story 10)

    private sealed class LowDrive(long freeBytes) : IDriveInfoProvider
    {
        public List<string> Asked { get; } = new();

        public DriveSpace? Get(string root)
        {
            Asked.Add(root);
            return new DriveSpace(root, freeBytes, 100L * 1024 * 1024 * 1024);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DownloadVideoAsync_OutsideTheLibrary_ShouldSaveOnlyTheVideo(bool outside)
    {
        _testSettings.Download.WriteComments = true;
        var runner = new FakeYtDlpRunner();
        var service = CreateService(runner: runner);

        await service.DownloadVideoAsync(new DownloadItem { Url = "https://www.youtube.com/watch?v=classic0001", SkipLibrary = outside });

        var options = runner.DownloadCalls.First().Options!.ToString();
        foreach (var option in new[] { "--write-thumbnail", "--write-info-json", "--write-description", "--write-comments" })
            options.Contains(option).Should().Be(!outside, option);
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenTheOutputDriveIsBelowTheLimit_ShouldFailWithDiskSpaceBeforeYtDlpRuns()
    {
        _testSettings.PauseDownloadsBelowFreeGb = 2;
        var runner = new FakeYtDlpRunner();
        var drive = new LowDrive(1024L * 1024 * 1024);
        var service = CreateService(runner: runner);
        service.DriveSpace = drive;
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=lowspace1" };

        (await service.DownloadVideoAsync(item)).Should().BeFalse();

        item.ErrorType.Should().Be(YtDlpErrorType.InsufficientDiskSpace);
        item.ErrorMessage.Should().Contain(Path.GetPathRoot(_testDownloadFolder)!).And.Contain("1.0 GB free");
        runner.FetchCalls.Should().BeEmpty();
        runner.DownloadCalls.Should().BeEmpty();
        drive.Asked.Should().Equal(Path.GetPathRoot(_testDownloadFolder));
        DownloadService.IsRetryableError(YtDlpErrorType.InsufficientDiskSpace).Should().BeFalse();
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenTheDriveOfTheDownloadFolderIsNotConnected_ShouldSaySoBeforeYtDlpRuns()
    {
        var runner = new FakeYtDlpRunner();
        var service = CreateService(runner: runner);
        service.IsDriveMissing = folder => folder == _testDownloadFolder;
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=nodrive1" };

        (await service.DownloadVideoAsync(item)).Should().BeFalse();

        item.ErrorMessage.Should().Contain(_testDownloadFolder).And.Contain("not connected");
        runner.DownloadCalls.Should().BeEmpty();
    }

    [Fact]
    public async Task DownloadVideoAsync_WhenTheLimitIsOff_ShouldNotLookAtTheDrive()
    {
        _testSettings.PauseDownloadsBelowFreeGb = 0;
        var runner = new FakeYtDlpRunner();
        var drive = new LowDrive(0);
        var service = CreateService(runner: runner);
        service.DriveSpace = drive;

        await service.DownloadVideoAsync(new DownloadItem { Url = "https://www.youtube.com/watch?v=lowspace2" });

        drive.Asked.Should().BeEmpty();
        runner.DownloadCalls.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("ERROR: unable to write data: [Errno 28] No space left on device")]
    [InlineData("ERROR: There is not enough space on the disk")]
    public void ParseYtDlpError_ShouldKnowAFullDisk(string line)
    {
        DownloadService.ParseYtDlpError([line]).Should().Be(YtDlpErrorType.InsufficientDiskSpace);
    }

    #endregion
}
