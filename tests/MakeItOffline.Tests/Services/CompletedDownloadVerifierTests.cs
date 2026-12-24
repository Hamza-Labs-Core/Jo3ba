using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
    /// <summary>The web address yt-dlp's --embed-metadata writes for the test video.</summary>
    public const string TaggedUrl = "https://www.youtube.com/watch?v=wZDwbsrpICA";

    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public Task<MediaProbeDetail?> ProbeAsync(string filePath, double tailFromSeconds, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        return answer(filePath, cancellationToken);
    }

    public static FakeMediaProbe Answering(MediaProbeDetail? detail) => new((_, _) => Task.FromResult(detail));

    /// <summary>A picture and a sound stream whose headers and last packets end at the given times.</summary>
    public static MediaProbeDetail Streams(double video, double audio, params string[] tags) =>
        new([Stream("video", video), Stream("audio", audio)], Math.Max(video, audio), tags);

    /// <summary>Like <see cref="Streams"/>, with the test video's address in its tags.</summary>
    public static MediaProbeDetail Tagged(double video, double audio) => Streams(video, audio, TaggedUrl);

    public static ProbedStream Stream(string kind, double seconds) => new(kind, false, seconds, seconds);
}

/// <summary>A file system whose drive never answers, like a disconnected network share.</summary>
internal sealed class HangingFileSystem() : BoundedFileSystem(TimeSpan.FromMilliseconds(100))
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    protected override async Task<T?> RunAsync<T>(string path, Func<T> operation, CancellationToken ct) where T : default
    {
        Interlocked.Increment(ref _calls);
        return await base.RunAsync(path, () =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(15));
            return operation();
        }, ct);
    }
}

/// <summary>A file system that cannot read one folder (no permission), but answers for its files.</summary>
internal sealed class UnlistableFolderFileSystem(string folder) : BoundedFileSystem
{
    protected override Task<T?> RunAsync<T>(string path, Func<T> operation, CancellationToken ct) where T : default =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
            ? Task.FromResult<T?>(default)
            : base.RunAsync(path, operation, ct);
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

    private static CompletionExpectation Expect(string path, double seconds = 600) => new()
    {
        CandidatePath = path,
        VideoId = Id,
        DurationSeconds = seconds
    };

    private static Task<CompletionCheck> Verify(CompletionExpectation expected, MediaProbeDetail? probe) =>
        new CompletedDownloadVerifier(FakeMediaProbe.Answering(probe)).VerifyAsync(expected, CancellationToken.None);

    [Fact]
    public async Task AFileWhoseTagsNameTheVideo_WithFullLengthStreams_IsComplete()
    {
        var path = Make("Talk.mp4");

        var check = await Verify(Expect(path), FakeMediaProbe.Tagged(600, 599.5));

        check.Verdict.Should().Be(CompletionVerdict.Complete);
        check.FilePath.Should().Be(path);
        check.SizeBytes.Should().Be(new FileInfo(path).Length);
        check.LastWriteUtc.Should().Be(new FileInfo(path).LastWriteTimeUtc);
    }

    [Fact]
    public async Task AFileWrittenJustNow_WithoutTags_IsNotAccepted()
    {
        // A fresh write time says nothing about whose download it is: another one may have written it
        var path = Make("Talk.mp4");

        var check = await Verify(Expect(path), FakeMediaProbe.Streams(600, 600));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        check.Reason.Should().Contain("tags");
    }

    [Fact]
    public async Task AnInfoFileNamingTheVideo_IsNotEnough_WithoutTheFilesOwnTags()
    {
        // The info file may have been written by this attempt beside an older, unrelated file of the same name
        var path = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\": \"{Id}\"}}");

        (await Verify(Expect(path), FakeMediaProbe.Streams(600, 600))).Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task AnInfoFileNamingAnotherVideo_IsAConflict_EvenWithTheRightTags()
    {
        var path = Make("Talk.mp4");
        Make("Talk.info.json", $"{{\"id\": \"{OtherId}\", \"title\": \"Talk\"}}");

        var check = await Verify(Expect(path), FakeMediaProbe.Tagged(600, 600));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        check.Reason.Should().Contain(OtherId);
    }

