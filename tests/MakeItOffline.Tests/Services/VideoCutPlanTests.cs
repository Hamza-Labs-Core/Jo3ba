using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The pure parts of cutting clips (LI28) and removing slices (LI29): which parts stay, where timestamps move, the
/// FFmpeg arguments and the file names.
/// </summary>
public sealed class VideoCutPlanTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static VideoTimestamp R(double start, double? end) => new(S(start), end is { } e ? S(e) : null, "");

    [Fact]
    public void Normalize_ShouldClampSortAndJoinOverlaps()
    {
        var ranges = VideoCutPlan.Normalize([R(50, 70), R(-5, 10), R(60, 80), R(80, 90), R(95, null), R(30, 30)], S(100));

        ranges.Should().Equal(new TimeRange(S(0), S(10)), new TimeRange(S(50), S(90)), new TimeRange(S(95), S(100)));
    }

    [Fact]
    public void Kept_ShouldBeWhatIsBetweenTheRemovedParts()
    {
        var removed = VideoCutPlan.Normalize([R(0, 10), R(40, 50)], S(100));

        VideoCutPlan.Kept(removed, S(100)).Should().Equal(new TimeRange(S(10), S(40)), new TimeRange(S(50), S(100)));
    }

    [Fact]
    public void Kept_WhenEverythingIsRemoved_ShouldBeEmpty()
    {
        VideoCutPlan.Kept(VideoCutPlan.Normalize([R(0, 60), R(59.95, 100)], S(100)), S(100)).Should().BeEmpty();
        VideoCutPlan.Kept(VideoCutPlan.Normalize([R(0, 99.95)], S(100)), S(100)).Should().BeEmpty("a twentieth of a second is not worth keeping");
    }

    [Fact]
    public void ShiftTimestamps_ShouldDropThoseRemovedAndMoveTheRestEarlier()
    {
        var removed = VideoCutPlan.Normalize([R(10, 20), R(50, 60)], S(100));
        var stamps = new[]
        {
            new VideoTimestamp(S(0), S(10), "Kept start"),
            new VideoTimestamp(S(15), null, "Inside a slice"),
            new VideoTimestamp(S(30), S(55), "Ends in a slice"),
            new VideoTimestamp(S(70), null, "After both")
        };

        VideoCutPlan.ShiftTimestamps(stamps, removed).Should().Equal(
            new VideoTimestamp(S(0), S(10), "Kept start"),
            new VideoTimestamp(S(20), S(40), "Ends in a slice"),
            new VideoTimestamp(S(50), null, "After both"));
    }

    [Fact]
    public void CutArguments_ByCopy_ShouldSeekCopyAndAvoidNegativeTimes()
    {
        var args = VideoCutPlan.CutArguments("in put.mp4", S(90.5), S(120), "out.mp4", reEncode: false);

        args.Should().ContainInOrder("-ss", "90.5", "-i", "in put.mp4", "-t", "29.5");
        args.Should().ContainInOrder("-c", "copy", "-avoid_negative_ts", "make_zero");
        args.Should().ContainInOrder("-map_chapters", "-1");
        args.Should().ContainInOrder("-movflags", "+faststart");
        args.Should().Contain("-nostdin");
        args[^1].Should().Be("out.mp4");
    }

    [Fact]
    public void CutArguments_ReEncoded_ToTheEnd_ShouldNotCopyOrLimitTheLength()
    {
        var args = VideoCutPlan.CutArguments("in.webm", S(10), null, "out.webm", reEncode: true);

        args.Should().NotContain("-t");
        args.Should().NotContain("make_zero");
        args.Should().ContainInOrder("-crf", "20", "-c:s", "copy");
        args.Should().NotContain("-movflags", "WebM has no faststart");
    }

    [Fact]
    public void ConcatList_ShouldQuoteEachPart()
    {
        VideoCutPlan.ConcatList(["C:\\a\\part 1.mp4", "/b/it's.mp4"]).Should().Be(
            "ffconcat version 1.0\nfile 'C:/a/part 1.mp4'\nfile '/b/it'\\''s.mp4'\n");
        VideoCutPlan.ConcatArguments("list.txt", "out.mkv").Should().ContainInOrder("-f", "concat", "-safe", "0", "-i", "list.txt", "-c", "copy", "out.mkv");
    }

    [Fact]
    public void ClipFileName_ShouldNumberAndCleanTheName()
    {
        VideoCutPlan.ClipFileName(3, "Q&A: what/why?", "Video", new TimeRange(S(0), S(5)), ".mp4").Should().Be("03 Q&A_ what_why_.mp4");
        VideoCutPlan.ClipFileName(1, "  ", "My video", new TimeRange(S(90), S(3723)), ".mkv").Should().Be("01 My video (1.30-1.02.03).mkv");
        VideoCutPlan.ClipFileName(1, new string('x', 300), "v", new TimeRange(S(0), S(1)), ".mp4").Length.Should().Be(3 + 120 + 4);
    }

    [Fact]
    public void ClipTitle_ShouldBeTheClipsOrTheVideosWithTimes()
    {
        VideoCutPlan.ClipTitle(" Intro ", "Video", new TimeRange(S(0), S(5))).Should().Be("Intro");
        VideoCutPlan.ClipTitle(null, "Video", new TimeRange(S(5), S(65))).Should().Be("Video (0:05-1:05)");
    }

    [Fact]
    public void ClipsFolder_ShouldBeBesideTheVideo()
    {
        var file = Path.Combine(Path.GetTempPath(), "show", "Episode 1.mp4");

        VideoCutPlan.ClipsFolder(file).Should().Be(Path.Combine(Path.GetTempPath(), "show", "Episode 1 - clips"));
    }

    [Fact]
    public void UniquePath_ShouldCountUpPastTakenNames()
    {
        var taken = new[] { Path.Combine("d", "a.mp4"), Path.Combine("d", "a (2).mp4") };

        VideoCutPlan.UniquePath(Path.Combine("d", "a.mp4"), p => Array.IndexOf(taken, p) >= 0).Should().Be(Path.Combine("d", "a (3).mp4"));
        VideoCutPlan.UniquePath(Path.Combine("d", "b.mp4"), p => Array.IndexOf(taken, p) >= 0).Should().Be(Path.Combine("d", "b.mp4"));
    }

    [Fact]
    public void Seconds_ShouldUseAPointAndAtMostThreeDecimals()
    {
        VideoCutPlan.Seconds(TimeSpan.FromMilliseconds(1234.5678)).Should().Be("1.235");
        VideoCutPlan.Seconds(S(-1)).Should().Be("0");
    }
}
