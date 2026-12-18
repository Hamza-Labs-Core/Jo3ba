using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Settings → Downloads → "Audio tracks" (Tartube issue 773): every audio language, or the chosen ones, merged into
/// the video file with yt-dlp's --audio-multistreams.
/// </summary>
public sealed class MultiAudioTests
{
    private static FormatData Audio(string id, string? language, double abr, string? note = null) =>
        new() { FormatId = id, Language = language, AudioBitrate = abr, VideoCodec = "none", AudioCodec = "mp4a.40.2", FormatNote = note };

    private static FormatData Video(string id) =>
        new() { FormatId = id, VideoCodec = "avc1", AudioCodec = "none" };

    /// <summary>A site's HLS stream with four audio languages, as in the Tartube issue, plus YouTube-like extras.</summary>
    private static readonly FormatData[] FourLanguages =
    [
        Video("hls-1080p"),
        Audio("audio-en-64", "en", 64),
        Audio("audio-en-128", "en", 128, "original (default)"),
        Audio("audio-en-drc", "en", 160),
        Audio("audio-de-128", "de", 128),
        Audio("audio-fr-96", "fr-FR", 96),
        Audio("audio-ar-128", "ar", 128),
        Audio("audio-und", "und", 256),
        Audio("audio-odd id", "es", 128)
    ];

    [Fact]
    public void PickTracks_Best_ShouldChangeNothing()
    {
        MultiAudio.PickTracks(FourLanguages, AudioTrackChoice.Best, "en,de").Should().BeEmpty();
    }

    [Fact]
    public void PickTracks_All_ShouldTakeTheBestFormatOfEachLanguage_OriginalFirst()
    {
        var tracks = MultiAudio.PickTracks(FourLanguages, AudioTrackChoice.All, null);

        // The original first, then by language; "und" names no language, an ID with a space cannot be selected,
        // and the louder "drc" variant loses to the plain one
        tracks.Select(t => t.FormatId).Should().Equal("audio-en-128", "audio-ar-128", "audio-de-128", "audio-fr-96");
    }

    [Fact]
    public void PickTracks_All_WithOneLanguage_ShouldChangeNothing()
    {
        MultiAudio.PickTracks([Video("v"), Audio("a1", "en", 64), Audio("a2", "en", 128)], AudioTrackChoice.All, null)
            .Should().BeEmpty();
    }

    [Fact]
    public void PickTracks_Languages_ShouldFollowTheOrderGiven_AndTakeRegionalCodes()
    {
        var tracks = MultiAudio.PickTracks(FourLanguages, AudioTrackChoice.Languages, "fr; de, ja, de");

        tracks.Select(t => t.FormatId).Should().Equal("audio-fr-96", "audio-de-128");
    }

    [Fact]
    public void PickTracks_Smallest_ShouldTakeTheLowestBitrateOfEachLanguage()
    {
        var tracks = MultiAudio.PickTracks(FourLanguages, AudioTrackChoice.Languages, "en", smallest: true);

        tracks.Select(t => t.FormatId).Should().Equal("audio-en-64");
    }

    [Theory]
    [InlineData("en", "en", true)]
    [InlineData("en-US", "en", true)]
    [InlineData("en_GB", "en", true)]
    [InlineData("eng", "en", false)]
    [InlineData(null, "en", false)]
    [InlineData("DE", "de", true)]
    public void IsLanguage_ShouldTakeTheCodeAndItsRegions(string? language, string wanted, bool expected)
    {
        MultiAudio.IsLanguage(language, wanted).Should().Be(expected);
    }

    [Theory]
    [InlineData(null, "bestvideo+a1+a2/bestvideo+bestaudio/best")]
    [InlineData("bestvideo[height<=1080]+bestaudio/best[height<=1080]",
        "bestvideo[height<=1080]+a1+a2/bestvideo[height<=1080]+bestaudio/best[height<=1080]")]
    [InlineData("bv*[format_id!*=dash/x]+ba/b", "bv*[format_id!*=dash/x]+a1+a2/bv*[format_id!*=dash/x]+ba/b")]
    public void WithTracks_ShouldMergeTheTracksWithTheVideo_AndFallBackToTheUsualSelector(string? format, string expected)
    {
        MultiAudio.WithTracks(format, ["a1", "a2"]).Should().Be(expected);
    }

    [Theory]
    [InlineData("best")]
    [InlineData("(bv*+ba/b)[height<=720]")]
    public void WithTracks_ShouldLeaveASingleFileSelectorAlone(string format)
    {
        MultiAudio.WithTracks(format, ["a1"]).Should().BeNull();
        MultiAudio.WithTracks("bestvideo+bestaudio", []).Should().BeNull();
    }

    [Fact]
    public void WantsSmallestAudio_ShouldReadTheFirstChoice()
    {
        MultiAudio.WantsSmallestAudio("worstvideo+worstaudio/worst").Should().BeTrue();
        MultiAudio.WantsSmallestAudio("bestvideo+bestaudio/best").Should().BeFalse();
        MultiAudio.WantsSmallestAudio(null).Should().BeFalse();
    }

    [Fact]
    public void Apply_ShouldSetTheSelectorAndAudioMultistreams()
    {
        var options = new OptionSet { Format = "bestvideo+bestaudio/best" };
        var settings = new DownloadSettings { AudioTracks = AudioTrackChoice.All };

        var tracks = MultiAudio.Apply(options, new VideoData { Formats = FourLanguages }, settings);

        tracks.Should().HaveCount(4);
        options.Format.Should().Be("bestvideo+audio-en-128+audio-ar-128+audio-de-128+audio-fr-96/bestvideo+bestaudio/best");
        options.AudioMultistreams.Should().BeTrue();
        options.ToString().Should().Contain("--audio-multistreams");
    }

    [Fact]
    public void Apply_WithOneTrackOrNoOtherLanguage_ShouldLeaveTheOptionsAlone()
    {
        var options = new OptionSet { Format = "bestvideo+bestaudio/best" };

        MultiAudio.Apply(options, new VideoData { Formats = FourLanguages }, new DownloadSettings()).Should().BeEmpty();
        MultiAudio.Apply(options, new VideoData { Formats = FourLanguages },
            new DownloadSettings { AudioTracks = AudioTrackChoice.Languages, AudioLanguages = "ja" }).Should().BeEmpty();
        MultiAudio.Apply(options, null, new DownloadSettings { AudioTracks = AudioTrackChoice.All }).Should().BeEmpty();

        options.Format.Should().Be("bestvideo+bestaudio/best");
        options.AudioMultistreams.Should().BeFalse();
    }

    [Fact]
    public void ParseLanguages_ShouldSplitOnCommasSemicolonsAndSpaces()
    {
        MultiAudio.ParseLanguages(" EN, de;fr  ja,,en").Should().Equal("en", "de", "fr", "ja");
        MultiAudio.ParseLanguages(null).Should().BeEmpty();
    }
}