    [Fact]
    public async Task TagsNamingAnotherVideo_AreConflictingEvidence()
    {
        var path = Make("Talk.mp4");

        var check = await Verify(Expect(path), FakeMediaProbe.Streams(600, 600, $"https://youtu.be/{OtherId}"));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        check.Reason.Should().Contain(OtherId);
    }

    [Fact]
    public async Task MixedIdentityTags_AreRejected_EvenWhenOneNamesTheVideo()
    {
        var path = Make("Talk.mp4");

        var check = await Verify(Expect(path),
            FakeMediaProbe.Streams(600, 600, FakeMediaProbe.TaggedUrl, $"https://www.youtube.com/watch?v={OtherId}"));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        check.Reason.Should().Contain(OtherId);
    }

    [Fact]
    public async Task AnAudioOnlySubstitute_ForAVideoDownload_IsIncomplete()
    {
        var path = Make("Talk.mp4");
        var audioOnly = new MediaProbeDetail([FakeMediaProbe.Stream("audio", 600)], 600, [FakeMediaProbe.TaggedUrl]);

        var check = await Verify(Expect(path), audioOnly);

        check.Verdict.Should().Be(CompletionVerdict.Incomplete);
        check.Reason.Should().Contain("sound only");
    }

    [Fact]
    public async Task CoverArt_DoesNotCountAsAPicture()
    {
        var path = Make("Talk.mp4");
        var withCover = new MediaProbeDetail(
            [new ProbedStream("video", true, null), FakeMediaProbe.Stream("audio", 600)], 600, [FakeMediaProbe.TaggedUrl]);

        (await Verify(Expect(path), withCover)).Verdict.Should().Be(CompletionVerdict.Incomplete);
    }

    [Fact]
    public async Task AnAudioDownload_NeedsOnlyItsSound()
    {
        var path = Make("Talk.m4a");
        var withCover = new MediaProbeDetail(
            [new ProbedStream("video", true, null), FakeMediaProbe.Stream("audio", 600)], 600, [FakeMediaProbe.TaggedUrl]);

        (await Verify(Expect(path) with { ExpectsVideo = false }, withCover)).Verdict.Should().Be(CompletionVerdict.Complete);
    }

