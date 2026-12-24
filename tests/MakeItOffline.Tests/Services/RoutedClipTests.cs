using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Options;
using static MakeItOffline.Tests.Helpers.DownloadHarness;
using DownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// A part of a video through a VPN route: FFmpeg would fetch it outside the route, so yt-dlp downloads the whole video and
/// the part is cut from the file.
/// </summary>
public sealed class RoutedClipTests : IAsyncLifetime
{
    private DownloadHarness _harness = null!;
    private readonly Mock<IVideoCutService> _cutter = new();
    private readonly List<(string Source, double Start, double? End, bool ReEncode)> _cuts = [];

    public async Task InitializeAsync()
    {
        _harness = await CreateAsync();
        _harness.CutService = _cutter.Object;
        _harness.Download = (_, options, output) => new RunResult<string>(true, [], Whole(options, output));
        _cutter.Setup(c => c.IsFFmpegAvailable()).Returns(true);
        _cutter.Setup(c => c.CutPartAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<TimeSpan?>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns((string source, TimeSpan start, TimeSpan? end, string output, bool reEncode, CancellationToken _) =>
            {
                _cuts.Add((source, start.TotalSeconds, end?.TotalSeconds, reEncode));
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                File.WriteAllText(output, $"part {start.TotalSeconds}");
                return Task.FromResult<string?>(null);
            });
    }

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private static string PathOf(OptionSet options, string extension) =>
        options.Output!.Replace("%(title)s", "Video", StringComparison.Ordinal).Replace("%(ext)s", extension, StringComparison.Ordinal);

    private static string Whole(OptionSet options, IProgress<string>? output, string extension = "mp4")
    {
        var file = PathOf(options, extension);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "whole");
        output?.Report($"[download] Destination: {file}");
        return file;
    }

    private Task<DownloadItem> RunClipAsync(string sections = "*0:10-0:20", DownloadProfile? profile = null, string? route = Route, CancellationToken token = default) =>
        _harness.RunAsync(profile, route, sections: sections, token: token);

    private string[] Files() => Directory.EnumerateFileSystemEntries(_harness.Folder, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(_harness.Folder, f)).Order(StringComparer.Ordinal).ToArray();

    private async Task<Video> VideoAsync() => (await _harness.Videos.GetByUrlAsync(Url))!;

    [Fact]
    public async Task TheWholeVideo_ShouldComeThroughTheRoute_AndOnlyThePartBeKept()
    {
        _harness.Download = (_, options, output) =>
        {
            var file = Whole(options, output);
            File.WriteAllText(Path.ChangeExtension(file, ".en.vtt"), "words");
            File.WriteAllText(Path.ChangeExtension(file, ".info.json"), "{}");
            output!.Report($"[info] Writing video metadata as JSON to: {Path.ChangeExtension(file, ".info.json")}");
            return new RunResult<string>(true, [], file);
        };

        var item = await RunClipAsync();

        item.Status.Should().Be(DownloadStatus.Complete, item.ErrorMessage);
        var run = _harness.Downloads.Should().ContainSingle().Subject;
        run.Should().NotContain("--download-sections");
        Last(run, "--proxy").Should().Be(RouteAddress);
        _cuts.Should().ContainSingle().Which.Should().BeEquivalentTo((_cuts[0].Source, 10d, (double?)20d, false));
        Files().Should().Equal("Video.en.vtt", "Video.info.json", "Video.mp4");
        File.ReadAllText(Path.Combine(_harness.Folder, "Video.mp4")).Should().Be("part 10");
        item.FilePath.Should().Be(Path.Combine(_harness.Folder, "Video.mp4"));
        var video = await VideoAsync();
        video.FilePath.Should().Be(item.FilePath);
        video.InfoJsonPath.Should().Be(Path.Combine(_harness.Folder, "Video.info.json"));
        video.FileSizeBytes.Should().Be("part 10".Length);
        video.PartialFilePath.Should().BeNull();
        _harness.Terminal.Output.Should().Contain("whole video").And.Contain("VPN route vpn");
    }

