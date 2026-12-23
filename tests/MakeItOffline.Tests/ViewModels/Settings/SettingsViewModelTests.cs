using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Xunit;

namespace MakeItOffline.Tests.ViewModels.Settings;

public class SettingsViewModelTests
{
    private sealed class Harness
    {
        public AppSettings Settings { get; set; } = new() { DownloadFolder = Path.GetTempPath() };
        public List<DetectedBrowser> Browsers { get; } = [];
        public int Detections { get; private set; }
        public int Saves { get; private set; }
        public Action? Tick { get; private set; }
        public bool TimerStopped { get; private set; }

        public SettingsViewModel Create() => new(
            () => Settings,
            _ =>
            {
                Saves++;
                return Task.CompletedTask;
            },
            new SettingsValidator(_ => true, _ => true),
            tick =>
            {
                Tick = tick;
                TimerStopped = false;
                return new Stop(() => TimerStopped = true);
            },
            browsers: new FakeDetector(this));

        private sealed class FakeDetector(Harness harness) : IBrowserDetector
        {
            public IReadOnlyList<DetectedBrowser> Detect()
            {
                harness.Detections++;
                return harness.Browsers.ToList();
            }
        }

        private sealed class Stop(Action stop) : IDisposable
        {
            public void Dispose() => stop();
        }
    }

    [Fact]
    public async Task ExternalDownloader_PresetAndCustomPathAreSaved()
    {
        var harness = new Harness();
        var screen = harness.Create();
        screen.Open();
        screen.UseAriaPresetCommand.Execute(null);
        screen.DownloaderChoice.Should().Be("aria2c");
        screen.DownloaderArgs.Should().Be("aria2c:-x 8 -s 8 -k 1M");
        screen.DownloaderChoice = "Custom";
        screen.DownloaderArgs.Should().BeNull();
        screen.DownloaderPath = Environment.ProcessPath;
        screen.DownloaderStatus.Should().StartWith("Found");
        await screen.CheckForChangesAsync();
        harness.Saves.Should().Be(1);
        harness.Settings.Download.Clone().ExternalDownloader.Should().Be(Environment.ProcessPath);
        screen.DownloaderChoice = SettingsViewModel.BuiltInDownloader;
        harness.Settings.Download.ExternalDownloader.Should().BeNull();
    }

    [Fact]
    public void Categories_ShouldBeInTheOrderOfTheSections()
    {
        var screen = new Harness().Create();

        screen.Categories.Select(c => c.Section).Should().Equal(Enum.GetValues<SettingsSection>());
        screen.SelectedCategory!.Section.Should().Be(SettingsSection.General);
    }

    [Fact]
    public async Task Changes_ShouldBeSavedByTheTimerAndOnClose()
    {
        var harness = new Harness();
        var screen = harness.Create();
        screen.Open();

        harness.Settings.MaxConcurrentDownloads = 5;
        await screen.CheckForChangesAsync();

        harness.Saves.Should().Be(1);
        screen.IsSaved.Should().BeTrue();
        screen.SaveStatusText.Should().Be(SettingsViewModel.SavedText);

        harness.Settings.MaxConcurrentDownloads = 6;
        await screen.CloseAsync();

        harness.Saves.Should().Be(2);
        harness.TimerStopped.Should().BeTrue();
    }

    [Fact]
    public async Task AFieldWithAnError_ShouldShowItsProblemAndHoldTheSave()
    {
        var harness = new Harness();
        var screen = harness.Create();
        screen.Open();

        harness.Settings.DownloadFolder = "not a full path";
        await screen.CheckForChangesAsync();

        harness.Saves.Should().Be(0);
        screen.SaveState.Should().Be(SettingsSaveState.Invalid);
        screen.Problems.DownloadFolder.Should().NotBeNull();
        screen.Problems.ErrorCount.Should().Be(1);
        screen.SaveStatusText.Should().Contain("one field");
    }

    [Fact]
    public async Task AFieldLeftWrong_ShouldStillWaitWhenSettingsOpensAgain()
    {
        var harness = new Harness();
        var screen = harness.Create();
        screen.Open();
        harness.Settings.DownloadFolder = "not a full path";
        await screen.CloseAsync();

        screen.Open();
        await screen.CheckForChangesAsync();

        screen.SaveState.Should().Be(SettingsSaveState.Invalid);
        screen.Problems.DownloadFolder.Should().NotBeNull();
        harness.Saves.Should().Be(0);
    }

    [Fact]
    public void Search_ShouldCountMatchesPerPage()
    {
        var screen = new Harness().Create();

        screen.SearchText = "proxy";
        screen.ReportMatches(new Dictionary<SettingsSection, int> { [SettingsSection.Network] = 5 });

        screen.IsSearching.Should().BeTrue();
        screen.Categories.Single(c => c.Section == SettingsSection.Network).MatchText.Should().Be("5");
        screen.Categories.Single(c => c.Section == SettingsSection.General).HasNoMatches.Should().BeTrue();
        screen.SearchSummary.Should().Be("5 settings match");

        screen.ClearSearchCommand.Execute(null);

        screen.IsSearching.Should().BeFalse();
        screen.Categories.Should().OnlyContain(c => c.MatchCount == -1);
    }

