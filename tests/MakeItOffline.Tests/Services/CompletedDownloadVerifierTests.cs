using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Tests.Services;

/// <summary>A probe that answers from a function, so no ffprobe runs.</summary>
internal sealed class FakeMediaProbe(Func<string, CancellationToken, Task<MediaProbeDetail?>> answer) : IMediaDetailProbe
{
    public int Calls { get; private set; }

    public Task<MediaProbeDetail?> ProbeAsync(string filePath, CancellationToken cancellationToken)
    {
        Calls++;
        return answer(filePath, cancellationToken);
    }

    public static FakeMediaProbe Answering(MediaProbeDetail? detail) => new((_, _) => Task.FromResult(detail));

    public static MediaProbeDetail Streams(double video, double audio, params string[] tags) =>
        new([new ProbedStream("video", false, video), new ProbedStream("audio", false, audio)], Math.Max(video, audio), tags);
}

/// <summary>A file system whose drive never answers, like a disconnected network share.</summary>
internal sealed class HangingFileSystem() : BoundedFileSystem(TimeSpan.FromMilliseconds(100))
{
    public int Calls { get; private set; }

    protected override async Task<T?> RunAsync<T>(string path, Func<T> operation, CancellationToken ct) where T : default
    {
        Calls++;
        return await base.RunAsync(path, () =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(2));
            return operation();
        }, ct);
    }
}

public sealed class CompletedDownloadVerifierTests : IDisposable
{
    private const string Id = "wZDwbsrpICA";
    private const string OtherId = "aaaaaaaaaaa";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Verify", Guid.NewGuid().ToString("N"));

    public CompletedDownloadVerifierTests() => Directory.CreateDirectory(_folder);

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

    private string Make(string name, string content = "video bytes")
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private CompletionExpectation ThisRun(string path, double seconds = 600) => new()
    {
        CandidatePath = path,
        VideoId = Id,
        DurationSeconds = seconds,
        RecordedByThisRun = true,
        RunStartedUtc = DateTime.UtcNow.AddMinutes(-1)
    };

    private static Task<CompletionCheck> Verify(CompletionExpectation expected, MediaProbeDetail? probe) =>
        new CompletedDownloadVerifier(FakeMediaProbe.Answering(probe)).VerifyAsync(expected, CancellationToken.None);

    [Fact]
    public async Task AFileThisRunRecordedAndWrote_WithFullLengthStreams_IsComplete()
    {
        var path = Make("Talk.mp4");

        var check = await Verify(ThisRun(path), FakeMediaProbe.Streams(600, 599.5));

        check.Verdict.Should().Be(CompletionVerdict.Complete);
        check.FilePath.Should().Be(path);
        check.SizeBytes.Should().Be(new FileInfo(path).Length);
    }

