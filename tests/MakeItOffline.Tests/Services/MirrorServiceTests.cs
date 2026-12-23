using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Moq;
using Moq.Protected;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

// SystemShell.LastOpened is shared: these classes take turns
[Collection("SystemShell")]
public class MirrorServiceTests
{
    private readonly Mock<ILoggerService> _mockLogger = new();

    private MirrorService CreateService(
        MirrorSettings? mirrorSettings = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null)
    {
        var appSettings = new AppSettings();
        if (mirrorSettings != null)
        {
            appSettings.Mirror = mirrorSettings;
        }

        return new MirrorService(() => appSettings, _mockLogger.Object, httpClient, timeout);
    }

    private static MirrorInstance InvidiousMirror(string baseUrl = "https://yewtu.be") => new()
    {
        Id = "inv-1",
        Name = "yewtu.be",
        BaseUrl = baseUrl,
        Kind = MirrorKind.Invidious,
        IsEnabled = true
    };

    private static MirrorInstance PipedMirror(string baseUrl = "https://piped.video") => new()
    {
        Id = "piped-1",
        Name = "piped.video",
        BaseUrl = baseUrl,
        Kind = MirrorKind.Piped,
        IsEnabled = true
    };

    private static MirrorInstance CustomMirror(string baseUrl = "https://mirror.example.org") => new()
    {
        Id = "custom-1",
        Name = "My Mirror",
        BaseUrl = baseUrl,
        Kind = MirrorKind.Custom,
        IsEnabled = true
    };

    // ===== Base URL Validation & Security =====

    [Theory]
    [InlineData("https://yewtu.be", "https://yewtu.be")]
    [InlineData("https://yewtu.be/", "https://yewtu.be")]
    [InlineData("  https://yewtu.be///  ", "https://yewtu.be")]
    [InlineData("http://localhost:3000/", "http://localhost:3000")]
    [InlineData("https://example.com/invidious/", "https://example.com/invidious")]
    public void IsValidBaseUrl_ValidHttpOrHttps_ShouldAcceptAndNormalize(string input, string expectedNormalized)
    {
        var service = CreateService();

        var valid = service.IsValidBaseUrl(input, out var normalized, out var error);

        valid.Should().BeTrue();
        normalized.Should().Be(expectedNormalized);
        error.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("javascript:alert(1)")]
    [InlineData("JAVASCRIPT:alert(document.cookie)")]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    [InlineData("file:///etc/passwd")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("ftp://yewtu.be")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("yewtu.be")]
    [InlineData("/relative/path")]
    [InlineData("https://")]
    public void IsValidBaseUrl_MaliciousOrInvalidScheme_ShouldReject(string? badUrl)
    {
        var service = CreateService();

        var valid = service.IsValidBaseUrl(badUrl, out var normalized, out var error);

        valid.Should().BeFalse();
        normalized.Should().BeEmpty();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("data:text/html,hi")]
    public void RewriteUrl_WithMaliciousMirrorBaseUrl_ShouldNeverUseMirrorAndReturnOriginal(string badMirrorUrl)
    {
        var mirror = new MirrorInstance
        {
            Id = "evil",
            Name = "Evil",
            BaseUrl = badMirrorUrl,
            Kind = MirrorKind.Custom,
            IsEnabled = true
        };
        var service = CreateService(new MirrorSettings
        {
            Enabled = true,
            ActiveMirrorId = "evil",
            Instances = [mirror]
        });

        const string original = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";

        service.RewriteUrl(original, mirror).Should().Be(original);
        service.TryGetMirrorUrl(original, mirror).Should().BeNull();
        service.GetActiveMirror().Should().BeNull();
    }

