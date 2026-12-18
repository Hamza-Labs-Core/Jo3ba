using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using Xunit;

namespace MakeItOffline.Tests.Models;

/// <summary>
/// The value of yt-dlp's --cookies-from-browser: the browser, the Linux keyring that holds its cookie key (Tartube
/// issue 807 used "vivaldi+kwallet6") and the profile.
/// </summary>
public sealed class CookiesFromBrowserValueTests
{
    [Theory]
    [InlineData("none", null, null, null)]
    [InlineData("chrome", null, null, "chrome")]
    [InlineData("chrome", null, "Profile 1", "chrome:Profile 1")]
    [InlineData("vivaldi", "kwallet6", null, "vivaldi+KWALLET6")]
    [InlineData("brave", " GnomeKeyring ", "Default", "brave+GNOMEKEYRING:Default")]
    [InlineData("chromium", "nosuchring", null, "chromium")]
    [InlineData("firefox", "", null, "firefox")]
    public void CookiesFromBrowserValue_ShouldJoinBrowserKeyringAndProfile(string browser, string? keyring, string? profile, string? expected)
    {
        var settings = new DownloadSettings { CookiesFromBrowser = browser, CookiesKeyring = keyring, BrowserProfile = profile };

        settings.CookiesFromBrowserValue().Should().Be(expected);
        if (expected == null)
            settings.ToYtDlpOptions().Should().BeEmpty();
        else
            settings.ToYtDlpOptions().Should().Equal("--cookies-from-browser", expected);
    }

    [Fact]
    public void Clone_ShouldKeepTheKeyringAndTheAudioTracks()
    {
        var settings = new DownloadSettings
        {
            CookiesKeyring = "kwallet5",
            AudioTracks = AudioTrackChoice.Languages,
            AudioLanguages = "en, de"
        };

        var clone = settings.Clone();

        clone.CookiesKeyring.Should().Be("kwallet5");
        clone.AudioTracks.Should().Be(AudioTrackChoice.Languages);
        clone.AudioLanguages.Should().Be("en, de");
    }
}
