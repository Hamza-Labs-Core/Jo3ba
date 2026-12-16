using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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

namespace MakeItOffline.Tests.Services;

/// <summary>
/// A run yt-dlp reported as failed is saved as downloaded only when the file that run recorded is proven complete.
/// Fake runner, fake probe, temp files.
/// </summary>
public sealed class DownloadVerifiedCompletionTests : IDisposable
{
    private const string Url = "https://www.youtube.com/watch?v=wZDwbsrpICA";
    private readonly string _folder;
    private readonly AppSettings _settings;

    public DownloadVerifiedCompletionTests()
    {
        _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "VerifiedCompletion", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        _settings = new AppSettings
        {
            DownloadFolder = _folder,
            MaxConcurrentDownloads = 3,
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

    private DownloadService CreateService(FakeYtDlpRunner runner, MediaProbeDetail? probe,
        System.Collections.Generic.List<Video>? saved = null, Video? existing = null, IMirrorService? mirror = null)
    {
        var repository = new Mock<IVideoRepository>();
        repository.Setup(x => x.GetByUrlAsync(It.IsAny<string>())).ReturnsAsync(existing);
        repository.Setup(x => x.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video v) =>
        {
            v.Id = 1;
            return v;
        });
        repository.Setup(x => x.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video v) =>
        {
            saved?.Add(v);
            return v;
        });
        return new DownloadService(_settings, repository.Object, new Mock<ILoggerService>().Object, null, runner, mirrorService: mirror)
        {
            TartubeLibraryFolder = () => null,
            CompletionVerifier = new CompletedDownloadVerifier(FakeMediaProbe.Answering(probe))
        };
    }

    private static string FinalPathFile(OptionSet options) =>
        Regex.Match(options.ToString(), "--print-to-file after_move:filepath \"(?<file>[^\"]+)\"").Groups["file"].Value;

    private static RunResult<string> Failed(params string[] lines) => new(false, lines, null!);

    private static RunResult<VideoData> Metadata(double seconds = 100, string? id = "wZDwbsrpICA") =>
        new(true, [], new VideoData { ID = id, Title = "Talk", Duration = (float)seconds });

    [Fact]
    public async Task AFailedExit_WithTheRunsOwnCompleteFile_IsSavedAsDownloaded_AndKeepsTheError()
    {
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, _, _, options) =>
            {
                File.WriteAllText(final, "whole video");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(Failed(YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100)).DownloadVideoAsync(item)).Should().BeTrue();

