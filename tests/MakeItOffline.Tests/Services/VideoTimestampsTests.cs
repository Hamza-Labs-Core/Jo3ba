using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// A video's timestamps (LI30): read from the description and the .info.json chapters, the text form the windows edit,
/// and what is stored with the video.
/// </summary>
public sealed class VideoTimestampsTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Theory]
    [InlineData("90", 90)]
    [InlineData("1:30", 90)]
    [InlineData("01:30", 90)]
    [InlineData("1:02:03", 3723)]
    [InlineData("1:30.5", 90.5)]
    [InlineData("1:30,25", 90.25)]
    [InlineData(" 0:00 ", 0)]
    public void TryParseTime_ShouldReadSecondsMinutesAndHours(string text, double seconds)
    {
        VideoTimestamps.TryParseTime(text, out var time).Should().BeTrue();
        time.Should().Be(S(seconds));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1:60")]
    [InlineData("1:2:3:4")]
    [InlineData("-5")]
    [InlineData("1.5:30")]
    [InlineData(":30")]
    public void TryParseTime_ShouldRefuseWhatIsNotATime(string text)
    {
        VideoTimestamps.TryParseTime(text, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, "0:00")]
    [InlineData(90, "1:30")]
    [InlineData(3723, "1:02:03")]
    [InlineData(90.5, "1:30.5")]
    public void FormatTime_ShouldWriteMinutesOrHours(double seconds, string expected)
    {
        VideoTimestamps.FormatTime(S(seconds)).Should().Be(expected);
    }

    [Fact]
    public void FromDescription_ShouldReadTimesFirstOrLast()
    {
        const string description = """
            Thanks for watching! Links below.
            0:00 Intro
            [01:30] - The setup
            2. 05:10 Questions
            Outro - 1:02:03
            Visit https://example.com at 10 am.
            """;

        var stamps = VideoTimestamps.FromDescription(description);

        stamps.Select(s => (s.Start, s.Title)).Should().Equal(
            (S(0), "Intro"), (S(90), "The setup"), (S(310), "Questions"), (S(3723), "Outro"));
        stamps.Should().OnlyContain(s => s.End == null);
    }

    [Fact]
    public void FromDescription_ShouldNeedAtLeastTwoTimes()
    {
        VideoTimestamps.FromDescription("The show starts at 1:30 sharp.\nSee you there").Should().BeEmpty();
        VideoTimestamps.FromDescription("Only one\n1:30 Main part").Should().BeEmpty();
        VideoTimestamps.FromDescription(null).Should().BeEmpty();
    }

    [Fact]
    public void FromDescription_ShouldSortAndKeepATimeOnce()
    {
        var stamps = VideoTimestamps.FromDescription("2:00 Second\n0:00 First\n2:00 Again");

        stamps.Select(s => s.Title).Should().Equal("First", "Second");
    }

    [Fact]
    public void FromInfoJson_ShouldReadTheChapters()
    {
        const string json = """
            {"id":"x","chapters":[
              {"start_time":30.0,"end_time":95.5,"title":"Second"},
              {"start_time":0,"end_time":30,"title":"First"},
              {"start_time":"bad","title":"Ignored"}
            ]}
            """;

        var stamps = VideoTimestamps.FromInfoJson(json);

        stamps.Should().Equal(new VideoTimestamp(S(0), S(30), "First"), new VideoTimestamp(S(30), S(95.5), "Second"));
    }

    [Theory]
    [InlineData("{\"id\":\"x\"}")]
    [InlineData("{\"chapters\":null}")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("")]
    public void FromInfoJson_WithoutChapters_ShouldBeEmpty(string json)
    {
        VideoTimestamps.FromInfoJson(json).Should().BeEmpty();
    }

    [Fact]
    public void ParseText_ShouldReadStartsEndsAndTitles_AndReportBadLines()
    {
        var stamps = VideoTimestamps.ParseText("0:00 Intro\n\n1:30-2:45 Middle part\n 200\nnot a time\n3:00-2:00 Backwards", out var errors);

        stamps.Should().Equal(
            new VideoTimestamp(S(0), null, "Intro"),
            new VideoTimestamp(S(90), S(165), "Middle part"),
            new VideoTimestamp(S(200), null, ""));
        errors.Should().Equal(new TimestampLineError(5, "not a time"), new TimestampLineError(6, "3:00-2:00 Backwards"));
    }

    [Fact]
    public void ToText_ShouldRoundTripThroughParseText()
    {
        var stamps = new[]
        {
            new VideoTimestamp(S(0), null, "Intro"),
            new VideoTimestamp(S(90), S(165.5), "Middle"),
            new VideoTimestamp(S(3723), null, "")
        };

        var text = VideoTimestamps.ToText(stamps);

        text.Should().Be("0:00 Intro\n1:30-2:45.5 Middle\n1:02:03");
        VideoTimestamps.ParseText(text, out var errors).Should().Equal(stamps);
        errors.Should().BeEmpty();
    }

    [Fact]
    public void WithEnds_ShouldRunEachToTheNextAndTheLastToTheEnd()
    {
        var stamps = VideoTimestamps.WithEnds(
            [new VideoTimestamp(S(60), null, "b"), new VideoTimestamp(S(0), null, "a"), new VideoTimestamp(S(100), S(110), "c"),
             new VideoTimestamp(S(500), null, "after the end")],
            S(300));

        stamps.Should().Equal(
            new VideoTimestamp(S(0), S(60), "a"),
            new VideoTimestamp(S(60), S(100), "b"),
            new VideoTimestamp(S(100), S(110), "c"));
    }

    [Fact]
    public void WithEnds_WithoutALength_ShouldLeaveTheLastOpen()
    {
        VideoTimestamps.WithEnds([new VideoTimestamp(S(0), null, "a"), new VideoTimestamp(S(9), null, "b")], null)
            .Select(s => s.End).Should().Equal(S(9), null);
    }

    [Fact]
    public void Serialize_ShouldRoundTrip_AndBadJsonGivesNone()
    {
        var stamps = new[] { new VideoTimestamp(S(0), S(10.25), "Intro"), new VideoTimestamp(S(10.25), null, "Rest") };

        VideoTimestamps.Deserialize(VideoTimestamps.Serialize(stamps)).Should().Equal(stamps);
        VideoTimestamps.Deserialize("{broken").Should().BeEmpty();
        VideoTimestamps.Deserialize(null).Should().BeEmpty();
    }

    [Fact]
    public void ForVideo_ShouldPreferSaved_ThenChapters_ThenDescription()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"stamps-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "video.mp4");
            File.WriteAllBytes(file, [1]);
            var video = new Video
            {
                Url = "https://example.com/v",
                Title = "v",
                FilePath = file,
                Description = "0:00 From the description\n1:00 Second"
            };

            VideoTimestamps.ForVideo(video).Source.Should().Be(TimestampSource.Description);

            File.WriteAllText(Path.Combine(folder, "video.info.json"), "{\"chapters\":[{\"start_time\":0,\"end_time\":5,\"title\":\"Chapter\"}]}");
            var (chapters, source) = VideoTimestamps.ForVideo(video);
            source.Should().Be(TimestampSource.Chapters);
            chapters.Single().Title.Should().Be("Chapter");

            video.Timestamps = VideoTimestamps.Serialize([]);
            var (saved, savedSource) = VideoTimestamps.ForVideo(video);
            savedSource.Should().Be(TimestampSource.Saved);
            saved.Should().BeEmpty("timestamps saved empty stay empty");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
