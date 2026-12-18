using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>DL29: the formats and subtitles of a video, listed before downloading so they can be picked.</summary>
public sealed class FormatListingServiceTests
{
    private const string SampleInfoJson = """
        {
          "id": "dQw4w9WgXcQ",
          "title": "Sample video",
          "formats": [
            { "format_id": "sb2", "ext": "mhtml", "format_note": "storyboard", "vcodec": "none", "acodec": "none", "resolution": "48x27" },
            { "format_id": "140", "ext": "m4a", "format_note": "medium", "vcodec": "none", "acodec": "mp4a.40.2", "resolution": "audio only", "filesize": 3440000 },
            { "format_id": "22", "ext": "mp4", "format_note": "720p", "vcodec": "avc1.64001F", "acodec": "mp4a.40.2", "resolution": "1280x720", "fps": 25 },
            { "format_id": "137", "ext": "mp4", "format_note": "1080p", "vcodec": "avc1.640028", "acodec": "none", "resolution": "1920x1080", "fps": 25, "filesize_approx": 47300000 }
          ],
          "subtitles": {
            "en": [ { "ext": "vtt", "name": "English" }, { "ext": "srt", "name": "English" } ],
            "live_chat": [ { "ext": "json" } ]
          },
          "automatic_captions": {
            "fr": [ { "ext": "vtt", "name": "French" } ],
            "en": [ { "ext": "vtt", "name": "English (auto)" } ]
          }
        }
        """;

    [Fact]
    public void ParseInfoJson_ShouldListFormatsBestFirstWithoutStoryboards()
    {
        var choices = FormatListingService.ParseInfoJson(SampleInfoJson);

        choices.Title.Should().Be("Sample video");
        choices.Formats.Select(f => f.FormatId).Should().Equal("137", "22", "140");
        var video = choices.Formats[0];
        video.Extension.Should().Be("mp4");
        video.Resolution.Should().Be("1920x1080");
        video.HasVideo.Should().BeTrue();
        video.HasAudio.Should().BeFalse();
        video.Details.Should().Contain("1080p").And.Contain("25 fps");
        choices.Formats[2].Resolution.Should().Be("audio only");
    }

    [Fact]
    public void Selector_ShouldAddSoundToAPictureWithoutIt()
    {
        var formats = FormatListingService.ParseInfoJson(SampleInfoJson).Formats;

        formats.Single(f => f.FormatId == "137").Selector.Should().Be("137+bestaudio/137");
        formats.Single(f => f.FormatId == "22").Selector.Should().Be("22");
        formats.Single(f => f.FormatId == "140").Selector.Should().Be("140");
    }

    [Fact]
    public void ParseInfoJson_ShouldListWrittenThenAutoSubtitlesWithoutLiveChat()
    {
        var subtitles = FormatListingService.ParseInfoJson(SampleInfoJson).Subtitles;

        subtitles.Select(s => (s.LanguageCode, s.IsAutomatic)).Should().Equal(("en", false), ("fr", true), ("en", true));
        subtitles[0].Name.Should().Be("English");
        subtitles[0].Formats.Should().Equal("vtt", "srt");
        subtitles[0].Label.Should().Contain("English (en)").And.Contain("vtt, srt");
    }

    [Theory]
    [InlineData("")]
    [InlineData("ERROR: Video unavailable")]
    [InlineData("[1, 2]")]
    [InlineData("{}")]
    public void ParseInfoJson_ShouldGiveNothingForOtherText(string text)
    {
        var choices = FormatListingService.ParseInfoJson(text);

        choices.Formats.Should().BeEmpty();
        choices.Subtitles.Should().BeEmpty();
    }

    [Fact]
    public void SubtitleArguments_ShouldAskForEachLanguageOnceAndForAutoSubtitlesWhenPicked()
    {
        var subtitles = FormatListingService.ParseInfoJson(SampleInfoJson).Subtitles;

        FormatListingService.SubtitleArguments([]).Should().Be(((string?)null, false));
        FormatListingService.SubtitleArguments(subtitles.Where(s => !s.IsAutomatic)).Should().Be(("en", false));
        FormatListingService.SubtitleArguments(subtitles).Should().Be(("en,fr", true));
    }

    [Fact]
    public void ApplyPickedChoices_ShouldOverrideTheFormatAndSubtitles()
    {
        var options = new OptionSet { Format = "bestvideo[height<=720]+bestaudio", SubLangs = "de" };
        var item = new DownloadItem { Url = "https://www.youtube.com/watch?v=x", FormatSelector = "137+bestaudio/137", SubtitleLanguages = "en,fr", AutoSubtitles = true };

        DownloadService.ApplyPickedChoices(options, item);

        options.Format.Should().Be("137+bestaudio/137");
        options.WriteSubs.Should().BeTrue();
        options.SubLangs.Should().Be("en,fr");
        options.WriteAutoSubs.Should().BeTrue();
    }

    [Fact]
    public void ApplyPickedChoices_ShouldLeaveTheOptionsWhenNothingWasPicked()
    {
        var options = new OptionSet { Format = "best", SubLangs = "de" };

        DownloadService.ApplyPickedChoices(options, new DownloadItem { Url = "https://www.youtube.com/watch?v=x" });

        options.Format.Should().Be("best");
        options.SubLangs.Should().Be("de");
        options.WriteAutoSubs.Should().BeFalse();
    }

    [Fact]
    public void DownloadChoices_ShouldBeEmptyWhenNothingIsPicked()
    {
        DownloadChoices.None.IsEmpty.Should().BeTrue();
        new DownloadChoices(IsTemporary: true).IsEmpty.Should().BeFalse();
        new DownloadChoices(FormatSelector: "22").IsEmpty.Should().BeFalse();
        new DownloadChoices(SubtitleLanguages: "en").IsEmpty.Should().BeFalse();
        new DownloadChoices(FileName: "My talk").IsEmpty.Should().BeFalse();
    }
}
