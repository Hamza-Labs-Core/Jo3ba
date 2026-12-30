using System.Text.RegularExpressions;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Cli.Tests;

[Collection(AppCollection.Name)]
public sealed class SettingsTests(AppFixture app) : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.RunAsync("open", "settings", "General");
    }

    public async Task DisposeAsync()
    {
        await app.RunAsync("home");
    }

    /// <summary>Settings save by themselves soon after a change; this saves at once, so the file can be read.</summary>
    private async Task SaveAsync() => await app.RunAsync("vm", "run", "MainWindow.SaveSettings");

    /// <summary>Show one page of Settings, the way a person does: by clicking it in the page list.</summary>
    private async Task PageAsync(string title) => await app.RunAsync("click", $"item:{title}");

    [Fact]
    public async Task RebuildSearchIndex_ShouldReportDone()
    {
        await PageAsync("Library & storage");
        await app.RunAsync("click", "button:Rebuild search index");
        await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text")).Contains("Search index rebuilt:"), "the rebuild is reported");

        // The Library search still finds the seeded videos through the index
        await app.RunAsync("home");
        await app.RunAsync("type", "textbox:Search videos...", "seeded");
        await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text")).Contains("A seeded video"), "the search finds videos");
        await app.RunAsync("clear", "Search videos...");
    }

    [Theory]
    [InlineData("Deep Ocean", "DeepOcean")]
    [InlineData("Jo3ba Gold", "Jo3baGold")]
    [InlineData("Forest Night", "ForestNight")]
    [InlineData("Crimson Dark", "CrimsonDark")]
    [InlineData("Purple Haze", "PurpleHaze")]
    [InlineData("Light Modern", "LightModern")]
    [InlineData("High Contrast", "HighContrast")]
    [InlineData("Classic Dark", "ClassicDark")]
    public async Task Theme_ShouldApplyAndSurviveSave(string name, string id)
    {
        await app.RunAsync("set", "Theme", name);
        app.ReadSettings().Theme.Should().Be(id);

        await SaveAsync();
        app.ReadSettings().Theme.Should().Be(id, "saving must not bring the old theme back");
    }

    [Fact]
    public async Task HighestResolution_ShouldBeSaved()
    {
        await PageAsync("Quality & formats");
        await app.RunAsync("set", "Highest resolution for all downloads", "1080p");
        await SaveAsync();
        app.ReadSettings().Download.HighestResolution.Should().Be("1080p");

        await app.RunAsync("set", "Highest resolution for all downloads", "No limit");
        await SaveAsync();
        app.ReadSettings().Download.HighestResolution.Should().Be("none");
        await app.RunAsync("click", "button:Close");
    }

    [Theory]
    [InlineData("720p", "720p")]
    [InlineData("2160p (4K)", "2160p")]
    [InlineData("Best available", "best")]
    public async Task Quality_ShouldBeUsedForTheNextDownload(string choice, string value)
    {
        await PageAsync("Quality & formats");
        await app.RunAsync("set", "Video Quality", choice);
        await SaveAsync();
        app.ReadSettings().PreferredQuality.Should().Be(value);
        await app.RunAsync("click", "button:Close");

        var id = $"qual{value.TrimEnd('p'),7}".Replace(' ', '0');
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("type", "textbox:URL", $"https://www.youtube.com/watch?v={id}");
        await app.RunAsync("click", "button:Add");
        await app.RunAsync("click", "Start queue");

        var expected = value == "best" ? "bestvideo+bestaudio/best" : $"height<={value.TrimEnd('p')}";
        await AppFixture.EventuallyAsync(
            async () => (await app.ReadYtDlpLogAsync()).Any(l => l.Contains(id) && l.Contains(expected)),
            $"yt-dlp is asked for {expected}");
    }

    [Fact]
    public async Task EveryField_ShouldBeSaved()
    {
        await PageAsync("Downloads");
        await app.RunAsync("set", "Concurrent Downloads", "4");
        await app.RunAsync("set", "Per-site limit", "3");
        await app.RunAsync("set", "Pause between downloads", "0.2");
        await app.RunAsync("uncheck", "Resume unfinished downloads when the app starts");
        await app.RunAsync("uncheck", "Save the thumbnail");
        await app.RunAsync("set", "expander:Advanced: unfinished files", "on");
        await app.RunAsync("uncheck", "Keep unfinished files");

        await PageAsync("Network");
        await app.RunAsync("set", "Browser Cookies", "Firefox");
        await app.RunAsync("type", "textbox:Browser profile", "Work");
        await app.RunAsync("check", "Limit download speed");
        await app.RunAsync("set", "Maximum speed", "2048");

        await PageAsync("Subtitles");
        await app.RunAsync("check", "Save subtitles");
        await app.RunAsync("check", "Include auto-generated");
        await app.RunAsync("uncheck", "Include auto-generated");
        await app.RunAsync("check", "Embed in video file");

        await PageAsync("Subscriptions");
        await app.RunAsync("set", "Subscription Check", "120");

        await PageAsync("Tools & updates");
        await app.RunAsync("type", "FFmpeg Path", "/somewhere/ffmpeg");
        await app.RunAsync("check", "Check for app updates on startup");
        await app.RunAsync("uncheck", "Include beta releases");
        await app.RunAsync("check", "Check for yt-dlp updates on startup");
        await app.RunAsync("check", "Auto-update yt-dlp");
        await SaveAsync();

        var settings = app.ReadSettings();
        settings.MaxConcurrentDownloads.Should().Be(4);
        settings.PerDomainConcurrentLimit.Should().Be(3);
        settings.DelayBetweenDownloadsMs.Should().Be(200);
        settings.AutoResumeEnabled.Should().BeFalse();
        settings.Download.WriteThumbnail.Should().BeFalse();
        settings.KeepPartialDownloads.Should().BeFalse();
        settings.Download.CookiesFromBrowser.Should().Be("firefox");
        settings.Download.BrowserProfile.Should().Be("Work");
        settings.Bandwidth.LimitEnabled.Should().BeTrue();
        settings.Bandwidth.LimitKbps.Should().Be(2048);
        settings.Subtitle.AutoDownload.Should().BeTrue();
        settings.Subtitle.IncludeAutoGenerated.Should().BeFalse();
        settings.Subtitle.EmbedInVideo.Should().BeTrue();
        settings.Download.WriteSubtitles.Should().BeTrue("older builds read the same choice");
        settings.SubscriptionPollingIntervalMinutes.Should().Be(120);
        settings.FFmpegPath.Should().Be("/somewhere/ffmpeg");
        settings.Update.CheckForAppUpdatesOnStartup.Should().BeTrue();
        settings.Update.IncludePrereleases.Should().BeFalse();
        settings.Update.CheckForUpdatesOnStartup.Should().BeTrue();
        settings.Update.AutoUpdateYtDlp.Should().BeTrue();

        // Back to how the other tests need it
        await app.RunAsync("uncheck", "Check for app updates on startup");
        await app.RunAsync("check", "Include beta releases");
        await app.RunAsync("uncheck", "Auto-update yt-dlp");
        await PageAsync("Subtitles");
        await app.RunAsync("uncheck", "Embed in video file");
        await PageAsync("Network");
        await app.RunAsync("set", "Browser Cookies", "Don't use cookies");
        await app.RunAsync("uncheck", "Limit download speed");
        await PageAsync("Downloads");
        await app.RunAsync("set", "Concurrent Downloads", "3");
        await app.RunAsync("set", "Per-site limit", "2");
        await app.RunAsync("set", "Pause between downloads", "1");
        await app.RunAsync("check", "Resume unfinished downloads when the app starts");
        await app.RunAsync("check", "Save the thumbnail");
        await app.RunAsync("check", "Keep unfinished files");
        await SaveAsync();
    }

    [Fact]
    public async Task BrowserCookies_ShouldListTheBrowsersAndProfilesFoundOnThisComputer()
    {
        // A Firefox with two profiles, where this system keeps it
        var firefoxRoot = OperatingSystem.IsWindows() ? Path.Combine(app.BrowserHome, "AppData", "Roaming", "Mozilla", "Firefox")
            : OperatingSystem.IsMacOS() ? Path.Combine(app.BrowserHome, "Library", "Application Support", "Firefox")
            : Path.Combine(app.BrowserHome, ".mozilla", "firefox");
        var work = Path.Combine(firefoxRoot, "Profiles", "w1.work");
        Directory.CreateDirectory(work);
        Directory.CreateDirectory(Path.Combine(firefoxRoot, "Profiles", "d1.default-release"));
        await File.WriteAllTextAsync(Path.Combine(firefoxRoot, "profiles.ini"),
            "[Profile0]\nName=default-release\nIsRelative=1\nPath=Profiles/d1.default-release\nDefault=1\n\n" +
            "[Profile1]\nName=Work\nIsRelative=1\nPath=Profiles/w1.work\n");
        try
        {
            await PageAsync("Network");
            await app.RunAsync("click", "button:Look for browsers again");
            await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text")).Contains("Found on this computer: Firefox"), "Firefox is found");
            await app.RunAsync("set", "Browser Cookies", "Firefox");
            await app.RunAsync("wait", "Browser profile list");
            await app.RunAsync("set", "Browser profile list", "Work");
            await SaveAsync();

            var settings = app.ReadSettings();
            settings.Download.CookiesFromBrowser.Should().Be("firefox");
            settings.Download.BrowserProfile.Should().Be(work, "yt-dlp is given the profile's folder");
        }
        finally
        {
            await app.RunAsync("set", "Browser Cookies", "Don't use cookies");
            Directory.Delete(app.BrowserHome, recursive: true);
            await app.RunAsync("click", "button:Look for browsers again");
            await SaveAsync();
        }
    }

    /// <summary>Adds one video in the queue's Add URL dialog, with a profile when one is named, and starts the queue.</summary>
    private async Task DownloadAsync(string id, string? profile = null)
    {
        await app.RunAsync("click", "button:Close");
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "#AddUrlButton");
        await app.RunAsync("type", "textbox:URL", $"https://www.youtube.com/watch?v={id}");
        if (profile != null)
            await app.RunAsync("set", "Download profile", profile);
        await app.RunAsync("click", "button:Add");
        await app.RunAsync("click", "Start queue");
    }

    private async Task<string> WaitForYtDlpAsync(string id, string what) =>
        await WaitForYtDlpAsync(id, line => line.Contains(what), what);

    private async Task<string> WaitForYtDlpAsync(string id, Func<string, bool> match, string what)
    {
        string? found = null;
        await AppFixture.EventuallyAsync(
            async () => (found = (await app.ReadYtDlpLogAsync()).LastOrDefault(l => l.Contains(id) && l.Contains("--encoding") && match(l))) != null,
            $"yt-dlp is asked for {what} for {id}",
            60,
            async () => string.Join(Environment.NewLine, (await app.ReadYtDlpLogAsync()).Where(l => l.Contains(id))));
        return found!;
    }

    [Fact]
    public async Task FileNames_ShouldNameTheNextDownloadAndTheLibraryShouldFindIt()
    {
        try
        {
            await PageAsync("Downloads");
            await app.RunAsync("type", "File-name template", "%(nosuchfield)s.%(ext)s");
            (await app.RunAsync("text")).Should().Contain("nosuchfield");
            await app.RunAsync("click", "button:Title [ID]");
            await app.RunAsync("type", "Template for selected file type", "lesson.%(ext)s");
            (await app.RunAsync("text")).Should().Contain(".cc-lesson.en.srt");
            await app.RunAsync("set", "Names and folders by file type", "Thumbnail");
            await app.RunAsync("type", "Template for selected file type", "poster.%(ext)s");
            (await app.RunAsync("text")).Should().Contain(".art-poster.jpg");
            await app.RunAsync("check", "Only plain letters, digits, - and _ (no spaces or accents)");
            await app.RunAsync("set", "Maximum file-name length", "60");
            (await app.RunAsync("text")).Should().Contain("How_To_Build_Offline_Archives [dQw4w9WgXcQ].mp4");
            await SaveAsync();

            var names = app.ReadSettings().Download.FileNames;
            names.Template.Should().Be("%(title)s [%(id)s].%(ext)s");
            names.TypeTemplates!["subtitle"].Should().Be("lesson.%(ext)s");
            names.TypeTemplates["thumbnail"].Should().Be("poster.%(ext)s");
            names.RestrictToAscii.Should().BeTrue();
            names.MaxLength.Should().Be(60);

            const string id = "filenames01";
            await DownloadAsync(id);
            var line = await WaitForYtDlpAsync(id, "%(title)s [%(id)s].%(ext)s");
            line.Should().Contain("--restrict-filenames").And.Contain("--trim-filenames 60");
            line.Should().Contain("subtitle:").And.Contain(".cc-lesson.%(ext)s");
            line.Should().Contain("thumbnail:").And.Contain(".art-poster.%(ext)s");

            // The library keeps the path yt-dlp reports, so a file named by the template is found
            await AppFixture.EventuallyAsync(() =>
            {
                using var context = app.OpenDatabase();
                var video = context.Videos.AsNoTracking().FirstOrDefault(v => v.Url.Contains(id));
                return Task.FromResult(video?.Status == MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete &&
                    video.FilePath?.EndsWith($"Fake video {id} [{id}].mp4", StringComparison.Ordinal) == true);
            }, "the download is complete under its template name", 60);
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Downloads");
            await app.RunAsync("clear", "File-name template");
            await app.RunAsync("set", "Names and folders by file type", "Thumbnail");
            await app.RunAsync("clear", "Template for selected file type");
            await app.RunAsync("set", "Names and folders by file type", "Subtitles");
            await app.RunAsync("clear", "Template for selected file type");
            await app.RunAsync("uncheck", "Only plain letters, digits, - and _ (no spaces or accents)");
            await app.RunAsync("set", "Maximum file-name length", "0");
            await SaveAsync();
            app.ReadSettings().Download.FileNames.HasAny.Should().BeFalse();
        }
    }

    [Fact]
    public async Task Subtitles_ChosenLanguagesAndFormat_ShouldBeUsedForTheNextDownload()
    {
        try
        {
            await PageAsync("Subtitles");
            await app.RunAsync("click", "Chosen languages");
            await app.RunAsync("type", "Search subtitle languages", "Arabic");
            await app.RunAsync("click", "button:Add language");
            await app.RunAsync("set", "Subtitle format", "SRT");
            await app.RunAsync("check", "Convert to this format");
            await app.RunAsync("uncheck", "Convert to this format");
            (await app.RunAsync("text")).Should().Contain("Arabic");
            await SaveAsync();

            var settings = app.ReadSettings();
            settings.Subtitle.AutoDownload.Should().BeTrue();
            settings.Subtitle.DownloadAllLanguages.Should().BeFalse();
            settings.Subtitle.PreferredLanguages.Should().Equal("en", "ar");
            settings.Subtitle.Format.Should().Be(SubtitleFormat.SRT);

            const string id = "subtitles01";
            await DownloadAsync(id);
            var line = await WaitForYtDlpAsync(id, "--sub-langs en,ar");
            line.Should().Contain("--sub-format srt/best").And.Contain("--write-subs").And.NotContain("live_chat");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Subtitles");
            await app.RunAsync("click", "button:Reset Subtitles to defaults");
            await SaveAsync();
            app.ReadSettings().Subtitle.DownloadAllLanguages.Should().BeTrue();
        }
    }

    [Fact]
    public async Task Subtitles_TurnedOff_ShouldNotBeAskedFor()
    {
        try
        {
            await PageAsync("Subtitles");
            await app.RunAsync("uncheck", "Save subtitles");
            await SaveAsync();
            app.ReadSettings().Subtitle.AutoDownload.Should().BeFalse();
            app.ReadSettings().Download.WriteSubtitles.Should().BeFalse();

            const string id = "nosubtitle1";
            await DownloadAsync(id);
            var line = await WaitForYtDlpAsync(id, "--encoding");
            line.Should().NotContain("--write-subs").And.NotContain("--sub-langs");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Subtitles");
            await app.RunAsync("check", "Save subtitles");
            await SaveAsync();
            app.ReadSettings().Subtitle.AutoDownload.Should().BeTrue();
        }
    }

    [Fact]
    public async Task Subtitles_Default_ShouldSaveEveryCreatorMadeLanguage()
    {
        await PageAsync("Subtitles");
        (await app.RunAsync("get", "All languages")).Should().Be("on");
        const string id = "allsubtitl1";
        await DownloadAsync(id);

        var line = await WaitForYtDlpAsync(id, "--sub-langs all,-live_chat");
        line.Should().NotContain("--sub-format");
    }

    [Fact]
    public async Task Profiles_CustomSubtitles_ShouldBeUsedWhenChosenForADownload()
    {
        try
        {
            await PageAsync("Quality & formats");
            await app.RunAsync("click", "button:New profile");
            await app.RunAsync("type", "Profile name", "Spanish VTT");
            await app.RunAsync("set", "Profile subtitles", "Custom");
            await app.RunAsync("click", "Remove English");
            await app.RunAsync("type", "Search subtitle languages", "Spanish");
            await app.RunAsync("click", "button:Add language");
            await app.RunAsync("set", "Profile subtitle format", "VTT");
            await app.RunAsync("set", "Profile SponsorBlock", "Off");
            await app.RunAsync("click", "button:Save profile");
            await AppFixture.EventuallyAsync(() => Task.FromResult(FindProfile("Spanish VTT") != null), "the profile is saved");

            var saved = FindProfile("Spanish VTT")!;
            saved.SubtitleMode.Should().Be(ProfileSubtitleMode.Custom);
            saved.SubtitleLanguages.Should().Be("es");
            saved.SubtitleFormat.Should().Be(SubtitleFormat.VTT);
            saved.SponsorBlockMode.Should().Be(SponsorBlockMode.Off);
            (await app.RowsAsync(Profiles)).Single(r => r.Contains("Spanish VTT")).Should().Contain("subtitles: es as VTT");

            const string id = "profsubs001";
            await DownloadAsync(id, "Spanish VTT");
            var line = await WaitForYtDlpAsync(id, "--sub-langs es");
            line.Should().Contain("--sub-format vtt/best").And.NotContain("all,-live_chat").And.NotContain("--sponsorblock");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Quality");
            if (FindProfile("Spanish VTT") != null)
            {
                await app.RunAsync("click", $"{Profiles} >> row:Spanish VTT >> Delete");
                await AppFixture.EventuallyAsync(() => Task.FromResult(FindProfile("Spanish VTT") == null), "the profile is deleted");
            }
        }
    }

    [Fact]
    public async Task Profiles_NoSubtitles_ShouldSaveNoneWhileSettingsSaveThem()
    {
        await using (var context = app.OpenDatabase())
        {
            context.DownloadProfiles.Add(new DownloadProfile
            {
                Name = "Without subtitles",
                VideoQuality = "480",
                SubtitleMode = ProfileSubtitleMode.None,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        try
        {
            const string id = "nosubsprof1";
            await DownloadAsync(id, "Without subtitles");
            var line = await WaitForYtDlpAsync(id, "height<=480");
            line.Should().NotContain("--write-subs");
        }
        finally
        {
            await using var context = app.OpenDatabase();
            await context.DownloadProfiles.Where(p => p.Name == "Without subtitles").ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Profiles_FormatAndConversions_ShouldBeSavedAndUsed()
    {
        try
        {
            await PageAsync("Quality & formats");
            await app.RunAsync("click", "button:New profile");
            await app.RunAsync("type", "Profile name", "Remuxed 720p");
            await app.RunAsync("type", "Profile format string", "bv*[height<=720]+ba/b");
            await app.RunAsync("set", "Profile remux video", "mkv");
            await app.RunAsync("set", "Profile thumbnail format", "png");
            await app.RunAsync("set", "Profile fragments at the same time", "3");
            await app.RunAsync("click", "button:Save profile");
            await AppFixture.EventuallyAsync(() => Task.FromResult(FindProfile("Remuxed 720p") != null), "the profile is saved");

            var saved = FindProfile("Remuxed 720p")!;
            saved.FormatString.Should().Be("bv*[height<=720]+ba/b");
            saved.RemuxVideo.Should().Be("mkv");
            saved.RecodeVideo.Should().BeNull();
            saved.ConvertThumbnails.Should().Be("png");
            saved.ConcurrentFragments.Should().Be(3);

            const string id = "profremux01";
            await DownloadAsync(id, "Remuxed 720p");
            var line = await WaitForYtDlpAsync(id, "--remux-video mkv");
            line.Should().Contain("bv*[height<=720]+ba/b").And.Contain("--convert-thumbnails png").And.NotContain("--recode-video");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Quality");
            if (FindProfile("Remuxed 720p") != null)
            {
                await app.RunAsync("click", $"{Profiles} >> row:Remuxed 720p >> Delete");
                await AppFixture.EventuallyAsync(() => Task.FromResult(FindProfile("Remuxed 720p") == null), "the profile is deleted");
            }
        }
    }

    [Fact]
    public async Task Downloads_EmbedFragmentsPlacesAndIgnoredErrors_ShouldBeSavedAndUsed()
    {
        var original = app.ReadSettings();
        try
        {
            await PageAsync("Downloads");
            await app.RunAsync("set", "Fragments at the same time", "4");
            await app.RunAsync("set", "Embed the thumbnail", "on");
            await app.RunAsync("set", "Embed video details", "on");
            await app.RunAsync("set", "Video details (.info.json)", "In a sub-folder");
            await app.RunAsync("set", "Description file", "Deleted after the download");
            await app.RunAsync("set", "expander:Advanced: errors and warnings to ignore", "on");
            await app.RunAsync("set", "Ignore videos not found (HTTP 404)", "on");
            await app.RunAsync("type", "Other errors and warnings to ignore", "private video");
            await SaveAsync();

            var download = app.ReadSettings().Download;
            download.ConcurrentFragments.Should().Be(4);
            download.EmbedThumbnail.Should().BeTrue();
            download.EmbedMetadata.Should().BeTrue();
            download.InfoJsonPlacement.Should().Be(CompanionPlacement.SubFolder);
            download.DescriptionPlacement.Should().Be(CompanionPlacement.DeleteAfterDownload);
            download.ThumbnailPlacement.Should().Be(CompanionPlacement.NextToVideo);
            download.IgnoreNotFoundErrors.Should().BeTrue();
            download.IgnoredMessages.Should().Be("private video");

            const string id = "embedfrag01";
            await DownloadAsync(id);
            var line = await WaitForYtDlpAsync(id, "--embed-thumbnail");
            line.Should().Contain("--embed-metadata").And.Contain("-N 4");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Downloads");
            await app.RunAsync("click", "button:Reset Downloads to defaults");
            // The reset also puts back the default download folder: the other tests use the fixture's folder
            await app.RunAsync("type", "textbox:Download Folder", original.DownloadFolder);
            await SaveAsync();
            app.ReadSettings().DownloadFolder.Should().Be(original.DownloadFolder);
        }
    }

    [Fact]
    public async Task Subscriptions_KnownVideoLimitForPlaylists_ShouldBeSaved()
    {
        try
        {
            await PageAsync("Subscriptions");
            await app.RunAsync("set", "Stop after known videos", "5");
            await app.RunAsync("set", "Also for playlists", "on");
            await app.RunAsync("set", "Count videos that rules leave out", "on");
            await SaveAsync();

            var settings = app.ReadSettings();
            settings.StopCheckAfterKnownVideos.Should().Be(5);
            settings.StopPlaylistCheckAfterKnownVideos.Should().BeTrue();
            settings.CountFilteredVideosAsKnown.Should().BeTrue();
        }
        finally
        {
            await app.RunAsync("set", "Also for playlists", "off");
            await app.RunAsync("set", "Count videos that rules leave out", "off");
            await app.RunAsync("set", "Stop after known videos", "0");
            await SaveAsync();
        }
    }

    [Fact]
    public async Task Changes_ShouldBeSavedWithoutAButton()
    {
        await PageAsync("Subscriptions");
        await app.RunAsync("set", "Subscription Check", "45");

        await AppFixture.EventuallyAsync(
            () => Task.FromResult(app.ReadSettings().SubscriptionPollingIntervalMinutes == 45), "it is saved by itself");
        await app.RunAsync("wait", "text:All changes saved");

        await app.RunAsync("set", "Subscription Check", "30");
        await app.RunAsync("click", "button:Close");
        await AppFixture.EventuallyAsync(
            () => Task.FromResult(app.ReadSettings().SubscriptionPollingIntervalMinutes == 30), "closing saves what is left");
    }

    [Fact]
    public async Task BackgroundChecks_ShouldTurnOffAndShowTheNextCheck()
    {
        await PageAsync("Subscriptions");
        (await app.RunAsync("text")).Should().Contain("Next check at");

        await app.RunAsync("set", "Check in the background", "off");
        await app.RunAsync("wait", "text:Background checks are off");
        (await app.RunAsync("get", "Subscription Check", "enabled")).Should().Be("no");
        await AppFixture.EventuallyAsync(
            () => Task.FromResult(!app.ReadSettings().SubscriptionBackgroundChecks), "off is saved");

        await app.RunAsync("set", "Check in the background", "on");
        await app.RunAsync("wait", "text:Next check at");
        await app.RunAsync("click", "button:Close");
        await AppFixture.EventuallyAsync(
            () => Task.FromResult(app.ReadSettings().SubscriptionBackgroundChecks), "on is saved");
    }

    [Fact]
    public async Task AWrongValue_ShouldBeExplainedAndNotSaved()
    {
        var before = app.ReadSettings().DownloadFolder;
        await PageAsync("Downloads");

        await app.RunAsync("type", "textbox:Download Folder", "relative folder");
        await app.RunAsync("wait", "text:Use a full path");
        await SaveAsync();
        app.ReadSettings().DownloadFolder.Should().Be(before, "a wrong value is not saved");
        await app.RunAsync("wait", "text:Not saved: one field needs fixing");

        await app.RunAsync("type", "textbox:Download Folder", before);
        await SaveAsync();
        await app.RunAsync("wait", "text:Use a full path", "--gone");
    }

    [Fact]
    public async Task Search_ShouldShowOnlyMatchingSettingsAcrossPages()
    {
        await app.RunAsync("type", "Search settings", "proxy");

        await app.RunAsync("wait", "Use a proxy");
        (await app.RunAsync("text")).Should().Contain("settings match").And.NotContain("Theme");

        await app.RunAsync("type", "Search settings", "ytdlp version");
        await app.RunAsync("wait", "button:Update yt-dlp");

        await app.RunAsync("type", "Search settings", "zebra crossing");
        await app.RunAsync("wait", "text:No setting matches");

        await app.RunAsync("click", "button:Clear search");
        await app.RunAsync("wait", "Theme");
    }

    [Fact]
    public async Task SpeedLimit_PresetsAndTimedLimits_ShouldBeSaved()
    {
        await PageAsync("Network");
        await app.RunAsync("check", "Limit download speed");
        await app.RunAsync("click", "button:5 MB/s");
        await app.RunAsync("set", "Speed limits are for", "All downloads together");
        await app.RunAsync("check", "Use other limits at set hours");
        await app.RunAsync("set", "Timed limits from", "22:00");
        await app.RunAsync("set", "Timed limits until", "06:00");
        await app.RunAsync("set", "Days", "Weekends (Saturday and Sunday)");
        await app.RunAsync("set", "Maximum speed during these hours", "256");
        await app.RunAsync("set", "Downloads at once during these hours", "4");
        await SaveAsync();

        var bandwidth = app.ReadSettings().Bandwidth;
        bandwidth.LimitKbps.Should().Be(5120);
        bandwidth.LimitIsForAllDownloads.Should().BeTrue();
        bandwidth.TimedLimitsEnabled.Should().BeTrue();
        bandwidth.ScheduleStart.Should().Be(TimeSpan.FromHours(22));
        bandwidth.ScheduleEnd.Should().Be(TimeSpan.FromHours(6));
        bandwidth.ScheduleDays.Should().Be(TimedLimitDays.Weekends);
        bandwidth.TimedLimitSpeed.Should().BeTrue();
        bandwidth.TimedLimitKbps.Should().Be(256);
        bandwidth.TimedMaxConcurrentDownloads.Should().Be(4);

        await app.RunAsync("click", "button:Reset Network to defaults");
        await SaveAsync();
        app.ReadSettings().Bandwidth.LimitEnabled.Should().BeFalse();
        app.ReadSettings().Bandwidth.LimitIsForAllDownloads.Should().BeFalse();
    }

    [Fact]
    public async Task Subtitles_ShouldBeSavedAndReset()
    {
        await PageAsync("Subtitles");
        await app.RunAsync("uncheck", "Save subtitles");
        await SaveAsync();
        app.ReadSettings().Subtitle.AutoDownload.Should().BeFalse();
        app.ReadSettings().Download.WriteSubtitles.Should().BeFalse("older builds read the same choice");

        await app.RunAsync("click", "button:Reset Subtitles to defaults");
        await SaveAsync();
        app.ReadSettings().Subtitle.AutoDownload.Should().BeTrue();
        app.ReadSettings().Subtitle.DownloadAllLanguages.Should().BeTrue();
        app.ReadSettings().Download.WriteSubtitles.Should().BeTrue();
    }

    [Fact]
    public async Task Proxy_ShouldBeSentToYtDlp()
    {
        await PageAsync("Network");
        await app.RunAsync("check", "Use a proxy");
        await app.RunAsync("wait", "text:Host is required");
        await app.RunAsync("set", "Proxy kind", "SOCKS5");
        await app.RunAsync("type", "Proxy server", "proxy.invalid");
        await app.RunAsync("set", "Proxy port", "1080");
        await SaveAsync();
        try
        {
            app.ReadSettings().Proxy.GetProxyUrl().Should().Be("socks5://proxy.invalid:1080");
            await app.RunAsync("click", "button:Close");

            const string id = "proxyused01";
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "#AddUrlButton");
            await app.RunAsync("type", "textbox:URL", $"https://www.youtube.com/watch?v={id}");
            await app.RunAsync("click", "button:Add");
            await app.RunAsync("click", "Start queue");
            await AppFixture.EventuallyAsync(
                async () => (await app.ReadYtDlpLogAsync()).Any(l => l.Contains(id) && l.Contains("socks5://proxy.invalid:1080")),
                "yt-dlp is asked to use the proxy");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Network");
            await app.RunAsync("uncheck", "Use a proxy");
            await SaveAsync();
            app.ReadSettings().Proxy.IsEnabled.Should().BeFalse();
        }
    }

    [Fact]
    public async Task SiteOptions_GeoBypassUserAgentRefererAndCertificates_ShouldBeSentToYtDlp()
    {
        await PageAsync("Network");
        await app.RunAsync("set", "expander:Advanced: timeouts, retries and IP", "on");
        await app.RunAsync("set", "Geo-restriction bypass", "Pretend to be in a country");
        await app.RunAsync("type", "Country code", "1");
        await app.RunAsync("wait", "text:Enter a two-letter country code, like US.");
        await app.RunAsync("clear", "Country code");
        await app.RunAsync("type", "Country code", "de");
        await app.RunAsync("type", "User agent", "Jo3baTest/1.0");
        await app.RunAsync("type", "Referer", "example.com");
        await app.RunAsync("wait", "text:Enter a web address that starts with http:// or https://, without spaces.");
        await app.RunAsync("clear", "Referer");
        await app.RunAsync("type", "Referer", "https://example.com/embed");
        await app.RunAsync("check", "Don't check security certificates");
        await app.RunAsync("check", "Read video details without encryption");
        await app.RunAsync("type", "Proxy for country checks", "proxy.invalid");
        await app.RunAsync("wait", "text:Write it as a full address");
        await app.RunAsync("clear", "Proxy for country checks");
        await app.RunAsync("type", "Proxy for country checks", "http://verify.invalid:8080");
        await SaveAsync();
        try
        {
            var network = app.ReadSettings().Network;
            network.GeoBypass.Should().Be(GeoBypassMode.Country);
            network.GeoBypassCountry.Should().Be("de");
            network.UserAgent.Should().Be("Jo3baTest/1.0");
            network.Referer.Should().Be("https://example.com/embed");
            network.SkipCertificateChecks.Should().BeTrue();
            await app.RunAsync("click", "button:Close");

            const string id = "siteopts001";
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "#AddUrlButton");
            await app.RunAsync("type", "textbox:URL", $"https://www.youtube.com/watch?v={id}");
            await app.RunAsync("click", "button:Add");
            await app.RunAsync("click", "Start queue");
            await AppFixture.EventuallyAsync(
                async () => (await app.ReadYtDlpLogAsync()).Any(l =>
                    l.Contains(id) &&
                    Regex.IsMatch(l, @"(?<!\S)--geo-bypass-country ""?DE""?(?!\S)") &&
                    Regex.IsMatch(l, @"(?<!\S)--user-agent ""?Jo3baTest/1\.0""?(?!\S)") &&
                    Regex.IsMatch(l, @"(?<!\S)--referer ""?https://example\.com/embed""?(?!\S)") &&
                    Regex.IsMatch(l, @"(?<!\S)--geo-verification-proxy ""?http://verify\.invalid:8080""?(?!\S)") &&
                    Regex.IsMatch(l, @"(?<!\S)--prefer-insecure(?!\S)") &&
                    Regex.IsMatch(l, @"(?<!\S)--no-check-certificates(?!\S)")),
                "yt-dlp is given the geo-restriction country, the user agent, the referer and no certificate checks");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Network");
            await app.RunAsync("click", "button:Reset Network to defaults");
            await SaveAsync();
            app.ReadSettings().Network.GeoBypass.Should().Be(GeoBypassMode.Default);
            app.ReadSettings().Network.SkipCertificateChecks.Should().BeFalse();
        }
    }

    [Fact]
    public async Task QuitWhenDownloadsFinish_ShouldBeSaved()
    {
        await PageAsync("Downloads");
        await app.RunAsync("check", "Quit Jo3ba when all downloads finish");
        await SaveAsync();
        try
        {
            app.ReadSettings().QuitWhenDownloadsFinish.Should().BeTrue();
        }
        finally
        {
            // Off again at once: the app the other tests use must stay open
            await app.RunAsync("uncheck", "Quit Jo3ba when all downloads finish");
            await SaveAsync();
            app.ReadSettings().QuitWhenDownloadsFinish.Should().BeFalse();
        }
    }

    [Fact]
    public async Task NetworkOptions_ShouldBeSentToYtDlp()
    {
        await PageAsync("Network");
        // "set ... on" opens it whatever an earlier test left; "click" would close it if it is already open
        await app.RunAsync("set", "expander:Advanced: timeouts, retries and IP", "on");
        await app.RunAsync("type", "Source address", "not-an-ip");
        await app.RunAsync("wait", "text:Use an IP address of this computer");
        await app.RunAsync("clear", "Source address");
        await app.RunAsync("set", "Connection timeout", "30");
        await app.RunAsync("set", "Retries", "4");
        await app.RunAsync("set", "IP version", "IPv4 only");
        await SaveAsync();
        try
        {
            var network = app.ReadSettings().Network;
            network.SocketTimeoutSeconds.Should().Be(30);
            network.Retries.Should().Be(4);
            network.IpVersion.Should().Be(IpVersion.IPv4);
            await app.RunAsync("click", "button:Close");

            const string id = "netopts0001";
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "#AddUrlButton");
            await app.RunAsync("type", "textbox:URL", $"https://www.youtube.com/watch?v={id}");
            await app.RunAsync("click", "button:Add");
            await app.RunAsync("click", "Start queue");
            await AppFixture.EventuallyAsync(
                // YoutubeDLSharp writes -R for --retries and -4 for --force-ipv4; either spelling is the same to yt-dlp
                async () => (await app.ReadYtDlpLogAsync()).Any(l =>
                    l.Contains(id) &&
                    Regex.IsMatch(l, @"(?<!\S)--socket-timeout ""?30""?(?!\S)") &&
                    Regex.IsMatch(l, @"(?<!\S)(-R|--retries) ""?4""?(?!\S)") &&
                    Regex.IsMatch(l, @"(?<!\S)(-4|--force-ipv4)(?!\S)")),
                "yt-dlp is given the network options");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Network");
            await app.RunAsync("click", "button:Reset Network to defaults");
            await SaveAsync();
            app.ReadSettings().Network.SocketTimeoutSeconds.Should().BeNull();
        }
    }

    [Fact]
    public async Task DownloadWaitsAndStallRestart_ShouldBeSavedAndSentToYtDlp()
    {
        await PageAsync("Downloads");
        await app.RunAsync("set", "expander:Advanced: waits yt-dlp makes", "on");
        var pause = (await app.RunAsync("get", "Pause between downloads")).Trim();
        // A longest pause below the pause is refused until it is fixed
        await app.RunAsync("set", "Pause between downloads", "2");
        await app.RunAsync("set", "Longest pause between downloads", "1");
        await app.RunAsync("wait", "text:The longest pause between downloads is shorter than the pause.");
        await app.RunAsync("set", "Longest pause between downloads", "4");
        await app.RunAsync("set", "Wait between requests", "1");
        await app.RunAsync("set", "Wait before each download", "1");
        await app.RunAsync("set", "Longest wait before each download", "2");
        await app.RunAsync("set", "Wait before each subtitle file", "3");
        await app.RunAsync("set", "Stalled after", "7");
        await app.RunAsync("set", "Restarts before failing", "2");
        await SaveAsync();
        try
        {
            var settings = app.ReadSettings();
            settings.DelayBetweenDownloadsMs.Should().Be(2000);
            settings.DelayBetweenDownloadsMaxMs.Should().Be(4000);
            settings.Pacing.SleepRequestsSeconds.Should().Be(1);
            settings.Pacing.SleepIntervalSeconds.Should().Be(1);
            settings.Pacing.MaxSleepIntervalSeconds.Should().Be(2);
            settings.Pacing.RestartStalledDownloads.Should().BeTrue();
            settings.Pacing.StallMinutes.Should().Be(7);
            settings.Pacing.MaxStallRestarts.Should().Be(2);

            // Off hides its two rows
            await app.RunAsync("set", "Restart stalled downloads", "off");
            await app.RunAsync("wait", "Stalled after", "--gone");
            await app.RunAsync("set", "Restart stalled downloads", "on");
            await app.RunAsync("click", "button:Close");

            const string id = "waitopts001";
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "#AddUrlButton");
            await app.RunAsync("type", "textbox:URL", $"https://www.youtube.com/watch?v={id}");
            await app.RunAsync("click", "button:Add");
            await app.RunAsync("click", "Start queue");
            await AppFixture.EventuallyAsync(
                async () => (await app.ReadYtDlpLogAsync()).Any(l =>
                    l.Contains(id) &&
                    Regex.IsMatch(l, @"(?<!\S)--sleep-requests ""?1""?(?!\S)") &&
                    Regex.IsMatch(l, @"(?<!\S)(--sleep-interval|--min-sleep-interval) ""?1""?(?!\S)") &&
                    Regex.IsMatch(l, @"(?<!\S)--sleep-subtitles ""?3""?(?!\S)") &&
                    Regex.IsMatch(l, @"(?<!\S)--max-sleep-interval ""?2""?(?!\S)")),
                "yt-dlp is given the waits", 60);
        }
        finally
        {
            // Put back by hand: resetting the whole page would also reset the download folder
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Downloads");
            await app.RunAsync("set", "expander:Advanced: waits yt-dlp makes", "on");
            await app.RunAsync("set", "Longest pause between downloads", "0");
            await app.RunAsync("set", "Pause between downloads", pause);
            await app.RunAsync("set", "Wait between requests", "0");
            await app.RunAsync("set", "Longest wait before each download", "0");
            await app.RunAsync("set", "Wait before each download", "0");
            await app.RunAsync("set", "Stalled after", "5");
            await app.RunAsync("set", "Restarts before failing", "3");
            await SaveAsync();
            app.ReadSettings().DelayBetweenDownloadsMaxMs.Should().Be(0);
        }
    }

    [Fact]
    public async Task DownloadFolder_ShouldComeFromTheFolderDialog()
    {
        await PageAsync("Downloads");
        var other = Path.Combine(app.Root, "other folder");
        Directory.CreateDirectory(other);

        await app.RunAsync("pick", other);
        await app.RunAsync("click", "button:Browse");
        await AppFixture.EventuallyAsync(() => Task.FromResult(app.ReadSettings().DownloadFolder == other), "the folder is saved");

        await app.RunAsync("type", "textbox:Download Folder", app.Downloads);
        await SaveAsync();
        app.ReadSettings().DownloadFolder.Should().Be(app.Downloads);
    }

    [Fact]
    public async Task VpnConfigs_ShouldBeImportedFromOneFolderDialog()
    {
        await PageAsync("Network");
        var tools = Path.Combine(app.Root, "Local", "Jo3ba", "vpn", "tools");
        Directory.CreateDirectory(tools);
        var executable = OperatingSystem.IsWindows() ? "wireproxy.exe" : "wireproxy";
        File.Copy(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "fake-yt-dlp.exe" : "fake-yt-dlp"),
            Path.Combine(tools, executable), overwrite: true);
        var source = Path.Combine(app.Root, "proton-configs");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "one.conf"), Config("private-one", "public-one"));
        await File.WriteAllTextAsync(Path.Combine(source, "two.conf"), Config("private-two", "public-two"));

        await app.RunAsync("pick", source);
        await app.RunAsync("click", "button:Import folder");
        await AppFixture.EventuallyAsync(
            () => Task.FromResult(app.ReadSettings().ManagedVpnRoutes.Count == 2), "both VPN configs are imported");

        var settings = app.ReadSettings();
        settings.ManagedVpnRoutes.Select(route => route.Name).Should().BeEquivalentTo("one", "two");
        settings.ManagedVpnRoutes.Select(route => route.Port).Should().OnlyHaveUniqueItems();
        File.ReadAllText(app.SettingsPath).Should().NotContain("private-one").And.NotContain("public-one");

        await app.RunAsync("wait", "button:Remove one VPN server", "--timeout", "30");
        await app.RunAsync("click", "button:Remove one VPN server");
        await AppFixture.EventuallyAsync(
            () => Task.FromResult(app.ReadSettings().ManagedVpnRoutes.Count == 1), "the first imported route is removed");
        await app.RunAsync("click", "button:Remove two VPN server");
        await AppFixture.EventuallyAsync(
            () => Task.FromResult(app.ReadSettings().ManagedVpnRoutes.Count == 0), "the second imported route is removed");
    }

    [Fact]
    public async Task AutomaticProtonSetup_ShouldBeAvailableWithoutOpeningTheFolderDialog()
    {
        await PageAsync("Network");
        await app.RunAsync("wait", "button:Automatic Proton setup");
        (await app.RunAsync("text")).Should().Contain("internal account API");
    }

    [Fact]
    public async Task OpenIn_ShouldListTheInstalledBrowsersWithoutStartingSetup()
    {
        await PageAsync("Network");
        await app.RunAsync("wait", "button:Automatic Proton setup");

        var entries = await app.RunAsync("menu", "Open Proton setup in");

        // Either the detected Chromium browsers, or a disabled note when the machine has none.
        entries.Should().MatchRegex("Brave|Microsoft Edge|Google Chrome|Chromium|Opera|Vivaldi|No supported browser installed");
        // Browsers without Chromium automation are listed as Windows lists them, but marked unusable.
        foreach (var line in entries.Split('\n').Where(line => line.Contains("Firefox")))
            line.Should().Contain("not supported");
        (await app.RunAsync("get", "button:Automatic Proton setup", "enabled")).Should().Be("yes");
    }

    [Fact]
    public async Task ExportData_ShouldWriteTheFile()
    {
        await PageAsync("Library & storage");
        var file = Path.Combine(app.Root, "export.json");
        await app.RunAsync("pick", file);
        await app.RunAsync("click", "button:Export Data");

        await AppFixture.EventuallyAsync(
            () => Task.FromResult(File.Exists(file) && new FileInfo(file).Length > 100), "the library is exported");
        await AppFixture.EventuallyAsync(
            async () => (await File.ReadAllTextAsync(file)).Contains("Seeded channel"), "the export has the channel");
        await app.RunAsync("wait", "button:Copy export result");
        (await app.RunAsync("text")).Should().Contain("Exported");
    }

    [Fact]
    public async Task OpenFolder_ShouldOpenTheDataFolder()
    {
        await PageAsync("Library & storage");
        await app.RunAsync("click", "button:Open data folder");
        (await app.RunAsync("opened")).Should().Contain(Path.Combine("Local", "Jo3ba"));
    }

    [Fact]
    public async Task ResetToDefaults_ShouldRestoreTheDefaultsOfOnePage()
    {
        var original = app.ReadSettings();
        await PageAsync("Downloads");
        await app.RunAsync("set", "Per-site limit", "4");
        await app.RunAsync("click", "button:Reset Downloads to defaults");
        await AppFixture.EventuallyAsync(() => Task.FromResult(app.ReadSettings().PerDomainConcurrentLimit == 2), "the defaults are back");
        app.ReadSettings().YtDlpPath.Should().Be(original.YtDlpPath, "the tools are on another page");

        await app.RunAsync("type", "textbox:Download Folder", original.DownloadFolder);
        await SaveAsync();
        app.ReadSettings().DownloadFolder.Should().Be(original.DownloadFolder);
    }

    [Fact]
    public async Task ClickOutside_ShouldClose()
    {
        await app.RunAsync("click", "Close settings");
        await app.RunAsync("wait", "Search settings", "--gone");
    }

    private const string Profiles = "#ProfilesList";

    private DownloadProfile? FindProfile(string name)
    {
        using var context = app.OpenDatabase();
        return context.DownloadProfiles.AsNoTracking().FirstOrDefault(p => p.Name == name);
    }

    [Fact]
    public async Task Profiles_ShouldListTheBuiltInOnes()
    {
        await PageAsync("Quality & formats");
        var rows = await app.RowsAsync(Profiles);

        foreach (var name in new[] { "Best Quality", "1080p", "720p", "480p", "Audio Only (MP3)", "Audio Only (Best)" })
            rows.Should().Contain(r => r.Contains(name) && r.Contains("Built-in"), $"{name} is built in");
        (await app.RunAsync("get", $"{Profiles} >> row:720p >> Edit", "enabled")).Should().Be("no");
    }

    [Fact]
    public async Task Profiles_New_ShouldSaveTheProfile()
    {
        await PageAsync("Quality & formats");
        await app.RunAsync("click", "button:New profile");
        await app.RunAsync("type", "Profile name", "My 720p");
        await app.RunAsync("set", "Profile video quality", "720p60");
        await app.RunAsync("set", "Profile container", "mkv");
        await app.RunAsync("check", "Embed thumbnail");
        await app.RunAsync("type", "Profile extra arguments", "--no-mtime");
        await app.RunAsync("click", "button:Save profile");

        await AppFixture.EventuallyAsync(async () => (await app.RowsAsync(Profiles)).Any(r => r.Contains("My 720p")), "the profile is listed");
        var saved = FindProfile("My 720p")!;
        saved.IsBuiltIn.Should().BeFalse();
        saved.VideoQuality.Should().Be("720p60");
        saved.Format.Should().Be("mkv");
        saved.EmbedThumbnail.Should().BeTrue();
        saved.CustomArguments.Should().Be("--no-mtime");
    }

    [Fact]
    public async Task Profiles_CloneThenEdit_ShouldSaveTheCopy()
    {
        await PageAsync("Quality & formats");
        await app.RunAsync("click", $"{Profiles} >> row:Audio Only (MP3) >> Clone");
        (await app.RunAsync("get", "Profile name")).Should().Be("Audio Only (MP3) copy");
        await app.RunAsync("type", "Profile name", "My MP3");
        await app.RunAsync("set", "Profile audio quality", "320");
        await app.RunAsync("click", "button:Save profile");
        await AppFixture.EventuallyAsync(() => Task.FromResult(FindProfile("My MP3") != null), "the copy is saved");
        FindProfile("My MP3")!.AudioQuality.Should().Be("320");
        FindProfile("My MP3")!.AudioOnly.Should().BeTrue();

        await app.RunAsync("click", $"{Profiles} >> row:My MP3 >> Edit");
        await app.RunAsync("set", "Profile audio format", "flac");
        await app.RunAsync("click", "button:Save profile");
        await AppFixture.EventuallyAsync(() => Task.FromResult(FindProfile("My MP3")?.AudioFormat == "flac"), "the change is saved");
        FindProfile("Audio Only (MP3)")!.AudioQuality.Should().Be("192", "the built-in profile is not changed");
    }

    [Fact]
    public async Task Profiles_ResetToDefaults_ShouldKeepNameAndDescriptionAndRequireSave()
    {
        await using (var context = app.OpenDatabase())
        {
            context.DownloadProfiles.Add(new DownloadProfile
            {
                Name = "Resettable profile",
                Description = "Keep this note",
                VideoQuality = "480",
                AudioOnly = true,
                AudioFormat = "flac",
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        try
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Quality");
            await app.RunAsync("wait", $"{Profiles} >> row:Resettable profile");

            // Resetting in the editor keeps name & description, and cancelling saves nothing
            await app.RunAsync("click", $"{Profiles} >> row:Resettable profile >> Edit");
            await app.RunAsync("click", "button:Reset to defaults");
            (await app.RunAsync("get", "Profile name")).Should().Be("Resettable profile");
            await app.RunAsync("click", "button:Cancel");
            FindProfile("Resettable profile")!.AudioOnly.Should().BeTrue("cancelling leaves the saved profile unchanged");

            // Resetting and saving writes the defaults while keeping name & description
            await app.RunAsync("click", $"{Profiles} >> row:Resettable profile >> Edit");
            await app.RunAsync("click", "button:Reset to defaults");
            await app.RunAsync("click", "button:Save profile");
            await AppFixture.EventuallyAsync(() => Task.FromResult(FindProfile("Resettable profile")?.AudioOnly == false), "the reset profile is saved");
            var saved = FindProfile("Resettable profile")!;
            saved.Name.Should().Be("Resettable profile");
            saved.Description.Should().Be("Keep this note");
            saved.VideoQuality.Should().Be("best");
        }
        finally
        {
            await using var context = app.OpenDatabase();
            await context.DownloadProfiles.Where(p => p.Name == "Resettable profile").ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Profiles_NotAllowedValues_ShouldKeepSaveDisabled()
    {
        await PageAsync("Quality & formats");
        await app.RunAsync("click", "button:New profile");
        await app.RunAsync("type", "Profile name", "Sorted by uploader");
        await app.RunAsync("type", "File-name template", "%(uploader)s/%(title)s.%(ext)s");
        (await app.RunAsync("get", "button:Save profile", "enabled")).Should().Be("no");
        (await app.RunAsync("text")).Should().Contain("file name only");

        await app.RunAsync("clear", "File-name template");
        await app.RunAsync("type", "Profile extra arguments", "--exec \"rm x\"");
        (await app.RunAsync("get", "button:Save profile", "enabled")).Should().Be("no");
        (await app.RunAsync("text")).Should().Contain("cannot be used in a profile");

        await app.RunAsync("click", "button:Cancel");
        FindProfile("Sorted by uploader").Should().BeNull();
    }

    [Fact]
    public async Task Profiles_DeleteOfAProfileInUse_ShouldBeRefused()
    {
        await using (var context = app.OpenDatabase())
        {
            var profile = new DownloadProfile { Name = "Used by a channel", VideoQuality = "720", CreatedAt = DateTime.UtcNow };
            context.DownloadProfiles.Add(profile);
            context.Channels.Add(new Channel
            {
                Url = "https://www.youtube.com/@profileuser",
                Name = "Profile user",
                IsSubscribed = true,
                LastChecked = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow,
                DownloadProfile = profile
            });
            await context.SaveChangesAsync();
        }

        try
        {
            // Opening Settings lists the profiles again
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Quality");
            await app.RunAsync("wait", $"{Profiles} >> row:Used by a channel");
            (await app.RowsAsync(Profiles)).Single(r => r.Contains("Used by a channel")).Should().Contain("Used by 1 channel or playlist");

            await app.RunAsync("click", $"{Profiles} >> row:Used by a channel >> Delete");

            await app.RunAsync("wait", "text:used by 1 channel(s) or playlist(s)");
            FindProfile("Used by a channel").Should().NotBeNull();
        }
        finally
        {
            await app.ForgetChannelAsync("Profile user");
        }

        await app.RunAsync("home");
        await app.RunAsync("open", "settings", "Quality");
        await app.RunAsync("click", $"{Profiles} >> row:Used by a channel >> Delete");
        await AppFixture.EventuallyAsync(() => Task.FromResult(FindProfile("Used by a channel") == null), "an unused profile is deleted");
    }

    private static string Config(string privateKey, string publicKey) => $"""
        [Interface]
        PrivateKey = {privateKey}
        Address = 10.2.0.2/32

        [Peer]
        PublicKey = {publicKey}
        Endpoint = 192.0.2.1:51820
        AllowedIPs = 0.0.0.0/0
        """;

    [Fact]
    public async Task SponsorBlock_ShouldRemoveTheChosenSegmentsOnDownload()
    {
        // Other tests may have pointed FFmpeg somewhere else; SponsorBlock needs it to be there
        var ffmpeg = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "fake-yt-dlp.exe" : "fake-yt-dlp");
        await PageAsync("Tools & updates");
        await app.RunAsync("type", "FFmpeg Path", ffmpeg);
        try
        {
            await PageAsync("Quality & formats");
            await app.RunAsync("set", "SponsorBlock", "Remove segments");
            await app.RunAsync("check", "Intro");
            await app.RunAsync("uncheck", "Intro");
            await SaveAsync();

            var settings = app.ReadSettings();
            settings.Download.SponsorBlockMode.Should().Be(SponsorBlockMode.Remove);
            settings.Download.SponsorBlockCategories.Should().Equal("sponsor", "selfpromo", "interaction");
            await app.RunAsync("click", "button:Close");

            const string id = "sponsorbl01";
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "#AddUrlButton");
            await app.RunAsync("type", "textbox:URL", $"https://www.youtube.com/watch?v={id}");
            await app.RunAsync("click", "button:Add");
            await app.RunAsync("click", "Start queue");

            await AppFixture.EventuallyAsync(
                async () => (await app.ReadYtDlpLogAsync()).Any(l => l.Contains(id) && l.Contains("--sponsorblock-remove sponsor,selfpromo,interaction")),
                "yt-dlp is asked to remove the sponsor, self-promotion and interaction segments");
        }
        finally
        {
            await app.RunAsync("home");
            await app.RunAsync("open", "settings", "Quality");
            await app.RunAsync("set", "SponsorBlock", "Off");
            await SaveAsync();
            app.ReadSettings().Download.SponsorBlockMode.Should().Be(SponsorBlockMode.Off);
        }
    }
}