        item.Status.Should().Be(UiDownloadStatus.Complete);
        item.FilePath.Should().Be(final);
        item.Warnings.Should().Contain(YtDlpDiagnosticsTests.GaveUpError, "the error stays visible");
        runner.DownloadCalls.Should().ContainSingle();
    }

    [Fact]
    public async Task AFailedExit_WithACutShortFile_StaysFailed_AndTheFileIsKept()
    {
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, _, _, options) =>
            {
                File.WriteAllText(final, "half");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(Failed(YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner, FakeMediaProbe.Tagged(41, 41)).DownloadVideoAsync(item)).Should().BeFalse();

        item.Status.Should().Be(UiDownloadStatus.Failed);
        File.Exists(final).Should().BeTrue();
    }

    [Fact]
    public async Task AnAudioOnlySubstitute_StaysFailed()
    {
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, _, _, options) =>
            {
                File.WriteAllText(final, "sound");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(Failed(YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };
        var audioOnly = new MediaProbeDetail([FakeMediaProbe.Stream("audio", 100)], 100, [FakeMediaProbe.TaggedUrl]);

        (await CreateService(runner, audioOnly).DownloadVideoAsync(item)).Should().BeFalse();

        item.Status.Should().Be(UiDownloadStatus.Failed);
    }

    [Fact]
    public async Task ARunNeverUsesTheRecordOfAnEarlierRun()
    {
        // The first run records a file, then fails on a subtitle; the retry without subtitles fails and records nothing
        _settings.Subtitle.AutoDownload = true;
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, _, _, options) =>
            {
                if (!options!.ToString().Contains("--no-write-subs"))
                {
                    File.WriteAllText(final, "whole video");
                    File.WriteAllText(FinalPathFile(options), final);
                    return Task.FromResult(Failed(YtDlpDiagnosticsTests.SubtitlesRateLimited));
                }

                return Task.FromResult(Failed(YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100)).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().HaveCount(2);
        item.Status.Should().Be(UiDownloadStatus.Failed);
    }

    [Fact]
    public async Task WithoutTheVideosId_AFailedExitStaysFailed()
    {
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata(id: null)),
            DownloadHandler = (_, _, _, _, options) =>
            {
                File.WriteAllText(final, "whole video");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(Failed(YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100)).DownloadVideoAsync(item)).Should().BeFalse();
    }

    [Fact]
    public async Task EveryRun_WritesItsOwnRecord_AndARecordThatCannotBeDeletedIsNeverReadAgain()
    {
        // The first run records a file and fails on a subtitle, and its record stays open so it cannot be deleted
        // (on Windows). The retry records nothing: it must not inherit the first run's path
        _settings.Subtitle.AutoDownload = true;
        var final = Path.Combine(_folder, "Talk.mp4");
        var records = new System.Collections.Generic.List<string>();
        FileStream? held = null;
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, _, _, options) =>
            {
                var record = FinalPathFile(options!);
                records.Add(record);
                if (records.Count == 1)
                {
                    File.WriteAllText(final, "whole video");
                    File.WriteAllText(record, final);
                    held = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return Task.FromResult(Failed(YtDlpDiagnosticsTests.SubtitlesRateLimited));
                }

                return Task.FromResult(Failed(YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        try
        {
            (await CreateService(runner, FakeMediaProbe.Tagged(100, 100)).DownloadVideoAsync(item)).Should().BeFalse();
        }
        finally
        {
            held?.Dispose();
            foreach (var record in records)
                File.Delete(record);
        }

        records.Should().HaveCount(2);
        records.Distinct(StringComparer.OrdinalIgnoreCase).Should().HaveCount(2, "each run has its own record");
        item.Status.Should().Be(UiDownloadStatus.Failed);
    }

    [Fact]
    public async Task ASameTitleFileWrittenByAnotherDownload_IsNotSaved()
    {
        // Another download with the same title wrote the file this run recorded: its tags name the other video
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, _, _, options) =>
            {
                File.WriteAllText(final, "the other video");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(Failed(YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };
        var other = FakeMediaProbe.Streams(100, 100, "https://www.youtube.com/watch?v=bbbbbbbbbbb");

        (await CreateService(runner, other).DownloadVideoAsync(item)).Should().BeFalse();

        item.Status.Should().Be(UiDownloadStatus.Failed);
        File.Exists(final).Should().BeTrue();
    }

    [Fact]
    public async Task ALowerResolutionFile_ThanTheChosenFormat_StaysFailed()
    {
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                ID = "wZDwbsrpICA",
                Title = "Talk",
                Duration = 100,
                FormatID = "137+140",
                Formats =
                [
                    new FormatData { FormatId = "137", VideoCodec = "avc1", AudioCodec = "none", Width = 1920, Height = 1080 },
                    new FormatData { FormatId = "140", VideoCodec = "none", AudioCodec = "mp4a" }
                ]
            })),
            DownloadHandler = (_, _, _, _, options) =>
            {
                File.WriteAllText(final, "small video");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(Failed(YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };
        var small = new MediaProbeDetail(
            [new ProbedStream("video", false, 100, 100, 1280, 720), FakeMediaProbe.Stream("audio", 100)], 100, [FakeMediaProbe.TaggedUrl]);

        (await CreateService(runner, small).DownloadVideoAsync(item)).Should().BeFalse();

        item.Status.Should().Be(UiDownloadStatus.Failed);
    }

    [Fact]
    public async Task AnUnprovenFinishedFile_KeepsItsParts_AndNoOtherAttemptStartsTheDownloadAgain()
    {
        // YouTube refused a request (HTTP 403), which normally deletes the parts and tries the fallback client. The run
        // also recorded a finished file that cannot be proven either way, so nothing is deleted and nothing else runs
        _settings.KeepPartialDownloads = false;
        var final = Path.Combine(_folder, "Talk.mp4");
        var part = Path.Combine(_folder, "Talk.f251.webm.part");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, output, _, options) =>
            {
                output!.Report($"[download] Destination: {part[..^".part".Length]}");
                File.WriteAllText(part, "audio piece");
                File.WriteAllText(final, "video");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(Failed("ERROR: unable to download video data: HTTP Error 403: Forbidden"));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100)).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().ContainSingle();
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.KeepUnprovenFiles.Should().BeTrue();
        File.Exists(part).Should().BeTrue("an unproven file keeps its parts whatever the setting");
        File.Exists(final).Should().BeTrue();
        item.PartialBytes.Should().Be(new FileInfo(part).Length, "the kept parts are reported even with Keep partial downloads off");
    }

    [Fact]
    public async Task AnUnprovenFinishedFile_IsNotStartedAgainOnAnotherVpnRoute_AndKeepsItsParts()
    {
        // The route failed (SOCKS error), which normally moves the download to the next route with the parts deleted
        // when Keep partial downloads is off. The run also recorded a finished file that cannot be proven either way
        _settings.KeepPartialDownloads = false;
        _settings.VpnGateways = "Route 1=socks5h://127.0.0.1:18121\nRoute 2=socks5h://127.0.0.1:18122";
        var final = Path.Combine(_folder, "Talk.mp4");
        var part = Path.Combine(_folder, "Talk.f251.webm.part");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, output, _, options) =>
            {
                output!.Report($"[download] Destination: {part[..^".part".Length]}");
                File.WriteAllText(part, "audio piece");
                File.WriteAllText(final, "video");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(Failed(YtDlpDiagnosticsTests.HostUnreachableWarning, YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100)).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().ContainSingle("no other route starts the download again");
        item.KeepUnprovenFiles.Should().BeTrue();
        item.Status.Should().Be(UiDownloadStatus.Failed);
        File.Exists(part).Should().BeTrue("an unproven file keeps its parts whatever the setting");
        File.Exists(final).Should().BeTrue();
        item.PartialBytes.Should().Be(new FileInfo(part).Length, "the kept parts are reported even with Keep partial downloads off");
    }

    [Fact]
    public async Task AnAttemptAfterAnUnprovenFile_DeletesNothing()
    {
        // An earlier attempt of this queue item left a finished file that could not be checked. The next attempt fails
        // in an ordinary way, with Keep partial downloads off: its parts stay, and no fallback starts it again
        _settings.KeepPartialDownloads = false;
        var part = Path.Combine(_folder, "Talk.f251.webm.part");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, output, _, _) =>
            {
                output!.Report($"[download] Destination: {part[..^".part".Length]}");
                File.WriteAllText(part, "audio piece");
                return Task.FromResult(Failed("ERROR: unable to download video data: HTTP Error 403: Forbidden"));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, KeepUnprovenFiles = true };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100)).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().ContainSingle("the fallback client would delete the parts and start again");
        File.Exists(part).Should().BeTrue();
        item.KeepUnprovenFiles.Should().BeTrue("it lasts for the rest of the queue item's life");
    }

    [Fact]
    public async Task AVerifiedFileThatChangesWhileDubsDownload_IsNotSaved()
    {
        // The file passes its check, then changes during the dubbed-audio downloads, before the entry is written
        var final = Path.Combine(_folder, "Talk.mp4");
        var saved = new System.Collections.Generic.List<Video>();
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                ID = "wZDwbsrpICA",
                Title = "Talk",
                Duration = 100,
                Formats =
                [
                    new FormatData { FormatId = "251", VideoCodec = "none", AudioCodec = "opus", Language = "en", FormatNote = "original" },
                    new FormatData { FormatId = "251-1", VideoCodec = "none", AudioCodec = "opus", Language = "fr" }
                ]
            })),
            DownloadHandler = (_, _, _, _, options) =>
            {
                if (options!.Output?.Contains("Talk.fr.", StringComparison.Ordinal) == true)
                {
                    File.AppendAllText(final, " and more");
                    return Task.FromResult(new RunResult<string>(true, [], Path.Combine(_folder, "Talk.fr.m4a")));
                }

                File.WriteAllText(final, "whole video");
                File.WriteAllText(FinalPathFile(options), final);
                return Task.FromResult(Failed(YtDlpDiagnosticsTests.GaveUpError));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100), saved).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().HaveCount(2, "the dubbed track ran after the check");
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.KeepUnprovenFiles.Should().BeTrue();
        saved.Should().NotContain(video => video.Status == MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);
        File.Exists(final).Should().BeTrue();
    }
    private const string MirrorUrl = "https://mirror.example/watch?v=wZDwbsrpICA";

    private static Mock<IMirrorService> Mirror()
    {
        var mirror = new Mock<IMirrorService>();
        mirror.Setup(x => x.TryGetDownloadFallbackUrl(It.IsAny<string>())).Returns(MirrorUrl);
        return mirror;
    }

    /// <summary>
    /// The request's own run fails and records nothing; the mirror's run writes and records <paramref name="final"/>,
    /// then fails too.
    /// </summary>
    private static FakeYtDlpRunner MirrorRunner(string final, RunResult<VideoData> mirrorMetadata) => new()
    {
        FetchHandler = (url, _, _) => Task.FromResult(url == MirrorUrl ? mirrorMetadata : Metadata()),
        DownloadHandler = (url, _, _, _, options) =>
        {
            if (url == MirrorUrl)
            {
                File.WriteAllText(final, "a whole video");
                File.WriteAllText(FinalPathFile(options!), final);
            }

            return Task.FromResult(Failed(DirectReadTimedOut));
        }
    };

    /// <summary>A read timeout on a direct connection: a network error, not a VPN route failure.</summary>
    private const string DirectReadTimedOut =
        "ERROR: [download] Got error: HTTPSConnectionPool(host='rr2---.googlevideo.com', port=443): Read timed out. Giving up after 10 retries";

    [Fact]
    public async Task AMirrorThatNamesAnotherVideo_CannotRedefineTheVideoBeingChecked()
    {
        // The mirror's metadata is for video B, and the file it left is a complete copy of B. Checked against B it
        // would pass; the download is for A, so nothing is accepted and the file is kept as unproven
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = MirrorRunner(final, Metadata(seconds: 50, id: "bbbbbbbbbbb"));
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };
        var videoB = FakeMediaProbe.Streams(50, 50, "https://www.youtube.com/watch?v=bbbbbbbbbbb");

        (await CreateService(runner, videoB, mirror: Mirror().Object).DownloadVideoAsync(item)).Should().BeFalse();

        runner.DownloadCalls.Should().HaveCount(2, "the mirror ran");
        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.KeepUnprovenFiles.Should().BeTrue("a file that may be another video's is not proven");
        File.Exists(final).Should().BeTrue();
    }

    [Fact]
    public async Task AMirrorWithAnotherLength_CannotRedefineTheVideoBeingChecked()
    {
        // Same ID, but the mirror says the video lasts half as long, and the file runs that shorter length
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = MirrorRunner(final, Metadata(seconds: 50));
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner, FakeMediaProbe.Tagged(50, 50), mirror: Mirror().Object).DownloadVideoAsync(item)).Should().BeFalse();

        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.KeepUnprovenFiles.Should().BeTrue();
        File.Exists(final).Should().BeTrue();
    }

    [Fact]
    public async Task AMirrorThatAgreesWithTheRequest_CanStillHaveItsFileProvenComplete()
    {
        var final = Path.Combine(_folder, "Talk.mp4");
        var runner = MirrorRunner(final, Metadata());
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100), mirror: Mirror().Object).DownloadVideoAsync(item)).Should().BeTrue();

        item.Status.Should().Be(UiDownloadStatus.Complete);
        item.FilePath.Should().Be(final);
    }

    [Fact]
    public void ConflictingIdentity_NamesAnotherIdOrLength_AndIgnoresWhatIsUnknown()
    {
        var a = new VideoData { ID = "wZDwbsrpICA", Duration = 100 };
        DownloadService.ConflictingIdentity(a, new VideoData { ID = "wZDwbsrpICA", Duration = 100.5f }).Should().BeNull();
        DownloadService.ConflictingIdentity(a, new VideoData { ID = null, Duration = null }).Should().BeNull();
        DownloadService.ConflictingIdentity(a, new VideoData { ID = "bbbbbbbbbbb", Duration = 100 }).Should().Contain("bbbbbbbbbbb");
        DownloadService.ConflictingIdentity(a, new VideoData { ID = "wZDwbsrpICA", Duration = 50 }).Should().Contain("length");
    }

    [Fact]
    public async Task CancellingAnAttemptAfterAnUnprovenFile_DeletesNothing()
    {
        // Keep partial downloads is off, which normally removes what a cancelled attempt left
        _settings.KeepPartialDownloads = false;
        var part = Path.Combine(_folder, "Talk.f251.webm.part");
        using var stop = new CancellationTokenSource();
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, output, _, _) =>
            {
                output!.Report($"[download] Destination: {part[..^".part".Length]}");
                File.WriteAllText(part, "audio piece");
                stop.Cancel();
                throw new OperationCanceledException(stop.Token);
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, KeepUnprovenFiles = true };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100)).DownloadVideoAsync(item, null, null, stop.Token)).Should().BeFalse();

        File.Exists(part).Should().BeTrue("the parts of an unproven file stay whatever the setting");
    }

    [Fact]
    public async Task AnAttemptThatThrows_AfterAnUnprovenFile_DeletesNothing()
    {
        _settings.KeepPartialDownloads = false;
        var part = Path.Combine(_folder, "Talk.f251.webm.part");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, output, _, _) =>
            {
                output!.Report($"[download] Destination: {part[..^".part".Length]}");
                File.WriteAllText(part, "audio piece");
                throw new InvalidOperationException("yt-dlp could not be started");
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, KeepUnprovenFiles = true };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100)).DownloadVideoAsync(item)).Should().BeFalse();

        item.Status.Should().Be(UiDownloadStatus.Failed);
        File.Exists(part).Should().BeTrue("the parts of an unproven file stay whatever the setting");
    }

    [Fact]
    public async Task ASuccessfulRetry_KeepsThePartOfAnEarlierUnprovenFile()
    {
        // An earlier attempt left a part next to a finished file that could not be checked. A retry the user asked
        // for downloads the video to another file: the earlier part is not that file, so it stays
        _settings.KeepPartialDownloads = false;
        var earlierPart = Path.Combine(_folder, "Talk (earlier).f251.webm.part");
        File.WriteAllText(earlierPart, "audio piece");
        var final = Path.Combine(_folder, "Talk.mp4");
        var existing = new Video { Id = 1, Url = Url, Title = "Talk", PartialFilePath = earlierPart, Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Failed };
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, _, _, options) =>
            {
                File.WriteAllText(final, "whole video");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(new RunResult<string>(true, [], final));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, KeepUnprovenFiles = true };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100), existing: existing).DownloadVideoAsync(item)).Should().BeTrue();

        item.Status.Should().Be(UiDownloadStatus.Complete);
        File.Exists(earlierPart).Should().BeTrue("an unproven file's parts are never deleted");
        File.Exists(final).Should().BeTrue();
    }

    [Fact]
    public async Task ASuccessfulDownload_NeverDeletesItsOwnFile_WhenThatIsTheTrackedPart()
    {
        // The tracked part is a single-format file that the run finished in place: the completed file itself
        var final = Path.Combine(_folder, "Talk.mp4");
        File.WriteAllText(final, "half a video");
        var existing = new Video { Id = 1, Url = Url, Title = "Talk", PartialFilePath = final, Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Failed };
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, _, _, options) =>
            {
                File.WriteAllText(final, "whole video");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(new RunResult<string>(true, [], final));
            }
        };
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100), existing: existing).DownloadVideoAsync(item)).Should().BeTrue();

        item.FilePath.Should().Be(final);
        File.Exists(final).Should().BeTrue("the completed file is never cleaned up as a part");
        existing.PartialFilePath.Should().BeNull();
    }

    /// <summary>A drive that never answers: every operation that starts on it hangs past the time limit.</summary>
    private sealed class DeadDriveFileSystem() : BoundedFileSystem(TimeSpan.FromMilliseconds(100))
    {
        private int _started;

        /// <summary>Operations that really reached the drive.</summary>
        public int Started => Volatile.Read(ref _started);

        protected override Task<T?> RunAsync<T>(string path, Func<T> operation, CancellationToken ct) where T : default =>
            base.RunAsync(path, () =>
            {
                Interlocked.Increment(ref _started);
                Thread.Sleep(TimeSpan.FromSeconds(2));
                return operation();
            }, ct);
    }

    [Fact]
    public async Task AfterTheCheckFindsTheDriveUnresponsive_TheFailureAccountingDoesNotTouchItAgain()
    {
        // The check gives up on the drive. Looking for the parts and measuring them would block on it again, so they
        // are left as they are and not counted
        _settings.KeepPartialDownloads = false;
        var final = Path.Combine(_folder, "Talk.mp4");
        var part = Path.Combine(_folder, "Talk.f251.webm.part");
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(Metadata()),
            DownloadHandler = (_, _, output, _, options) =>
            {
                output!.Report($"[download] Destination: {part[..^".part".Length]}");
                File.WriteAllText(part, "audio piece");
                File.WriteAllText(final, "video");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(Failed(DirectReadTimedOut));
            }
        };
        var drive = new DeadDriveFileSystem();
        var service = CreateService(runner, FakeMediaProbe.Tagged(100, 100));
        service.CreateFileAccess = () => drive;
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct };

        (await service.DownloadVideoAsync(item)).Should().BeFalse();

        item.Status.Should().Be(UiDownloadStatus.Failed);
        item.KeepUnprovenFiles.Should().BeTrue();
        drive.Started.Should().Be(1, "only the check's first look reached the drive");
        item.PartialBytes.Should().Be(0, "files on a drive that does not answer are not measured");
        File.Exists(part).Should().BeTrue();
    }

    [Fact]
    public async Task AProtectedDownload_MovesOnFromARouteThatFailsBeforeAnyTransfer()
    {
        // Route 1 cannot even load the page, so nothing is transferred on it: the next route takes the download, which
        // an unproven file from an earlier attempt does not prevent
        _settings.KeepPartialDownloads = false;
        _settings.VpnGateways = "Route 1=socks5h://127.0.0.1:18121\nRoute 2=socks5h://127.0.0.1:18122";
        var final = Path.Combine(_folder, "Talk.mp4");
        // Whichever route is tried first is the one that fails
        string? firstPort = null;
        var runner = new FakeYtDlpRunner
        {
            FetchHandler = (_, options, _) =>
            {
                var port = options!.ToString().Contains("18121") ? "18121" : "18122";
                firstPort ??= port;
                return Task.FromResult(port == firstPort
                    ? new RunResult<VideoData>(false, ["ERROR: VPN route unavailable: the route did not answer"], null!)
                    : Metadata());
            },
            DownloadHandler = (_, _, _, _, options) =>
            {
                File.WriteAllText(final, "whole video");
                File.WriteAllText(FinalPathFile(options!), final);
                return Task.FromResult(new RunResult<string>(true, [], final));
            }
        };
        var item = new DownloadItem { Url = Url, KeepUnprovenFiles = true };

        (await CreateService(runner, FakeMediaProbe.Tagged(100, 100)).DownloadVideoAsync(item)).Should().BeTrue();

        runner.FetchCalls.Should().HaveCountGreaterThanOrEqualTo(2, "both routes were tried");
        runner.DownloadCalls.Should().ContainSingle();
        runner.DownloadCalls[0].Options!.ToString().Should().NotContain(firstPort!, "the download ran on the second route");
        item.Status.Should().Be(UiDownloadStatus.Complete);
    }
}
