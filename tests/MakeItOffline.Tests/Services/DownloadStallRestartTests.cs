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
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Options;
using UiDownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Settings → Downloads → Restart stalled downloads: a run that receives nothing for the set time is stopped and
/// started again from its part file, up to the set number of restarts, then fails with a message that says so.
/// Like Tartube's operation_auto_restart. No network and no real yt-dlp: a fake runner that hangs or reports progress.
/// </summary>
public sealed class DownloadStallRestartTests : IDisposable
{
    private const string Url = "https://www.youtube.com/watch?v=stall000001";
    private readonly string _folder;
    private readonly AppSettings _settings;

    public DownloadStallRestartTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "StallRestart", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        _settings = new AppSettings
        {
            DownloadFolder = _folder,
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
            TartubeLibraryFolder = () => null,
            StalledAfterOverride = TimeSpan.FromMilliseconds(300),
            StallCheckInterval = TimeSpan.FromMilliseconds(50)
        };
    }

    private RunResult<string> Finished() => new(true, [], Path.Combine(_folder, "Talk.mp4"));

    [Fact]
    public async Task AStalledDownload_IsRestartedAndContinuesItsPartFile()
    {
        var clock = new FakeTimeProvider();
        var calls = 0;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, ct, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    clock.Advance(TimeSpan.FromMilliseconds(300));
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(Finished());
            }
        };
        var item = new DownloadItem { Url = Url };
        var service = CreateService(runner);
        service.Time = clock;

        (await service.DownloadVideoAsync(item).WaitAsync(TimeSpan.FromSeconds(30))).Should().BeTrue();

        runner.DownloadCalls.Should().HaveCount(2);
        runner.DownloadCalls.Should().OnlyContain(call => YtDlpArgs.Count(call.Options!, "--continue") == 1 &&
                                                          YtDlpArgs.Count(call.Options!, "--no-continue") == 0);
        item.Status.Should().Be(UiDownloadStatus.Complete);
    }

    [Fact]
    public async Task ADownloadThatStallsAfterEveryRestart_FailsWithAClearMessage()
    {
        _settings.Pacing.MaxStallRestarts = 2;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, ct, _) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return Finished();
            }
        };
        var item = new DownloadItem { Url = Url };

        (await CreateService(runner).DownloadVideoAsync(item).WaitAsync(TimeSpan.FromSeconds(30))).Should().BeFalse();

        runner.DownloadCalls.Should().HaveCount(3, "the first run and two restarts");
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.ErrorType.Should().Be(YtDlpErrorType.Stalled);
        DownloadService.IsRetryableError(item.ErrorType).Should().BeFalse("it was already restarted as often as Settings allow");
        item.ErrorMessage.Should().StartWith("ERROR: Download stalled: No progress for")
            .And.Contain("It stalled again after 2 restarts.")
            .And.Contain("Its part file is kept");
    }

    [Fact]
    public async Task ADownloadThatKeepsReceivingData_IsNeverRestarted()
    {
        var clock = new FakeTimeProvider();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, progress, _, ct, _) =>
            {
                for (var step = 1; step <= 16; step++)
                {
                    clock.Advance(TimeSpan.FromMilliseconds(50));
                    ct.ThrowIfCancellationRequested();
                    progress!.Report(new DownloadProgress(DownloadState.Downloading, step / 20f, "100.00MiB", null, null, 1, null));
                }

                return Task.FromResult(Finished());
            }
        };
        var item = new DownloadItem { Url = Url };
        var service = CreateService(runner);
        service.Time = clock;

        // Progress<T> posts asynchronously. Deliver each report before advancing to the next timer tick.
        await InlineSynchronizationContext.RunAsync(async () =>
            (await service.DownloadVideoAsync(item).WaitAsync(TimeSpan.FromSeconds(30))).Should().BeTrue());

        runner.DownloadCalls.Should().ContainSingle("it received data all the time, for longer than the stall limit");
    }

    [Fact]
    public async Task WithTheSwitchOff_AStalledDownloadIsLeftRunning()
    {
        _settings.Pacing.RestartStalledDownloads = false;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, ct, _) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return Finished();
            }
        };
        var item = new DownloadItem { Url = Url };
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));

        (await CreateService(runner).DownloadVideoAsync(item, profile: null, cancellationToken: stop.Token)
            .WaitAsync(TimeSpan.FromSeconds(30))).Should().BeFalse();

        runner.DownloadCalls.Should().ContainSingle();
        item.ErrorType.Should().NotBe(YtDlpErrorType.Stalled);
    }

    [Fact]
    public async Task AStalledRunWhoseFilesMustBeKept_IsNotRestarted()
    {
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, ct, _) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return Finished();
            }
        };
        var item = new DownloadItem { Url = Url, KeepUnprovenFiles = true };

        (await CreateService(runner).DownloadVideoAsync(item).WaitAsync(TimeSpan.FromSeconds(30))).Should().BeFalse();

        runner.DownloadCalls.Should().ContainSingle("restarting could replace parts of a finished file that was not checked");
        item.ErrorType.Should().Be(YtDlpErrorType.Stalled);
        item.ErrorMessage.Should().Contain("It was not restarted because a file it finished could not be checked.");
    }

    [Fact]
    public void TheStalledErrorLine_IsReadAsStalled()
    {
        DownloadService.ParseYtDlpError(["ERROR: Download stalled: No progress for 5 minutes. It stalled again after 3 restarts."])
            .Should().Be(YtDlpErrorType.Stalled);
        DownloadService.IsStalledRun(new RunResult<string>(false, ["ERROR: Download stalled: No progress for 300 seconds."], null!))
            .Should().BeTrue();
        DownloadService.IsStalledRun(new RunResult<string>(false, ["ERROR: HTTP Error 403: Forbidden"], null!)).Should().BeFalse();
    }

    [Theory]
    [InlineData(90, "No progress for 90 seconds.")]
    [InlineData(300, "No progress for 5 minutes.")]
    public void DescribeStall_SaysHowLongNothingCame(int seconds, string text)
    {
        DownloadService.DescribeStall(TimeSpan.FromSeconds(seconds)).Should().Be(text);
    }
}
