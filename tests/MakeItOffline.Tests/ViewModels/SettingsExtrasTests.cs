using System;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// The settings added for Tartube's download setup: internet shortcuts (DL50), the JavaScript runtime (DL57), other
/// logins kept in the secret store (DL51), the confirmations that can be turned off (ST11), and what Reset puts back.
/// </summary>
public sealed class SettingsExtrasTests
{
    private readonly AppSettings _settings = new();

    private SettingsViewModel Screen(Func<string, string>? protect = null) =>
        new(() => _settings, _ => Task.CompletedTask) { ProtectSecret = protect ?? (value => "protected:" + value) };

    [Fact]
    public void InternetShortcutIndex_ShouldFollowTheEnum()
    {
        var screen = Screen();

        screen.InternetShortcutChoices.Should().HaveCount(Enum.GetValues<InternetShortcut>().Length);
        screen.InternetShortcutIndex = (int)InternetShortcut.Webloc;

        _settings.Download.InternetShortcut.Should().Be(InternetShortcut.Webloc);
        screen.InternetShortcutIndex = 99;
        _settings.Download.InternetShortcut.Should().Be(InternetShortcut.Webloc);
    }

    [Fact]
    public void AudioTracksIndex_ShouldFollowTheEnum_AndShowTheLanguagesOnlyWhenChosen()
    {
        var screen = Screen();

        screen.AudioTrackChoices.Should().HaveCount(Enum.GetValues<AudioTrackChoice>().Length);
        screen.ChoosesAudioLanguages.Should().BeFalse();
        screen.AudioTracksIndex = (int)AudioTrackChoice.Languages;

        _settings.Download.AudioTracks.Should().Be(AudioTrackChoice.Languages);
        screen.ChoosesAudioLanguages.Should().BeTrue();
        screen.AudioTracksIndex = 99;
        _settings.Download.AudioTracks.Should().Be(AudioTrackChoice.Languages);
        screen.AudioTracksIndex = (int)AudioTrackChoice.All;
        screen.ChoosesAudioLanguages.Should().BeFalse();
    }

    [Fact]
    public void CookieKeyringIndex_ShouldSaveTheKeyring_AndAutomaticAsNone()
    {
        var screen = Screen();

        screen.CookieKeyringChoices.Should().HaveCount(DownloadSettings.Keyrings.Count + 1);
        screen.CookieKeyringIndex.Should().Be(0);
        screen.CookieKeyringIndex = 5;

        _settings.Download.CookiesKeyring.Should().Be("kwallet6");
        screen.CookieKeyringIndex = 0;
        _settings.Download.CookiesKeyring.Should().BeNull();
        screen.CookieKeyringIndex = 42;
        _settings.Download.CookiesKeyring.Should().BeNull();

        // A keyring written by hand in another case is still shown
        _settings.Download.CookiesKeyring = "GnomeKeyring";
        screen.CookieKeyringIndex.Should().Be(2);
    }

    [Fact]
    public void StoreComments_ShouldShowTheSwitchOfChecksAtOnce()
    {
        var screen = Screen();
        var changed = new System.Collections.Generic.List<string?>();
        screen.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        screen.StoreComments.Should().BeFalse();
        screen.StoreComments = true;

        _settings.Download.StoreComments.Should().BeTrue();
        changed.Should().Contain(nameof(screen.StoreComments));
    }

    [Fact]
    public void JavaScriptRuntimeIndex_ShouldShowThePathOnlyForAChosenRuntime()
    {
        var screen = Screen();

        screen.JavaScriptRuntimeChoices.Should().HaveCount(Enum.GetValues<JavaScriptRuntime>().Length);
        screen.HasChosenJavaScriptRuntime.Should().BeFalse();
        screen.JavaScriptRuntimeIndex = (int)JavaScriptRuntime.Bun;

        _settings.JavaScriptRuntime.Should().Be(JavaScriptRuntime.Bun);
        screen.HasChosenJavaScriptRuntime.Should().BeTrue();
    }

    [Fact]
    public void Secrets_ShouldBeKeptProtected_AndClearingTheBoxShouldRemoveThem()
    {
        var screen = Screen();

        screen.VideoPassword = "hunter2";
        screen.TwoFactorCode = "123456";
        screen.AdobePassPassword = "tv";

        _settings.OtherLogins.ProtectedVideoPassword.Should().Be("protected:hunter2");
        _settings.OtherLogins.ProtectedTwoFactorCode.Should().Be("protected:123456");
        _settings.OtherLogins.ProtectedAdobePassPassword.Should().Be("protected:tv");
        screen.HasVideoPassword.Should().BeTrue();
        screen.VideoPasswordWatermark.Should().Be(screen.AdobePassPasswordWatermark, "both say the secret is saved");

        screen.VideoPassword = string.Empty;

        _settings.OtherLogins.ProtectedVideoPassword.Should().BeNull();
        screen.HasVideoPassword.Should().BeFalse();
        screen.SecretProblem.Should().BeNull();
    }

