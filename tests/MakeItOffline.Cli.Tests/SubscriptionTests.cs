using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using SponsorBlockMode = MakeItOffline.Avalonia.Models.SponsorBlockMode;

namespace MakeItOffline.Cli.Tests;

[Collection(AppCollection.Name)]
public sealed class SubscriptionTests(AppFixture app) : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.DismissNoticesAsync();
        await app.RunAsync("open", "subscriptions");
        await app.RunAsync("click", "tab:Channels");
        await app.RunAsync("clear", "textbox:Search channels and playlists...");
        await app.RunAsync("set", "Toggle List/Grid view", "off");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task FailedChannelCheck_ShouldShowTheCauseUntilTheNextSuccessfulCheck()
    {
        await SubscribeAsync("https://www.youtube.com/@deletedcheck", "@deletedcheck");
        await app.RunAsync("click", "row:deletedcheck >> Check for new videos");
        await app.RunAsync("wait", "row:deletedcheck", "--value", "Channel unavailable");

        await using var database = app.OpenDatabase();
        var channel = await database.Channels.SingleAsync(channel => channel.Url.EndsWith("/@deletedcheck"));
        channel.LastCheckError.Should().Contain("This channel does not exist");

        channel.Url = "https://www.youtube.com/@recover";
        await database.SaveChangesAsync();
        await app.RunAsync("click", "row:deletedcheck >> Check for new videos");
        await app.RunAsync("wait", "row:@recover", "--value", "3 videos");
        await database.Entry(channel).ReloadAsync();
        channel.LastCheckError.Should().BeNull();
        await app.RunAsync("menu", "row:@recover >> More actions", "Unsubscribe");
    }

    [Fact]
    public async Task BackgroundPolling_ShouldDownloadNewVideosFromEnabledSubscriptions()
    {
        await using var other = await app.StartOtherAsync(settings =>
            settings.VpnGateways = "Channel gateway=socks5h://127.0.0.1:18102\nPlaylist gateway=socks5h://127.0.0.1:18103");
        await other.RunAsync("stop");

        await using (var context = other.OpenDatabase())
        {
            context.Channels.AddRange(
                new Channel { Url = "https://www.youtube.com/@autoch", Name = "Automatic channel", IsSubscribed = true, AutoDownload = true, VpnRoute = "Channel gateway" },
                new Channel { Url = "https://www.youtube.com/@observe", Name = "Detection only", IsSubscribed = true });
            context.Playlists.Add(new Playlist
            {
                Url = "https://www.youtube.com/playlist?list=autopl",
                Name = "Automatic playlist",
                IsSubscribed = true,
                AutoDownload = true,
                VpnRoute = "Playlist gateway"
            });
            await context.SaveChangesAsync();
        }

        string[] start = AppFixture.IsVisible ? ["start"] : ["start", "--headless"];
        await other.RunAsync(start);
        await AppFixture.EventuallyAsync(async () =>
        {
            await using var context = other.OpenDatabase();
            return await context.DownloadQueue.CountAsync(item => item.Status == DownloadStatus.Complete) == 6;
        }, "background polling queues and completes three channel and three playlist downloads", seconds: 45);

        await using var database = other.OpenDatabase();
        var videos = await database.Videos.ToListAsync();
        var automatic = videos.Where(video => video.Url.Contains("autoch") || video.Url.Contains("autopl")).ToList();
        automatic.Should().HaveCount(6).And.OnlyContain(video =>
            video.Status == DownloadStatus.Complete && video.FilePath != null && File.Exists(video.FilePath));
        videos.Where(video => video.Url.Contains("observe")).Should().HaveCount(3)
            .And.OnlyContain(video => video.FilePath == null);
        (await database.DownloadQueue.CountAsync()).Should().Be(6);

        var invocations = await File.ReadAllLinesAsync(app.YtDlpLog);
        CheckGateway("autoch", "18102");
        CheckGateway("autopl", "18103");

        void CheckGateway(string id, string port)
        {
            invocations.Where(line => line.Contains(id)).Should().HaveCountGreaterThanOrEqualTo(7)
                .And.OnlyContain(line => line.Contains($"socks5h://127.0.0.1:{port}"));
        }
    }

    private async Task SubscribeAsync(string url, string expectedName, string tab = "Channels")
    {
        await app.RunAsync("click", "+ Add");
        await app.RunAsync("type", "textbox:URL", url);
        await app.RunAsync("click", "button:Add Subscription");
        await app.RunAsync("click", $"tab:{tab}");
        await app.RunAsync("wait", $"row:{expectedName}", "--timeout", "30");
    }

    private async Task<string> SingleFileAsync(string id)
    {
        string? file = null;
        await AppFixture.EventuallyAsync(() =>
        {
            file = Directory.GetFiles(app.Root, $"*{id}*", SearchOption.AllDirectories)
                .FirstOrDefault(f => !f.EndsWith(".json", StringComparison.Ordinal) && !f.EndsWith(".log", StringComparison.Ordinal)
                                     && !f.EndsWith(".part", StringComparison.Ordinal) && !f.EndsWith(".description", StringComparison.Ordinal)
                                     && !f.EndsWith(".jpg", StringComparison.Ordinal) && !f.Contains(".vtt", StringComparison.Ordinal));
            return Task.FromResult(file != null);
        }, $"{id} is downloaded", 60);
        return file!;
    }

    private async Task DownloadAllFromCheckAsync(string name)
    {
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Operations");
        await app.RunAsync("wait", $"row:Check {name}", "--timeout", "30");
        await app.RunAsync("click", $"row:Check {name} >> Download All");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("click", "Start queue");
    }

    [Fact]
    public async Task DownloadProfile_ChosenForAChannel_ShouldBeUsedByDownloadAllAndKeepItsFolder()
    {
        await SubscribeAsync("https://www.youtube.com/@profchan", "Fake profchan");
        try
        {
            await app.RunAsync("menu", "row:Fake profchan >> More actions for Fake profchan", "Download profile…");
            (await app.RunAsync("get", "Profile for downloads")).Should().Be("Use settings (no profile)");
            await app.RunAsync("set", "Profile for downloads", "Audio Only (MP3)");
            await app.RunAsync("click", "button:Save profile");
            await app.RunAsync("wait", "row:Fake profchan", "--value", "Profile: Audio Only (MP3)");

            await using (var context = app.OpenDatabase())
            {
                var channel = await context.Channels.AsNoTracking().Include(c => c.DownloadProfile).SingleAsync(c => c.Url.EndsWith("/@profchan"));
                channel.DownloadProfile!.Name.Should().Be("Audio Only (MP3)");
                channel.ExtraUrls.Should().BeNull("only the profile changes");
            }

            await app.RunAsync("menu", "row:Fake profchan >> More actions for Fake profchan", "Details…");
            await app.RunAsync("wait", "text:Profile: Audio Only (MP3)");
            await app.RunAsync("click", "button:Close");

            await app.RunAsync("click", "row:Fake profchan >> Check for new videos");
            await app.RunAsync("wait", "row:Fake profchan", "--value", "3 videos", "--timeout", "30");
            await DownloadAllFromCheckAsync("Fake profchan");

            await AppFixture.EventuallyAsync(
                async () => (await app.ReadYtDlpLogAsync()).Count(l => l.Contains("profchan") && l.Contains("--audio-format mp3")) >= 3,
                "every video found by the check is downloaded with the channel's profile", 60,
                async () => string.Join(Environment.NewLine, (await app.ReadYtDlpLogAsync()).Where(l => l.Contains("profchan"))));
            var file = await SingleFileAsync("00profchan1");
            Path.GetFileName(Path.GetDirectoryName(file)).Should().Be("Fake profchan", "a profile never changes the folder");
        }
        finally
        {
            await app.RunAsync("open", "subscriptions");
            await app.ForgetChannelAsync("Fake profchan");
        }
    }

    [Fact]
    public async Task DownloadProfile_ChosenForAPlaylist_ShouldBringItsSponsorBlockChoice()
    {
        int profileId;
        await using (var context = app.OpenDatabase())
        {
            var profile = new DownloadProfile { Name = "No sponsors", VideoQuality = "720", SponsorBlockMode = SponsorBlockMode.Remove, CreatedAt = DateTime.UtcNow };
            context.DownloadProfiles.Add(profile);
            await context.SaveChangesAsync();
            profileId = profile.Id;
        }

        // SponsorBlock needs FFmpeg, and other tests may have pointed it elsewhere
        var ffmpeg = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "fake-yt-dlp.exe" : "fake-yt-dlp");
        await app.RunAsync("open", "settings", "Tools");
        await app.RunAsync("type", "FFmpeg Path", ffmpeg);
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        await app.RunAsync("home");
        await InitializeAsync();
        try
        {
            await SubscribeAsync("https://www.youtube.com/playlist?list=nosponsor", "Fake nosponsor", "Playlists");
            await app.RunAsync("menu", "row:Fake nosponsor >> More actions for Fake nosponsor", "Download profile…");
            await app.RunAsync("set", "Profile for downloads", "No sponsors");
            await app.RunAsync("click", "button:Save profile");
            await app.RunAsync("wait", "row:Fake nosponsor", "--value", "Profile: No sponsors");
            await using (var context = app.OpenDatabase())
                (await context.Playlists.AsNoTracking().SingleAsync(p => p.Url.EndsWith("list=nosponsor"))).DownloadProfileId.Should().Be(profileId);

            await app.RunAsync("click", "row:Fake nosponsor >> Check for new videos");
            await app.RunAsync("wait", "row:Fake nosponsor", "--value", "3 videos", "--timeout", "30");
            await DownloadAllFromCheckAsync("Fake nosponsor");

            await AppFixture.EventuallyAsync(
                async () => (await app.ReadYtDlpLogAsync()).Any(l => l.Contains("nosponsor") && l.Contains("--sponsorblock-remove") && l.Contains("height<=720")),
                "the playlist's profile asks for SponsorBlock though Settings has it off", 60,
                async () => string.Join(Environment.NewLine, (await app.ReadYtDlpLogAsync()).Where(l => l.Contains("nosponsor"))));
        }
        finally
        {
            await app.RunAsync("open", "subscriptions");
            await app.RunAsync("click", "tab:Playlists");
            await app.RunAsync("menu", "row:Fake nosponsor >> More actions for Fake nosponsor", "Remove from library…");
            await app.RunAsync("click", "button:Remove");
            await app.RunAsync("wait", "row:Fake nosponsor", "--gone");
            await using var context = app.OpenDatabase();
            await context.Videos.Where(v => v.DownloadProfileId == profileId).ExecuteUpdateAsync(u => u.SetProperty(v => v.DownloadProfileId, (int?)null));
            await context.DownloadProfiles.Where(p => p.Id == profileId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task AddSubscription_WithAProfile_ShouldStoreIt()
    {
        await app.RunAsync("click", "+ Add");
        (await app.RunAsync("get", "Download profile")).Should().Be("Use settings (no profile)");
        await app.RunAsync("type", "textbox:URL", "https://www.youtube.com/@addprof");
        await app.RunAsync("set", "Download profile", "720p");
        await app.RunAsync("click", "button:Add Subscription");
        await app.RunAsync("wait", "row:Fake addprof", "--timeout", "30");
        try
        {
            await app.RunAsync("wait", "row:Fake addprof", "--value", "Profile: 720p");
            await using var context = app.OpenDatabase();
            var channel = await context.Channels.AsNoTracking().Include(c => c.DownloadProfile).SingleAsync(c => c.Url.EndsWith("/@addprof"));
            channel.DownloadProfile!.Name.Should().Be("720p");
        }
        finally
        {
            await app.ForgetChannelAsync("Fake addprof");
        }
    }

    [Fact]
    public async Task AddAndUnsubscribeChannel()
    {
        await SubscribeAsync("https://www.youtube.com/@addme", "Fake addme");

        await app.RunAsync("menu", "row:Fake addme >> More actions for Fake addme", "Unsubscribe");
        await app.RunAsync("wait", "row:Fake addme", "--gone");
    }

    [Fact]
    public async Task PlaylistAddress_ShouldValidateSaveAndReopenWithTheNewUrl()
    {
        const string original = "https://www.youtube.com/playlist?list=editlist";
        const string changed = "https://www.youtube.com/playlist?list=newlist";
        const string menu = "row:Fake editlist >> More actions for Fake editlist";
        await SubscribeAsync(original, "Fake editlist", "Playlists");
        await app.RunAsync("menu", menu, "Edit URL…");
        await app.RunAsync("wait", "textbox:Playlist URL", "--value", original);
        await app.RunAsync("type", "textbox:Playlist URL", "invalid");
        await app.RunAsync("click", "button:Save");
        await app.RunAsync("wait", "text:Enter one playlist URL");
        await app.RunAsync("type", "textbox:Playlist URL", changed);
        await app.RunAsync("click", "button:Save");
        await app.RunAsync("wait", "textbox:Playlist URL", "--gone");

        await app.RunAsync("open", "library");
        await app.RunAsync("click", "Refresh library");
        await app.RunAsync("wait", "item:Fake editlist");
        await app.RunAsync("menu", "item:Fake editlist", "Edit URL…");
        await app.RunAsync("wait", "textbox:Playlist URL", "--value", changed);
        await app.RunAsync("click", "button:Cancel");
        await using var db = app.OpenDatabase();
        (await db.Playlists.SingleAsync(p => p.Name == "Fake editlist")).PlaylistId.Should().Be("newlist");
        await app.RunAsync("menu", menu, "Unsubscribe");
    }

    [Fact]
    public async Task RemoveWithFiles_ShouldPreviewBeforeRemovingASubscription()
    {
        await SubscribeAsync("https://www.youtube.com/@confirmfiles", "Fake confirmfiles");
        const string menu = "row:Fake confirmfiles >> More actions for Fake confirmfiles";
        await app.RunAsync("menu", menu, "Remove and delete files…");
        await app.RunAsync("wait", "button:Remove and delete files", "--enabled");
        (await app.RunAsync("text")).Should().Contain("Files to delete").And.Contain("permanently deleted");
        await app.RunAsync("click", "button:Cancel");
        await app.RunAsync("wait", "row:Fake confirmfiles");

        await app.RunAsync("menu", menu, "Remove and delete files…");
        await app.RunAsync("wait", "button:Remove and delete files", "--enabled");
        await app.RunAsync("click", "button:Remove and delete files");
        await app.RunAsync("wait", "row:Fake confirmfiles", "--gone");
        await using var db = app.OpenDatabase();
        (await db.Channels.AnyAsync(c => c.Name == "Fake confirmfiles")).Should().BeFalse();
    }

    [Fact]
    public async Task RemoveFromLibrary_ShouldAskFirstThenRemoveTheChannel()
    {
        await SubscribeAsync("https://www.youtube.com/@removeme", "Fake removeme");

        await app.RunAsync("menu", "row:Fake removeme >> More actions for Fake removeme", "Remove from library…");
        (await app.RunAsync("text")).Should().Contain("Remove channel from library?");
        await app.RunAsync("click", "button:Cancel");
        await app.RunAsync("wait", "row:Fake removeme");

        await app.RunAsync("menu", "row:Fake removeme >> More actions for Fake removeme", "Remove from library…");
        await app.RunAsync("click", "button:Remove");
        await app.RunAsync("wait", "row:Fake removeme", "--gone");
    }

    [Fact]
    public async Task AddDialog_ShouldCloseWithCancel()
    {
        await app.RunAsync("click", "+ Add");
        await app.RunAsync("check", "Auto-download new videos");
        await app.RunAsync("uncheck", "Auto-download new videos");
        await app.RunAsync("click", "button:Cancel");
        await app.RunAsync("wait", "button:Add Subscription", "--gone");
    }

    [Fact]
    public async Task PlaylistRange_ShouldLimitWhatAChannelCheckReadsAndTakes()
    {
        await SubscribeAsync("https://www.youtube.com/@rangechan", "Fake rangechan");
        try
        {
            await app.RunAsync("menu", "row:Fake rangechan >> More actions for Fake rangechan", "More", "Playlist range…");
            await app.RunAsync("set", "Playlist range from item", "2");
            await app.RunAsync("set", "Playlist range to item", "3");
            await app.RunAsync("set", "Playlist range most new videos per check", "1");
            await app.RunAsync("click", "button:Save range");
            await app.RunAsync("wait", "button:Save range", "--gone");

            await using (var context = app.OpenDatabase())
            {
                var channel = await context.Channels.AsNoTracking().SingleAsync(c => c.Url.EndsWith("/@rangechan"));
                channel.PlaylistStart.Should().Be(2);
                channel.PlaylistEnd.Should().Be(3);
                channel.MaxNewDownloads.Should().Be(1);
            }

            await app.RunAsync("click", "row:Fake rangechan >> Check for new videos");
            await AppFixture.EventuallyAsync(
                async () => (await app.ReadYtDlpLogAsync()).Any(l => l.Contains("@rangechan") &&
                    System.Text.RegularExpressions.Regex.IsMatch(l, @"(?<!\S)--playlist-start ""?2""?(?!\S)") &&
                    System.Text.RegularExpressions.Regex.IsMatch(l, @"(?<!\S)--playlist-end ""?3""?(?!\S)")),
                "the check asks yt-dlp for items 2 to 3", 30,
                async () => string.Join(Environment.NewLine, (await app.ReadYtDlpLogAsync()).Where(l => l.Contains("@rangechan"))));
            // The fake yt-dlp lists 3 videos whatever it is asked: the check still takes only 1 new one
            await app.RunAsync("wait", "row:Fake rangechan", "--value", "1 video", "--timeout", "30");
        }
        finally
        {
            await app.RunAsync("open", "subscriptions");
            await app.ForgetChannelAsync("Fake rangechan");
        }
    }

    [Fact]
    public async Task Check_ShouldCountNewVideosOnce()
    {
        await SubscribeAsync("https://www.youtube.com/@counted", "Fake counted");

        await app.RunAsync("click", "row:Fake counted >> Check for new videos");
        await app.RunAsync("wait", "row:Fake counted", "--value", "3 videos", "--timeout", "30");
        await app.RunAsync("click", "row:Fake counted >> Check for new videos");
        await app.RunAsync("sleep", "2");

        await using var context = app.OpenDatabase();
        context.Videos.Count(v => v.Url.Contains("counted")).Should().Be(3);
    }

    [Fact]
    public async Task Details_ShouldListTheVideos()
    {
        await app.RunAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Details…");
        (await app.RunAsync("text")).Should().Contain("in the library").And.Contain("A seeded video 2");

        await app.RunAsync("click", "button:Check for Videos");
        await app.RunAsync("click", "button:Close");
        await app.RunAsync("wait", "button:Check for Videos", "--gone");
    }

    [Fact]
    public async Task Details_ShouldLeadToTheLibrary()
    {
        await app.RunAsync("menu", "row:Seeded channel >> More actions for Seeded channel", "Details…");
        await app.RunAsync("click", "button:View in Library");
        await app.RunAsync("wait", "#VideoListBox");
        await app.RunAsync("click", "button:All Videos");
    }

    [Fact]
    public async Task AutoDownload_ShouldToggle()
    {
        await app.RunAsync("click", "row:Seeded channel >> Enable Auto-download");
        await app.RunAsync("wait", "row:Seeded channel >> Disable Auto-download");
        await app.RunAsync("click", "row:Seeded channel >> Disable Auto-download");
        await app.RunAsync("wait", "row:Seeded channel >> Enable Auto-download");
    }

    [Fact]
    public async Task Switches_ShouldToggleFromTheRow()
    {
        await app.RunAsync("click", "row:Seeded channel >> Don't check");
        await app.RunAsync("wait", "row:Seeded channel >> Allow checks");
        (await app.RunAsync("get", "row:Seeded channel >> Allow checks")).Should().Be("on");
        await app.RunAsync("click", "row:Seeded channel >> Allow checks");
        await app.RunAsync("wait", "row:Seeded channel >> Don't check");

        await app.RunAsync("click", "row:Seeded channel >> Don't download");
        await app.RunAsync("wait", "row:Seeded channel >> Allow downloads");
        await app.RunAsync("click", "row:Seeded channel >> Allow downloads");
        await app.RunAsync("wait", "row:Seeded channel >> Don't download");
    }

    [Fact]
    public async Task AlwaysSimulate_ShouldToggleFromTheMenuAndTheDetails()
    {
        const string more = "row:Seeded channel >> More actions for Seeded channel";
        bool Saved()
        {
            using var context = app.OpenDatabase();
            return context.Channels.Single(c => c.Name == "Seeded channel").AlwaysSimulate;
        }

        await app.RunAsync("menu", more, "Always simulate");
        await AppFixture.EventuallyAsync(() => Task.FromResult(Saved()), "it is on");
        await app.RunAsync("menu", more, "Details…");
        (await app.RunAsync("get", "checkbox:Always simulate")).Should().Be("on");
        await app.RunAsync("click", "checkbox:Always simulate");
        await AppFixture.EventuallyAsync(() => Task.FromResult(!Saved()), "it is off");
        await app.RunAsync("click", "button:Close");
    }

    [Fact]
    public async Task DontAddVideos_ShouldToggleFromTheMenuAndTheDetails_AndTurnTheOthersOff()
    {
        const string more = "row:Seeded channel >> More actions for Seeded channel";
        (bool NoAdds, bool Simulate) Saved()
        {
            using var context = app.OpenDatabase();
            var channel = context.Channels.Single(c => c.Name == "Seeded channel");
            return (channel.DontAddVideos, channel.AlwaysSimulate);
        }

        await app.RunAsync("menu", more, "Always simulate");
        await AppFixture.EventuallyAsync(() => Task.FromResult(Saved() == (false, true)), "it is simulated");
        await app.RunAsync("menu", more, "Don't add videos to the library");
        await AppFixture.EventuallyAsync(() => Task.FromResult(Saved() == (true, false)), "it adds no videos and is not simulated");
        await app.RunAsync("menu", more, "Details…");
        (await app.RunAsync("get", "checkbox:Always simulate")).Should().Be("off");
        (await app.RunAsync("get", "checkbox:Don't add videos to the library")).Should().Be("on");
        await app.RunAsync("click", "checkbox:Don't add videos to the library");
        await AppFixture.EventuallyAsync(() => Task.FromResult(Saved() == (false, false)), "it is off");
        await app.RunAsync("click", "button:Close");
    }

    [Fact]
    public async Task CheckAndDownload_ShouldDownloadWhatTheCheckFinds()
    {
        await SubscribeAsync("https://www.youtube.com/@checkload", "Fake checkload");
        try
        {
            await app.RunAsync("menu", "row:Fake checkload", "Check and download");

            for (var i = 1; i <= 3; i++)
                File.Exists(await SingleFileAsync($"0checkload{i}")).Should().BeTrue();
        }
        finally
        {
            await app.RunAsync("open", "queue");
            await app.RunAsync("vm", "run", "Queue.ClearAll");
            await app.RunAsync("open", "subscriptions");
            await app.ForgetChannelAsync("Fake checkload");
        }
    }

    [Fact]
    public async Task DontAddVideos_ShouldDownloadTheFilesAndAddNoVideos()
    {
        const string more = "row:Fake filesonly >> More actions for Fake filesonly";
        await SubscribeAsync("https://www.youtube.com/@filesonly", "Fake filesonly");
        try
        {
            await app.RunAsync("menu", more, "Don't add videos to the library");
            await app.RunAsync("wait", "row:Fake filesonly", "--value", "Don't add videos to the library");
            await app.RunAsync("menu", "row:Fake filesonly", "Download pending videos");
            await app.RunAsync("open", "queue");
            await app.RunAsync("click", "Start queue");

            for (var i = 1; i <= 3; i++)
                File.Exists(await SingleFileAsync($"0filesonly{i}")).Should().BeTrue();
            await using var context = app.OpenDatabase();
            await AppFixture.EventuallyAsync(async () => await context.UnlistedDownloads.CountAsync(d => d.Url.Contains("filesonly")) == 3, "the three downloads are remembered");
            (await context.Videos.CountAsync(v => v.Url.Contains("filesonly"))).Should().Be(0);
        }
        finally
        {
            await app.RunAsync("open", "queue");
            await app.RunAsync("vm", "run", "Queue.ClearAll");
            await app.RunAsync("open", "subscriptions");
            await app.ForgetChannelAsync("Fake filesonly");
        }
    }

    [Fact]
    public async Task Search_ShouldFilterChannels()
    {
        await app.RunAsync("type", "textbox:Search channels and playlists...", "no such channel");
        await app.RunAsync("wait", "row:Seeded channel", "--gone");
        await app.RunAsync("type", "textbox:Search channels and playlists...", "seeded");
        await app.RunAsync("wait", "row:Seeded channel");
    }

    [Fact]
    public async Task Grid_ShouldOfferTheSameActions()
    {
        await app.RunAsync("click", "Toggle List/Grid view");

        // What was searched for before does not limit what is shown
        await app.RunAsync("open", "library");
        await app.RunAsync("set", "Sort by", "Title");
        await app.RunAsync("set", "Toggle sort direction (Ascending/Descending)", "off");
        await app.RunAsync("set", "Show", "Favorites");
        await app.RunAsync("type", "Search videos...", "nothing has this name");
        await app.RunAsync("open", "subscriptions");

        await app.RunAsync("click", "row:Seeded channel >> View videos");
        await app.RunAsync("wait", "#VideoListBox", "--value", "A seeded video ");
        (await app.RunAsync("get", "Show")).Should().Contain("All Videos");
        (await app.RunAsync("text", "#VideoListBox")).Should().NotContain("A seeded video 01");
        await app.RunAsync("click", "button:All Videos");
    }

    [Fact]
    public async Task CheckAll_ShouldCheckEverything()
    {
        await app.RunAsync("click", "button:Check All", "--no-wait");
        await AppFixture.EventuallyAsync(
            async () => await app.RunAsync("get", "button:Check All", "enabled") == "yes", "the check is done", seconds: 60);

        await using var context = app.OpenDatabase();
        context.Channels.Single(c => c.Name == "Seeded channel").LastChecked.Should().BeAfter(DateTime.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public async Task ChannelUrls_ShouldBeEditableAndAllChecked()
    {
        await SubscribeAsync("https://www.youtube.com/@renamed", "Fake renamed");

        // The old handle is gone; the channel now lives at a new one too
        await app.RunAsync("menu", "row:Fake renamed >> More actions for Fake renamed", "Edit URLs…");
        await app.RunAsync("type", "textbox:Channel URLs", "https://www.youtube.com/@deletedcheck\nhttps://www.youtube.com/@renamed\n\nnot a url");
        await app.RunAsync("click", "button:Save URLs");
        await app.RunAsync("wait", "text:Not a web address: not a url");
        await app.RunAsync("type", "textbox:Channel URLs", "https://www.youtube.com/@deletedcheck\nhttps://www.youtube.com/@renamed\nhttps://www.youtube.com/@renamed");
        await app.RunAsync("click", "button:Save URLs");
        await app.RunAsync("wait", "button:Save URLs", "--gone");

        await using (var context = app.OpenDatabase())
        {
            var channel = await context.Channels.SingleAsync(c => c.Name == "Fake renamed");
            channel.Url.Should().Be("https://www.youtube.com/@deletedcheck");
            channel.ExtraUrls.Should().Be("https://www.youtube.com/@renamed");
        }

        await app.RunAsync("wait", "row:Fake renamed", "--value", "+1 more");
        await app.RunAsync("click", "row:Fake renamed >> Check for new videos");
        await app.RunAsync("wait", "row:Fake renamed", "--value", "3 videos", "--timeout", "30");
        await using (var context = app.OpenDatabase())
            (await context.Channels.SingleAsync(c => c.Name == "Fake renamed")).LastCheckError.Should().BeNull("one address answered");

        await app.RunAsync("menu", "row:Fake renamed >> More actions for Fake renamed", "Unsubscribe");
    }

    [Fact]
    public async Task Folders_ShouldOpenForTheLibraryAndEachChannel()
    {
        var (_, folder) = await app.SeedMisplacedVideoAsync("Foldered channel");
        try
        {
            await app.RunAsync("vm", "run", "Subscriptions.Refresh");
            await app.RunAsync("wait", "row:Foldered channel", "--value", "Folder: " + folder);

            await app.RunAsync("menu", "row:Foldered channel >> More actions for Foldered channel", "Open folder");
            (await app.RunAsync("opened")).Should().Be(folder);

            // The library folder is the one most channel folders are in (other tests may have imported a library)
            await app.RunAsync("menu", "More subscription actions", "Open library folder");
            await using var context = app.OpenDatabase();
            var parents = (await context.Channels.Where(c => c.DownloadFolder != null).Select(c => c.DownloadFolder!).ToListAsync())
                .Select(Path.GetDirectoryName)
                .ToList();
            parents.Should().Contain(await app.RunAsync("opened"));
        }
        finally
        {
            await app.ForgetChannelAsync("Foldered channel");
        }
    }

    [Fact]
    public async Task Scan_ShouldMarkTheChannelsVideosThatAreOnDiskAsDownloaded_AndSkipUnfinishedOnes()
    {
        var finished = await app.SeedChannelWithFilesOnDiskAsync("Scanned speaker");
        try
        {
            await app.RunAsync("vm", "run", "Subscriptions.Refresh");
            await app.RunAsync("wait", "row:Scanned speaker", "--timeout", "30");

            await app.RunAsync("click", "row:Scanned speaker >> Scan files of Scanned speaker");
            await app.RunAsync("wait", "text:Scanned speaker: 1 found on disk", "--timeout", "60");
            var result = await app.RunAsync("get", "text:Scanned speaker: 1 found on disk");
            result.Should().Contain("Scanned speaker: 1 found on disk and marked downloaded, 1 not found")
                .And.Contain("unfinished downloads skipped");

            await using (var context = app.OpenDatabase())
            {
                var found = await context.Videos.SingleAsync(v => v.Url == "https://www.youtube.com/watch?v=scanfound01");
                found.Status.Should().Be(DownloadStatus.Complete);
                found.FilePath.Should().Be(finished);
                (await context.Videos.SingleAsync(v => v.Url == "https://www.youtube.com/watch?v=scanmissing"))
                    .Status.Should().Be(DownloadStatus.Queued, "a half-downloaded video is not downloaded");
            }

            // Scanning again finds nothing new, and the result can be closed
            await app.RunAsync("click", "row:Scanned speaker >> Scan files of Scanned speaker");
            await app.RunAsync("wait", "text:none of the 1 videos without a file", "--timeout", "60");
            await app.RunAsync("click", "Dismiss scan");
            await app.RunAsync("wait", "text:none of the 1 videos without a file", "--gone");

            // A file deleted outside the app: its video is not downloaded any more
            File.Delete(finished);
            await app.RunAsync("click", "row:Scanned speaker >> Scan files of Scanned speaker");
            await app.RunAsync("wait", "text:1 marked as not downloaded, because their file is gone", "--timeout", "60");
            await using (var context = app.OpenDatabase())
                (await context.Videos.SingleAsync(v => v.Url == "https://www.youtube.com/watch?v=scanfound01"))
                    .FilePath.Should().BeNullOrEmpty();
            await app.RunAsync("click", "Dismiss scan");
        }
        finally
        {
            await app.ForgetChannelAsync("Scanned speaker");
        }
    }

    [Fact]
    public async Task Scan_ShouldAddTheFilesTheChannelDoesNotHaveYet()
    {
        const string name = "Added speaker";
        await app.SeedChannelWithFilesOnDiskAsync(name);
        try
        {
            string folder;
            await using (var context = app.OpenDatabase())
                folder = (await context.Channels.SingleAsync(c => c.Name == name)).DownloadFolder!;
            await File.WriteAllTextAsync(Path.Combine(folder, "file name.mp4"), "video");
            await File.WriteAllTextAsync(Path.Combine(folder, "file name.info.json"),
                "{\"id\": \"addedscan01\", \"title\": \"A talk only on disk\", \"webpage_url\": \"https://www.youtube.com/watch?v=addedscan01\", \"upload_date\": \"20200102\"}");
            await app.RunAsync("vm", "run", "Subscriptions.Refresh");
            await app.RunAsync("wait", $"row:{name}", "--timeout", "30");

            await app.RunAsync("click", $"row:{name} >> Scan files of {name}");
            await app.RunAsync("wait", "text:1 files added as new videos", "--timeout", "60");

            await using (var context = app.OpenDatabase())
            {
                var added = await context.Videos.Include(v => v.Channel).SingleAsync(v => v.Url == "https://www.youtube.com/watch?v=addedscan01");
                added.Title.Should().Be("A talk only on disk");
                added.Channel!.Name.Should().Be(name);
                added.Status.Should().Be(DownloadStatus.Complete);
                added.UploadDate.Should().Be(new DateTime(2020, 1, 2));
            }

            await app.RunAsync("click", "Dismiss scan");
        }
        finally
        {
            await app.ForgetChannelAsync(name);
        }
    }

    [Fact]
    public async Task ScanAll_ShouldScanEveryChannelsFolder()
    {
        var finished = await app.SeedChannelWithFilesOnDiskAsync("Scanned by all");
        try
        {
            await app.RunAsync("vm", "run", "Subscriptions.Refresh");
            await app.RunAsync("wait", "row:Scanned by all", "--timeout", "30");

            await app.RunAsync("click", "button:Scan All");
            await app.RunAsync("wait", "text:Scan all:", "--timeout", "60");

            await using var context = app.OpenDatabase();
            (await context.Videos.SingleAsync(v => v.Url == "https://www.youtube.com/watch?v=scanfound01")).FilePath.Should().Be(finished);
            await app.RunAsync("click", "Dismiss scan");
        }
        finally
        {
            await app.ForgetChannelAsync("Scanned by all");
        }
    }

    [Fact]
    public async Task MisplacedVideos_ShouldMoveIntoTheChannelsFolderAfterAsking()
    {
        var (file, folder) = await app.SeedMisplacedVideoAsync("Misplaced speaker");
        try
        {
            await app.RunAsync("vm", "run", "Subscriptions.Refresh");
            const string more = "row:Misplaced speaker >> More actions for Misplaced speaker";
            const string move = "Move its videos into its folder…";

            // Cancelling moves nothing
            await app.RunAsync("menu", more, "More", move);
            await app.RunAsync("wait", "text:Misplaced speaker → " + folder + " (1)");
            await app.RunAsync("click", "button:Cancel");
            File.Exists(file).Should().BeTrue();

            await app.RunAsync("menu", more, "More", move);
            await app.RunAsync("click", "button:Move");
            await app.RunAsync("wait", "text:Moved 1 of 1 video(s).", "--timeout", "30");

            // The result, the log and its folder are one click away
            await app.RunAsync("click", "button:Open log folder");
            (await app.RunAsync("opened")).Should().Contain("logs");
            if (!AppFixture.IsVisible)
            {
                await app.RunAsync("click", "button:Copy result");
                (await app.RunAsync("clipboard")).Should().Contain("Moved 1 of 1 video(s).");
                await app.RunAsync("click", "button:Copy log");
                await AppFixture.EventuallyAsync(async () => (await app.RunAsync("clipboard")).StartsWith("Log: "), "the log is copied");
            }

            await app.RunAsync("click", "button:Close");

            var moved = Path.Combine(folder, Path.GetFileName(file));
            File.Exists(moved).Should().BeTrue();
            File.Exists(file).Should().BeFalse();
            Directory.Exists(Path.GetDirectoryName(file)).Should().BeFalse("the emptied folder is removed");
            await using var context = app.OpenDatabase();
            (await context.Videos.SingleAsync(v => v.Title == "Misplaced speaker talk")).FilePath.Should().Be(moved);

            // Nothing is left to move
            await app.RunAsync("menu", more, "More", move);
            await app.RunAsync("wait", "text:Misplaced speaker: nothing to move");
        }
        finally
        {
            await app.ForgetChannelAsync("Misplaced speaker");
        }
    }

    [Fact]
    public async Task CheckAll_ShouldGiveEachChannelItsOwnCheckToDownloadFrom()
    {
        await SubscribeAsync("https://www.youtube.com/@checkall", "Fake checkall");

        await app.RunAsync("click", "button:Check All", "--no-wait");
        await AppFixture.EventuallyAsync(
            async () => await app.RunAsync("get", "button:Check All", "enabled") == "yes", "the check is done", seconds: 60);

        // Nothing is queued by the check
        await using (var context = app.OpenDatabase())
            context.DownloadQueue.Count(q => q.Url.Contains("checkall")).Should().Be(0);

        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Terminal");
        // Each check writes to a terminal of the pool; with more channels than terminals a later check reuses the
        // terminal of an earlier one, so which channel's name is still shown depends on how many channels there are
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("text")).Contains("Check: ", StringComparison.Ordinal), "the checks wrote to a terminal");

        await app.RunAsync("click", "tab:Operations");
        var operations = await app.RunAsync("text");
        operations.Should().Contain("Check Fake checkall").And.Contain("Check Seeded channel").And.NotContain("Check All Subscriptions");
        await app.RunAsync("click", "row:Check Fake checkall >> Download All");
        await app.RunAsync("click", "tab:Downloads");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync("#QueueItemsControl")).Count(r => r.Contains("checkall")) == 3,
            "the videos found on the channel are queued from its check");
        await app.RunAsync("open", "subscriptions");
    }

    [Fact]
    public async Task Playlist_ShouldRememberItsVideos()
    {
        await SubscribeAsync("https://www.youtube.com/playlist?list=mylist", "Fake mylist", "Playlists");

        await app.RunAsync("click", "row:Fake mylist >> Check for new videos");
        await app.RunAsync("wait", "row:Fake mylist", "--value", "3 videos", "--timeout", "30");
        await app.RunAsync("click", "row:Fake mylist >> Enable Auto-download");
        await app.RunAsync("wait", "row:Fake mylist >> Disable Auto-download");
        await app.RunAsync("click", "row:Fake mylist >> Disable Auto-download");

        await app.RunAsync("menu", "row:Fake mylist >> More actions for Fake mylist", "View videos");
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync("#VideoListBox")).Length == 3, "the library shows the videos of the playlist");
        await app.RunAsync("click", "button:All Videos");

        await app.RunAsync("open", "subscriptions");
        await app.RunAsync("click", "tab:Playlists");
        await app.RunAsync("click", "Toggle List/Grid view");
        await app.RunAsync("wait", "row:Fake mylist >> View videos");
        await app.RunAsync("menu", "row:Fake mylist >> More actions for Fake mylist", "Unsubscribe");
        await app.RunAsync("wait", "row:Fake mylist", "--gone");
    }

    [Fact]
    public async Task AddDialog_WithSeveralUrls_ShouldAddThemAtOnceWithoutDuplicates()
    {
        try
        {
            await app.RunAsync("click", "+ Add");
            await app.RunAsync("type", "textbox:URL",
                "https://www.youtube.com/@pastedone\nhttps://www.youtube.com/@pastedtwo\nhttps://www.youtube.com/@seeded");
            await app.RunAsync("click", "button:Add Subscription");
            await app.RunAsync("wait", "text:2 added, 1 already subscribed", "--timeout", "30");
            await app.RunAsync("click", "expander:What happened to each URL");
            (await app.RunAsync("text")).Should().Contain("Already subscribed: Seeded channel");
            await app.RunAsync("click", "button:Close");
            await app.RunAsync("wait", "button:Add Subscription", "--gone");

            await app.RunAsync("wait", "row:Fake pastedone", "--timeout", "30");
            await app.RunAsync("wait", "row:Fake pastedtwo", "--timeout", "30");
            await using (var context = app.OpenDatabase())
            {
                (await context.Channels.CountAsync(c => c.Url == "https://www.youtube.com/@seeded")).Should().Be(1, "no duplicate");
                (await context.Channels.CountAsync(c => c.Url.Contains("@pasted"))).Should().Be(2);
            }

            // A new channel's folder can be opened before its first download, like one added alone
            await app.RunAsync("menu", "row:Fake pastedone >> More actions for Fake pastedone", "Open folder");
            (await app.RunAsync("opened")).Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            await app.ForgetChannelsAtAsync("@pasted");
        }
    }
}
