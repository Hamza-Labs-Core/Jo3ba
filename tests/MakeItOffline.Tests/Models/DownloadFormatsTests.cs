using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Tests.Models;

/// <summary>The formats and qualities a profile and Settings offer, and what yt-dlp gets for them.</summary>
public class DownloadFormatsTests
{
    [Theory]
    [InlineData("1080", 1080, null)]
    [InlineData("1080p", 1080, null)]
    [InlineData("4320P", 4320, null)]
    [InlineData("720p60", 720, 60)]
    public void TryParseQuality_ShouldReadHeightAndFrameRate(string quality, int height, int? frames)
    {
        DownloadFormats.TryParseQuality(quality, out var h, out var f).Should().BeTrue();
        h.Should().Be(height);
        f.Should().Be(frames);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("best")]
    [InlineData("worst")]
    [InlineData("p60")]
    [InlineData("1080p60p")]
    [InlineData("bestvideo[height<=720]")]
    [InlineData("0")]
    public void TryParseQuality_ShouldLeaveOtherValues(string? quality) =>
        DownloadFormats.TryParseQuality(quality, out _, out _).Should().BeFalse();

    [Theory]
    [InlineData("144", "bestvideo[height<=144]+bestaudio/best[height<=144]")]
    [InlineData("4320p", "bestvideo[height<=4320]+bestaudio/best[height<=4320]")]
    [InlineData("1080p60", "bestvideo[height<=1080][fps<=?60]+bestaudio/best[height<=1080]")]
    public void SelectorFor_ShouldLimitHeightAndFrameRate(string quality, string selector) =>
        DownloadFormats.SelectorFor(quality).Should().Be(selector);

    [Fact]
    public void Lists_ShouldOfferTartubesFormats_CommonOnesFirst()
    {
        DownloadFormats.VideoQualities.Should().StartWith(["best", "2160", "1440", "1080"]).And
            .Contain(["144", "240", "4320", "720p60", "1080p60", "1440p60", "2160p60", "4320p60"]).And.OnlyHaveUniqueItems();
        DownloadFormats.AudioFormats.Should().StartWith(["mp3", "m4a"]).And
            .BeEquivalentTo(["mp3", "wav", "aac", "m4a", "vorbis", "opus", "flac", "best"]);
        DownloadFormats.Containers.Should().NotContain(["3gp", "ogg"], "yt-dlp makes neither");
    }

    [Theory]
    [InlineData("aac", "m4a")]
    [InlineData("vorbis", "ogg")]
    [InlineData("flac", "flac")]
    [InlineData("wav", "wav")]
    [InlineData("best", "best")]
    public void AudioExtension_ShouldBeWhatYtDlpWrites(string format, string extension) =>
        DownloadFormats.AudioExtension(format).Should().Be(extension);

    [Fact]
    public void EveryAudioFormatsFile_ShouldBeKnownAsMedia()
    {
        foreach (var format in DownloadFormats.AudioFormats.Where(f => f != "best"))
        {
            var extension = "." + DownloadFormats.AudioExtension(format);
            DownloadService.MediaFileExtensions.Should().Contain(extension);
            LibraryTidyService.VideoExtensions.Should().Contain(extension, "its thumbnail and info file belong to a video");
            MisplacedVideoMover.VideoExtensions.Should().Contain(extension);
        }
    }

    [Theory]
    [InlineData("1080", "1080p")]
    [InlineData("1080p60", "1080p60")]
    public void ProfileDescription_ShouldNameTheQuality(string quality, string expected) =>
        new DownloadProfile { Name = "Q", VideoQuality = quality }.GetDescription().Should().StartWith(expected).And.NotContain("60p");
}
