using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class SettingsSearchTests
{
    [Theory]
    [InlineData("ytdlp")]
    [InlineData("YT-DLP")]
    [InlineData("yt dlp")]
    [InlineData("  program  ")]
    public void Matches_ShouldIgnoreCasePunctuationAndSpaces(string query)
    {
        SettingsSearch.Matches(query, ["yt-dlp program", "The downloader."]).Should().BeTrue();
    }

    [Fact]
    public void Matches_ShouldNeedEveryWord()
    {
        SettingsSearch.Matches("proxy password", ["Password", "Saved on this computer", "proxy password"]).Should().BeTrue();
        SettingsSearch.Matches("proxy cookies", ["Password", "proxy password"]).Should().BeFalse();
    }

    [Fact]
    public void Matches_ShouldIgnoreAccentsAndEmptyTexts()
    {
        SettingsSearch.Matches("resume", ["Résumé", null, ""]).Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-- ")]
    public void Matches_WithoutWords_ShouldMatchEverything(string? query)
    {
        SettingsSearch.Words(query).Should().BeEmpty();
        SettingsSearch.Matches(query, ["anything"]).Should().BeTrue();
    }
}

public class SettingsValidatorTests
{
    private static readonly string FullFolder = OperatingSystem.IsWindows() ? @"C:\Videos" : "/home/you/Videos";

    private static SettingsValidator Validator(bool filesExist = true, bool foldersExist = true) =>
        new(_ => filesExist, _ => foldersExist);

    private static AppSettings Valid() => new() { DownloadFolder = FullFolder };

    [Fact]
    public void Validate_WithDefaults_ShouldFindNothing()
    {
        Validator().Validate(Valid()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Videos")]
    public void DownloadFolder_EmptyOrRelative_ShouldBeAnError(string folder)
    {
        var settings = Valid();
        settings.DownloadFolder = folder;

        Validator().Validate(settings).Should().ContainSingle(p => p.Field == SettingsFields.DownloadFolder && p.IsError);
    }

    [Fact]
    public void DownloadFolder_ThatDoesNotExistYet_ShouldOnlyWarn()
    {
        var problem = Validator(foldersExist: false).Validate(Valid()).Single();

        problem.Field.Should().Be(SettingsFields.DownloadFolder);
        problem.IsError.Should().BeFalse();
        problem.Message.Should().Contain("first download");
    }

    [Fact]
    public void ToolPaths_ShouldBeErrorsWhenEmptyAndWarningsWhenMissing()
    {
        var settings = Valid();
        settings.YtDlpPath = "";
        settings.FFmpegPath = Path.Combine(FullFolder, "ffmpeg.exe");

        var problems = Validator(filesExist: false).Validate(settings);

        problems.Should().Contain(p => p.Field == SettingsFields.YtDlpPath && p.IsError);
        problems.Should().Contain(p => p.Field == SettingsFields.FFmpegPath && !p.IsError);
    }

    [Fact]
    public void ToolName_WithoutPath_ShouldBeAccepted()
    {
        var settings = Valid();
        settings.YtDlpPath = "yt-dlp";

        Validator(filesExist: false).Validate(settings).Should().NotContain(p => p.Field == SettingsFields.YtDlpPath);
    }

    [Theory]
    [InlineData("sponsor.ajay.app", true)]
    [InlineData("ftp://sponsor.ajay.app", true)]
    [InlineData("https://sponsor.ajay.app", false)]
    [InlineData("", false)]
    public void SponsorBlockServer_ShouldBeAWebAddress(string url, bool isError)
    {
        var settings = Valid();
        settings.Download.SponsorBlockApiUrl = url;

        Validator().Validate(settings).Any(p => p.Field == SettingsFields.SponsorBlockApiUrl).Should().Be(isError);
    }

    [Fact]
    public void Gateways_ShouldNameEachWrongLine()
    {
        var settings = Valid();
        settings.VpnGateways = "Good=socks5h://127.0.0.1:1081\nno equals sign\n\nDirect=socks5h://127.0.0.1:1082\nFar=socks5h://10.0.0.1:1080";

        var problem = Validator().Validate(settings).Single(p => p.Field == SettingsFields.VpnGateways);

        problem.IsError.Should().BeTrue();
        problem.Message.Should().Contain("Line 2").And.Contain("Line 4").And.Contain("Line 5").And.NotContain("Line 1:");
    }

    [Theory]
    [InlineData("US, CA, de", false)]
    [InlineData("", false)]
    [InlineData("USA, Canada", true)]
    public void Countries_ShouldBeTwoLetterCodes(string countries, bool isError)
    {
        var settings = Valid();
        settings.VpnCountries = countries;

        Validator().Validate(settings).Any(p => p.Field == SettingsFields.VpnCountries && p.IsError).Should().Be(isError);
    }

    [Fact]
    public void Proxy_TurnedOnWithoutServer_ShouldBeAnError()
    {
        var settings = Valid();
        settings.Proxy = new ProxySettings { IsEnabled = true, ProxyType = ProxyType.Socks5 };

        Validator().Validate(settings).Should().Contain(p => p.Field == SettingsFields.Proxy && p.IsError);

        settings.Proxy.Host = "proxy.example.com";
        settings.Proxy.Port = 1080;
        Validator().Validate(settings).Should().NotContain(p => p.Field == SettingsFields.Proxy);
    }

    [Fact]
    public void TimedLimits_WithSameStartAndEnd_ShouldWarnThatTheyApplyAllDay()
    {
        var settings = Valid();
        settings.Bandwidth.TimedLimitsEnabled = true;

        Validator().Validate(settings).Should().ContainSingle(p => p.Field == SettingsFields.BandwidthSchedule && !p.IsError);
    }

    [Fact]
    public void TimedLimits_WhenOff_AreNotChecked()
    {
        var settings = Valid();
        settings.Bandwidth.TimedLimitKbps = 1;

        Validator().Validate(settings).Should().NotContain(p => p.Field == SettingsFields.BandwidthSchedule);
    }

    [Theory]
    [InlineData(10, null)]
    [InlineData(200000, null)]
    [InlineData(512, 33)]
    public void TimedLimits_OutOfRange_AreErrors(int kbps, int? downloads)
    {
        var settings = Valid();
        settings.Bandwidth.TimedLimitsEnabled = true;
        settings.Bandwidth.ScheduleStart = TimeSpan.FromHours(1);
        settings.Bandwidth.ScheduleEnd = TimeSpan.FromHours(6);
        settings.Bandwidth.TimedLimitKbps = kbps;
        settings.Bandwidth.TimedMaxConcurrentDownloads = downloads;

        Validator().Validate(settings).Should().ContainSingle(p => p.Field == SettingsFields.BandwidthSchedule && p.IsError);
    }

    [Fact]
    public void ResetNetwork_RestoresTheTimedLimits()
    {
        var settings = Valid();
        settings.Bandwidth.TimedLimitsEnabled = true;
        settings.Bandwidth.ScheduleDays = TimedLimitDays.Weekends;
        settings.Bandwidth.TimedLimitSpeed = false;
        settings.Bandwidth.TimedLimitKbps = 900;
        settings.Bandwidth.TimedMaxConcurrentDownloads = 5;

        SettingsDefaults.Reset(settings, SettingsSection.Network);

        settings.Bandwidth.Should().BeEquivalentTo(new BandwidthSettings());
    }

    [Fact]
    public void ResetDownloads_TurnsQuittingWhenDownloadsFinishOff()
    {
        var settings = Valid();
        settings.QuitWhenDownloadsFinish = true;

        SettingsDefaults.Reset(settings, SettingsSection.Downloads);

        settings.QuitWhenDownloadsFinish.Should().BeFalse();
    }
}

public class SettingsAutoSaverTests
{
    private sealed class Store
    {
        public AppSettings Settings { get; } = new() { DownloadFolder = Path.GetTempPath() };
        public List<string> Saved { get; } = [];
        public bool Fail { get; set; }

        public Task SaveAsync(AppSettings settings)
        {
            if (Fail)
            {
                throw new IOException("The disk is full");
            }

            Saved.Add(settings.DownloadFolder);
            return Task.CompletedTask;
        }
    }

    private static SettingsAutoSaver Saver(Store store) =>
        new(() => store.Settings, store.SaveAsync, new SettingsValidator(_ => true, _ => true));

    [Fact]
    public async Task NothingChanged_ShouldNotSave()
    {
        var store = new Store();
        var saver = Saver(store);
        saver.Accept();

        var result = await saver.SaveIfChangedAsync();

        result.Saved.Should().BeFalse();
        result.State.Should().Be(SettingsSaveState.Idle);
        store.Saved.Should().BeEmpty();
    }

    [Fact]
    public async Task AChange_ShouldBeSavedOnceAndNamed()
    {
        var store = new Store();
        var saver = Saver(store);
        saver.Accept();
        store.Settings.MaxConcurrentDownloads = 7;
        store.Settings.Bandwidth.LimitKbps = 2048;

        var result = await saver.SaveIfChangedAsync();
        var again = await saver.SaveIfChangedAsync();

        result.Saved.Should().BeTrue();
        result.State.Should().Be(SettingsSaveState.Saved);
        result.ChangedParts.Should().BeEquivalentTo(nameof(AppSettings.MaxConcurrentDownloads), nameof(AppSettings.Bandwidth));
        again.Saved.Should().BeFalse();
        store.Saved.Should().HaveCount(1);
    }

    [Fact]
    public async Task AnError_ShouldHoldTheSaveUntilFixed()
    {
        var store = new Store();
        var saver = Saver(store);
        saver.Accept();
        store.Settings.DownloadFolder = "relative";

        var held = await saver.SaveIfChangedAsync();
        store.Settings.DownloadFolder = Path.GetTempPath() + "fixed";
        var fixedResult = await saver.SaveIfChangedAsync();

        held.State.Should().Be(SettingsSaveState.Invalid);
        held.Problems.Should().Contain(p => p.Field == SettingsFields.DownloadFolder);
        fixedResult.Saved.Should().BeTrue();
        store.Saved.Should().ContainSingle();
    }

    [Fact]
    public async Task AFailedSave_ShouldBeReportedAndRetriedOnlyWhenAsked()
    {
        var store = new Store { Fail = true };
        var saver = Saver(store);
        saver.Accept();
        store.Settings.MaxConcurrentDownloads = 9;

        var failed = await saver.SaveIfChangedAsync();
        store.Fail = false;
        var notRetried = await saver.SaveIfChangedAsync();
        var retried = await saver.SaveIfChangedAsync(retryFailed: true);

        failed.State.Should().Be(SettingsSaveState.Failed);
        failed.Error.Should().Contain("disk is full");
        notRetried.Saved.Should().BeFalse();
        retried.Saved.Should().BeTrue();
    }

    [Fact]
    public void ChangedParts_ShouldNeverHoldValues()
    {
        var parts = SettingsAutoSaver.ChangedParts("""{"Proxy":{"Password":"a"}}""", """{"Proxy":{"Password":"secret"}}""");

        parts.Should().Equal("Proxy");
    }
}

public class SettingsDefaultsTests
{
    [Fact]
    public void ResetDownloads_ShouldOnlyTouchDownloadSettings()
    {
        var settings = new AppSettings
        {
            MaxConcurrentDownloads = 9,
            PerDomainConcurrentLimit = 7,
            DelayBetweenDownloadsMs = 0,
            PreferredQuality = "720p",
            Theme = "ForestNight"
        };
        settings.Download.WriteThumbnail = false;
        settings.Download.CookiesFromBrowser = "firefox";

        SettingsDefaults.Reset(settings, SettingsSection.Downloads);

        settings.MaxConcurrentDownloads.Should().Be(3);
        settings.PerDomainConcurrentLimit.Should().Be(2);
        settings.DelayBetweenDownloadsMs.Should().Be(1000);
        settings.Download.WriteThumbnail.Should().BeTrue();
        settings.PreferredQuality.Should().Be("720p", "quality is on another page");
        settings.Theme.Should().Be("ForestNight", "the theme is on another page");
        settings.Download.CookiesFromBrowser.Should().Be("firefox", "cookies are on the Network page");
    }

    [Theory]
    [InlineData(SettingsSection.Quality)]
    [InlineData(SettingsSection.Subtitles)]
    [InlineData(SettingsSection.Network)]
    [InlineData(SettingsSection.Advanced)]
    public void ResettingAnotherPage_ShouldKeepTheFileNames(SettingsSection section)
    {
        var settings = new AppSettings();
        settings.Download.FileNames.Template = "%(title)s mine.%(ext)s";

        SettingsDefaults.Reset(settings, section);

        settings.Download.FileNames.Template.Should().Be("%(title)s mine.%(ext)s");
    }

    [Fact]
    public void ResetNetwork_ShouldKeepImportedVpnServers()
    {
        var settings = new AppSettings { VpnCountries = "US", VpnGateways = "A=socks5h://127.0.0.1:1" };
        settings.ManagedVpnRoutes.Add(new ManagedVpnRoute { Name = "imported", Port = 25001 });
        settings.VpnGateways += $"\nimported={settings.ManagedVpnRoutes[0].Endpoint}";
        settings.Download.CookiesKeyring = "kwallet";
        settings.Bandwidth.LimitEnabled = true;
        var bandwidth = settings.Bandwidth;

        SettingsDefaults.Reset(settings, SettingsSection.Network);

        settings.VpnCountries.Should().BeEmpty();
        settings.VpnGateways.Should().Be($"imported={settings.ManagedVpnRoutes[0].Endpoint}", "only typed gateways go; routes are chosen from this list");
        settings.ManagedVpnRoutes.Should().ContainSingle();
        settings.Download.CookiesKeyring.Should().Be(new AppSettings().Download.CookiesKeyring);
        settings.Bandwidth.Should().BeSameAs(bandwidth, "services hold on to it");
        settings.Bandwidth.LimitEnabled.Should().BeFalse();
    }

    [Fact]
    public void ResetAdvanced_ShouldResetTheSponsorBlockServerButNotTheMode()
    {
        var settings = new AppSettings { LogLevel = "Debug" };
        settings.Download.SponsorBlockApiUrl = "https://example.com";
        settings.Download.SponsorBlockMode = SponsorBlockMode.Remove;

        SettingsDefaults.Reset(settings, SettingsSection.Advanced);

        settings.LogLevel.Should().Be("Information");
        settings.Download.SponsorBlockApiUrl.Should().BeNull();
        settings.Download.SponsorBlockMode.Should().Be(SponsorBlockMode.Remove);
    }

    [Fact]
    public void ResetGeneral_ShouldResetTrayAndNotificationsInPlaceButKeepTheTrayNoticeRecord()
    {
        var settings = new AppSettings();
        var window = settings.Window;
        var notifications = settings.Notifications;
        window.ShowTrayIcon = false;
        window.CloseToTray = false;
        window.TrayNoticeShown = true;
        notifications.Enabled = false;
        notifications.DownloadFinished = false;
        notifications.OnlyWhenInBackground = false;

        SettingsDefaults.Reset(settings, SettingsSection.General);

        settings.Window.Should().BeSameAs(window, "the tray service holds on to it");
        settings.Notifications.Should().BeSameAs(notifications);
        window.ShowTrayIcon.Should().Be(new WindowSettings().ShowTrayIcon);
        window.CloseToTray.Should().Be(new WindowSettings().CloseToTray);
        window.TrayNoticeShown.Should().BeTrue("it records what happened");
        notifications.Enabled.Should().BeTrue();
        notifications.DownloadFinished.Should().BeTrue();
        notifications.OnlyWhenInBackground.Should().BeTrue();
    }

    [Fact]
    public void ResetSubtitles_ShouldSaveEveryLanguageAndKeepTheOldSwitchInStep()
    {
        var settings = new AppSettings();
        settings.Subtitle.AutoDownload = false;
        settings.Subtitle.DownloadAllLanguages = false;
        settings.Subtitle.PreferredLanguages = ["ar"];
        settings.Download.WriteSubtitles = false;

        SettingsDefaults.Reset(settings, SettingsSection.Subtitles);

        settings.Subtitle.AutoDownload.Should().Be(new SubtitleSettings().AutoDownload);
        settings.Subtitle.DownloadAllLanguages.Should().BeTrue();
        settings.Download.WriteSubtitles.Should().Be(settings.Subtitle.AutoDownload, "older builds read the same choice");
    }

    [Fact]
    public void ResetAll_ShouldKeepRecordsOfWhatHappened()
    {
        var settings = new AppSettings { HasShownWelcomeScreen = true, MaxConcurrentDownloads = 8 };
        settings.Update.InstalledYtDlpVersion = "2026.01.01";

        SettingsDefaults.ResetAll(settings);

        settings.MaxConcurrentDownloads.Should().Be(3);
        settings.HasShownWelcomeScreen.Should().BeTrue();
        settings.Update.InstalledYtDlpVersion.Should().Be("2026.01.01");
    }
}

public class SettingsServiceWriteTests
{
    [Fact]
    public async Task SettingsService_ShouldReplaceTheFileWhole()
    {
        var path = Path.Combine(Path.GetTempPath(), $"settings-write-{Guid.NewGuid():N}.json");
        try
        {
            var service = new SettingsService(path);
            service.Settings.MaxConcurrentDownloads = 6;

            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => service.SaveSettingsAsync(service.Settings)));

            File.Exists(path + ".tmp").Should().BeFalse();
            new SettingsService(path).Settings.MaxConcurrentDownloads.Should().Be(6);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class StartupSettingsTests
{
    [Fact]
    public void LogLevel_ShouldPreferTheEnvironmentThenSettings()
    {
        var saved = new AppSettings { LogLevel = "Debug" };

        StartupSettings.LogLevel("Warning", saved).Should().Be("Warning");
        StartupSettings.LogLevel(null, saved).Should().Be("Debug");
        StartupSettings.LogLevel("", null).Should().Be("Information");
    }

    [Fact]
    public void Splunk_ShouldComeFromSettingsWhenTurnedOnThere()
    {
        var saved = new AppSettings();
        saved.Splunk.Enabled = true;
        saved.Splunk.Host = "https://splunk.example.com:8088";
        var legacy = new AppSettings();
        legacy.Splunk.Host = "https://old.example.com";

        StartupSettings.Splunk(saved, legacy)!.Host.Should().Be("https://splunk.example.com:8088");
        saved.Splunk.Enabled = false;
        StartupSettings.Splunk(saved, legacy)!.Host.Should().Be("https://old.example.com");
        StartupSettings.Splunk(null, null).Should().BeNull();
    }

    [Fact]
    public void Read_ShouldReturnNullForMissingOrBrokenFiles()
    {
        var path = Path.Combine(Path.GetTempPath(), $"broken-{Guid.NewGuid():N}.json");
        try
        {
            StartupSettings.Read(path).Should().BeNull();
            File.WriteAllText(path, "{ not json");
            StartupSettings.Read(path).Should().BeNull();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SettingsPath_ShouldBeTheFileSettingsServiceWrites()
    {
        StartupSettings.SettingsPath.Should().Be(new SettingsService().GetSettingsPath());
    }
}
