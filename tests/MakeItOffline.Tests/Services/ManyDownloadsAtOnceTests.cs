using System;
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

namespace MakeItOffline.Tests.Services;

/// <summary>Up to 32 downloads at once: nothing below the setting may allow fewer.</summary>
public sealed class ManyDownloadsAtOnceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "ManyAtOnce", Guid.NewGuid().ToString("N"));

    public ManyDownloadsAtOnceTests() => Directory.CreateDirectory(_folder);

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

    [Fact]
    public void TheSetting_ShouldAllowAsManyAsTartube() => BandwidthSettings.MaxDownloadsAtOnce.Should().Be(32);

    [Fact]
    public async Task YtDlpRuns_ShouldNotWaitForEachOther()
    {
        // A stand-in for yt-dlp that says it started and ends once the file "go" is there
        const int Runs = 12;
        var program = Path.Combine(_folder, OperatingSystem.IsWindows() ? "yt-dlp.cmd" : "yt-dlp");
        if (OperatingSystem.IsWindows())
        {
            await File.WriteAllTextAsync(program,
                "@echo off\r\nset n=0\r\n:next\r\nset /a n+=1\r\nmkdir \"%~dp0run-%n%\" 2>nul || goto next\r\n:wait\r\nif exist \"%~dp0go\" exit /b 0\r\nping -n 2 127.0.0.1 >nul\r\ngoto wait\r\n");
        }
        else
        {
            await File.WriteAllTextAsync(program,
                "#!/bin/sh\nmkdir \"$(dirname \"$0\")/run-$$\"\nwhile [ ! -e \"$(dirname \"$0\")/go\" ]; do sleep 0.2; done\n");
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var settings = new AppSettings { DownloadFolder = _folder, YtDlpPath = program, FFmpegPath = "ffmpeg-missing", MaxConcurrentDownloads = Runs };
        var videos = new Mock<IVideoRepository>();
        videos.Setup(r => r.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => v);
        videos.Setup(r => r.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => v);
        var service = new DownloadService(settings, videos.Object, new Mock<ILoggerService>().Object);
        using var stop = new CancellationTokenSource();
        var runs = Enumerable.Range(0, Runs)
            .Select(n => new DownloadItem { Url = $"https://example.org/{n}", VpnRoute = VpnRoutes.Direct })
            .Select(item => service.DownloadVideoAsync(item, profile: null, terminal: null, stop.Token)).ToList();
        try
        {
            await TestWait.UntilAsync(() => Directory.GetDirectories(_folder, "run-*").Length >= Runs, "all of them run at the same time",
                TimeSpan.FromSeconds(60));
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(_folder, "go"), string.Empty);
            await stop.CancelAsync();
            await TestWait.ForAsync(Task.WhenAll(runs));
        }
    }
}
