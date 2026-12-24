using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class ChannelAvatarServiceTests : IDisposable
{
    private readonly string _tempDir;

    public ChannelAvatarServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mio-avatar-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    [Fact]
    public async Task CacheAvatarAsync_ShouldDownloadAndSaveAvatarToTempDirectory()
    {
        var imageBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4 };
        var requestCount = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            requestCount++;
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(imageBytes)
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            return resp;
        });

        using var http = new HttpClient(handler);
        var service = new ChannelAvatarService(http, _tempDir);
        var channel = new Channel
        {
            Id = 42,
            ChannelId = "UC_TEST_42",
            Name = "Test Channel",
            Url = "https://www.youtube.com/@test",
            ThumbnailUrl = "https://cdn.example.com/avatar.jpg"
        };

        var savedPath = await service.CacheAvatarAsync(channel);

        savedPath.Should().NotBeNull();
        File.Exists(savedPath!).Should().BeTrue();
        Path.GetDirectoryName(savedPath)!.Should().Be(_tempDir);
        Path.GetExtension(savedPath).Should().Be(".jpg");
        (await File.ReadAllBytesAsync(savedPath!)).Should().Equal(imageBytes);
        requestCount.Should().Be(1);

        // Second call without forceRefresh should reuse local file without another HTTP request
        channel.ThumbnailFilePath = savedPath;
        var cachedPath = await service.CacheAvatarAsync(channel);
        cachedPath.Should().Be(savedPath);
        requestCount.Should().Be(1);
    }

    [Fact]
    public async Task CacheAvatarAsync_WithForceRefresh_ShouldRedownloadAndOverwrite()
    {
        var version = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            version++;
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, (byte)version })
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            return resp;
        });

        using var http = new HttpClient(handler);
        var service = new ChannelAvatarService(http, _tempDir);
        var channel = new Channel
        {
            Id = 7,
            ChannelId = "UC_REFRESH",
            Name = "Refreshable",
            Url = "https://www.youtube.com/@refresh",
            ThumbnailUrl = "https://cdn.example.com/avatar"
        };

        var first = await service.CacheAvatarAsync(channel);
        channel.ThumbnailFilePath = first;
        var second = await service.CacheAvatarAsync(channel, forceRefresh: true);

        second.Should().NotBeNull();
        version.Should().Be(2);
        (await File.ReadAllBytesAsync(second!)).Should().Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 2 });
    }

    [Fact]
    public async Task CacheChannelMediaAsync_ShouldDownloadBothAvatarAndBanner()
    {
        var avatarBytes = new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P', 1 };
        var bannerBytes = new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P', 9 };
        var handler = new StubHttpMessageHandler(req =>
        {
            var isBanner = req.RequestUri!.AbsoluteUri.Contains("banner", StringComparison.OrdinalIgnoreCase);
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(isBanner ? bannerBytes : avatarBytes)
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("image/webp");
            return resp;
        });

        using var http = new HttpClient(handler);
        var service = new ChannelAvatarService(http, _tempDir);
        var channel = new Channel
        {
            Id = 10,
            ChannelId = "UC_MEDIA_10",
            Name = "Media Channel",
            Url = "https://www.youtube.com/@media",
            ThumbnailUrl = "https://cdn.example.com/avatar.webp",
            BannerUrl = "https://cdn.example.com/banner.webp"
        };

        var result = await service.CacheChannelMediaAsync(channel);

        result.AvatarFilePath.Should().NotBeNull();
        result.BannerFilePath.Should().NotBeNull();
        File.Exists(result.AvatarFilePath!).Should().BeTrue();
        File.Exists(result.BannerFilePath!).Should().BeTrue();
        (await File.ReadAllBytesAsync(result.AvatarFilePath!)).Should().Equal(avatarBytes);
        (await File.ReadAllBytesAsync(result.BannerFilePath!)).Should().Equal(bannerBytes);
    }

    [Fact]
    public async Task CacheChannelMediaAsync_WhenChannelUsesNamedVpnRoute_ShouldSkipDirectHttpDownload()
    {
        var requestsMade = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            requestsMade++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) };
        });

        using var http = new HttpClient(handler);
        var service = new ChannelAvatarService(http, _tempDir);
        var channel = new Channel
        {
            Id = 11,
            Name = "VPN Channel",
            Url = "https://www.youtube.com/@vpn",
            VpnRoute = "Proton 1",
            ThumbnailUrl = "https://cdn.example.com/avatar.jpg",
            BannerUrl = "https://cdn.example.com/banner.jpg"
        };

        var result = await service.CacheChannelMediaAsync(channel);

        requestsMade.Should().Be(0, "channels pinned to a VPN route must not leak direct HTTP requests");
        result.AvatarFilePath.Should().BeNull();
        result.BannerFilePath.Should().BeNull();
    }

    [Fact]
    public async Task CacheAvatarAsync_WithDangerousChannelId_ShouldSanitizeFilenameInsideCacheDir()
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 })
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            return resp;
        });

        using var http = new HttpClient(handler);
        var service = new ChannelAvatarService(http, _tempDir);
        var channel = new Channel
        {
            Id = 99,
            ChannelId = "../../evil/..\\path:name*?",
            Name = "Bad Name",
            Url = "https://www.youtube.com/@bad",
            ThumbnailUrl = "https://cdn.example.com/avatar.jpg"
        };

        var savedPath = await service.CacheAvatarAsync(channel);

        savedPath.Should().NotBeNull();
        Path.GetFullPath(savedPath!).Should().StartWith(Path.GetFullPath(_tempDir));
        Path.GetFileName(savedPath).Should().NotContain("..");
    }

    [Fact]
    public async Task CacheAvatarAsync_WhenPayloadExceedsSizeLimit_ShouldRejectAndLeaveNoFile()
    {
        var oversized = new byte[1024];
        var handler = new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(oversized)
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            return resp;
        });

        using var http = new HttpClient(handler);
        var service = new ChannelAvatarService(http, _tempDir, maxAvatarBytes: 256, maxBannerBytes: 512);
        var channel = new Channel
        {
            Id = 12,
            ChannelId = "UC_BIG",
            Name = "Huge Avatar",
            Url = "https://www.youtube.com/@big",
            ThumbnailUrl = "https://cdn.example.com/big.jpg"
        };

        var savedPath = await service.CacheAvatarAsync(channel);

        savedPath.Should().BeNull();
        Directory.GetFiles(_tempDir).Should().BeEmpty();
    }

    [Fact]
    public async Task CacheAvatarAsync_WhenOfflineOrHttpError_ShouldFallbackGracefully()
    {
        var handler = new StubHttpMessageHandler(_ => throw new HttpRequestException("Network unreachable"));

        using var http = new HttpClient(handler);
        var service = new ChannelAvatarService(http, _tempDir);
        var channel = new Channel
        {
            Id = 13,
            ChannelId = "UC_OFFLINE",
            Name = "Offline Channel",
            Url = "https://www.youtube.com/@offline",
            ThumbnailUrl = "https://cdn.example.com/avatar.jpg"
        };

        var savedPath = await service.CacheAvatarAsync(channel);
        savedPath.Should().BeNull();

        // If an existing local file was already present, offline refresh preserves it
        var existingFile = Path.Combine(_tempDir, "existing.jpg");
        await File.WriteAllBytesAsync(existingFile, new byte[] { 1, 2, 3 });
        channel.ThumbnailFilePath = existingFile;

        var fallback = await service.CacheAvatarAsync(channel, forceRefresh: true);
        fallback.Should().Be(existingFile);
    }

    [Fact]
    public async Task CacheAvatarAsync_WhenResponseIsNotAnImage_ShouldReject()
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>not an image</html>")
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
            return resp;
        });

        using var http = new HttpClient(handler);
        var service = new ChannelAvatarService(http, _tempDir);
        var channel = new Channel
        {
            Id = 14,
            ChannelId = "UC_HTML",
            Name = "Html Channel",
            Url = "https://www.youtube.com/@html",
            ThumbnailUrl = "https://cdn.example.com/avatar.jpg"
        };

        var savedPath = await service.CacheAvatarAsync(channel);
        savedPath.Should().BeNull();
    }

    [Fact]
    public void ExtractBannerUrl_ShouldPickBannerUncroppedOrWideThumbnail()
    {
        var withNamedBanner = new VideoData
        {
            Thumbnails =
            [
                new ThumbnailData { ID = "avatar_uncropped", Url = "https://cdn.example.com/avatar.jpg", Width = 900, Height = 900 },
                new ThumbnailData { ID = "banner_uncropped", Url = "https://cdn.example.com/banner-full.jpg", Width = 2560, Height = 423 },
                new ThumbnailData { ID = "0", Url = "https://cdn.example.com/banner-small.jpg", Width = 1060, Height = 175 }
            ]
        };

        ChannelAvatarService.ExtractBannerUrl(withNamedBanner).Should().Be("https://cdn.example.com/banner-full.jpg");

        var withWideFallback = new VideoData
        {
            Thumbnails =
            [
                new ThumbnailData { ID = "0", Url = "https://cdn.example.com/square.jpg", Width = 900, Height = 900 },
                new ThumbnailData { ID = "1", Url = "https://cdn.example.com/wide-small.jpg", Width = 1060, Height = 175 },
                new ThumbnailData { ID = "2", Url = "https://cdn.example.com/wide-large.jpg", Width = 2560, Height = 424 }
            ]
        };

        ChannelAvatarService.ExtractBannerUrl(withWideFallback).Should().Be("https://cdn.example.com/wide-large.jpg");
        ChannelAvatarService.ExtractBannerUrl(new VideoData()).Should().BeNull();
    }

    [Fact]
    public async Task SubscriptionService_FetchChannelMetadataAndCheck_ShouldCacheAvatarAndBannerLocally()
    {
        await using var connection = TestDatabase.InMemory();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(connection.ConnectionString).Options;
        await using (var initCtx = new MakeItOfflineDbContext(options))
            await initCtx.Database.EnsureCreatedAsync();

        var factory = new TestDbContextFactory(options);
        var channelRepo = new ChannelRepository(factory);
        var playlistRepo = new PlaylistRepository(factory);
        var videoRepo = new VideoRepository(factory);

        var avatarBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 10, 20, 30, 40 };
        var bannerBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 50, 60, 70, 80, 90 };
        using var http = new HttpClient(new StubHttpMessageHandler(req =>
        {
            var isBanner = req.RequestUri!.AbsoluteUri.Contains("banner", StringComparison.OrdinalIgnoreCase);
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(isBanner ? bannerBytes : avatarBytes)
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            return resp;
        }));

        var avatarService = new ChannelAvatarService(http, _tempDir);
        var runner = new StubYtDlpRunner(new VideoData
        {
            Channel = "Cached Channel",
            ChannelID = "UC_CACHED_1",
            Description = "Channel desc",
            ChannelFollowerCount = 5000,
            Thumbnails =
            [
                new ThumbnailData { ID = "avatar_uncropped", Url = "https://cdn.example.com/avatar.jpg", Width = 900, Height = 900 },
                new ThumbnailData { ID = "banner_uncropped", Url = "https://cdn.example.com/banner.jpg", Width = 2560, Height = 423 }
            ],
            Entries = []
        });

        var subscriptionService = new SubscriptionService(
            channelRepo, playlistRepo, videoRepo, new AppSettings(), runner, avatarService: avatarService);

        var channel = await channelRepo.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@cached",
            Name = "Loading...",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        await subscriptionService.FetchChannelMetadataAsync(channel);

        var saved = (await channelRepo.GetByIdAsync(channel.Id))!;
        saved.Name.Should().Be("Cached Channel");
        saved.ThumbnailUrl.Should().Be("https://cdn.example.com/avatar.jpg");
        saved.BannerUrl.Should().Be("https://cdn.example.com/banner.jpg");
        saved.ThumbnailFilePath.Should().NotBeNull();
        saved.BannerFilePath.Should().NotBeNull();
        File.Exists(saved.ThumbnailFilePath!).Should().BeTrue();
        File.Exists(saved.BannerFilePath!).Should().BeTrue();
        (await File.ReadAllBytesAsync(saved.ThumbnailFilePath!)).Should().Equal(avatarBytes);
        (await File.ReadAllBytesAsync(saved.BannerFilePath!)).Should().Equal(bannerBytes);
    }

    [Fact]
    public async Task CacheAvatarAsync_ShouldRejectLoopbackPrivateUrlsRedirectsSvgAndAutomaticVpnPool()
    {
        var requests = 0;
        var handler = new StubHttpMessageHandler(req =>
        {
            requests++;
            if (req.RequestUri!.AbsoluteUri.Contains("redirect", StringComparison.Ordinal))
            {
                var redir = new HttpResponseMessage(HttpStatusCode.Redirect);
                redir.Headers.Location = new Uri("http://127.0.0.1:8080/secret");
                return redir;
            }
            if (req.RequestUri.AbsoluteUri.Contains("svg", StringComparison.Ordinal))
            {
                var svg = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<svg></svg>") };
                svg.Content.Headers.ContentType = new MediaTypeHeaderValue("image/svg+xml");
                return svg;
            }
            var ok = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1 })
            };
            ok.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            return ok;
        });

        using var http = new HttpClient(handler);
        using var vpnService = new ChannelAvatarService(http, _tempDir, getVpnGateways: () => "US=socks5h://127.0.0.1:1080");

        // Automatic VPN pool configured: VpnRoute == null must NOT fetch directly
        var autoChannel = new Channel { Id = 1, Name = "Auto", Url = "https://youtube.com/@a", ThumbnailUrl = "https://cdn.example.com/a.jpg" };
        (await vpnService.CacheAvatarAsync(autoChannel)).Should().BeNull();
        requests.Should().Be(0);

        // Explicit Direct route IS allowed
        var directChannel = new Channel { Id = 2, Name = "Direct", Url = "https://youtube.com/@d", VpnRoute = VpnRoutes.Direct, ThumbnailUrl = "https://cdn.example.com/d.jpg" };
        (await vpnService.CacheAvatarAsync(directChannel)).Should().NotBeNull();
        requests.Should().Be(1);

        // SSRF loopback / metadata blocked before network call
        var ssrf = new Channel { Id = 3, Name = "SSRF", Url = "https://youtube.com/@s", VpnRoute = VpnRoutes.Direct, ThumbnailUrl = "http://169.254.169.254/latest/meta-data/" };
        (await vpnService.CacheAvatarAsync(ssrf)).Should().BeNull();
        requests.Should().Be(1);

        // Redirect to 127.0.0.1 blocked
        var redirCh = new Channel { Id = 4, Name = "Redir", Url = "https://youtube.com/@r", VpnRoute = VpnRoutes.Direct, ThumbnailUrl = "https://cdn.example.com/redirect.jpg" };
        (await vpnService.CacheAvatarAsync(redirCh)).Should().BeNull();

        // SVG rejected
        var svgCh = new Channel { Id = 5, Name = "Svg", Url = "https://youtube.com/@svg", VpnRoute = VpnRoutes.Direct, ThumbnailUrl = "https://cdn.example.com/svg.svg" };
        (await vpnService.CacheAvatarAsync(svgCh)).Should().BeNull();
    }

    private sealed class StubYtDlpRunner(VideoData data) : IYtDlpRunner
    {
        public string YoutubeDLPath { get; set; } = string.Empty;
        public string FFmpegPath { get; set; } = string.Empty;
        public string OutputFolder { get; set; } = string.Empty;
        public string OutputFileTemplate { get; set; } = string.Empty;

        public Task<RunResult<VideoData>> RunVideoDataFetchAsync(string url, OptionSet? overrideOptions = null, CancellationToken ct = default)
            => Task.FromResult(new RunResult<VideoData>(true, [], data));

        public Task<RunResult<string>> RunVideoDownloadAsync(string url, IProgress<DownloadProgress>? progress = null, IProgress<string>? output = null, CancellationToken ct = default, OptionSet? overrideOptions = null)
            => Task.FromResult(new RunResult<string>(true, [], string.Empty));
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
