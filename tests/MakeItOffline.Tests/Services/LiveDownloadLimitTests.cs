using System;
using System.IO;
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

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Raising "Concurrent downloads" or the per-site limit must start more downloads right away, not after a restart.
/// </summary>
public sealed class LiveDownloadLimitTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "LiveLimits", Guid.NewGuid().ToString("N"));

    public LiveDownloadLimitTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public void PerSiteLimit_ShouldFollowTheSettingWithoutARestart()
    {
        var settings = new AppSettings { PerDomainConcurrentLimit = 2 };
        var throttle = new DownloadThrottleService(settings, new Mock<ILoggerService>().Object);

        settings.PerDomainConcurrentLimit = 6;

        throttle.PerDomainLimit.Should().Be(6);
    }

    [Fact]
    public async Task RaisingConcurrentDownloads_ShouldLetAWaitingDownloadStart()
    {
        var settings = new AppSettings { DownloadFolder = _folder, MaxConcurrentDownloads = 1 };
        var release = new TaskCompletionSource();
        var started = 0;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (url, _, _, ct, _) =>
            {
                Interlocked.Increment(ref started);
                await release.Task.WaitAsync(ct);
                var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.mp4");
                await File.WriteAllBytesAsync(path, new byte[8], ct);
                return new RunResult<string>(true, [], path);
            }
        };
        var videos = new Mock<IVideoRepository>();
        videos.Setup(r => r.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => { v.Id = 1; return v; });
        videos.Setup(r => r.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => v);
        var service = new DownloadService(settings, videos.Object, new Mock<ILoggerService>().Object, null, runner, null);

        var first = service.DownloadVideoAsync(new DownloadItem { Url = "https://www.youtube.com/watch?v=one", VpnRoute = VpnRoutes.Direct });
        await WaitUntil(() => started == 1);
        var second = service.DownloadVideoAsync(new DownloadItem { Url = "https://www.youtube.com/watch?v=two", VpnRoute = VpnRoutes.Direct });
        // A download that must not start has no signal to wait for: give a wrong one time to show
        await Task.Delay(300);
        started.Should().Be(1, "only one slot is open");

        settings.MaxConcurrentDownloads = 2;
        var third = service.DownloadVideoAsync(new DownloadItem { Url = "https://www.youtube.com/watch?v=three", VpnRoute = VpnRoutes.Direct });

        await WaitUntil(() => started >= 2);
        release.SetResult();
        await Task.WhenAll(first, second, third);
    }

    private static Task WaitUntil(Func<bool> condition) => TestWait.UntilAsync(condition, "the downloads start");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }
}