    // ===== YouTube URL Forms =====

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "https://yewtu.be/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtube.com/watch?v=dQw4w9WgXcQ", "https://yewtu.be/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/watch?v=dQw4w9WgXcQ", "https://yewtu.be/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://music.youtube.com/watch?v=dQw4w9WgXcQ", "https://yewtu.be/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=42s", "https://yewtu.be/watch?v=dQw4w9WgXcQ&t=42s")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PL12345", "https://yewtu.be/watch?v=dQw4w9WgXcQ&list=PL12345")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PL12345&t=90", "https://yewtu.be/watch?v=dQw4w9WgXcQ&list=PL12345&t=90")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PL12345&index=3&t=120s&si=trackingtoken", "https://yewtu.be/watch?v=dQw4w9WgXcQ&list=PL12345&index=3&t=120s")]
    public void RewriteUrl_WatchUrls_ShouldPreserveVideoTimestampAndPlaylist(string input, string expected)
    {
        var service = CreateService();

        var rewritten = service.RewriteUrl(input, InvidiousMirror());

        rewritten.Should().Be(expected);
    }

    [Theory]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", "https://yewtu.be/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?t=45", "https://yewtu.be/watch?v=dQw4w9WgXcQ&t=45")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?list=PLxyz&t=12s", "https://yewtu.be/watch?v=dQw4w9WgXcQ&list=PLxyz&t=12s")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?si=abcdef", "https://yewtu.be/watch?v=dQw4w9WgXcQ")]
    public void RewriteUrl_YoutuBeShortLinks_ShouldRewriteToWatchUrl(string input, string expected)
    {
        var service = CreateService();

        service.RewriteUrl(input, InvidiousMirror()).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://www.youtube.com/shorts/abc123XYZ_-", "https://yewtu.be/watch?v=abc123XYZ_-")]
    [InlineData("https://youtube.com/shorts/abc123XYZ_-?feature=share", "https://yewtu.be/watch?v=abc123XYZ_-")]
    [InlineData("https://www.youtube.com/shorts/abc123XYZ_-?t=5", "https://yewtu.be/watch?v=abc123XYZ_-&t=5")]
    public void RewriteUrl_ShortsUrls_ShouldRewriteToWatchUrl(string input, string expected)
    {
        var service = CreateService();

        service.RewriteUrl(input, InvidiousMirror()).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://www.youtube.com/live/LiveId98765", "https://yewtu.be/watch?v=LiveId98765")]
    [InlineData("https://youtube.com/live/LiveId98765?t=300", "https://yewtu.be/watch?v=LiveId98765&t=300")]
    [InlineData("https://www.youtube.com/embed/dQw4w9WgXcQ", "https://yewtu.be/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ?start=15", "https://yewtu.be/watch?v=dQw4w9WgXcQ&t=15")]
    public void RewriteUrl_LiveAndEmbedUrls_ShouldRewriteToWatchUrl(string input, string expected)
    {
        var service = CreateService();

        service.RewriteUrl(input, InvidiousMirror()).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://www.youtube.com/playlist?list=PL1234567890abcdef", "https://yewtu.be/playlist?list=PL1234567890abcdef")]
    [InlineData("https://music.youtube.com/playlist?list=OLAK5uy_abc", "https://yewtu.be/playlist?list=OLAK5uy_abc")]
    public void RewriteUrl_PlaylistUrls_ShouldRewriteToPlaylistEndpoint(string input, string expected)
    {
        var service = CreateService();

        service.RewriteUrl(input, InvidiousMirror()).Should().Be(expected);
    }

    [Theory]
    [InlineData("https://www.youtube.com/channel/UC_x5XG1OV2P6uZZ5FSM9Ttw", "https://yewtu.be/channel/UC_x5XG1OV2P6uZZ5FSM9Ttw")]
    [InlineData("https://www.youtube.com/channel/UC_x5XG1OV2P6uZZ5FSM9Ttw/videos", "https://yewtu.be/channel/UC_x5XG1OV2P6uZZ5FSM9Ttw")]
    [InlineData("https://www.youtube.com/@Veritasium", "https://yewtu.be/@Veritasium")]
    [InlineData("https://www.youtube.com/@Veritasium/streams", "https://yewtu.be/@Veritasium")]
    [InlineData("https://www.youtube.com/c/Kurzgesagt", "https://yewtu.be/c/Kurzgesagt")]
    [InlineData("https://www.youtube.com/user/LinusTechTips", "https://yewtu.be/user/LinusTechTips")]
    public void RewriteUrl_ChannelAndHandleUrls_ShouldRewriteCleanly(string input, string expected)
    {
        var service = CreateService();

        service.RewriteUrl(input, InvidiousMirror()).Should().Be(expected);
    }

    [Fact]
    public void RewriteUrl_PipedAndCustomMirrorsAndSubpath_ShouldFormatProperly()
    {
        var service = CreateService();
        const string watchUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=10";
        const string playlistUrl = "https://www.youtube.com/playlist?list=PL999";
        const string handleUrl = "https://www.youtube.com/@3blue1brown";

        service.RewriteUrl(watchUrl, PipedMirror("https://piped.video/")).Should().Be("https://piped.video/watch?v=dQw4w9WgXcQ&t=10");
        service.RewriteUrl(playlistUrl, PipedMirror()).Should().Be("https://piped.video/playlist?list=PL999");
        service.RewriteUrl(handleUrl, PipedMirror()).Should().Be("https://piped.video/@3blue1brown");
        service.RewriteUrl(watchUrl, CustomMirror("https://host.example/yt/")).Should().Be("https://host.example/yt/watch?v=dQw4w9WgXcQ&t=10");
    }

    // ===== Non-YouTube Passthrough =====

    [Theory]
    [InlineData("https://vimeo.com/123456789")]
    [InlineData("https://www.twitch.tv/videos/987654321")]
    [InlineData("https://soundcloud.com/artist/song-title")]
    [InlineData("https://www.dailymotion.com/video/x8abcde")]
    [InlineData("https://notyoutube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtube.com.evil.example/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://example.com/youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/videos/test.mp4")]
    public void RewriteUrl_NonYouTubeOrUnsafeInputUrls_ShouldPassThroughUntouched(string url)
    {
        var service = CreateService(new MirrorSettings
        {
            Enabled = true,
            UseMirrorForOpenInBrowser = true,
            UseMirrorFallbackForDownloads = true,
            ActiveMirrorId = "inv-1",
            Instances = [InvidiousMirror()]
        });

        service.IsYouTubeUrl(url).Should().BeFalse();
        service.RewriteUrl(url).Should().Be(url);
        service.ResolveBrowserUrl(url).Should().Be(url);
        service.TryGetMirrorUrl(url).Should().BeNull();
        service.TryGetDownloadFallbackUrl(url).Should().BeNull();
    }

    // ===== Mode Toggles & Active Mirror Selection =====

    [Fact]
    public void ResolveBrowserUrl_RespectsEnabledAndUseMirrorForOpenInBrowserToggles()
    {
        const string ytUrl = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
        var settings = new MirrorSettings
        {
            Enabled = false,
            UseMirrorForOpenInBrowser = true,
            ActiveMirrorId = "inv-1",
            Instances = [InvidiousMirror()]
        };
        var service = CreateService(settings);

        // Disabled -> passthrough
        service.IsBrowserMirrorActive.Should().BeFalse();
        service.ResolveBrowserUrl(ytUrl).Should().Be(ytUrl);
        // Explicit "Open via mirror" still works when an enabled mirror exists
        service.HasConfiguredMirror.Should().BeTrue();
        service.TryGetMirrorUrl(ytUrl).Should().Be("https://yewtu.be/watch?v=dQw4w9WgXcQ");

        // Enabled + UseMirrorForOpenInBrowser = false -> passthrough
        settings.Enabled = true;
        settings.UseMirrorForOpenInBrowser = false;
        service.IsBrowserMirrorActive.Should().BeFalse();
        service.ResolveBrowserUrl(ytUrl).Should().Be(ytUrl);

        // Enabled + UseMirrorForOpenInBrowser = true -> rewritten
        settings.UseMirrorForOpenInBrowser = true;
        service.IsBrowserMirrorActive.Should().BeTrue();
        service.ResolveBrowserUrl(ytUrl).Should().Be("https://yewtu.be/watch?v=dQw4w9WgXcQ");
    }

    [Fact]
    public void TryGetDownloadFallbackUrl_RespectsEnabledAndUseMirrorFallbackForDownloads()
    {
        const string ytUrl = "https://youtu.be/dQw4w9WgXcQ";
        var settings = new MirrorSettings
        {
            Enabled = false,
            UseMirrorFallbackForDownloads = true,
            ActiveMirrorId = "piped-1",
            Instances = [PipedMirror()]
        };
        var service = CreateService(settings);

        service.IsDownloadFallbackActive.Should().BeFalse();
        service.TryGetDownloadFallbackUrl(ytUrl).Should().BeNull();

        settings.Enabled = true;
        settings.UseMirrorFallbackForDownloads = false;
        service.IsDownloadFallbackActive.Should().BeFalse();
        service.TryGetDownloadFallbackUrl(ytUrl).Should().BeNull();

        settings.UseMirrorFallbackForDownloads = true;
        service.IsDownloadFallbackActive.Should().BeTrue();
        service.TryGetDownloadFallbackUrl(ytUrl).Should().Be("https://piped.video/watch?v=dQw4w9WgXcQ");
    }

    [Fact]
    public void GetActiveMirror_FallsBackToFirstEnabledValidMirror_WhenActiveIdDisabledOrMissing()
    {
        var disabled = InvidiousMirror("https://disabled.example");
        disabled.IsEnabled = false;
        var valid = PipedMirror("https://piped.video");

        var settings = new MirrorSettings
        {
            Enabled = true,
            ActiveMirrorId = disabled.Id,
            Instances = [disabled, valid]
        };
        var service = CreateService(settings);

        service.GetActiveMirror().Should().BeSameAs(valid);

        valid.IsEnabled = false;
        service.GetActiveMirror().Should().BeNull();
        service.HasConfiguredMirror.Should().BeFalse();
    }

    // ===== Settings Persistence =====

    [Fact]
    public async Task SettingsService_RoundTrip_ShouldPersistMirrorSettingsAndHealthMetadata()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mio-mirror-settings-{Guid.NewGuid():N}.json");
        try
        {
            var checkedAt = new DateTime(2026, 6, 15, 12, 30, 0, DateTimeKind.Utc);
            var settingsService = new SettingsService(tempFile);
            settingsService.Settings.Mirror = new MirrorSettings
            {
                Enabled = true,
                UseMirrorForOpenInBrowser = true,
                UseMirrorFallbackForDownloads = true,
                ActiveMirrorId = "custom-home",
                Instances =
                [
                    new MirrorInstance
                    {
                        Id = "custom-home",
                        Name = "Home Invidious",
                        BaseUrl = "http://192.168.1.50:3000",
                        Kind = MirrorKind.Invidious,
                        IsEnabled = true,
                        LastHealthy = true,
                        LastLatencyMs = 42,
                        LastHealthCheckUtc = checkedAt
                    }
                ]
            };

            await settingsService.SaveSettingsAsync(settingsService.Settings);

            var reloadedService = new SettingsService(tempFile);
            var mirror = reloadedService.Settings.Mirror;

            mirror.Enabled.Should().BeTrue();
            mirror.UseMirrorForOpenInBrowser.Should().BeTrue();
            mirror.UseMirrorFallbackForDownloads.Should().BeTrue();
            mirror.ActiveMirrorId.Should().Be("custom-home");
            mirror.Instances.Should().ContainSingle();
            mirror.Instances[0].Name.Should().Be("Home Invidious");
            mirror.Instances[0].BaseUrl.Should().Be("http://192.168.1.50:3000");
            mirror.Instances[0].Kind.Should().Be(MirrorKind.Invidious);
            mirror.Instances[0].LastHealthy.Should().BeTrue();
            mirror.Instances[0].LastLatencyMs.Should().Be(42);
            mirror.Instances[0].LastHealthCheckUtc.Should().Be(checkedAt);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task SettingsService_EmptyInstancesList_ShouldPersistEmptyWithoutReseeding()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mio-mirror-empty-{Guid.NewGuid():N}.json");
        try
        {
            var settingsService = new SettingsService(tempFile);
            settingsService.Settings.Mirror.Instances = [];
            settingsService.Settings.Mirror.ActiveMirrorId = null;

            await settingsService.SaveSettingsAsync(settingsService.Settings);

            var reloaded = new SettingsService(tempFile);
            reloaded.Settings.Mirror.Instances.Should().BeEmpty();
            reloaded.Settings.Mirror.ActiveMirrorId.Should().BeNull();
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void AppSettings_DeserializedFromLegacyJsonWithoutMirror_ShouldHaveSafeDefaults()
    {
        const string legacyJson = """{"DownloadFolder": "C:\\Videos", "DarkMode": true}""";

        var deserialized = JsonSerializer.Deserialize<AppSettings>(legacyJson);

        deserialized.Should().NotBeNull();
        deserialized!.Mirror.Should().NotBeNull();
        deserialized.Mirror.Enabled.Should().BeFalse();
        deserialized.Mirror.UseMirrorForOpenInBrowser.Should().BeTrue();
        deserialized.Mirror.UseMirrorFallbackForDownloads.Should().BeFalse();
        deserialized.Mirror.Instances.Should().NotBeEmpty();
    }

    // ===== Mocked Health Checks =====

    [Fact]
    public async Task TestMirrorAsync_InvidiousHealthy_ShouldCallStatsEndpointAndRecordLatency()
    {
        Uri? requestedUri = null;
        HttpMethod? requestedMethod = null;
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((req, _) =>
            {
                requestedUri = req.RequestUri;
                requestedMethod = req.Method;
            })
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"version":"2.0","software":{"name":"invidious"}}""")
            });

        using var client = new HttpClient(handler.Object);
        var service = CreateService(httpClient: client);
        var instance = InvidiousMirror("https://yewtu.be/");

        var result = await service.TestMirrorAsync(instance);

        result.IsHealthy.Should().BeTrue();
        result.StatusCode.Should().Be(200);
        result.ErrorMessage.Should().BeNull();
        result.LatencyMs.Should().BeGreaterThanOrEqualTo(0);

        requestedMethod.Should().Be(HttpMethod.Get);
        requestedUri.Should().Be(new Uri("https://yewtu.be/api/v1/stats"));

        instance.LastHealthy.Should().BeTrue();
        instance.LastLatencyMs.Should().Be(result.LatencyMs);
        instance.LastHealthCheckUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task TestMirrorAsync_InvidiousServerError_ShouldMarkUnhealthy()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        using var client = new HttpClient(handler.Object);
        var service = CreateService(httpClient: client);
        var instance = InvidiousMirror();

        var result = await service.TestMirrorAsync(instance);

        result.IsHealthy.Should().BeFalse();
        result.StatusCode.Should().Be(503);
        result.ErrorMessage.Should().Contain("503");
        instance.LastHealthy.Should().BeFalse();
        instance.LastLatencyMs.Should().Be(result.LatencyMs);
        instance.LastHealthCheckUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task TestMirrorAsync_PipedMirror_ShouldUseHeadAndFallbackToGetOn405()
    {
        var methods = new List<HttpMethod>();
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
            {
                methods.Add(req.Method);
                return req.Method == HttpMethod.Head
                    ? new HttpResponseMessage(HttpStatusCode.MethodNotAllowed)
                    : new HttpResponseMessage(HttpStatusCode.OK);
            });

        using var client = new HttpClient(handler.Object);
        var service = CreateService(httpClient: client);
        var instance = PipedMirror("https://piped.video");

        var result = await service.TestMirrorAsync(instance);

        result.IsHealthy.Should().BeTrue();
        result.StatusCode.Should().Be(200);
        methods.Should().Equal(HttpMethod.Head, HttpMethod.Get);
        instance.LastHealthy.Should().BeTrue();
    }

    [Fact]
    public async Task TestMirrorAsync_NetworkFailure_ShouldReturnUnhealthyWithError()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("Name or service not known"));

        using var client = new HttpClient(handler.Object);
        var service = CreateService(httpClient: client);
        var instance = CustomMirror("https://offline.invalid");

        var result = await service.TestMirrorAsync(instance);

        result.IsHealthy.Should().BeFalse();
        result.ErrorMessage.Should().Contain("Name or service not known");
        instance.LastHealthy.Should().BeFalse();
    }

    [Fact]
    public async Task TestMirrorAsync_Timeout_ShouldReturnUnhealthyWithTimeoutMessage()
    {
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage _, CancellationToken ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });

        using var client = new HttpClient(handler.Object);
        var service = CreateService(httpClient: client, timeout: TimeSpan.FromMilliseconds(50));
        var instance = CustomMirror("https://slow.example");

        var result = await service.TestMirrorAsync(instance);

        result.IsHealthy.Should().BeFalse();
        result.ErrorMessage.Should().ContainEquivalentOf("timed out");
        instance.LastHealthy.Should().BeFalse();
    }

    [Fact]
    public async Task TestMirrorAsync_InvalidScheme_ShouldFailWithoutMakingHttpRequest()
    {
        var handler = new Mock<HttpMessageHandler>();
        using var client = new HttpClient(handler.Object, disposeHandler: false);
        var service = CreateService(httpClient: client);
        var instance = CustomMirror("javascript:alert(1)");

        var result = await service.TestMirrorAsync(instance);

        result.IsHealthy.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrWhiteSpace();
        instance.LastHealthy.Should().BeFalse();
        handler.Protected().Verify(
            "SendAsync",
            Times.Never(),
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    // ===== DownloadService Mirror Fallback Integration =====

    private sealed class FakeYtDlpRunner : IYtDlpRunner
    {
        public string YoutubeDLPath { get; set; } = "yt-dlp";
        public string FFmpegPath { get; set; } = "ffmpeg";
        public string OutputFolder { get; set; } = string.Empty;
        public string OutputFileTemplate { get; set; } = "%(title)s.%(ext)s";

        public List<string> FetchUrls { get; } = [];
        public List<string> DownloadUrls { get; } = [];
        public List<string?> DownloadCookiesFromBrowser { get; } = [];
        public List<string?> DownloadCookies { get; } = [];
        public Func<string, RunResult<VideoData>>? OnFetch { get; set; }
        public Func<string, RunResult<string>>? OnDownload { get; set; }

        public Task<RunResult<VideoData>> RunVideoDataFetchAsync(
            string url,
            OptionSet? overrideOptions = null,
            CancellationToken ct = default)
        {
            FetchUrls.Add(url);
            var result = OnFetch?.Invoke(url) ?? new RunResult<VideoData>(false, ["ERROR"], null!);
            return Task.FromResult(result);
        }

        public Task<RunResult<string>> RunVideoDownloadAsync(
            string url,
            IProgress<DownloadProgress>? progress = null,
            IProgress<string>? output = null,
            CancellationToken ct = default,
            OptionSet? overrideOptions = null)
        {
            DownloadUrls.Add(url);
            DownloadCookiesFromBrowser.Add(overrideOptions?.CookiesFromBrowser);
            DownloadCookies.Add(overrideOptions?.Cookies);
            var result = OnDownload?.Invoke(url) ?? new RunResult<string>(false, ["ERROR"], null!);
            return Task.FromResult(result);
        }
    }

    [Fact]
    public async Task DownloadService_FetchVideoInfoAsync_WhenFallbackEnabledAndYouTubeFails_ShouldRetryWithMirrorUrl()
    {
        var tempFolder = Path.Combine(Path.GetTempPath(), $"mio-mirror-dl-{Guid.NewGuid():N}");
        try
        {
            var settings = new AppSettings
            {
                DownloadFolder = tempFolder,
                Mirror = new MirrorSettings
                {
                    Enabled = true,
                    UseMirrorFallbackForDownloads = true,
                    ActiveMirrorId = "inv-1",
                    Instances = [InvidiousMirror("https://yewtu.be")]
                }
            };

            var mockRepo = new Mock<IVideoRepository>();
            var fakeRunner = new FakeYtDlpRunner
            {
                OnFetch = url => url.StartsWith("https://yewtu.be/", StringComparison.Ordinal)
                    ? new RunResult<VideoData>(true, [], new VideoData { Title = "Mirror Video", Duration = 60 })
                    : new RunResult<VideoData>(false, ["Sign in to confirm you're not a bot"], null!)
            };

            var mirrorService = new MirrorService(settings, _mockLogger.Object);
            var downloadService = new DownloadService(settings, mockRepo.Object, _mockLogger.Object, null, fakeRunner, mirrorService: mirrorService);

            var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ" };
            var data = await downloadService.FetchVideoInfoAsync(item);

            data.Should().NotBeNull();
            data!.Title.Should().Be("Mirror Video");
            fakeRunner.FetchUrls.Should().Equal(
                "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
                "https://yewtu.be/watch?v=dQw4w9WgXcQ");
        }
        finally
        {
            if (Directory.Exists(tempFolder)) Directory.Delete(tempFolder, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadService_FetchVideoInfoAsync_WhenFallbackDisabled_ShouldNotRetryWithMirrorUrl()
    {
        var tempFolder = Path.Combine(Path.GetTempPath(), $"mio-mirror-dl-off-{Guid.NewGuid():N}");
        try
        {
            var settings = new AppSettings
            {
                DownloadFolder = tempFolder,
                Mirror = new MirrorSettings
                {
                    Enabled = true,
                    UseMirrorFallbackForDownloads = false,
                    ActiveMirrorId = "inv-1",
                    Instances = [InvidiousMirror("https://yewtu.be")]
                }
            };

            var mockRepo = new Mock<IVideoRepository>();
            var fakeRunner = new FakeYtDlpRunner
            {
                OnFetch = _ => new RunResult<VideoData>(false, ["ERROR"], null!)
            };

            var mirrorService = new MirrorService(settings, _mockLogger.Object);
            var downloadService = new DownloadService(settings, mockRepo.Object, _mockLogger.Object, null, fakeRunner, mirrorService: mirrorService);

            var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ" };
            var data = await downloadService.FetchVideoInfoAsync(item);

            data.Should().BeNull();
            fakeRunner.FetchUrls.Should().ContainSingle().Which.Should().Be("https://www.youtube.com/watch?v=dQw4w9WgXcQ");
        }
        finally
        {
            if (Directory.Exists(tempFolder)) Directory.Delete(tempFolder, recursive: true);
        }
    }

    // ===== Settings ViewModel & Browser Open Integration =====

    [Fact]
    public async Task MirrorSettingsViewModel_AddSelectTestAndRemove_ShouldUpdateSettingsAndRowsInline()
    {
        var appSettings = new AppSettings
        {
            Mirror = new MirrorSettings
            {
                Enabled = false,
                ActiveMirrorId = null,
                Instances = []
            }
        };

        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK));

        using var client = new HttpClient(handler.Object, disposeHandler: false);
        var mirrorService = new MirrorService(() => appSettings, _mockLogger.Object, client);
        var vm = new MirrorSettingsViewModel(() => appSettings, mirrorService, _mockLogger.Object);

        // Reject malicious scheme inline without throwing
        vm.NewName = "Bad";
        vm.NewBaseUrl = "javascript:alert(1)";
        vm.AddInstanceCommand.Execute(null);
        vm.HasFormError.Should().BeTrue();
        vm.Instances.Should().BeEmpty();

        // Add valid Invidious instance
        vm.NewName = "My Invidious";
        vm.NewKind = MirrorSettingsViewModel.KindOptions[0];
        vm.NewBaseUrl = "https://invidious.example.org/";
        vm.AddInstanceCommand.Execute(null);
        vm.HasFormError.Should().BeFalse();
        vm.Instances.Should().ContainSingle();
        vm.Instances[0].BaseUrl.Should().Be("https://invidious.example.org");
        vm.Instances[0].IsActive.Should().BeTrue();
        appSettings.Mirror.ActiveMirrorId.Should().Be(vm.Instances[0].Id);

        // Duplicate URL rejected inline
        vm.NewName = "Duplicate";
        vm.NewBaseUrl = "https://invidious.example.org";
        vm.AddInstanceCommand.Execute(null);
        vm.HasFormError.Should().BeTrue();
        vm.Instances.Should().ContainSingle();

        // Add second instance (Piped) and switch active selection
        vm.NewName = "My Piped";
        vm.NewKind = MirrorSettingsViewModel.KindOptions[1];
        vm.NewBaseUrl = "https://piped.example.org";
        vm.AddInstanceCommand.Execute(null);
        vm.Instances.Should().HaveCount(2);

        vm.SelectActiveMirrorCommand.Execute(vm.Instances[1]);
        vm.Instances[0].IsActive.Should().BeFalse();
        vm.Instances[1].IsActive.Should().BeTrue();
        appSettings.Mirror.ActiveMirrorId.Should().Be(vm.Instances[1].Id);

        // Test health check updates badge and latency
        await vm.TestInstanceCommand.ExecuteAsync(vm.Instances[1]);
        vm.Instances[1].IsHealthyBadge.Should().BeTrue();
        vm.Instances[1].StatusBadgeText.Should().StartWith("Online ·");

        // Remove active instance reassigns ActiveMirrorId to remaining instance
        vm.RemoveInstanceCommand.Execute(vm.Instances[1]);
        vm.Instances.Should().ContainSingle();
        appSettings.Mirror.ActiveMirrorId.Should().Be(vm.Instances[0].Id);
        vm.Instances[0].IsActive.Should().BeTrue();
    }

    [Fact]
    public void VideoInfoDialogViewModel_OpenUrlAndOpenInMirror_ShouldUseMirrorSettings()
    {
        var originalSuppressed = SystemShell.IsSuppressed;
        SystemShell.IsSuppressed = true;
        try
        {
            var settings = new AppSettings
            {
                Mirror = new MirrorSettings
                {
                    Enabled = true,
                    UseMirrorForOpenInBrowser = true,
                    ActiveMirrorId = "inv-1",
                    Instances = [InvidiousMirror("https://yewtu.be")]
                }
            };
            var mirrorService = new MirrorService(settings, _mockLogger.Object);
            var video = new Video { Title = "Test", Url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=15" };
            var vm = new VideoInfoDialogViewModel(video, mirrorService);

            vm.HasMirrorUrl.Should().BeTrue();
            vm.MirrorUrl.Should().Be("https://yewtu.be/watch?v=dQw4w9WgXcQ&t=15");

            vm.OpenUrlCommand.Execute(null);
            SystemShell.LastOpened.Should().Be("https://yewtu.be/watch?v=dQw4w9WgXcQ&t=15");

            settings.Mirror.UseMirrorForOpenInBrowser = false;
            vm.OpenUrlCommand.Execute(null);
            SystemShell.LastOpened.Should().Be("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=15");

            vm.OpenInMirrorCommand.Execute(null);
            SystemShell.LastOpened.Should().Be("https://yewtu.be/watch?v=dQw4w9WgXcQ&t=15");
        }
        finally
        {
            SystemShell.IsSuppressed = originalSuppressed;
        }
    }

    [Theory]
    [InlineData("https://youtube.com@evil.example")]
    [InlineData("https://user:pass@yewtu.be")]
    [InlineData("https://www.youtube.com")]
    [InlineData("https://youtu.be")]
    [InlineData("https://yewtu.be?foo=bar")]
    [InlineData("https://yewtu.be#frag")]
    public void IsValidBaseUrl_ShouldRejectUserInfoYouTubeHostsAndQueryOrFragment(string badUrl)
    {
        var service = CreateService();
        service.IsValidBaseUrl(badUrl, out _, out var error).Should().BeFalse();
        error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void TryGetMirrorUrl_ShouldRejectDotTraversalAndAvoidDoubleEncoding()
    {
        var service = CreateService();
        service.TryGetMirrorUrl("https://www.youtube.com/c/%2e%2e").Should().BeNull();
        service.TryGetMirrorUrl("https://www.youtube.com/channel/..").Should().BeNull();
        service.TryGetMirrorUrl("https://www.youtube.com/c/My%20Channel")
            .Should().Be("https://yewtu.be/c/My%20Channel");
    }

    [Fact]
    public async Task DownloadService_DownloadVideoAsync_WhenPrimaryFails_ShouldFallbackToMirrorAndStripYouTubeAuth()
    {
        var tempFolder = Path.Combine(Path.GetTempPath(), $"mio-mirror-dl-ok-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempFolder);
        try
        {
            var outputFile = Path.Combine(tempFolder, "Mirror Video.mp4");
            await File.WriteAllBytesAsync(outputFile, [1, 2, 3, 4]);

            var settings = new AppSettings
            {
                DownloadFolder = tempFolder,
                Download = new DownloadSettings { CookiesFromBrowser = "firefox" },
                Mirror = new MirrorSettings
                {
                    Enabled = true,
                    UseMirrorFallbackForDownloads = true,
                    ActiveMirrorId = "inv-1",
                    Instances = [InvidiousMirror("https://yewtu.be")]
                }
            };

            var mockRepo = new Mock<IVideoRepository>();
            mockRepo.Setup(r => r.GetByUrlAsync(It.IsAny<string>())).ReturnsAsync((Video?)null);
            mockRepo.Setup(r => r.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => v);
            mockRepo.Setup(r => r.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => v);

            var fakeRunner = new FakeYtDlpRunner
            {
                OnFetch = url => new RunResult<VideoData>(true, [], new VideoData { Title = "Mirror Video", Duration = 60 }),
                OnDownload = url => url.StartsWith("https://yewtu.be/", StringComparison.Ordinal)
                    ? new RunResult<string>(true, [], outputFile)
                    : new RunResult<string>(false, ["Sign in to confirm you're not a bot"], null!)
            };

            var mirrorService = new MirrorService(settings, _mockLogger.Object);
            var downloadService = new DownloadService(settings, mockRepo.Object, _mockLogger.Object, null, fakeRunner, mirrorService: mirrorService);

            var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ" };
            await downloadService.DownloadVideoAsync(item);

            item.Status.Should().Be(MakeItOffline.Avalonia.Models.DownloadStatus.Complete);
            fakeRunner.DownloadUrls.Should().Equal(
                "https://www.youtube.com/watch?v=dQw4w9WgXcQ",
                "https://yewtu.be/watch?v=dQw4w9WgXcQ");
            fakeRunner.DownloadCookiesFromBrowser.Should().Equal("firefox", null);
            fakeRunner.DownloadCookies.Should().Equal(null, null);
        }
        finally
        {
            if (Directory.Exists(tempFolder)) Directory.Delete(tempFolder, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadService_DownloadVideoAsync_WhenBothPrimaryAndMirrorFail_ShouldPreservePrimaryYouTubeError()
    {
        var tempFolder = Path.Combine(Path.GetTempPath(), $"mio-mirror-dl-fail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempFolder);
        try
        {
            var settings = new AppSettings
            {
                DownloadFolder = tempFolder,
                Mirror = new MirrorSettings
                {
                    Enabled = true,
                    UseMirrorFallbackForDownloads = true,
                    ActiveMirrorId = "inv-1",
                    Instances = [InvidiousMirror("https://yewtu.be")]
                }
            };

            var mockRepo = new Mock<IVideoRepository>();
            mockRepo.Setup(r => r.GetByUrlAsync(It.IsAny<string>())).ReturnsAsync((Video?)null);
            mockRepo.Setup(r => r.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => v);
            mockRepo.Setup(r => r.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => v);

            var fakeRunner = new FakeYtDlpRunner
            {
                OnFetch = _ => new RunResult<VideoData>(false, ["ERROR: Private video"], null!),
                OnDownload = url => url.StartsWith("https://yewtu.be/", StringComparison.Ordinal)
                    ? new RunResult<string>(false, ["HTTP Error 503: Service Unavailable"], null!)
                    : new RunResult<string>(false, ["ERROR: Sign in to confirm your age"], null!)
            };

            var mirrorService = new MirrorService(settings, _mockLogger.Object);
            var downloadService = new DownloadService(settings, mockRepo.Object, _mockLogger.Object, null, fakeRunner, mirrorService: mirrorService);

            var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ" };
            var ok = await downloadService.DownloadVideoAsync(item);

            ok.Should().BeFalse();
            item.Status.Should().Be(MakeItOffline.Avalonia.Models.DownloadStatus.Failed);
            item.ErrorMessage.Should().NotContain("503");
        }
        finally
        {
            if (Directory.Exists(tempFolder)) Directory.Delete(tempFolder, recursive: true);
        }
    }

    [Fact]
    public async Task MirrorSettingsViewModel_WhenRowRemovedDuringTest_ShouldIgnoreStaleResult()
    {
        var appSettings = new AppSettings
        {
            Mirror = new MirrorSettings
            {
                Enabled = true,
                Instances = [InvidiousMirror("https://yewtu.be")]
            }
        };

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var httpClient = new HttpClient(new DelegateHttpMessageHandler((req, ct) =>
        {
            started.TrySetResult();
            return gate.Task.WaitAsync(ct);
        }));

        var mirrorService = new MirrorService(() => appSettings, _mockLogger.Object, httpClient, TimeSpan.FromSeconds(10));
        var onChangedCalls = 0;
        var vm = new MirrorSettingsViewModel(() => appSettings, mirrorService, _mockLogger.Object, () => onChangedCalls++);
        var row = vm.Instances.Single();

        var testTask = vm.TestInstanceCommand.ExecuteAsync(row);
        await started.Task;

        vm.RemoveInstanceCommand.Execute(row);
        var callsAfterRemove = onChangedCalls;
        gate.TrySetResult(new HttpResponseMessage(HttpStatusCode.OK));
        await testTask;

        vm.Instances.Should().BeEmpty();
        vm.StatusMessage.Should().Contain("Removed mirror");
        onChangedCalls.Should().Be(callsAfterRemove);
    }

    private sealed class DelegateHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => sendAsync(request, cancellationToken);
    }
}