    [Fact]
    public async Task AStaleRecordedFile_FromAnEarlierAttempt_WithoutTheId_IsNotAccepted()
    {
        var path = Make("Talk.mp4");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-3));

        var check = await Verify(ThisRun(path), FakeMediaProbe.Streams(600, 600));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task AnOlderRecordedFile_ThatCarriesTheVideoId_IsAccepted()
    {
        // yt-dlp's "has already been downloaded": the run named it, and the file's tags name the video
        var path = Make("Talk.mp4");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-3));

        var check = await Verify(ThisRun(path), FakeMediaProbe.Streams(600, 600, $"https://www.youtube.com/watch?v={Id}"));

        check.Verdict.Should().Be(CompletionVerdict.Complete);
    }

    [Fact]
    public async Task ASameTitleFile_OfAnotherVideo_IsNotAccepted_EvenWithFullLength()
    {
        var path = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\": \"{OtherId}\", \"title\": \"Talk\"}}");

        var check = await Verify(ThisRun(path), FakeMediaProbe.Streams(600, 600));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        check.Reason.Should().Contain(OtherId);
    }

    [Fact]
    public async Task TagsNamingAnotherVideo_AreConflictingEvidence()
    {
        var path = Make("Talk.mp4");

        var check = await Verify(ThisRun(path), FakeMediaProbe.Streams(600, 600, $"https://youtu.be/{OtherId}"));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task WithoutARunRecord_ANameMatchAloneIsNeverEnough()
    {
        var path = Make("Talk.mp4");

        var check = await Verify(ThisRun(path) with { RecordedByThisRun = false }, FakeMediaProbe.Streams(600, 600));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task WithoutARunRecord_TheInfoFileId_IsEvidence()
    {
        var path = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\": \"{Id}\"}}");

        var check = await Verify(ThisRun(path) with { RecordedByThisRun = false }, FakeMediaProbe.Streams(600, 600));

        check.Verdict.Should().Be(CompletionVerdict.Complete);
    }

    [Fact]
    public async Task AnAudioOnlySubstitute_ForAVideoDownload_IsIncomplete()
    {
        var path = Make("Talk.mp4");
        var audioOnly = new MediaProbeDetail([new ProbedStream("audio", false, 600)], 600, []);

        var check = await Verify(ThisRun(path), audioOnly);

        check.Verdict.Should().Be(CompletionVerdict.Incomplete);
        check.Reason.Should().Contain("sound only");
    }

    [Fact]
    public async Task CoverArt_DoesNotCountAsAPicture()
    {
        var path = Make("Talk.mp4");
        var withCover = new MediaProbeDetail([new ProbedStream("video", true, null), new ProbedStream("audio", false, 600)], 600, []);

        var check = await Verify(ThisRun(path), withCover);

        check.Verdict.Should().Be(CompletionVerdict.Incomplete);
    }

    [Fact]
    public async Task AnAudioDownload_NeedsOnlyItsSound()
    {
        var path = Make("Talk.m4a");
        var expected = ThisRun(path) with { ExpectsVideo = false };
        var withCover = new MediaProbeDetail([new ProbedStream("video", true, null), new ProbedStream("audio", false, 600)], 600, []);

        (await Verify(expected, withCover)).Verdict.Should().Be(CompletionVerdict.Complete);
    }

    [Fact]
    public async Task AMissingDuration_IsInconclusive()
    {
        var path = Make("Talk.mp4");

        var check = await Verify(ThisRun(path) with { DurationSeconds = null }, FakeMediaProbe.Streams(600, 600));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task AStreamWithoutItsOwnLength_IsInconclusive_EvenWhenTheContainerHasOne()
    {
        var path = Make("Talk.mp4");
        var probe = new MediaProbeDetail([new ProbedStream("video", false, 600), new ProbedStream("audio", false, null)], 600, []);

        (await Verify(ThisRun(path), probe)).Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task EveryStreamIsChecked_AShortAudioTrackFailsAFullContainer()
    {
        var path = Make("Talk.mp4");

        var check = await Verify(ThisRun(path), FakeMediaProbe.Streams(600, 312));

        check.Verdict.Should().Be(CompletionVerdict.Incomplete);
        check.Reason.Should().Contain("audio");
    }

    [Theory]
    [InlineData(3, 2.1, CompletionVerdict.Complete)]
    [InlineData(3, 1.9, CompletionVerdict.Incomplete)]
    [InlineData(600, 594.5, CompletionVerdict.Complete)]
    [InlineData(600, 593.5, CompletionVerdict.Incomplete)]
    [InlineData(7200, 7191, CompletionVerdict.Complete)]
    [InlineData(7200, 7189, CompletionVerdict.Incomplete)]
    public async Task TheToleranceIsBounded_ShortClipsAndLongVideos(double expected, double actual, CompletionVerdict verdict)
    {
        var path = Make("Talk.mp4");

        (await Verify(ThisRun(path, expected), FakeMediaProbe.Streams(actual, actual))).Verdict.Should().Be(verdict);
    }

    [Fact]
    public void Tolerance_IsAtLeastOneSecond_AndAtMostTen()
    {
        CompletedDownloadVerifier.ToleranceSeconds(3).Should().Be(1);
        CompletedDownloadVerifier.ToleranceSeconds(500).Should().Be(5);
        CompletedDownloadVerifier.ToleranceSeconds(36000).Should().Be(10);
    }

    [Fact]
    public async Task AClip_IsNeverAccepted()
    {
        var path = Make("Talk.mp4");

        (await Verify(ThisRun(path) with { IsClip = true }, FakeMediaProbe.Streams(600, 600))).Verdict
            .Should().Be(CompletionVerdict.Inconclusive);
    }

    [Theory]
    [InlineData("Talk.mp4.part")]
    [InlineData("Talk.mp4.ytdl")]
    [InlineData("Talk.f137.mp4")]
    [InlineData("Talk.f251.webm.part")]
    [InlineData("Talk.f137.mp4.part-Frag12")]
    [InlineData("Talk.temp.mp4")]
    [InlineData("Talk.webm.part")]
    public async Task PartsLeftBesideTheFile_MeanTheMergeOrTransferDidNotFinish(string leftover)
    {
        var path = Make("Talk.mp4");
        Make(leftover, "piece");

        var check = await Verify(ThisRun(path), FakeMediaProbe.Streams(600, 600));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        File.Exists(Path.Combine(_folder, leftover)).Should().BeTrue("nothing is deleted by a check");
    }

    [Fact]
    public async Task SubtitlesAndInfoFilesBesideTheFile_AreNotUnfinishedParts()
    {
        var path = Make("Talk.mp4");
        Make("Talk.fr.vtt", "WEBVTT");
        Make("Talk.en.srt", "1");
        Make("Talk.webp", "img");
        Make("Talk.f401.mp4.set-aside-20261216-101500.part", "old part");

        (await Verify(ThisRun(path), FakeMediaProbe.Streams(600, 600))).Verdict.Should().Be(CompletionVerdict.Complete);
    }

    [Fact]
    public async Task AnUnfinishedFileThisRunNamed_ElsewhereStillBlocks()
    {
        var path = Make("Talk.mp4");
        var elsewhere = Path.Combine(_folder, "sub");
        Directory.CreateDirectory(elsewhere);
        var part = Path.Combine(elsewhere, "Other.f140.m4a.part");
        File.WriteAllText(part, "x");

        var check = await Verify(ThisRun(path) with { UnfinishedFiles = [part] }, FakeMediaProbe.Streams(600, 600));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task AMergeInProgress_IsIncomplete()
    {
        var path = Make("Talk.temp.mp4");

        (await Verify(ThisRun(path), FakeMediaProbe.Streams(600, 600))).Verdict.Should().Be(CompletionVerdict.Incomplete);
    }

    [Fact]
    public async Task APartiallyMergedFile_IsIncomplete()
    {
        var path = Make("Talk.mkv");

        (await Verify(ThisRun(path), FakeMediaProbe.Streams(212, 212))).Verdict.Should().Be(CompletionVerdict.Incomplete);
    }

    [Fact]
    public async Task NoFfprobe_IsInconclusive()
    {
        var path = Make("Talk.mp4");

        (await Verify(ThisRun(path), null)).Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task AProbeThatDoesNotAnswerInTime_IsInconclusive()
    {
        var path = Make("Talk.mp4");
        var hanging = new FakeMediaProbe(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        });
        var verifier = new CompletedDownloadVerifier(hanging, probeTimeout: TimeSpan.FromMilliseconds(100));

        var check = await verifier.VerifyAsync(ThisRun(path), CancellationToken.None);

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        check.Reason.Should().Contain("in time");
    }

    [Fact]
    public async Task ADisconnectedDrive_IsInconclusive_AndIsNotAskedAgain()
    {
        var files = new HangingFileSystem();
        var probe = FakeMediaProbe.Answering(FakeMediaProbe.Streams(600, 600));
        var verifier = new CompletedDownloadVerifier(probe, files);
        var first = Path.Combine(_folder, "One.mp4");
        var second = Path.Combine(_folder, "Two.mp4");
        var watch = Stopwatch.StartNew();

        (await verifier.VerifyAsync(ThisRun(first), CancellationToken.None)).Verdict.Should().Be(CompletionVerdict.Inconclusive);
        var callsAfterFirst = files.Calls;
        (await verifier.VerifyAsync(ThisRun(second), CancellationToken.None)).Verdict.Should().Be(CompletionVerdict.Inconclusive);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2), "each operation gives up after its time limit");
        files.Calls.Should().Be(callsAfterFirst + 1, "a dead drive is skipped for the rest of the check");
        probe.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ACancelledCheck_Throws()
    {
        var path = Make("Talk.mp4");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => new CompletedDownloadVerifier(FakeMediaProbe.Answering(FakeMediaProbe.Streams(600, 600)))
            .VerifyAsync(ThisRun(path), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void FfprobeOutput_GivesEachStreamItsOwnLength_AndOnlyIdentityTags()
    {
        const string json = """
        {
          "streams": [
            { "codec_type": "video", "duration": "600.040000", "disposition": { "attached_pic": 0 } },
            { "codec_type": "audio", "tags": { "DURATION": "00:09:59.981000000" } },
            { "codec_type": "video", "disposition": { "attached_pic": 1 } }
          ],
          "format": {
            "duration": "600.040000",
            "tags": {
              "purl": "https://www.youtube.com/watch?v=wZDwbsrpICA",
              "description": "Also watch https://youtu.be/aaaaaaaaaaa"
            }
          }
        }
        """;

        var probe = FfprobeMediaDetailProbe.Parse(json)!;

        probe.Streams.Should().HaveCount(3);
        probe.Streams[0].DurationSeconds.Should().BeApproximately(600.04, 0.001);
        probe.Streams[1].DurationSeconds.Should().BeApproximately(599.981, 0.001);
        probe.Streams[2].IsCoverArt.Should().BeTrue();
        probe.TagValues.Should().Equal("https://www.youtube.com/watch?v=wZDwbsrpICA");
        CompletedDownloadVerifier.IdsInTags(probe.TagValues).Should().BeEquivalentTo(new[] { Id });
    }

    [Fact]
    public void ExpectedStreams_ComeFromTheChosenFormats()
    {
        var data = new VideoData
        {
            FormatID = "137+140",
            Formats =
            [
                new FormatData { FormatId = "137", VideoCodec = "avc1", AudioCodec = "none" },
                new FormatData { FormatId = "140", VideoCodec = "none", AudioCodec = "mp4a" }
            ]
        };

        CompletedDownloadVerifier.ExpectedStreams(data, "bv*+ba/b", false).Should().Be((true, true));
        CompletedDownloadVerifier.ExpectedStreams(new VideoData { FormatID = "140", Formats = data.Formats }, null, false)
            .Should().Be((false, true));
        CompletedDownloadVerifier.ExpectedStreams(null, "bestaudio", false).Should().Be((false, true));
        CompletedDownloadVerifier.ExpectedStreams(null, null, false).Should().Be((true, true));
        CompletedDownloadVerifier.ExpectedStreams(data, null, extractAudio: true).Should().Be((false, true));
    }

    [Fact]
    public void InfoJsonId_IsRead_AndBrokenJsonIsNoEvidence()
    {
        CompletedDownloadVerifier.ReadInfoJsonId($"{{\"id\":\"{Id}\"}}").Should().Be(Id);
        CompletedDownloadVerifier.ReadInfoJsonId("{ broken").Should().BeNull();
        CompletedDownloadVerifier.ReadInfoJsonId(null).Should().BeNull();
    }
}