    [Fact]
    public async Task AMissingDuration_IsInconclusive()
    {
        var path = Make("Talk.mp4");

        (await Verify(Expect(path) with { DurationSeconds = null }, FakeMediaProbe.Tagged(600, 600))).Verdict
            .Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task AStreamWithoutItsOwnLength_IsInconclusive_EvenWhenTheContainerHasOne()
    {
        var path = Make("Talk.mp4");
        var probe = new MediaProbeDetail(
            [FakeMediaProbe.Stream("video", 600), new ProbedStream("audio", false, null, 600)], 600, [FakeMediaProbe.TaggedUrl]);

        (await Verify(Expect(path), probe)).Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task EveryStreamIsChecked_AShortAudioTrackFailsAFullContainer()
    {
        var path = Make("Talk.mp4");

        var check = await Verify(Expect(path), FakeMediaProbe.Tagged(600, 312));

        check.Verdict.Should().Be(CompletionVerdict.Incomplete);
        check.Reason.Should().Contain("audio");
    }

    [Fact]
    public async Task ATruncatedFile_WhoseHeadersStillSayTheFullLength_IsIncomplete()
    {
        // The header was written first and survived; the last packets show where the file really ends
        var path = Make("Talk.mp4");
        var probe = new MediaProbeDetail(
            [new ProbedStream("video", false, 600, 312), new ProbedStream("audio", false, 600, 311.9)], 600, [FakeMediaProbe.TaggedUrl]);

        var check = await Verify(Expect(path), probe);

        check.Verdict.Should().Be(CompletionVerdict.Incomplete);
        check.Reason.Should().Contain("ends at");
    }

    [Fact]
    public async Task WithoutTheLastPackets_NothingIsAccepted()
    {
        var path = Make("Talk.mp4");
        var probe = new MediaProbeDetail(
            [new ProbedStream("video", false, 600), new ProbedStream("audio", false, 600)], 600, [FakeMediaProbe.TaggedUrl]);

        (await Verify(Expect(path), probe)).Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task ALowerResolutionRendition_OfTheChosenFormat_IsIncomplete()
    {
        var path = Make("Talk.mp4");
        var probe = new MediaProbeDetail(
            [new ProbedStream("video", false, 600, 600, 1280, 720), FakeMediaProbe.Stream("audio", 600)], 600, [FakeMediaProbe.TaggedUrl]);

        var check = await Verify(Expect(path) with { ExpectedWidth = 1920, ExpectedHeight = 1080 }, probe);

        check.Verdict.Should().Be(CompletionVerdict.Incomplete);
        check.Reason.Should().Contain("1280x720");
    }

    [Fact]
    public async Task TheChosenPictureSize_IsAccepted_AlsoStoredOnItsSide()
    {
        var path = Make("Talk.mp4");
        var upright = new MediaProbeDetail(
            [new ProbedStream("video", false, 600, 600, 1080, 1920), FakeMediaProbe.Stream("audio", 600)], 600, [FakeMediaProbe.TaggedUrl]);

        (await Verify(Expect(path) with { ExpectedWidth = 1920, ExpectedHeight = 1080 }, upright)).Verdict
            .Should().Be(CompletionVerdict.Complete);
    }

    [Fact]
    public async Task AnUnknownPictureSize_WhenTheChosenOneIsKnown_IsInconclusive()
    {
        var path = Make("Talk.mp4");

        (await Verify(Expect(path) with { ExpectedHeight = 1080 }, FakeMediaProbe.Tagged(600, 600))).Verdict
            .Should().Be(CompletionVerdict.Inconclusive);
    }

    [Theory]
    [InlineData(1, 0.95, CompletionVerdict.Complete)]
    [InlineData(1, 0.1, CompletionVerdict.Incomplete)]
    [InlineData(3, 2.75, CompletionVerdict.Complete)]
    [InlineData(3, 2.6, CompletionVerdict.Incomplete)]
    [InlineData(600, 594.5, CompletionVerdict.Complete)]
    [InlineData(600, 593.5, CompletionVerdict.Incomplete)]
    [InlineData(7200, 7191, CompletionVerdict.Complete)]
    [InlineData(7200, 7189, CompletionVerdict.Incomplete)]
    public async Task TheToleranceIsBounded_ShortVideosAndLongVideos(double expected, double actual, CompletionVerdict verdict)
    {
        var path = Make("Talk.mp4");

        (await Verify(Expect(path, expected), FakeMediaProbe.Tagged(actual, actual))).Verdict.Should().Be(verdict);
    }

    [Fact]
    public void Tolerance_IsOnePercent_AtLeastOneSecondButNeverATenthOfAShortVideo_AndAtMostTen()
    {
        CompletedDownloadVerifier.ToleranceSeconds(1).Should().BeApproximately(0.1, 0.0001);
        CompletedDownloadVerifier.ToleranceSeconds(3).Should().BeApproximately(0.3, 0.0001);
        CompletedDownloadVerifier.ToleranceSeconds(10).Should().BeApproximately(1, 0.0001);
        CompletedDownloadVerifier.ToleranceSeconds(500).Should().BeApproximately(5, 0.0001);
        CompletedDownloadVerifier.ToleranceSeconds(36000).Should().Be(10);
    }

    [Fact]
    public async Task AClip_IsNeverAccepted()
    {
        var path = Make("Talk.mp4");

        (await Verify(Expect(path) with { IsClip = true }, FakeMediaProbe.Tagged(600, 600))).Verdict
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

        var check = await Verify(Expect(path), FakeMediaProbe.Tagged(600, 600));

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
        Make("Talk.info.json", $"{{\"id\": \"{Id}\"}}");

        (await Verify(Expect(path), FakeMediaProbe.Tagged(600, 600))).Verdict.Should().Be(CompletionVerdict.Complete);
    }

    [Fact]
    public async Task AnUnfinishedFileThisRunNamed_ElsewhereStillBlocks()
    {
        var path = Make("Talk.mp4");
        var elsewhere = Path.Combine(_folder, "sub");
        Directory.CreateDirectory(elsewhere);
        var part = Path.Combine(elsewhere, "Other.f140.m4a.part");
        File.WriteAllText(part, "x");

        (await Verify(Expect(path) with { UnfinishedFiles = [part] }, FakeMediaProbe.Tagged(600, 600))).Verdict
            .Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task AMergeInProgress_IsIncomplete()
    {
        var path = Make("Talk.temp.mp4");

        (await Verify(Expect(path), FakeMediaProbe.Tagged(600, 600))).Verdict.Should().Be(CompletionVerdict.Incomplete);
    }

    [Fact]
    public async Task APartiallyMergedFile_IsIncomplete()
    {
        var path = Make("Talk.mkv");

        (await Verify(Expect(path), FakeMediaProbe.Tagged(212, 212))).Verdict.Should().Be(CompletionVerdict.Incomplete);
    }

    [Fact]
    public async Task NoFfprobe_IsInconclusive()
    {
        var path = Make("Talk.mp4");

        (await Verify(Expect(path), null)).Verdict.Should().Be(CompletionVerdict.Inconclusive);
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

        var check = await verifier.VerifyAsync(Expect(path), CancellationToken.None);

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        check.Reason.Should().Contain("in time");
    }

    [Fact]
    public async Task AProbeThatIgnoresCancellation_StillEndsTheCheckInTime()
    {
        var path = Make("Talk.mp4");
        var never = new TaskCompletionSource<MediaProbeDetail?>();
        var verifier = new CompletedDownloadVerifier(new FakeMediaProbe((_, _) => never.Task), probeTimeout: TimeSpan.FromMilliseconds(100));
        var watch = Stopwatch.StartNew();

        var check = await verifier.VerifyAsync(Expect(path), CancellationToken.None);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        check.Reason.Should().Contain("in time");
    }

    [Fact]
    public async Task AProbeThatBlocksItsCaller_DoesNotBlockTheCheck()
    {
        // Resolving and starting ffprobe are blocking calls: they run off the caller's thread, under the time limit
        var path = Make("Talk.mp4");
        using var checkReturned = new ManualResetEventSlim();
        var verifier = new CompletedDownloadVerifier(new FakeMediaProbe((_, _) =>
        {
            checkReturned.Wait(TimeSpan.FromSeconds(30)).Should().BeTrue("the check must not wait for the probe");
            return Task.FromResult<MediaProbeDetail?>(null);
        }), probeTimeout: TimeSpan.FromMilliseconds(100));

        var check = await Task.Run(() => verifier.VerifyAsync(Expect(path), CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(25));

        checkReturned.Set();
        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task ADisconnectedDrive_IsInconclusive_AndIsNotAskedAgainByTheSameFileAccess()
    {
        var files = new HangingFileSystem();
        var probe = FakeMediaProbe.Answering(FakeMediaProbe.Tagged(600, 600));
        var verifier = new CompletedDownloadVerifier(probe);
        var first = Path.Combine(_folder, "One.mp4");
        var second = Path.Combine(_folder, "Two.mp4");
        var watch = Stopwatch.StartNew();

        var check = await verifier.VerifyAsync(Expect(first), CancellationToken.None, files);
        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        check.DriveUnresponsive.Should().BeTrue();
        var callsAfterFirst = files.Calls;
        (await verifier.VerifyAsync(Expect(second), CancellationToken.None, files)).Verdict.Should().Be(CompletionVerdict.Inconclusive);

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "each operation gives up after its time limit");
        files.Calls.Should().Be(callsAfterFirst + 1, "a dead drive is skipped for the rest of the work");
        probe.Calls.Should().Be(0);
    }

    [Fact]
    public async Task AFolderThatCannotBeRead_IsInconclusive()
    {
        var path = Make("Talk.mp4");

        var check = await new CompletedDownloadVerifier(FakeMediaProbe.Answering(FakeMediaProbe.Tagged(600, 600)))
            .VerifyAsync(Expect(path), CancellationToken.None, new UnlistableFolderFileSystem(_folder));

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        check.Reason.Should().Contain("folder");
    }

    [Fact]
    public async Task RepeatedChecks_ReadTheFolderAgain_SoANewPartFileIsSeen()
    {
        // The verifier lives as long as the app: it must not keep a folder listing from an earlier download
        var path = Make("Talk.mp4");
        var verifier = new CompletedDownloadVerifier(FakeMediaProbe.Answering(FakeMediaProbe.Tagged(600, 600)));
        (await verifier.VerifyAsync(Expect(path), CancellationToken.None)).Verdict.Should().Be(CompletionVerdict.Complete);

        Make("Talk.f140.m4a.part", "piece");

        (await verifier.VerifyAsync(Expect(path), CancellationToken.None)).Verdict.Should().Be(CompletionVerdict.Inconclusive);
    }

    [Fact]
    public async Task AFileThatChangesWhileItIsChecked_IsNotAccepted()
    {
        var path = Make("Talk.mp4");
        var probe = new FakeMediaProbe((file, _) =>
        {
            File.AppendAllText(file, " and more");
            return Task.FromResult<MediaProbeDetail?>(FakeMediaProbe.Tagged(600, 600));
        });

        var check = await new CompletedDownloadVerifier(probe).VerifyAsync(Expect(path), CancellationToken.None);

        check.Verdict.Should().Be(CompletionVerdict.Inconclusive);
        check.Reason.Should().Contain("changed");
    }

    [Fact]
    public async Task ACancelledCheck_Throws()
    {
        var path = Make("Talk.mp4");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => new CompletedDownloadVerifier(FakeMediaProbe.Answering(FakeMediaProbe.Tagged(600, 600)))
            .VerifyAsync(Expect(path), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void FfprobeOutput_GivesEachStreamItsOwnLengthAndSize_AndOnlyIdentityTags()
    {
        const string json = """
        {
          "streams": [
            { "index": 0, "codec_type": "video", "width": 1920, "height": 1080, "duration": "600.040000", "disposition": { "attached_pic": 0 } },
            { "index": 1, "codec_type": "audio", "tags": { "DURATION": "00:09:59.981000000" } },
            { "index": 2, "codec_type": "video", "disposition": { "attached_pic": 1 } }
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
        probe.Streams[0].Width.Should().Be(1920);
        probe.Streams[0].Height.Should().Be(1080);
        probe.Streams[1].DurationSeconds.Should().BeApproximately(599.981, 0.001);
        probe.Streams[1].Index.Should().Be(1);
        probe.Streams[2].IsCoverArt.Should().BeTrue();
        probe.Streams.Should().OnlyContain(s => s.EndSeconds == null, "the header alone says nothing about the end");
        probe.TagValues.Should().Equal("https://www.youtube.com/watch?v=wZDwbsrpICA");
        CompletedDownloadVerifier.IdsInTags(probe.TagValues).Should().BeEquivalentTo(new[] { Id });
    }

    [Fact]
    public void FfprobePackets_GiveEachStreamWhereItReallyEnds_CountedFromTheFilesStart()
    {
        var header = new MediaProbeDetail(
            [new ProbedStream("video", false, 600, Index: 0), new ProbedStream("audio", false, 600, Index: 1),
             new ProbedStream("audio", false, 600, Index: 2)], 600, []);
        const string json = """
        {
          "packets": [
            { "stream_index": 0, "pts_time": "311.400000", "duration_time": "0.040000" },
            { "stream_index": 1, "pts_time": "311.380000", "duration_time": "0.020000" },
            { "stream_index": 0, "pts_time": "311.440000", "duration_time": "0.040000" },
            { "stream_index": 1, "pts_time": "N/A" }
          ],
          "format": { "start_time": "1.400000" }
        }
        """;

        var probe = FfprobeMediaDetailProbe.WithStreamEnds(header, json);

        probe.Streams[0].EndSeconds.Should().BeApproximately(310.08, 0.001);
        probe.Streams[1].EndSeconds.Should().BeApproximately(310.0, 0.001);
        probe.Streams[2].EndSeconds.Should().BeNull("no packet of it was read");
        FfprobeMediaDetailProbe.WithStreamEnds(header, "{ broken").Streams.Should().OnlyContain(s => s.EndSeconds == null);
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
    public void AnUnstatedCodec_IsUnknown_NotAbsent()
    {
        // yt-dlp states the picture codec but not the sound codec: the sound is still required, so a silent file fails
        var unstated = new VideoData
        {
            FormatID = "22",
            Formats = [new FormatData { FormatId = "22", VideoCodec = "avc1", AudioCodec = null }]
        };
        CompletedDownloadVerifier.ExpectedStreams(unstated, "bv*+ba/b", false).Should().Be((true, true));
        CompletedDownloadVerifier.ExpectedStreams(unstated, null, false).Should().Be((true, true));

        // Only a single format that clearly has no sound leaves it out
        CompletedDownloadVerifier.ExpectedStreams(unstated, "bestvideo", false).Should().Be((true, false));
        CompletedDownloadVerifier.ExpectedStreams(unstated, "best[acodec=none]", false).Should().Be((true, false));

        // A combined selection needs both streams when a codec is not stated, whatever the selector says
        var combined = new VideoData
        {
            FormatID = "137+140",
            Formats =
            [
                new FormatData { FormatId = "137", VideoCodec = "avc1", AudioCodec = "none" },
                new FormatData { FormatId = "140", VideoCodec = "none", AudioCodec = "" }
            ]
        };
        CompletedDownloadVerifier.ExpectedStreams(combined, "bestvideo", false).Should().Be((true, true));

        // Explicit "none" on every chosen format is the only evidence that a stream is not there
        var silent = new VideoData
        {
            FormatID = "137",
            Formats = [new FormatData { FormatId = "137", VideoCodec = "avc1", AudioCodec = "none" }]
        };
        CompletedDownloadVerifier.ExpectedStreams(silent, "bv*+ba/b", false).Should().Be((true, false));
    }

    [Fact]
    public async Task ASilentFile_FailsWhenTheSoundCodecIsNotStated()
    {
        var path = Make("Talk.mp4");
        var (video, audio) = CompletedDownloadVerifier.ExpectedStreams(new VideoData
        {
            FormatID = "22",
            Formats = [new FormatData { FormatId = "22", VideoCodec = "avc1" }]
        }, "bv*+ba/b", false);
        var silent = new MediaProbeDetail([FakeMediaProbe.Stream("video", 600)], 600, [FakeMediaProbe.TaggedUrl]);

        var check = await Verify(Expect(path) with { ExpectsVideo = video, ExpectsAudio = audio }, silent);

        check.Verdict.Should().Be(CompletionVerdict.Incomplete);
    }

    [Fact]
    public async Task ProbeOutput_PastItsLimit_StopsTheProbeWhileReading()
    {
        var stopped = 0;
        using var reader = new StringReader(new string('x', 1000));

        var text = await FfprobeMediaDetailProbe.ReadCappedAsync(reader, 100, () => stopped++, CancellationToken.None);

        text.Should().BeNull();
        stopped.Should().Be(1);
        using var small = new StringReader("{}");
        (await FfprobeMediaDetailProbe.ReadCappedAsync(small, 100, () => stopped++, CancellationToken.None)).Should().Be("{}");
        stopped.Should().Be(1);
    }

    [Fact]
    public void ExpectedPicture_IsTheChosenVideoFormatsSize()
    {
        var data = new VideoData
        {
            FormatID = "137+140",
            Formats =
            [
                new FormatData { FormatId = "137", VideoCodec = "avc1", AudioCodec = "none", Width = 1920, Height = 1080 },
                new FormatData { FormatId = "140", VideoCodec = "none", AudioCodec = "mp4a" }
            ]
        };

        CompletedDownloadVerifier.ExpectedPicture(data, false).Should().Be(((int?)1920, (int?)1080));
        CompletedDownloadVerifier.ExpectedPicture(data, extractAudio: true).Should().Be(((int?)null, (int?)null));
        CompletedDownloadVerifier.ExpectedPicture(null, false).Should().Be(((int?)null, (int?)null));
    }

    [Fact]
    public void InfoJsonId_IsRead_AndBrokenJsonIsNoEvidence()
    {
        CompletedDownloadVerifier.ReadInfoJsonId($"{{\"id\":\"{Id}\"}}").Should().Be(Id);
        CompletedDownloadVerifier.ReadInfoJsonId("{ broken").Should().BeNull();
        CompletedDownloadVerifier.ReadInfoJsonId(null).Should().BeNull();
    }
}