    [Fact]
    public void Search_WithoutMatches_ShouldSaySo()
    {
        var screen = new Harness().Create();

        screen.SearchText = "zzz";
        screen.ReportMatches(new Dictionary<SettingsSection, int>());

        screen.SearchSummary.Should().Contain("No setting matches \"zzz\"");
    }

    [Fact]
    public void ChoosingAPage_ShouldLeaveTheSearch()
    {
        var screen = new Harness().Create();
        screen.SearchText = "folder";

        screen.ShowSection(SettingsSection.Tools);

        screen.SelectedCategory!.Section.Should().Be(SettingsSection.Tools);
        screen.SearchText.Should().BeEmpty();
    }

    [Fact]
    public void DelayInSeconds_ShouldBeSavedInMilliseconds()
    {
        var harness = new Harness();
        var screen = harness.Create();

        screen.DelayBetweenDownloadsSeconds = 2.5m;
        harness.Settings.DelayBetweenDownloadsMs.Should().Be(2500);

        screen.DelayBetweenDownloadsSeconds = 9999m;
        harness.Settings.DelayBetweenDownloadsMs.Should().Be(600_000);
    }

    [Fact]
    public void CookieBrowser_ShouldMapToTheSavedId()
    {
        var harness = new Harness();
        var screen = harness.Create();

        screen.UsesCookies.Should().BeFalse();
        screen.SelectedCookieBrowser = screen.CookieBrowsers.Single(b => b.Id == "firefox");

        harness.Settings.Download.CookiesFromBrowser.Should().Be("firefox");
        screen.UsesCookies.Should().BeTrue();
    }

    private static DetectedBrowser Chrome() => new("chrome", "Google Chrome",
        [new BrowserProfileInfo("Default", "Me"), new BrowserProfileInfo("Profile 1", "Work")]);

    [Fact]
    public void CookieBrowsers_ShouldListTheFoundOnesFirst()
    {
        var harness = new Harness();
        harness.Browsers.Add(new DetectedBrowser("firefox", "Firefox", [new BrowserProfileInfo("/p/abc.default", "default")]));
        harness.Browsers.Add(Chrome());
        var screen = harness.Create();

        var list = screen.CookieBrowsers;

        list.Take(3).Select(b => b.Id).Should().Equal("none", "firefox", "chrome");
        list.Take(3).Skip(1).Should().OnlyContain(b => b.Note == "Found");
        list.Skip(3).Should().OnlyContain(b => b.Note == "Not found").And.Contain(b => b.Id == "edge");
        list.Select(b => b.Id).Should().OnlyHaveUniqueItems();
        screen.CookieBrowserNote.Should().Be("Found on this computer: Firefox, Google Chrome.");
    }

    [Fact]
    public void Browsers_ShouldBeLookedForOnceUntilAskedAgain()
    {
        var harness = new Harness();
        var screen = harness.Create();
        harness.Detections.Should().Be(0, "nothing is looked for until the Network page asks");

        _ = screen.CookieBrowsers;
        _ = screen.SelectedCookieBrowser;
        harness.Detections.Should().Be(1);
        screen.CookieBrowserNote.Should().Be("No supported browser was found on this computer.");

        harness.Browsers.Add(Chrome());
        screen.DetectBrowsersCommand.Execute(null);
        screen.CookieBrowsers[1].Id.Should().Be("chrome");
        harness.Detections.Should().Be(2);
    }

    [Fact]
    public void FoundBrowser_ShouldOfferItsProfiles()
    {
        var harness = new Harness();
        harness.Browsers.Add(Chrome());
        var screen = harness.Create();

        screen.SelectedCookieBrowser = screen.CookieBrowsers.Single(b => b.Id == "chrome");

        screen.HasFoundProfiles.Should().BeTrue();
        screen.TypesBrowserProfile.Should().BeFalse();
        screen.BrowserProfiles.Select(p => p.Label).Should().Equal("Default profile", "Me (Default)", "Work (Profile 1)");
        screen.SelectedBrowserProfile.Id.Should().BeEmpty();

        screen.SelectedBrowserProfile = screen.BrowserProfiles.Single(p => p.Id == "Profile 1");
        harness.Settings.Download.BrowserProfile.Should().Be("Profile 1");
        harness.Settings.Download.ToYtDlpOptions().Should().Equal("--cookies-from-browser", "chrome:Profile 1");

        screen.SelectedBrowserProfile = screen.BrowserProfiles[0];
        harness.Settings.Download.BrowserProfile.Should().BeNull();
    }

    [Fact]
    public void ChangingTheBrowser_ShouldForgetTheProfileOfTheOldOne()
    {
        var harness = new Harness();
        harness.Browsers.Add(Chrome());
        harness.Settings.Download.CookiesFromBrowser = "chrome";
        harness.Settings.Download.BrowserProfile = "Profile 1";
        var screen = harness.Create();

        screen.SelectedCookieBrowser = screen.CookieBrowsers.Single(b => b.Id == "firefox");

        harness.Settings.Download.BrowserProfile.Should().BeNull();
    }