    [Fact]
    public async Task WithoutARoute_YtDlpShouldFetchThePart()
    {
        await RunClipAsync(route: null);

        Last(_harness.Downloads.Single(), "--download-sections").Should().Be("*0:10-0:20");
        _cuts.Should().BeEmpty();
        Files().Should().Equal("Video.mp4");
    }

    /// <summary>yt-dlp without a route: one file for each range, and a file that is there already is taken as it is.</summary>
    private RunResult<string> FetchParts(OptionSet options, IProgress<string>? output, params (string Start, string End)[] ranges)
    {
        var last = string.Empty;
        foreach (var (start, end) in ranges)
        {
            last = PathOf(options, "mp4").Replace("%(section_start)s", start, StringComparison.Ordinal).Replace("%(section_end)s", end, StringComparison.Ordinal);
            Directory.CreateDirectory(Path.GetDirectoryName(last)!);
            if (File.Exists(last))
            {
                output!.Report($"[download] {last} has already been downloaded");
                continue;
            }

            File.WriteAllText(last, $"part {start}");
            File.WriteAllText(Path.ChangeExtension(last, ".en.vtt"), $"words {start}");
            output!.Report($"[download] Destination: {last}");
        }

        return new RunResult<string>(true, [], last);
    }

    [Fact]
    public async Task WithoutARoute_AnotherPart_ShouldGetItsOwnFile()
    {
        _harness.Settings.Download.UseDownloadArchive = true;
        _harness.Settings.Download.ArchivePlace = ArchivePlace.BesideVideos;
        _harness.Details.ExtractorKey = "Youtube";
        _harness.Download = (_, options, output) => FetchParts(options, output, ("10", "20"));
        (await RunClipAsync(route: null)).FilePath.Should().EndWith("Video.mp4");
        _harness.Download = (_, options, output) => FetchParts(options, output, ("30", "40"));

        var item = await RunClipAsync("*0:30-0:40", route: null);

        item.Status.Should().Be(DownloadStatus.Complete, item.ErrorMessage);
        item.FilePath.Should().Be(Path.Combine(_harness.Folder, "Video (2).mp4"));
        File.ReadAllText(item.FilePath!).Should().Be("part 30");
        File.ReadAllText(Path.Combine(_harness.Folder, "Video.mp4")).Should().Be("part 10");
        Files().Should().Equal("Video (2).en.vtt", "Video (2).mp4", "Video.en.vtt", "Video.mp4", DownloadArchive.FileName);
        (await VideoAsync()).FilePath.Should().Be(item.FilePath);
        _harness.Downloads.Should().OnlyContain(run => !run.Contains("--download-archive"));
        File.ReadAllText(Path.Combine(_harness.Folder, DownloadArchive.FileName)).Should().Be("youtube aaaaaaaaaaa\n");
    }

    [Fact]
    public async Task WithoutARoute_APartOfAVideoThatIsThere_ShouldNotBeTheWholeVideo()
    {
        File.WriteAllText(Path.Combine(_harness.Folder, "Video.mp4"), "whole");
        _harness.Download = (_, options, output) => FetchParts(options, output, ("10", "20"));

        var item = await RunClipAsync(route: null);

        File.ReadAllText(item.FilePath!).Should().Be("part 10");
        File.ReadAllText(Path.Combine(_harness.Folder, "Video.mp4")).Should().Be("whole");
    }

    [Theory]
    [InlineData("*0:10-0:20,0:30-0:40", null)]
    [InlineData("*0:10-0:20", "--download-sections *0:30-0:40")]
    public async Task WithoutARoute_SeveralParts_ShouldEachBecomeAFile(string sections, string? arguments)
    {
        _harness.Download = (_, options, output) => FetchParts(options, output, ("10", "20"), ("30", "40"));

        var item = await RunClipAsync(sections, new DownloadProfile { Name = "Own", CustomArguments = arguments }, route: null);

        item.Status.Should().Be(DownloadStatus.Complete, item.ErrorMessage);
        item.FilePath.Should().Be(Path.Combine(_harness.Folder, "Video.mp4"));
        Files().Should().Equal("Video (2).en.vtt", "Video (2).mp4", "Video.en.vtt", "Video.mp4");
        File.ReadAllText(Path.Combine(_harness.Folder, "Video.mp4")).Should().Be("part 10");
        File.ReadAllText(Path.Combine(_harness.Folder, "Video (2).mp4")).Should().Be("part 30");
    }

