using System;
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
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using DownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// What each way of stopping a recording does with what was recorded: Stop recording saves it, quitting, pausing and
/// cancelling keep the unfinished files, and a recording that starts again does not overwrite them.
/// </summary>
public sealed class StoppedRecordingTests : IDisposable
{
    private const string Url = "https://www.youtube.com/watch?v=livenow0001";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Stopped", Guid.NewGuid().ToString("N"));
    private readonly string _tools = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "StoppedTools", Guid.NewGuid().ToString("N"));
    private readonly AppSettings _settings;
    private readonly DownloadItem _item = new() { Url = Url, Title = "Talk", VpnRoute = VpnRoutes.Direct, IsLiveRecording = true };
    private readonly FakeYtDlpRunner _runner = new() { FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(false, ["ERROR: no metadata in tests"], null!)) };
    private readonly Video _video = new() { Id = 1, Url = Url, Title = "Talk", LiveStatus = VideoLiveStatus.Live, CreatedAt = DateTime.UtcNow };
    private ISplitMediaTool _joiner = new FfmpegSplitMediaTool();

    public StoppedRecordingTests()
    {
        Directory.CreateDirectory(_folder);
        Directory.CreateDirectory(_tools);
        _settings = new AppSettings { DownloadFolder = _folder };
        _settings.Download.DownloadDubs = false;
    }

    public void Dispose()
    {
        foreach (var folder in new[] { _folder, _tools })
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
            }
        }
    }

    private string PathOf(string name) => Path.Combine(_folder, name);

    private string[] Files() =>
        Directory.GetFiles(_folder, "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray();

    private Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        var videos = new Mock<IVideoRepository>();
        videos.Setup(r => r.GetByUrlAsync(Url)).ReturnsAsync(_video);
        videos.Setup(r => r.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video v) => v);
        var service = new DownloadService(_settings, videos.Object, new Mock<ILoggerService>().Object, null, _runner, null)
        {
            RecordingJoiner = _joiner
        };
        return TestWait.ForAsync(service.DownloadVideoAsync(_item, profile: null, terminal: null, cancellationToken));
    }

    /// <summary>yt-dlp writes these files, each with its Destination line, until it is stopped as <paramref name="stop"/> says.</summary>
    private async Task<bool> RecordAsync(Action<DownloadItem> stop, params (string Name, byte[] Content)[] files)
    {
        using var cancel = new CancellationTokenSource();
        _runner.DownloadHandler = async (_, _, output, ct, _) =>
        {
            foreach (var (name, content) in files)
            {
                output!.Report($"[download] Destination: {PathOf(name)}");
                // FFmpeg starts the file anew (-y)
                await File.WriteAllBytesAsync(PathOf(name) + ".part", content, CancellationToken.None);
            }

            output!.Report("[download] 2.00KiB at 1.00KiB/s (00:00:02)");
            await TestWait.UntilAsync(() => _item.DownloadedBytes == 2048);
            stop(_item);
            await cancel.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new RunResult<string>(false, [], null!);
        };
        _item.Status = DownloadStatus.Downloading;
        _item.DownloadedBytes = 0;
        return await RunAsync(cancel.Token);
    }

    private static void StopRecording(DownloadItem item) => item.StopRecordingRequested = true;

    /// <summary>MPEG-TS packets: 188 bytes that start with 0x47.</summary>
    private static byte[] TransportStream(byte fill, int packets = 40) =>
        Enumerable.Range(0, packets).SelectMany(_ => Enumerable.Repeat(fill, 187).Prepend((byte)0x47)).ToArray();

    private static ISplitMediaTool Joiner(bool joins)
    {
        var joiner = new Mock<ISplitMediaTool>();
        joiner.Setup(j => j.ProbeAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string file, string? _, CancellationToken _) => file.Contains(".f140.", StringComparison.Ordinal)
                ? new MediaStreamSummary(false, true, null, "aac", null, null, null)
                : new MediaStreamSummary(true, false, "h264", null, 1, 1, null));
        joiner.Setup(j => j.MuxAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string picture, string sound, string target, string? _, CancellationToken _) =>
            {
                File.WriteAllBytes(target, joins ? [.. File.ReadAllBytes(picture), .. File.ReadAllBytes(sound)] : []);
                return new SplitMuxResult(joins, joins ? null : "broken");
            });
        return joiner.Object;
    }

    private async Task<byte[]?> MakeWithFfmpegAsync(string ffmpeg, string name, params string[] arguments)
    {
        var file = Path.Combine(_tools, name);
        var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-v", "error", "-y", "-f", "lavfi" }.Concat(arguments).Append("-movflags").Append("frag_keyframe+empty_moov").Append(file))
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            return null;
        // A stopped program leaves the last fragment incomplete
        var bytes = await File.ReadAllBytesAsync(file);
        return bytes[..^200];
    }

    [Fact]
    public async Task StopRecording_WithRealPictureAndSoundFiles_ShouldSaveOnePlayableFile()
    {
        var tool = new FfmpegSplitMediaTool();
        if (tool.ResolveFFmpegExecutable(null) is not { } ffmpeg || tool.ResolveFFprobeExecutable(null) == null)
            return;
        var picture = await MakeWithFfmpegAsync(ffmpeg, "picture.mp4", "-i", "testsrc=duration=4:size=160x120:rate=10", "-c:v", "mpeg4", "-g", "10");
        var sound = await MakeWithFfmpegAsync(ffmpeg, "sound.m4a", "-i", "sine=duration=4", "-c:a", "aac");
        if (picture == null || sound == null)
            return;

        (await RecordAsync(StopRecording, ("Talk.f299.mp4", picture), ("Talk.f140.m4a", sound))).Should().BeTrue();

        Files().Should().Equal("Talk.mkv");
        _video.FilePath.Should().Be(PathOf("Talk.mkv"));
        var streams = await tool.ProbeAsync(PathOf("Talk.mkv"), null);
        streams!.HasVideo.Should().BeTrue();
        streams.HasAudio.Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopRecording_WithPictureAndSoundInTwoFiles_ShouldLoseNeither(bool joins)
    {
        _joiner = Joiner(joins);

        (await RecordAsync(StopRecording, ("Talk.f299.mp4", TransportStream(1)), ("Talk.f140.m4a", TransportStream(2, 5)))).Should().BeTrue();

        Files().Should().BeEquivalentTo(joins ? ["Talk.mkv"] : new[] { "Talk.f299.ts", "Talk.f140.m4a.part" });
        _item.FilePath.Should().Be(PathOf(joins ? "Talk.mkv" : "Talk.f299.ts"));
        _item.Status.Should().Be(DownloadStatus.Complete);
        _video.LiveRecording.Should().Be(LiveRecordingState.Interrupted, "the stream goes on");
    }

    [Theory]
    [InlineData(400, true)]
    [InlineData(20000, false)]
    public async Task StopRecording_WhileAProgramStillHoldsTheFile_ShouldSaveItOnceItIsFreeOrLeaveItForFinishRecording(int heldFor, bool saved)
    {
        if (!OperatingSystem.IsWindows())
            return;
        FileStream? held = null;

        var recorded = await RecordAsync(item =>
        {
            StopRecording(item);
            held = new FileStream(PathOf("Talk.mp4.part"), FileMode.Open, FileAccess.Read, FileShare.Read);
            _ = Task.Delay(heldFor).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
        }, ("Talk.mp4", TransportStream(1)));
        await held!.DisposeAsync();

        recorded.Should().Be(saved);
        Files().Should().Equal(saved ? "Talk.ts" : "Talk.mp4.part");
        _video.HasUnfinishedRecording.Should().Be(!saved);
    }

    public static TheoryData<DownloadStatus> OtherStops => new() { DownloadStatus.Queued, DownloadStatus.Paused, DownloadStatus.Cancelled };

    [Theory]
    [MemberData(nameof(OtherStops))]
    public async Task QuitPauseAndCancel_ShouldKeepTheUnfinishedFiles_AndTheNextRecordingShouldNotOverwriteThem(DownloadStatus status)
    {
        _joiner = Joiner(joins: true);
        (string, byte[])[] first = [("Talk.f299.mp4", TransportStream(1)), ("Talk.f140.m4a", TransportStream(2, 5))];
        (await RecordAsync(i => i.Status = status, first)).Should().BeFalse();
        Files().Should().Equal("Talk.f140.m4a.part", "Talk.f299.mp4.part");
        _video.HasUnfinishedRecording.Should().BeTrue("Finish recording is offered");

        (await RecordAsync(StopRecording, ("Talk.f299.mp4", TransportStream(3)), ("Talk.f140.m4a", TransportStream(4, 5)))).Should().BeTrue();

        // The earlier files are joined while the new recording runs
        await TestWait.UntilAsync(() => Files().SequenceEqual(["Talk (live recording).mkv", "Talk.mkv"]));
        (await File.ReadAllBytesAsync(PathOf("Talk (live recording).mkv"))).Should().Equal([.. TransportStream(1), .. TransportStream(2, 5)]);
        _video.FilePath.Should().Be(PathOf("Talk.mkv"));
    }

    [Fact]
    public async Task ARecordingThatStartsAgain_ShouldKeepBothEarlierFilesWhenTheyCannotBeJoined()
    {
        _joiner = Joiner(joins: false);
        await RecordAsync(i => i.Status = DownloadStatus.Queued, ("Talk.f299.mp4", TransportStream(1)), ("Talk.f140.m4a", TransportStream(2, 5)));

        await RecordAsync(StopRecording, ("Talk.mp4", TransportStream(3)));

        Files().Should().BeEquivalentTo("Talk (live recording).f299.ts", "Talk (live recording).f140.ts", "Talk.ts");
        (await File.ReadAllBytesAsync(PathOf("Talk (live recording).f299.ts"))).Should().Equal(TransportStream(1));
        (await File.ReadAllBytesAsync(PathOf("Talk (live recording).f140.ts"))).Should().Equal(TransportStream(2, 5));
    }

    [Fact]
    public async Task AFailedJoin_ShouldLeaveNoEmptyFileWhenAnotherProgramHoldsItForAMoment()
    {
        if (!OperatingSystem.IsWindows())
            return;
        await File.WriteAllBytesAsync(PathOf("Talk.f299.mp4"), TransportStream(1));
        await File.WriteAllBytesAsync(PathOf("Talk.f140.m4a"), TransportStream(2, 5));
        var joiner = Mock.Get(Joiner(joins: false));
        joiner.Setup(j => j.MuxAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, string _, string target, string? _, CancellationToken _) =>
            {
                var held = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                _ = Task.Delay(300).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
                return new SplitMuxResult(false, "broken");
            });

        var joined = await LiveRecording.JoinAsync([PathOf("Talk.f299.mp4"), PathOf("Talk.f140.m4a")], joiner.Object, null, Mock.Of<ILoggerService>());

        joined.Should().BeNull();
        Files().Should().BeEquivalentTo("Talk.f299.mp4", "Talk.f140.m4a");
    }

    [Fact]
    public async Task ARecordingAfterACrash_ShouldFindTheEarlierFilesBesideTheExpectedName()
    {
        // Only the name expected before the run was saved
        _video.PartialFilePath = PathOf("Talk.mp4.part");
        await File.WriteAllBytesAsync(PathOf("Talk.f299.mp4.part"), TransportStream(1));
        _joiner = Joiner(joins: false);

        await RecordAsync(StopRecording, ("Talk.f299.mp4", TransportStream(3)));

        (await File.ReadAllBytesAsync(PathOf("Talk (live recording).f299.ts"))).Should().Equal(TransportStream(1));
    }

    [Fact]
    public async Task WithoutKeepingUnfinishedFiles_QuittingShouldRemoveThem()
    {
        _settings.KeepPartialDownloads = false;

        await RecordAsync(i => i.Status = DownloadStatus.Queued, ("Talk.f299.mp4", TransportStream(1)), ("Talk.f140.m4a", TransportStream(2, 5)));

        Files().Should().BeEmpty();
    }

    /// <summary>
    /// Records with a stand-in for Streamlink, a script that writes <paramref name="content"/> and then nothing more,
    /// until <paramref name="stop"/>. It runs through the shell program, because on Windows only .exe files are taken.
    /// </summary>
    private async Task<bool> RecordWithStreamlinkAsync(byte[] content, Action<DownloadItem> stop, int exitCode = -1)
    {
        var media = Path.Combine(_tools, "media.ts");
        await File.WriteAllBytesAsync(media, content);
        var script = Path.Combine(_tools, OperatingSystem.IsWindows() ? "streamlink.cmd" : "streamlink.sh");
        if (OperatingSystem.IsWindows())
            await File.WriteAllTextAsync(script, $"@echo off\r\ntype \"{media}\"\r\n{(exitCode >= 0 ? $"exit {exitCode}" : "ping -n 60 127.0.0.1 >nul")}\r\n");
        else
            await File.WriteAllTextAsync(script, $"cat '{media}'\n{(exitCode >= 0 ? $"exit {exitCode}" : "sleep 60")}\n");
        _settings.Download.ExternalDownloader = "streamlink";
        _settings.Download.StreamlinkPath = OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("ComSpec") : "/bin/sh";
        _settings.Download.ExternalDownloaderArgs = OperatingSystem.IsWindows() ? $"streamlink:/d /c '{script}'" : $"streamlink:'{script}'";

        using var cancel = new CancellationTokenSource();
        _item.Status = DownloadStatus.Downloading;
        var run = RunAsync(cancel.Token);
        if (exitCode < 0)
        {
            if (content.Length > 0)
                await TestWait.UntilAsync(() => Directory.GetFiles(_folder, "*.part", SearchOption.AllDirectories).Any(f => new FileInfo(f).Length == content.Length), "Streamlink wrote everything");
            else
                await Task.Delay(1500);
            stop(_item);
            await cancel.CancelAsync();
        }

        var result = await run;
        _runner.DownloadCalls.Should().BeEmpty("Streamlink records, not yt-dlp");
        return result;
    }

    [Fact]
    public async Task StopRecording_WithStreamlink_ShouldSaveWhatWasWritten()
    {
        (await RecordWithStreamlinkAsync(TransportStream(1), StopRecording)).Should().BeTrue();

        Files().Should().ContainSingle().Which.Should().StartWith("Talk [").And.EndWith("].ts");
        (await File.ReadAllBytesAsync(_video.FilePath!)).Should().Equal(TransportStream(1));
        _item.Status.Should().Be(DownloadStatus.Complete);
        _video.PartialFilePath.Should().BeNull();
    }

    [Fact]
    public async Task StopRecording_WithStreamlinkBeforeAnythingCame_ShouldLeaveNoFile()
    {
        (await RecordWithStreamlinkAsync([], StopRecording)).Should().BeFalse();

        Files().Should().BeEmpty();
        _item.Status.Should().Be(DownloadStatus.Cancelled);
    }

    [Theory]
    [MemberData(nameof(OtherStops))]
    public async Task QuitPauseAndCancel_WithStreamlink_ShouldKeepTheUnfinishedFile_AndTheNextRecordingShouldNotOverwriteIt(DownloadStatus status)
    {
        (await RecordWithStreamlinkAsync(TransportStream(1), i => i.Status = status)).Should().BeFalse();
        Files().Should().ContainSingle().Which.Should().EndWith("].ts.part");
        _video.PartialFilePath.Should().EndWith("].ts.part");
        _video.HasUnfinishedRecording.Should().BeTrue("Finish recording is offered");

        (await RecordWithStreamlinkAsync(TransportStream(3), StopRecording)).Should().BeTrue();

        Files().Should().HaveCount(2);
        var earlier = Files().Single(f => f.EndsWith("] (live recording).ts", StringComparison.Ordinal));
        (await File.ReadAllBytesAsync(Path.Combine(Path.GetDirectoryName(_video.FilePath)!, earlier))).Should().Equal(TransportStream(1));
        (await File.ReadAllBytesAsync(_video.FilePath!)).Should().Equal(TransportStream(3));
    }

    [Fact]
    public async Task StreamlinkThatFailsPartWay_ShouldKeepWhatItWrote()
    {
        (await RecordWithStreamlinkAsync(TransportStream(1), _ => { }, exitCode: 1)).Should().BeFalse();

        _item.Status.Should().Be(DownloadStatus.Failed);
        (await File.ReadAllBytesAsync(_video.PartialFilePath!)).Should().Equal(TransportStream(1));
        _video.HasUnfinishedRecording.Should().BeTrue();
    }

    [Fact]
    public async Task WithoutKeepingUnfinishedFiles_CancellingStreamlinkShouldRemoveItsFile()
    {
        _settings.KeepPartialDownloads = false;

        await RecordWithStreamlinkAsync(TransportStream(1), i => i.Status = DownloadStatus.Cancelled);

        Files().Should().BeEmpty();
    }
}
