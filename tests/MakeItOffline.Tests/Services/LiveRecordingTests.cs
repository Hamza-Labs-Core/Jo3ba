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
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;
using DownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Recording a livestream: its options, its progress (time and size instead of a percentage), its own limit, and
/// keeping what was recorded when it is stopped.
/// </summary>
public sealed class LiveRecordingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "LiveRecording", Guid.NewGuid().ToString("N"));

    public LiveRecordingTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private AppSettings Settings(bool fromStart = true)
    {
        var settings = new AppSettings { DownloadFolder = _folder, FFmpegPath = "ffmpeg-missing" };
        settings.Download.DownloadDubs = false;
        settings.Livestreams.RecordFromStart = fromStart;
        return settings;
    }

    private static DownloadItem Recording(bool waiting = false) => new()
    {
        Url = "https://www.youtube.com/watch?v=livenow0001",
        VpnRoute = VpnRoutes.Direct,
        IsLiveRecording = true,
        IsWaitingForStream = waiting
    };

    private async Task<string> OptionsOfAsync(AppSettings settings, DownloadItem item)
    {
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) =>
            {
                var path = Path.Combine(_folder, "Stream.mp4");
                File.WriteAllBytes(path, new byte[16]);
                return Task.FromResult(new RunResult<string>(true, [], path));
            }
        };
        await CreateService(settings, runner, out _).DownloadVideoAsync(item);
        return runner.DownloadCalls.First().Options!.ToString();
    }

    [Fact]
    public async Task Recording_ShouldRecordFromTheStartAsMpegTs()
    {
        var options = await OptionsOfAsync(Settings(), Recording());

        options.Should().Contain("--live-from-start").And.Contain("--hls-use-mpegts").And.NotContain("--wait-for-video");
    }

    [Fact]
    public async Task Recording_FromNow_ShouldNotAskForTheStart()
    {
        var options = await OptionsOfAsync(Settings(fromStart: false), Recording());

        options.Should().NotContain("--live-from-start").And.Contain("--hls-use-mpegts");
    }

    [Fact]
    public async Task RecordingAnUpcomingStream_ShouldWaitForIt()
    {
        var options = await OptionsOfAsync(Settings(), Recording(waiting: true));

        options.Should().Contain($"--wait-for-video \"{LiveRecording.WaitForVideo}\"");
    }

    [Fact]
    public async Task NormalDownload_ShouldHaveNoLiveOptions()
    {
        var options = await OptionsOfAsync(Settings(), new DownloadItem { Url = "https://www.youtube.com/watch?v=abc", VpnRoute = VpnRoutes.Direct });

        options.Should().NotContain("--live-from-start").And.NotContain("--hls-use-mpegts").And.NotContain("--wait-for-video");
    }

    private bool? _downloadToo;

    [Theory]
    [InlineData(null, true, VideoLiveStatus.WasLive)]
    [InlineData(false, true, VideoLiveStatus.WasLive)]
    // The watcher goes on until the site has the finished video
    [InlineData(true, true, VideoLiveStatus.PostLive)]
    [InlineData(true, false, VideoLiveStatus.WasLive)]
    public async Task RecordingThatEndsWithTheStream_ShouldBeComplete(bool? downloadToo, bool watch, VideoLiveStatus status)
    {
        _downloadToo = downloadToo;
        var settings = Settings();
        settings.Livestreams.Watch = watch;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) =>
            {
                var path = Path.Combine(_folder, "Stream.mp4");
                File.WriteAllBytes(path, new byte[16]);
                return Task.FromResult(new RunResult<string>(true, [], path));
            }
        };
        var service = CreateService(settings, runner, out var saved);

        (await service.DownloadVideoAsync(Recording())).Should().BeTrue();

        saved.Last().LiveRecording.Should().Be(LiveRecordingState.Complete);
        saved.Last().LiveStatus.Should().Be(status);
        saved.Last().Status.Should().Be(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);
    }

    [Fact]
    public async Task StopRecording_ShouldKeepWhatWasRecordedAsAPlayableFile()
    {
        var settings = Settings();
        var partial = Path.Combine(_folder, "Stream.mp4.part");
        var item = Recording();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, output, ct, _) =>
            {
                output!.Report($"[download] Destination: {Path.Combine(_folder, "Stream.mp4")}");
                await File.WriteAllBytesAsync(partial, new byte[2048], CancellationToken.None);
                output.Report("[download] 2.00KiB at 1.00KiB/s (00:00:02)");
                item.StopRecordingRequested = true;
                await Task.Delay(Timeout.Infinite, ct);
                return new RunResult<string>(false, [], null!);
            }
        };
        var service = CreateService(settings, runner, out var saved);
        using var cts = new CancellationTokenSource();
        item.CancellationTokenSource = cts;

        var download = service.DownloadVideoAsync(item, profile: null, terminal: null, cts.Token);
        // yt-dlp's output is handled in the background
        await TestWait.UntilAsync(() => item.StopRecordingRequested && item.DownloadedBytes == 2048, "the recorded part is shown");
        item.RecordedDuration.Should().Be(TimeSpan.FromSeconds(2));
        item.DownloadedBytes.Should().Be(2048);
        await cts.CancelAsync();

        (await download).Should().BeTrue("what was recorded is kept");
        var kept = Path.Combine(_folder, "Stream.ts");
        File.Exists(kept).Should().BeTrue();
        File.Exists(partial).Should().BeFalse();
        item.Status.Should().Be(DownloadStatus.Complete);
        item.FilePath.Should().Be(kept);
        saved.Last().FilePath.Should().Be(kept);
        saved.Last().LiveRecording.Should().Be(LiveRecordingState.Interrupted);
    }

    [Fact]
    public async Task CancelledRecording_ShouldBeInterruptedAndNotComplete()
    {
        var item = Recording();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, ct, _) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return new RunResult<string>(false, [], null!);
            }
        };
        var service = CreateService(Settings(), runner, out var saved);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        (await service.DownloadVideoAsync(item, profile: null, terminal: null, cts.Token)).Should().BeFalse();

        saved.Last().LiveRecording.Should().Be(LiveRecordingState.Interrupted);
        saved.Last().Status.Should().NotBe(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);
    }

    [Theory]
    [InlineData("[download] 1.50MiB at 1.00MiB/s (00:00:03)", 1572864, 3)]
    [InlineData("[download]  1.20GiB at  2.50MiB/s (00:42:10)", 1288490188, 2530)]
    [InlineData("2: [download] 1.50MiB at 1.00MiB/s (00:00:03)", 1572864, 3)]
    [InlineData("frame= 1234 fps= 30 q=-1.0 size=    1536kB time=00:01:02.00 bitrate= 202.9kbits/s speed=1x", 1572864, 62)]
    public void LiveProgressLines_ShouldGiveTheTimeAndSizeRecorded(string line, long bytes, int seconds)
    {
        LiveRecording.TryParseProgress(line, out var size, out var recorded, out _).Should().BeTrue();

        size.Should().Be(bytes);
        recorded.Should().Be(TimeSpan.FromSeconds(seconds));
    }

    [Theory]
    [InlineData("[download]  45.0% of 10.00MiB at 1.00MiB/s ETA 00:05")]
    [InlineData("[wait] Waiting for 01:00:00 - Press Ctrl+C to try now")]
    [InlineData("[download] Destination: C:\\Videos\\Stream.mp4")]
    public void OtherLines_ShouldNotBeReadAsLiveProgress(string line)
    {
        LiveRecording.TryParseProgress(line, out _, out _, out _).Should().BeFalse();
    }

    [Fact]
    [EnglishNumbers]
    public void RecordingRow_ShouldShowTimeAndSizeInsteadOfAPercentage()
    {
        var item = Recording();
        item.Status = DownloadStatus.Downloading;
        item.RecordedDuration = new TimeSpan(0, 42, 10);
        item.DownloadedBytes = 1288490188;

        item.RecordingText.Should().Be("● Recording 00:42:10 · 1.2 GB");
        item.CanStopRecording.Should().BeTrue();
        new DownloadItem().RecordingText.Should().BeNull("a normal download shows its percentage");
    }

    [Fact]
    public void WaitingRecording_ShouldSayWhenTheStreamStarts()
    {
        var start = new DateTime(2026, 12, 1, 17, 0, 0, DateTimeKind.Utc);
        var item = Recording(waiting: true);
        item.LiveStartsAt = start;

        item.RecordingText.Should().Be($"Waiting for stream (starts {start.ToLocalTime():HH:mm})");
    }

    [Fact]
    public void Slots_RecordingsShouldUseTheirOwnLimitAndNotBlockDownloads()
    {
        DownloadItem Running(bool recording) => new() { IsLiveRecording = recording, Status = DownloadStatus.Downloading };

        DownloadSlots.Count([Running(true), Running(true)], maxDownloads: 1, maxRecordings: 2)
            .Should().Be((true, false), "two recordings do not take the one download slot");
        DownloadSlots.Count([Running(false)], maxDownloads: 1, maxRecordings: 2)
            .Should().Be((false, true), "a download does not keep a stream from being recorded");
        DownloadSlots.Count([Running(false), Running(true)], maxDownloads: 3, maxRecordings: 2)
            .Should().Be((true, true));
    }

    private DownloadService CreateService(AppSettings settings, FakeYtDlpRunner runner, out System.Collections.Generic.List<Video> saved)
    {
        var list = new System.Collections.Generic.List<Video>();
        saved = list;
        var videos = new Mock<IVideoRepository>();
        videos.Setup(r => r.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video v) =>
        {
            v.Id = 1;
            v.LiveStatus = VideoLiveStatus.Live;
            v.LiveDownloadOverride = _downloadToo;
            return v;
        });
        videos.Setup(r => r.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video v) =>
        {
            list.Add(new Video
            {
                Url = v.Url,
                Title = v.Title,
                FilePath = v.FilePath,
                Status = v.Status,
                LiveRecording = v.LiveRecording,
                LiveStatus = v.LiveStatus
            });
            return v;
        });
        runner.FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(false, ["ERROR: no metadata in tests"], null!));
        return new DownloadService(settings, videos.Object, new Mock<ILoggerService>().Object, null, runner, null);
    }

    [Fact]
    public void KeepStoppedRecording_ShouldNotReplaceAnEarlierRecording()
    {
        var earlier = Path.Combine(_folder, "Stream.ts");
        File.WriteAllText(earlier, "earlier");
        var unfinished = Path.Combine(_folder, "Stream.mp4.part");
        File.WriteAllText(unfinished, "the new recording");

        var kept = LiveRecording.KeepStoppedRecording([unfinished], mpegts: true);

        kept.Should().Be(Path.Combine(_folder, "Stream (2).ts"));
        File.ReadAllText(kept!).Should().Be("the new recording");
        File.ReadAllText(earlier).Should().Be("earlier");
    }
}