    [Fact]
    public async Task WithoutARoute_ChaptersAndNoFFmpegInSettings_ShouldStillBeLeftToYtDlp()
    {
        _cutter.Setup(c => c.IsFFmpegAvailable()).Returns(false);
        _harness.Download = (_, options, output) => FetchParts(options, output, ("5", "9"));

        var item = await RunClipAsync("intro", route: null);

        item.Status.Should().Be(DownloadStatus.Complete, item.ErrorMessage);
        Last(_harness.Downloads.Single(), "--download-sections").Should().Be("intro");
        Files().Should().Equal("Video.en.vtt", "Video.mp4");
    }

    [Fact]
    public async Task WithoutARoute_AFailedPart_ShouldLeaveNothing()
    {
        _harness.Download = (_, options, _) =>
        {
            var part = PathOf(options, "mp4") + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            File.WriteAllText(part, "half");
            return new RunResult<string>(false, ["ERROR: This video is private"], null!);
        };
        _harness.Settings.KeepPartialDownloads = false;

        (await RunClipAsync(route: null)).Status.Should().Be(DownloadStatus.Failed);

        Files().Should().BeEmpty();
    }

    private void UseSocksProxy() =>
        _harness.Settings.Proxy = new ProxySettings { IsEnabled = true, ProxyType = ProxyType.Socks5, Host = "proxy.invalid", Port = 1080, Username = "me", Password = "secret" };

    [Fact]
    public async Task ThroughAProxyFFmpegCannotUse_TheWholeVideoShouldBeDownloaded_AndCut()
    {
        UseSocksProxy();

        var item = await RunClipAsync(route: null);

        item.Status.Should().Be(DownloadStatus.Complete, item.ErrorMessage);
        var run = _harness.Downloads.Should().ContainSingle().Subject;
        run.Should().NotContain("--download-sections");
        Last(run, "--proxy").Should().Be("socks5://me:secret@proxy.invalid:1080");
        _cuts.Should().ContainSingle().Which.Start.Should().Be(10);
        Files().Should().Equal("Video.mp4");
        _harness.Terminal.Output.Should().Contain("whole video").And.Contain("socks5://***@proxy.invalid:1080").And.NotContain("secret");
    }

    [Theory]
    [InlineData("--proxy socks4://own.invalid:1080", 10d)]
    [InlineData("--proxy socks4://own.invalid:1080 --download-sections *1:00-2:00", 10d, 60d)]
    public async Task AProxyOfTheProfile_ShouldBeSeen_AndItsOwnPartsBeCutToo(string arguments, params double[] starts)
    {
        await RunClipAsync(profile: new DownloadProfile { Name = "Own", CustomArguments = arguments }, route: null);

        _harness.Downloads.Single().Should().NotContain("--download-sections");
        _cuts.Select(c => c.Start).Should().Equal(starts);
    }

    [Fact]
    public async Task PartsOnlyTheProfileNames_ShouldBeCutTooThroughSuchAProxy()
    {
        UseSocksProxy();

        await _harness.RunAsync(new DownloadProfile { Name = "Own", CustomArguments = "--download-s *0:10-0:20 --download-sections *1:00-inf" });

        _harness.Downloads.Single().Should().NotContain(a => a.StartsWith("--download-s", StringComparison.Ordinal));
        _cuts.Select(c => (c.Start, c.End)).Should().Equal((10d, 20d), (60d, null));
    }

