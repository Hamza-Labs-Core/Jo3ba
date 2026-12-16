using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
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
/// A run yt-dlp reported as failed is saved as downloaded only when the file that run recorded is proven complete;
/// a part file is continued on another route only when it is proven the same. Fake runner, fake probe, temp files.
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

    private DownloadService CreateService(FakeYtDlpRunner runner, MediaProbeDetail? probe)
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

        (await CreateService(runner, FakeMediaProbe.Streams(100, 100)).DownloadVideoAsync(item)).Should().BeTrue();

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

        (await CreateService(runner, FakeMediaProbe.Streams(41, 41)).DownloadVideoAsync(item)).Should().BeFalse();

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
        var audioOnly = new MediaProbeDetail([new ProbedStream("audio", false, 100)], 100, []);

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

        (await CreateService(runner, FakeMediaProbe.Streams(100, 100)).DownloadVideoAsync(item)).Should().BeFalse();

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

        (await CreateService(runner, FakeMediaProbe.Streams(100, 100)).DownloadVideoAsync(item)).Should().BeFalse();
    }

    [Fact]
    public async Task APartFromAnotherRoute_WithAnotherSize_IsMovedAside_AndTheNewFileIsWhole()
    {
        _settings.VpnGateways = "Route 1=socks5h://127.0.0.1:18121\nRoute 2=socks5h://127.0.0.1:18122";
        var item = new DownloadItem { Url = Url };
        var order = VpnRoutes.Automatic(_settings.VpnGateways, item.QueueId);
        var piece = Path.Combine(_folder, "Talk.f401.mp4");
        var final = Path.Combine(_folder, "Talk.mp4");
        const string fresh = "abcdefghijkl";
        var runner = new FakeYtDlpRunner
        {
            // The second server offers the same format at another size
            FetchHandler = (_, options, _) => Task.FromResult(new RunResult<VideoData>(true, [], new VideoData
            {
                ID = "wZDwbsrpICA",
                Title = "Talk",
                Duration = 100,
                FormatID = "401",
                Formats = [new FormatData { FormatId = "401", FileSize = options!.Proxy == order[0].Endpoint ? 10 : fresh.Length }]
            })),
            DownloadHandler = (_, _, output, _, options) =>
            {
                output!.Report($"[download] Destination: {piece}");
                if (options!.Proxy == order[0].Endpoint)
                {
                    File.WriteAllText(piece + ".part", "01234");
                    return Task.FromResult(Failed(DownloadRouteFailureSocks.Lines));
                }

                // Like --continue: append to whatever part file is there
                var have = File.Exists(piece + ".part") ? File.ReadAllText(piece + ".part") : string.Empty;
                File.AppendAllText(piece + ".part", fresh[have.Length..]);
                File.Move(piece + ".part", final);
                return Task.FromResult(new RunResult<string>(true, [], final));
            }
        };

        (await CreateService(runner, null).DownloadVideoAsync(item)).Should().BeTrue();

        File.ReadAllText(final).Should().Be(fresh, "no bytes of the other server's stream are mixed in");
        var setAside = Directory.GetFiles(_folder, "Talk.f401.mp4.set-aside-*.part").Should().ContainSingle().Subject;
        File.ReadAllText(setAside).Should().Be("01234", "the old part is kept");
    }
}

/// <summary>The SOCKS failure lines the route tests use.</summary>
internal static class DownloadRouteFailureSocks
{
    public static readonly string[] Lines =
    [
        YtDlpDiagnosticsTests.HostUnreachableWarning,
        YtDlpDiagnosticsTests.GaveUpError
    ];
}