    [Fact]
    public void SavedProfileThatIsNotFound_ShouldStayChosen()
    {
        var harness = new Harness();
        harness.Browsers.Add(Chrome());
        harness.Settings.Download.CookiesFromBrowser = "chrome";
        harness.Settings.Download.BrowserProfile = "Profile 7";
        var screen = harness.Create();

        screen.SelectedBrowserProfile.Should().Be(new BrowserProfileOption("Profile 7", "Profile 7 (not found)"));
    }

    [Fact]
    public void BrowserNotFound_ShouldSaySoAndLetTheProfileBeTyped()
    {
        var harness = new Harness();
        var screen = harness.Create();

        screen.SelectedCookieBrowser = screen.CookieBrowsers.Single(b => b.Id == "brave");

        screen.HasFoundProfiles.Should().BeFalse();
        screen.TypesBrowserProfile.Should().BeTrue();
        screen.CookieBrowserNote.Should().Be("Brave wasn't found on this computer. yt-dlp will still look in its usual folder.");
    }

    [Fact]
    public void FoundChromiumBrowser_OnWindows_ShouldWarnThatItsCookiesAreLocked()
    {
        var harness = new Harness();
        harness.Browsers.Add(Chrome());
        harness.Browsers.Add(new DetectedBrowser("firefox", "Firefox", [new BrowserProfileInfo("/p", "default")]));
        var screen = harness.Create();

        screen.SelectedCookieBrowser = screen.CookieBrowsers.Single(b => b.Id == "chrome");
        if (OperatingSystem.IsWindows())
            screen.CookieBrowserNote.Should().Contain("Google Chrome encrypts its cookies").And.Contain("Firefox");
        else
            screen.HasCookieBrowserNote.Should().BeFalse();

        screen.SelectedCookieBrowser = screen.CookieBrowsers.Single(b => b.Id == "firefox");
        screen.HasCookieBrowserNote.Should().BeFalse();
        screen.BrowserProfiles.Select(p => p.Label).Should().Equal("Default profile", "default");
    }

    [Fact]
    public void TurningTheProxyOn_ShouldPickAKind()
    {
        var harness = new Harness();
        var screen = harness.Create();

        screen.ProxyEnabled = true;

        harness.Settings.Proxy.IsEnabled.Should().BeTrue();
        harness.Settings.Proxy.ProxyType.Should().Be(ProxyType.Http);
        screen.SelectedProxyType!.Type.Should().Be(ProxyType.Http);
    }

    [Fact]
    public void SpeedPresets_ShouldTurnTheLimitOn()
    {
        var harness = new Harness();
        var screen = harness.Create();

        screen.SetBandwidthLimitCommand.Execute(5120);

        harness.Settings.Bandwidth.LimitEnabled.Should().BeTrue();
        harness.Settings.Bandwidth.LimitKbps.Should().Be(5120);
        screen.BandwidthLimitText.Should().Contain("5").And.Contain("MB/s");
    }

    [Fact]
    public void TypingASpeed_ShouldUpdateItsTextWhileOpen()
    {
        var harness = new Harness();
        var screen = harness.Create();
        screen.Open();
        var changed = new List<string?>();
        screen.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        harness.Settings.Bandwidth.LimitKbps = 512;

        changed.Should().Contain(nameof(SettingsViewModel.BandwidthLimitText));
        screen.BandwidthLimitText.Should().Be("= 512 KB/s");
    }

    [Fact]
    public void ResetSection_ShouldResetThePageAndTellTheViews()
    {
        var harness = new Harness();
        var screen = harness.Create();
        harness.Settings.DelayBetweenDownloadsMs = 0;
        SettingsSection? reset = SettingsSection.Advanced;
        screen.WasReset += section => reset = section;

        screen.ResetSectionCommand.Execute(SettingsSection.Downloads);

        harness.Settings.DelayBetweenDownloadsMs.Should().Be(1000);
        screen.DelayBetweenDownloadsSeconds.Should().Be(1m);
        reset.Should().Be(SettingsSection.Downloads);
    }

    [Fact]
    public void ResetAll_ShouldWaitForConfirmation()
    {
        var harness = new Harness();
        var screen = harness.Create();
        harness.Settings.MaxConcurrentDownloads = 9;

        screen.AskToResetAllCommand.Execute(null);
        screen.IsConfirmingResetAll.Should().BeTrue();
        screen.CancelResetAllCommand.Execute(null);
        harness.Settings.MaxConcurrentDownloads.Should().Be(9);

        screen.AskToResetAllCommand.Execute(null);
        screen.ResetAllCommand.Execute(null);

        harness.Settings.MaxConcurrentDownloads.Should().Be(3);
        screen.IsConfirmingResetAll.Should().BeFalse();
    }

    [Fact]
    public void Pages_ShouldFollowAReplacedSettingsObject()
    {
        var harness = new Harness();
        var screen = harness.Create();

        harness.Settings = new AppSettings { DelayBetweenDownloadsMs = 3000 };

        screen.DelayBetweenDownloadsSeconds.Should().Be(3m);
    }
}
