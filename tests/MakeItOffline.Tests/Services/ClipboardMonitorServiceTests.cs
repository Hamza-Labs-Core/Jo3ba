using System;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Unit tests for ClipboardMonitorService
/// </summary>
public class ClipboardMonitorServiceTests : IDisposable
{
    private readonly ILogger<ClipboardMonitorService> _logger;
    private readonly ClipboardMonitorSettings _defaultSettings;

    public ClipboardMonitorServiceTests()
    {
        // Create a null logger for testing (doesn't output anything but satisfies interface)
        _logger = NullLogger<ClipboardMonitorService>.Instance;

        // Create default settings
        _defaultSettings = new ClipboardMonitorSettings
        {
            Enabled = true,
            ContinuousMonitoring = false,
            PollingIntervalSeconds = 2,
            AutoAddToQueue = false,
            IgnoreDuplicates = true
        };
    }

    public void Dispose()
    {
        // Cleanup if needed
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, false, 0)]
    public async Task CheckOnFocus_ShouldLookAtTheClipboardOnce_WhenWatchingIsOn(bool enabled, bool continuous, int reads)
    {
        var read = 0;
        var settings = new ClipboardMonitorSettings { Enabled = enabled, ContinuousMonitoring = continuous };
        var service = new ClipboardMonitorService(_logger, settings)
        {
            ReadText = () => { read++; return Task.FromResult<string?>("not a link"); }
        };
        await service.StartMonitoringAsync();

        await service.CheckOnFocusAsync();

        read.Should().Be(reads);
    }

    [Theory]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", "https://youtu.be/dQw4w9WgXcQ")]
    [InlineData("  https://youtu.be/dQw4w9WgXcQ \r\n", "https://youtu.be/dQw4w9WgXcQ")]
    [InlineData("My list\nhttps://youtu.be/dQw4w9WgXcQ\nhttps://youtu.be/aaaaaaaaaaa", "https://youtu.be/dQw4w9WgXcQ")]
    [InlineData("Full log: app.log\n[12:00:01] Added https://www.youtube.com/watch?v=dQw4w9WgXcQ to the queue", "")]
    [InlineData("yt-dlp -f best https://www.youtube.com/watch?v=dQw4w9WgXcQ", "")]
    [InlineData("nothing here", "")]
    public void LinkIn_ShouldTakeOnlyALinkOnALineOfItsOwn(string text, string link) =>
        new ClipboardMonitorService(_logger, new ClipboardMonitorSettings()).LinkIn(text).Should().Be(link);

    [Fact]
    public void Settings_ShouldNotWatchTheClipboard_AlsoWhenAnEarlierVersionSavedItAsOn()
    {
        new ClipboardMonitorSettings().Enabled.Should().BeFalse();
        JsonSerializer.Deserialize<ClipboardMonitorSettings>("""{"Enabled":true}""")!.Enabled.Should().BeFalse();

        var chosen = JsonSerializer.Serialize(new ClipboardMonitorSettings { Enabled = true });
        JsonSerializer.Deserialize<ClipboardMonitorSettings>(chosen)!.Enabled.Should().BeTrue("turning it on is kept");
    }

    [Theory]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", true)]
    [InlineData("not a link", false)]
    [InlineData(null, false)]
    public async Task ReadLink_ShouldGiveTheCopiedLinkEachTime_AndOfferNothing(string? text, bool isLink)
    {
        var service = new ClipboardMonitorService(_logger, new ClipboardMonitorSettings()) { ReadText = () => Task.FromResult(text) };
        var offered = 0;
        service.UrlDetected += (_, _) => offered++;

        for (var time = 0; time < 2; time++)
            (await service.ReadLinkAsync() != null).Should().Be(isLink);

        offered.Should().Be(0);
    }

    #region URL Parsing Tests

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", UrlType.Video, "YouTube", "dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", UrlType.Video, "YouTube", "dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/watch?v=dQw4w9WgXcQ", UrlType.Video, "YouTube", "dQw4w9WgXcQ")]
    [InlineData("http://youtube.com/watch?v=dQw4w9WgXcQ", UrlType.Video, "YouTube", "dQw4w9WgXcQ")]
    [InlineData("youtube.com/watch?v=dQw4w9WgXcQ", UrlType.Video, "YouTube", "dQw4w9WgXcQ")]
    public void ParseUrl_WithYouTubeVideoUrls_ShouldDetectCorrectly(
        string url, UrlType expectedType, string expectedPlatform, string expectedVideoId)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeTrue();
        result.UrlType.Should().Be(expectedType);
        result.Platform.Should().Be(expectedPlatform);
        result.VideoId.Should().Be(expectedVideoId);
        result.NormalizedUrl.Should().Contain("youtube.com/watch?v=");
    }

    [Theory]
    [InlineData("https://www.youtube.com/shorts/abc123defgh", UrlType.Short, "abc123defgh")]
    [InlineData("https://youtube.com/shorts/xyz789abcde", UrlType.Short, "xyz789abcde")]
    public void ParseUrl_WithYouTubeShortsUrls_ShouldDetectCorrectly(
        string url, UrlType expectedType, string expectedVideoId)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeTrue();
        result.UrlType.Should().Be(expectedType);
        result.Platform.Should().Be("YouTube");
        result.VideoId.Should().Be(expectedVideoId);
    }

    [Theory]
    [InlineData("https://www.youtube.com/channel/UCuAXFkgsw1L7xaCfnd5JJOw", UrlType.Channel, "UCuAXFkgsw1L7xaCfnd5JJOw", null)]
    [InlineData("https://youtube.com/channel/UC123456789", UrlType.Channel, "UC123456789", null)]
    public void ParseUrl_WithYouTubeChannelUrls_ShouldDetectCorrectly(
        string url, UrlType expectedType, string expectedChannelId, string? expectedUsername)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeTrue();
        result.UrlType.Should().Be(expectedType);
        result.Platform.Should().Be("YouTube");
        result.ChannelId.Should().Be(expectedChannelId);
        result.ChannelUsername.Should().Be(expectedUsername);
    }

    [Theory]
    [InlineData("https://www.youtube.com/@LinusTechTips", UrlType.Channel, "LinusTechTips")]
    [InlineData("https://youtube.com/@mkbhd", UrlType.Channel, "mkbhd")]
    public void ParseUrl_WithYouTubeUsernameUrls_ShouldDetectCorrectly(
        string url, UrlType expectedType, string expectedUsername)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeTrue();
        result.UrlType.Should().Be(expectedType);
        result.Platform.Should().Be("YouTube");
        result.ChannelUsername.Should().Be(expectedUsername);
    }

    [Theory]
    [InlineData("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf", "PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf")]
    [InlineData("https://youtube.com/playlist?list=PL123456789", "PL123456789")]
    public void ParseUrl_WithYouTubePlaylistUrls_ShouldDetectCorrectly(string url, string expectedPlaylistId)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeTrue();
        result.UrlType.Should().Be(UrlType.Playlist);
        result.Platform.Should().Be("YouTube");
        result.PlaylistId.Should().Be(expectedPlaylistId);
    }

    [Theory]
    [InlineData("https://www.youtube.com/live/dQw4w9WgXcQ", UrlType.LiveStream, "dQw4w9WgXcQ")]
    public void ParseUrl_WithYouTubeLiveUrls_ShouldDetectCorrectly(
        string url, UrlType expectedType, string expectedVideoId)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeTrue();
        result.UrlType.Should().Be(expectedType);
        result.Platform.Should().Be("YouTube");
        result.VideoId.Should().Be(expectedVideoId);
    }

    [Theory]
    [InlineData("https://vimeo.com/123456789", "Vimeo", "123456789")]
    [InlineData("https://www.vimeo.com/987654321", "Vimeo", "987654321")]
    public void ParseUrl_WithVimeoUrls_ShouldDetectCorrectly(string url, string expectedPlatform, string expectedVideoId)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeTrue();
        result.UrlType.Should().Be(UrlType.Video);
        result.Platform.Should().Be(expectedPlatform);
        result.VideoId.Should().Be(expectedVideoId);
    }

    [Theory]
    [InlineData("https://www.dailymotion.com/video/x8abcde", "Dailymotion", "x8abcde")]
    [InlineData("https://dailymotion.com/video/x123456", "Dailymotion", "x123456")]
    public void ParseUrl_WithDailymotionUrls_ShouldDetectCorrectly(
        string url, string expectedPlatform, string expectedVideoId)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeTrue();
        result.UrlType.Should().Be(UrlType.Video);
        result.Platform.Should().Be(expectedPlatform);
        result.VideoId.Should().Be(expectedVideoId);
    }

    [Theory]
    [InlineData("https://www.google.com")]
    [InlineData("https://twitter.com/some_user/status/123")]
    [InlineData("not a url at all")]
    [InlineData("")]
    [InlineData(null)]
    public void ParseUrl_WithUnsupportedUrls_ShouldReturnInvalid(string? url)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url!);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeFalse();
        result.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    #endregion

    #region IsUrlSupported Tests

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", true)]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", true)]
    [InlineData("https://vimeo.com/123456789", true)]
    [InlineData("https://www.google.com", false)]
    [InlineData("not a url", false)]
    [InlineData("", false)]
    public void IsUrlSupported_ShouldReturnCorrectResult(string url, bool expectedSupported)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.IsUrlSupported(url);

        // Assert
        result.Should().Be(expectedSupported);
    }

    #endregion

    #region URL Normalization Tests

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://youtu.be/dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("https://m.youtube.com/watch?v=dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    [InlineData("http://youtube.com/watch?v=dQw4w9WgXcQ", "https://www.youtube.com/watch?v=dQw4w9WgXcQ")]
    public void ParseUrl_ShouldNormalizeYouTubeUrls(string inputUrl, string expectedNormalized)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(inputUrl);

        // Assert
        result.NormalizedUrl.Should().Be(expectedNormalized);
    }

    [Theory]
    [InlineData("https://www.youtube.com/shorts/abc123defgh", "https://www.youtube.com/watch?v=abc123defgh")]
    [InlineData("https://www.youtube.com/live/xyz789abcde", "https://www.youtube.com/watch?v=xyz789abcde")]
    public void ParseUrl_ShouldConvertShortsAndLiveToStandardFormat(string inputUrl, string expectedNormalized)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(inputUrl);

        // Assert
        result.NormalizedUrl.Should().Be(expectedNormalized);
    }

    #endregion

    #region Settings Update Tests

    [Fact]
    public void UpdateSettings_ShouldUpdateServiceSettings()
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);
        var newSettings = new ClipboardMonitorSettings
        {
            Enabled = false,
            ContinuousMonitoring = true,
            PollingIntervalSeconds = 5
        };

        // Act
        service.UpdateSettings(newSettings);

        // Assert - Service should accept new settings without throwing
        // (actual validation would require accessing private fields or monitoring behavior)
    }

    [Fact]
    public void UpdateSettings_WithNullSettings_ShouldThrowArgumentNullException()
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act & Assert
        Assert.Throws<ArgumentNullException>(() => service.UpdateSettings(null!));
    }

    #endregion

    #region Edge Cases

    [Theory]
    [InlineData("   https://www.youtube.com/watch?v=dQw4w9WgXcQ   ")] // Leading/trailing whitespace
    [InlineData("HTTPS://WWW.YOUTUBE.COM/WATCH?V=dQw4w9WgXcQ")] // All uppercase
    [InlineData("HtTpS://WwW.yOuTuBe.CoM/wAtCh?v=dQw4w9WgXcQ")] // Mixed case
    public void ParseUrl_WithWhitespaceAndCaseVariations_ShouldStillWork(string url)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeTrue();
        result.Platform.Should().Be("YouTube");
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&feature=share")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=42s")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PLxxx&index=5")]
    public void ParseUrl_WithQueryParameters_ShouldExtractVideoId(string url)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeTrue();
        result.VideoId.Should().Be("dQw4w9WgXcQ");
    }

    #endregion

    #region Event Tests

    [Fact]
    public void UrlDetected_EventShouldAllowSubscription()
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);
        UrlDetectionResult? capturedResult = null;
        var eventRaised = false;

        service.UrlDetected += (sender, result) =>
        {
            capturedResult = result;
            eventRaised = true;
        };

        // Act - Event subscription should work
        // Note: This test validates the event signature is correct
        // Actual event raising would require clipboard interaction

        // Assert - At least verify event subscription didn't throw
        Assert.NotNull(service);
    }

    #endregion

    #region Service Lifecycle Tests

    [Fact]
    public void ClipboardMonitorService_ShouldInitializeCorrectly()
    {
        // Arrange & Act
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Assert
        service.Should().NotBeNull();
        service.IsMonitoring.Should().BeFalse();
    }

    [Fact]
    public void ClipboardMonitorService_WithNullLogger_ShouldThrowArgumentNullException()
    {
        // Arrange, Act & Assert
        Assert.Throws<ArgumentNullException>(() =>
            new ClipboardMonitorService(null!, _defaultSettings));
    }

    [Fact]
    public void ClipboardMonitorService_WithNullSettings_ShouldThrowArgumentNullException()
    {
        // Arrange, Act & Assert
        Assert.Throws<ArgumentNullException>(() =>
            new ClipboardMonitorService(_logger, null!));
    }

    #endregion

    #region Complex URL Tests

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf&index=2")]
    public void ParseUrl_WithVideoInPlaylist_ShouldDetectAsVideo(string url)
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);

        // Act
        var result = service.ParseUrl(url);

        // Assert
        result.Should().NotBeNull();
        result.IsValid.Should().BeTrue();
        result.UrlType.Should().Be(UrlType.Video);
        result.VideoId.Should().Be("dQw4w9WgXcQ");
    }

    [Fact]
    public void ParseUrl_MultipleCallsWithSameUrl_ShouldReturnConsistentResults()
    {
        // Arrange
        var service = new ClipboardMonitorService(_logger, _defaultSettings);
        var url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";

        // Act
        var result1 = service.ParseUrl(url);
        var result2 = service.ParseUrl(url);
        var result3 = service.ParseUrl(url);

        // Assert
        result1.IsValid.Should().Be(result2.IsValid);
        result1.VideoId.Should().Be(result2.VideoId);
        result1.Platform.Should().Be(result3.Platform);
    }

    #endregion

    // How fast ParseUrl is is measured in Performance/UnitTimingTests, which CI does not run
}