    [Theory]
    [InlineData("intro", true)]
    [InlineData("*0:10-0:20", false)]
    public async Task ThroughAProxyFFmpegCannotUse_WhatCannotBeCut_ShouldStopTheDownload(string sections, bool ffmpeg)
    {
        UseSocksProxy();
        _cutter.Setup(c => c.IsFFmpegAvailable()).Returns(ffmpeg);

        var item = await RunClipAsync(sections, route: null);

        item.Status.Should().Be(DownloadStatus.Failed);
        item.ErrorMessage.Should().Contain("socks5://***@proxy.invalid:1080").And.NotContain("secret").And.NotContain("VPN route");
        DownloadService.IsRetryableError(item.ErrorType).Should().BeFalse();
        _harness.Downloads.Should().BeEmpty();
    }

    [Fact]
    public async Task ThroughAnHttpProxy_YtDlpShouldFetchThePart()
    {
        _harness.Settings.Proxy = new ProxySettings { IsEnabled = true, ProxyType = ProxyType.Http, Host = "proxy.invalid", Port = 8080 };

        await RunClipAsync(route: null);

        Last(_harness.Downloads.Single(), "--download-sections").Should().Be("*0:10-0:20");
        _cuts.Should().BeEmpty();
    }

    [Fact]
    public async Task AWholeVideoKeptByAnotherWay_ShouldNotBeTakenForThePart()
    {
        // The whole video was downloaded through the proxy but not cut; now the proxy is off
        UseSocksProxy();
        _harness.Settings.KeepPartialDownloads = true;
        _harness.Download = (_, options, output) =>
        {
            Whole(options, output);
            return new RunResult<string>(false, ["ERROR: This video is private"], null!);
        };
        await RunClipAsync(route: null);
        Files().Should().NotBeEmpty();
        _harness.Settings.Proxy = new ProxySettings();
        _harness.Download = (_, options, output) => FetchParts(options, output, ("10", "20"));

        var item = await RunClipAsync(route: null);

        File.ReadAllText(item.FilePath!).Should().Be("part 10");
        Files().Should().Equal("Video.en.vtt", "Video.mp4");
    }

    [Fact]
    public async Task SeveralParts_ShouldEachBecomeAFile()
    {
        var item = await RunClipAsync("*0:10-0:20,1:00-inf");

        item.Status.Should().Be(DownloadStatus.Complete, item.ErrorMessage);
        _harness.Downloads.Should().ContainSingle();
        _cuts.Select(c => (c.Start, c.End)).Should().Equal((10d, 20d), (60d, null));
        Files().Should().Equal("Video (2).mp4", "Video.mp4");
        File.ReadAllText(Path.Combine(_harness.Folder, "Video.mp4")).Should().Be("part 10");
        File.ReadAllText(Path.Combine(_harness.Folder, "Video (2).mp4")).Should().Be("part 60");
        (await VideoAsync()).FilePath.Should().EndWith("Video.mp4");
        _harness.Terminal.Output.Should().Contain("Video (2).mp4");
    }

    [Fact]
    public async Task AnotherPartLater_ShouldNotTakeOrReplaceTheFileThatIsThere()
    {
        _harness.Settings.Download.UseDownloadArchive = true;
        _harness.Settings.Download.ArchivePlace = ArchivePlace.BesideVideos;
        _harness.Details.ExtractorKey = "Youtube";
        await RunClipAsync();

        var item = await RunClipAsync("*0:30-0:40");

        item.Status.Should().Be(DownloadStatus.Complete, item.ErrorMessage);
        item.FilePath.Should().EndWith("Video (2).mp4");
        File.ReadAllText(Path.Combine(_harness.Folder, "Video.mp4")).Should().Be("part 10");
        File.ReadAllText(item.FilePath!).Should().Be("part 30");
        _harness.Downloads.Should().OnlyContain(run => !run.Contains("--download-archive"), "an archive that lists the video would skip its other parts");
        File.ReadAllText(Path.Combine(_harness.Folder, DownloadArchive.FileName)).Should().Be("youtube aaaaaaaaaaa\n");
    }

