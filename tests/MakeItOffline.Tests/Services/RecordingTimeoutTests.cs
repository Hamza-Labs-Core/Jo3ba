using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using YoutubeDLSharp.Metadata;
using DownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Settings → Subscriptions → End a recording after: a recording that receives nothing for that long is ended and saved
/// like one whose stream ended. Fake runner and clock.
/// </summary>
public sealed class RecordingTimeoutTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "RecordingTimeout", Guid.NewGuid().ToString("N"));
    private readonly SteppedClock _clock = new();
    private readonly AppSettings _settings;
    private readonly DownloadItem _item = new() { Url = "https://www.youtube.com/watch?v=livenow0001", VpnRoute = VpnRoutes.Direct, IsLiveRecording = true };
    private readonly FakeYtDlpRunner _runner = new() { FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(false, ["ERROR: no metadata in tests"], null!)) };
    private readonly Mock<ISplitMediaTool> _joiner = new();
    private Video? _saved;

    public RecordingTimeoutTests()
    {
        Directory.CreateDirectory(_folder);
        _settings = new AppSettings { DownloadFolder = _folder, FFmpegPath = "ffmpeg-missing" };
        _settings.Download.DownloadDubs = false;
        _settings.Livestreams.InactivityMinutes = 1;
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

    private Task<bool> RunAsync(CancellationToken cancellationToken = default)
    {
        var videos = new Mock<IVideoRepository>();
        videos.Setup(r => r.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video v) =>
        {
            v.Id = 1;
            v.LiveStatus = VideoLiveStatus.Live;
            return v;
        });
        videos.Setup(r => r.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => _saved = v);
        var service = new DownloadService(_settings, videos.Object, new Mock<ILoggerService>().Object, null, _runner, null)
        {
            RecordingJoiner = _joiner.Object,
            Time = _clock
        };
        return TestWait.ForAsync(service.DownloadVideoAsync(_item, profile: null, terminal: null, cancellationToken));
    }

    private string PathOf(string name) => Path.Combine(_folder, name);

    /// <summary>Lets the time pass second by second; one jump would be a computer that slept.</summary>
    private void Tick(TimeSpan time)
    {
        for (var passed = TimeSpan.Zero; passed < time; passed += TimeSpan.FromSeconds(1))
            _clock.Step(TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// Runs timers only where the test moves the time. <see cref="FakeTimeProvider"/> also runs them on any thread that
    /// reads the time; on a busy machine the test's clock then runs ahead of the watcher, which looks like a sleep.
    /// </summary>
    private sealed class SteppedClock : FakeTimeProvider
    {
        private long _passed;

        public override DateTimeOffset GetUtcNow() => Start + TimeSpan.FromTicks(Interlocked.Read(ref _passed));

        public void Step(TimeSpan time)
        {
            Interlocked.Add(ref _passed, time.Ticks);
            Advance(time);
        }
    }

    /// <summary>Prints a progress line and waits until it is handled, which happens in the background.</summary>
    private async Task ReceiveAsync(IProgress<string>? output, int kilobytes)
    {
        output!.Report($"[download] {kilobytes}.00KiB at 1.00KiB/s (00:00:{kilobytes:00})");
        await TestWait.UntilAsync(() => _item.DownloadedBytes == kilobytes * 1024);
        // The watcher looks at the recording
        Tick(TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task ARecordingWithoutNewData_ShouldBeSavedLikeAFinishedOne()
    {
        _runner.DownloadHandler = async (_, _, output, ct, _) =>
        {
            output!.Report($"[download] Destination: {PathOf("Stream.mp4")}");
            await File.WriteAllBytesAsync(PathOf("Stream.mp4.part"), new byte[2048], CancellationToken.None);
            await ReceiveAsync(output, 1);
            Tick(TimeSpan.FromSeconds(40));
            ct.IsCancellationRequested.Should().BeFalse("a minute has not passed");
            await ReceiveAsync(output, 2);
            Tick(TimeSpan.FromSeconds(40));
            ct.IsCancellationRequested.Should().BeFalse("new data came in between");
            Tick(TimeSpan.FromSeconds(30));
            await Task.Delay(Timeout.Infinite, ct);
            return new RunResult<string>(false, [], null!);
        };

        (await RunAsync()).Should().BeTrue();

        _item.Status.Should().Be(DownloadStatus.Complete);
        _item.FilePath.Should().Be(PathOf("Stream.ts"));
        File.Exists(PathOf("Stream.ts")).Should().BeTrue();
        _saved!.LiveRecording.Should().Be(LiveRecordingState.Complete);
        _saved.LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        _runner.DownloadCalls.Should().ContainSingle("it is not started again");
    }

    [Fact]
    public async Task TwoNumberedStreams_ShouldBothCount_AndEndWhenBothAreSilent()
    {
        // yt-dlp numbers the lines of a stream recorded from its start: picture and sound come at the same time
        _runner.DownloadHandler = async (_, _, output, ct, _) =>
        {
            async Task LineAsync(int stream, int kilobytes, int total)
            {
                output!.Report($"{stream}: [download] {kilobytes}.00KiB at 1.00KiB/s (00:00:02) (frag {kilobytes})");
                await TestWait.UntilAsync(() => _item.DownloadedBytes == total * 1024);
                Tick(TimeSpan.FromSeconds(6));
            }

            output!.Report($"[download] Destination: {PathOf("Stream.mp4")}");
            await File.WriteAllBytesAsync(PathOf("Stream.mp4.part"), new byte[2048], CancellationToken.None);
            await LineAsync(1, 5, 5);
            await LineAsync(2, 1, 6);
            Tick(TimeSpan.FromSeconds(40));
            await LineAsync(2, 2, 7);
            Tick(TimeSpan.FromSeconds(40));
            ct.IsCancellationRequested.Should().BeFalse("the sound still came");
            for (var i = 0; i < 5; i++)
            {
                output.Report("1: [download] 5.00KiB at 1.00KiB/s (00:00:02) (frag 5)");
                output.Report("2: [download] 2.00KiB at 1.00KiB/s (00:00:02) (frag 2)");
                Tick(TimeSpan.FromSeconds(6));
            }

            ct.IsCancellationRequested.Should().BeTrue("neither got anything new");
            ct.ThrowIfCancellationRequested();
            return new RunResult<string>(false, [], null!);
        };

        (await RunAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task ComputerThatWakes_ShouldCountAnew()
    {
        _runner.DownloadHandler = async (_, _, output, ct, _) =>
        {
            output!.Report($"[download] Destination: {PathOf("Stream.mp4")}");
            await File.WriteAllBytesAsync(PathOf("Stream.mp4.part"), new byte[2048], CancellationToken.None);
            await ReceiveAsync(output, 1);
            _clock.Step(TimeSpan.FromMinutes(2));
            ct.IsCancellationRequested.Should().BeFalse("the computer slept");
            Tick(TimeSpan.FromSeconds(48));
            ct.IsCancellationRequested.Should().BeFalse("less than a minute since it woke");
            Tick(TimeSpan.FromSeconds(24));
            ct.IsCancellationRequested.Should().BeTrue();
            ct.ThrowIfCancellationRequested();
            return new RunResult<string>(false, [], null!);
        };

        (await RunAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task ThePartOfAMinute_ShouldCount()
    {
        _settings.Livestreams.InactivityMinutes = 1.4;
        _runner.DownloadHandler = async (_, _, output, ct, _) =>
        {
            output!.Report($"[download] Destination: {PathOf("Stream.mp4")}");
            await File.WriteAllBytesAsync(PathOf("Stream.mp4.part"), new byte[2048], CancellationToken.None);
            await ReceiveAsync(output, 1);
            Tick(TimeSpan.FromMinutes(1.2));
            ct.IsCancellationRequested.Should().BeFalse();
            Tick(TimeSpan.FromMinutes(0.4));
            ct.IsCancellationRequested.Should().BeTrue();
            ct.ThrowIfCancellationRequested();
            return new RunResult<string>(false, [], null!);
        };

        (await RunAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task WaitingForAStream_AndRepairingTheFile_ShouldNeverTimeOut()
    {
        _item.IsWaitingForStream = true;
        _runner.DownloadHandler = async (_, _, output, ct, _) =>
        {
            output!.Report("[wait] Waiting for 01:00:00 - Press Ctrl+C to try now");
            Tick(TimeSpan.FromMinutes(2));
            ct.IsCancellationRequested.Should().BeFalse("nothing was received yet");
            await ReceiveAsync(output, 1);
            output.Report("[FixupM3u8] Fixing MPEG-TS in MP4 container of \"Stream.mp4\"");
            await TestWait.UntilAsync(() => _item.IsRecordingProcessed);
            Tick(TimeSpan.FromMinutes(2));
            ct.IsCancellationRequested.Should().BeFalse("the recording is only repaired");
            await File.WriteAllBytesAsync(PathOf("Stream.mp4"), new byte[16], CancellationToken.None);
            return new RunResult<string>(true, [], PathOf("Stream.mp4"));
        };

        (await RunAsync()).Should().BeTrue();

        _item.FilePath.Should().Be(PathOf("Stream.mp4"));
        _saved!.LiveRecording.Should().Be(LiveRecordingState.Complete);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PictureAndSoundInTwoFiles_ShouldBeJoined(bool joins)
    {
        var (picture, sound) = (PathOf("Stream.f299.mp4.part"), PathOf("Stream.f140.m4a.part"));
        _joiner.Setup(j => j.ProbeAsync(picture, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaStreamSummary(true, false, "h264", null, 1, 1, null));
        _joiner.Setup(j => j.ProbeAsync(sound, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaStreamSummary(false, true, null, "aac", null, null, null));
        _joiner.Setup(j => j.MuxAsync(picture, sound, It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, string target, string? _, CancellationToken _) =>
            {
                File.WriteAllText(target, joins ? "joined" : string.Empty);
                return new SplitMuxResult(joins, joins ? null : "broken");
            });
        _runner.DownloadHandler = async (_, _, output, ct, _) =>
        {
            output!.Report($"[download] Destination: {PathOf("Stream.f299.mp4")}");
            output.Report($"[download] Destination: {PathOf("Stream.f140.m4a")}");
            await File.WriteAllBytesAsync(picture, new byte[2048], CancellationToken.None);
            await File.WriteAllBytesAsync(sound, new byte[100], CancellationToken.None);
            await ReceiveAsync(output, 1);
            Tick(TimeSpan.FromSeconds(75));
            ct.ThrowIfCancellationRequested();
            return new RunResult<string>(false, [], null!);
        };

        (await RunAsync()).Should().BeTrue();

        Directory.GetFiles(_folder).Select(Path.GetFileName).Should().BeEquivalentTo(
            joins ? ["Stream.mkv"] : new[] { "Stream.f299.ts", "Stream.f140.m4a.part" }, "nothing recorded is lost");
        _item.FilePath.Should().Be(PathOf(joins ? "Stream.mkv" : "Stream.f299.ts"));
    }

    [Fact]
    public async Task CancelledByTheUser_ShouldStayCancelled()
    {
        using var cancel = new CancellationTokenSource();
        _runner.DownloadHandler = async (_, _, output, ct, _) =>
        {
            await ReceiveAsync(output, 1);
            await cancel.CancelAsync();
            Tick(TimeSpan.FromSeconds(90));
            ct.ThrowIfCancellationRequested();
            return new RunResult<string>(false, [], null!);
        };

        (await RunAsync(cancel.Token)).Should().BeFalse();

        _item.RecordingTimedOut.Should().BeFalse();
        _saved!.LiveRecording.Should().Be(LiveRecordingState.Interrupted);
    }

    [Fact]
    public async Task Streamlink_EndedForInactivity_ShouldKeepWhatItWrote()
    {
        // A stand-in for Streamlink: writes something, then nothing more
        var program = PathOf(OperatingSystem.IsWindows() ? "streamlink.cmd" : "streamlink");
        if (OperatingSystem.IsWindows())
        {
            await File.WriteAllTextAsync(program, "@echo off\r\necho recorded\r\nping -n 60 127.0.0.1 >nul\r\n");
        }
        else
        {
            await File.WriteAllTextAsync(program, "#!/bin/sh\necho recorded\nsleep 60\n");
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        using var end = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();
        var recording = new ExternalDownloader(program, null, IsStreamlink: true).RecordAsync(_item, _folder, CancellationToken.None, end: end.Token);
        await TestWait.UntilAsync(() => Directory.GetFiles(_folder, "*.ts.part").Any(f => new FileInfo(f).Length > 0));
        await end.CancelAsync();
        var result = await TestWait.ForAsync(recording);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(40));
        result.Success.Should().BeTrue();
        (await File.ReadAllTextAsync(result.Data)).Trim().Should().Be("recorded");
    }
}