    [Fact]
    public void Secrets_WithoutASecretStore_ShouldNotBeSavedInPlainText()
    {
        var screen = Screen(_ => throw new InvalidOperationException("no store"));

        screen.VideoPassword = "hunter2";

        _settings.OtherLogins.ProtectedVideoPassword.Should().BeNull();
        screen.SecretProblem.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void CsvSeparatorIndex_ShouldFollowTheEnum_AndBeResetWithItsPage()
    {
        var screen = Screen();

        screen.CsvSeparatorChoices.Should().HaveCount(Enum.GetValues<CsvSeparator>().Length);
        _settings.CsvSeparator.Should().Be(CsvSeparator.Comma);
        screen.CsvSeparatorIndex = 1;
        _settings.CsvSeparator.Should().Be(CsvSeparator.VerticalBar);
        screen.CsvSeparatorIndex = 99;
        _settings.CsvSeparator.Should().Be(CsvSeparator.VerticalBar);

        SettingsDefaults.Reset(_settings, SettingsSection.Library);
        _settings.CsvSeparator.Should().Be(CsvSeparator.Comma);
    }

    [Fact]
    public void FileMatchIndex_ShouldFollowTheEnum_AndUseTheNumberOnlyForAPart()
    {
        var screen = Screen();

        screen.FileMatchChoices.Should().HaveCount(Enum.GetValues<FileMatchMethod>().Length);
        _settings.FileMatchUsesCharacters.Should().BeFalse();
        screen.FileMatchIndex = (int)FileMatchMethod.FirstCharacters;

        _settings.FileMatchMethod.Should().Be(FileMatchMethod.FirstCharacters);
        _settings.FileMatchUsesCharacters.Should().BeTrue();
        screen.FileMatchIndex = 99;
        _settings.FileMatchMethod.Should().Be(FileMatchMethod.FirstCharacters);
    }

    [Fact]
    public void Confirmations_ShouldBeOnByDefault()
    {
        _settings.ConfirmBeforeDeleteTagOrCollection.Should().BeTrue();
        _settings.ConfirmBeforeDeleteRuleOrSchedule.Should().BeTrue();
        _settings.ConfirmBeforeMoveVideos.Should().BeTrue();
    }

    [Fact]
    public void Reset_ShouldPutTheNewSettingsBack_ButKeepTheDropZones()
    {
        _settings.ConfirmBeforeDeleteTagOrCollection = false;
        _settings.ConfirmBeforeDeleteRuleOrSchedule = false;
        _settings.ConfirmBeforeMoveVideos = false;
        _settings.Download.NoOverwrites = true;
        _settings.Download.UseServerFileTime = false;
        _settings.Download.InternetShortcut = InternetShortcut.Url;
        _settings.Download.DropZones.Add(new DropZone { Name = "Music" });
        _settings.OtherLogins.UseNetrc = true;
        _settings.JavaScriptRuntime = JavaScriptRuntime.Node;
        _settings.JavaScriptRuntimePath = "/usr/bin/node";

        SettingsDefaults.Reset(_settings, SettingsSection.General);
        SettingsDefaults.Reset(_settings, SettingsSection.Downloads);
        SettingsDefaults.Reset(_settings, SettingsSection.Network);
        SettingsDefaults.Reset(_settings, SettingsSection.Tools);

        _settings.ConfirmBeforeDeleteTagOrCollection.Should().BeTrue();
        _settings.ConfirmBeforeDeleteRuleOrSchedule.Should().BeTrue();
        _settings.ConfirmBeforeMoveVideos.Should().BeTrue();
        _settings.Download.NoOverwrites.Should().BeFalse();
        _settings.Download.UseServerFileTime.Should().BeTrue();
        _settings.Download.InternetShortcut.Should().Be(InternetShortcut.None);
        _settings.Download.DropZones.Should().ContainSingle("drop zones are made, not settings to reset");
        _settings.OtherLogins.UseNetrc.Should().BeFalse();
        _settings.JavaScriptRuntime.Should().Be(JavaScriptRuntime.Automatic);
        _settings.JavaScriptRuntimePath.Should().BeNullOrEmpty();
    }

    [Fact]
    public void MapLegacyPaths_ShouldMapTheNewPathSettings()
    {
        _settings.JavaScriptRuntimePath = "OLD/tools/node";
        _settings.OtherLogins.NetrcLocation = "OLD/netrc";
        _settings.OtherLogins.YtDlpConfigFilePath = "OLD/yt-dlp.conf";
        _settings.Download.DropZones.Add(new DropZone { Folder = "OLD/zone" });

        _settings.MapLegacyPaths(path => path?.Replace("OLD", "NEW", StringComparison.Ordinal)).Should().BeTrue();

        _settings.JavaScriptRuntimePath.Should().Be("NEW/tools/node");
        _settings.OtherLogins.NetrcLocation.Should().Be("NEW/netrc");
        _settings.OtherLogins.YtDlpConfigFilePath.Should().Be("NEW/yt-dlp.conf");
        _settings.Download.DropZones[0].Folder.Should().Be("NEW/zone");
    }
}