    [Theory]
    [InlineData("*intro")]
    [InlineData("chapter one")]
    [InlineData("*20-10")]
    [InlineData("*-10-20")]
    public async Task APartThatCannotBeRead_ShouldStopTheDownload(string sections)
    {
        var item = await RunClipAsync(sections);

        item.Status.Should().Be(DownloadStatus.Failed);
        item.ErrorMessage.Should().Contain("VPN route vpn");
        DownloadService.IsRetryableError(item.ErrorType).Should().BeFalse();
        _harness.Downloads.Should().BeEmpty();
    }

    [Fact]
    public async Task WithoutFFmpeg_TheDownloadShouldBeRefused()
    {
        _cutter.Setup(c => c.IsFFmpegAvailable()).Returns(false);

        var item = await RunClipAsync();

        item.Status.Should().Be(DownloadStatus.Failed);
        item.ErrorMessage.Should().Contain("FFmpeg").And.Contain("VPN route vpn");
        DownloadService.IsRetryableError(item.ErrorType).Should().BeFalse();
        _harness.Downloads.Should().BeEmpty();
    }

    [Fact]
    public async Task AFailedCut_ShouldFailTheDownload_AndLeaveNoWholeVideo()
    {
        _cutter.Setup(c => c.CutPartAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<TimeSpan?>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("broken input");

        var item = await RunClipAsync();

        item.Status.Should().Be(DownloadStatus.Failed);
        item.ErrorMessage.Should().Contain("broken input");
        DownloadService.IsRetryableError(item.ErrorType).Should().BeFalse("the whole video would be downloaded again");
        Files().Should().BeEmpty();
        (await VideoAsync()).PartialFilePath.Should().BeNull();
    }

    [Theory]
    [InlineData(DownloadStatus.Cancelled, false)]
    [InlineData(DownloadStatus.Paused, true)]
    public async Task StoppedWhileCutting_ShouldKeepTheWholeVideoOnlyWhenPaused(DownloadStatus status, bool kept)
    {
        using var stop = new CancellationTokenSource();
        DownloadItem? running = null;
        _harness.Started = item => running = item;
        _cutter.Setup(c => c.CutPartAsync(It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<TimeSpan?>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (status == DownloadStatus.Paused)
                    running!.Status = status;
                stop.Cancel();
                throw new OperationCanceledException(stop.Token);
            });

        var item = await RunClipAsync(token: stop.Token);

        item.Status.Should().Be(status);
        var partial = (await VideoAsync()).PartialFilePath;
        if (kept)
        {
            File.ReadAllText(partial!).Should().Be("whole");
            _harness.Terminal.Output.Should().Contain("is kept");
        }
        else
        {
            partial.Should().BeNull();
            Files().Should().BeEmpty();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailedDownload_ShouldKeepItsPartsOnlyWhenSettingsSaySo_AndContinueFromThem(bool keep)
    {
        _harness.Settings.KeepPartialDownloads = keep;
        string? part = null;
        _harness.Download = (_, options, output) =>
        {
            part = PathOf(options, "mp4") + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(part)!);
            File.WriteAllText(part, "half");
            File.WriteAllText(PathOf(options, "info.json"), "{}");
            output!.Report($"[download] Destination: {PathOf(options, "mp4")}");
            return new RunResult<string>(false, ["ERROR: This video is private"], null!);
        };

        (await RunClipAsync()).Status.Should().Be(DownloadStatus.Failed);

        File.Exists(part).Should().Be(keep);
        (await VideoAsync()).PartialFilePath.Should().Be(keep ? part : null);
        if (!keep)
        {
            Files().Should().BeEmpty();
            return;
        }

        _harness.Terminal.Output.Should().Contain(Path.GetDirectoryName(part));
        var seen = string.Empty;
        _harness.Download = (_, options, output) =>
        {
            seen = File.ReadAllText(PathOf(options, "mp4") + ".part");
            File.Delete(PathOf(options, "mp4") + ".part");
            return new RunResult<string>(true, [], Whole(options, output));
        };
        (await RunClipAsync()).Status.Should().Be(DownloadStatus.Complete);
        seen.Should().Be("half");
        Files().Should().Equal("Video.info.json", "Video.mp4");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemovingTheVideo_ShouldTakeAKeptWholeVideoWithIt(bool fileOnly)
    {
        _harness.Download = (_, options, output) =>
        {
            Whole(options, output);
            File.WriteAllText(PathOf(options, "info.json"), "{}");
            File.WriteAllText(PathOf(options, "mp4") + ".part", "half");
            return new RunResult<string>(false, ["ERROR: This video is private"], null!);
        };
        await RunClipAsync();
        var video = await VideoAsync();
        Files().Should().NotBeEmpty();
        var trash = new Mock<IFileTrash>();
        trash.Setup(t => t.Delete(It.IsAny<string>())).Returns((string file) =>
        {
            File.Delete(file);
            return TrashOutcome.Deleted;
        });
        var remover = new LibraryVideoRemover(_harness.Factory, trash.Object, _harness.Logger, () => _harness.Folder);

        if (fileOnly)
            await remover.DeleteVideoFilesAsync([video.Id]);
        else
            await remover.RemoveAsync([video.Id], deleteFiles: true);

        Files().Should().BeEmpty();
    }

    [Fact]
    public async Task ATemporaryFolder_ShouldHoldTheWholeVideo()
    {
        var temporary = Path.Combine(_harness.Folder, "temp");
        _harness.Settings.Download.FileNames = new FileNameRules { TypeFolders = new() { ["temp"] = temporary } };

        var item = await RunClipAsync();

        item.Status.Should().Be(DownloadStatus.Complete, item.ErrorMessage);
        _cuts.Single().Source.Should().StartWith(temporary);
        item.FilePath.Should().Be(Path.Combine(_harness.Folder, "Video.mp4"));
        Files().Should().NotContain(f => f.Contains(VideoCutService.WorkFolderMarker));
    }

    [Fact]
    public async Task WhatWouldCutOrSplitTheWholeVideo_ShouldBeLeftOut_AndExactCutsBeKept()
    {
        await RunClipAsync(profile: new DownloadProfile
        {
            Name = "Own",
            CustomArguments = "--sponsorblock-remove sponsor --remove-chapters Intro --split-chapters --force-keyframes-at-cuts --no-mtime"
        });

        var run = _harness.Downloads.Single();
        run.Should().Contain("--no-mtime").And.NotContain(a => a == "--sponsorblock-remove" || a == "--remove-chapters" || a == "--split-chapters");
        _harness.Terminal.Output.Should().Contain("--sponsorblock-remove").And.Contain("--remove-chapters").And.Contain("--split-chapters");
        _cuts.Single().ReEncode.Should().BeTrue();
    }

    [Fact]
    public async Task KeptFiles_ShouldBeCutToo()
    {
        _harness.Download = (_, options, output) =>
        {
            Whole(options, output, "webm");
            return new RunResult<string>(true, [], Whole(options, output, "mp3"));
        };

        await RunClipAsync(profile: new DownloadProfile { Name = "Audio", AudioOnly = true, AudioFormat = "mp3", KeepVideo = true });

        Files().Should().Equal("Video.mp3", "Video.webm");
        File.ReadAllText(Path.Combine(_harness.Folder, "Video.webm")).Should().Be("part 10");
    }

    [Fact]
    public async Task AMirror_ShouldNotFetchThePartEither()
    {
        // The mirror gets options of its own when a login is in use; the whole video still goes through the route
        _harness.Settings.Mirror = new MirrorSettings { Enabled = true, UseMirrorFallbackForDownloads = true };
        _harness.Download = (number, options, output) => number == 1
            ? new RunResult<string>(false, ["ERROR: This video is not available"], null!)
            : new RunResult<string>(true, [], Whole(options, output));

        var item = await RunClipAsync();

        item.Status.Should().Be(DownloadStatus.Complete, item.ErrorMessage);
        _harness.Downloads.Should().HaveCount(2).And.OnlyContain(run => !run.Contains("--download-sections") && Last(run, "--proxy") == RouteAddress);
        Files().Should().Equal("Video.mp4");
    }
}
