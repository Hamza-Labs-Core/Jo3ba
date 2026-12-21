using FluentAssertions;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Header, dialogs, scanner, importer and status bar.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class ToolTests(AppFixture app) : IAsyncLifetime
{
    public async Task InitializeAsync() => await app.RunAsync("home");

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("Queue", "Queue & Operations")]
    [InlineData("Subscriptions", "new today")]
    [InlineData("Library", "Per page:")]
    public async Task Tabs_ShouldLeadToTheirPage(string tab, string text)
    {
        await app.RunAsync("open", tab == "Library" ? "queue" : "library");
        await app.RunAsync("click", $"button:{tab}");
        await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text")).Contains(text), $"{tab} is shown");
        (await app.FailAsync("click", $"button:{tab}")).Should().Contain("cannot be used now");
    }

    [Fact]
    public async Task AddDownload_ShouldPutTheVideoInTheQueue()
    {
        await app.RunAsync("click", "Add Download");
        await app.RunAsync("fill", "textbox:URL=https://www.youtube.com/watch?v=header00001");
        await app.RunAsync("click", "button:Download");

        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("wait", "#QueueItemsControl", "--value", "header00001");
    }

    [Fact]
    public async Task About_ShouldShowTheVersionAndOpenTheProject()
    {
        (await app.RunAsync("menu", "More options")).Should().Contain("View Logs").And.Contain("About").And.Contain("Exit");
        await app.RunAsync("menu", "More options", "About");
        (await app.RunAsync("text")).Should().Contain($"Version {AppUpdateService.GetInformationalAppVersion()}").And.Contain("yt-dlp");

        var link = (await app.RunAsync("tree")).Split('\n').First(l => l.Contains("GitHub")).Split('"')[1];
        await app.RunAsync("click", link);
        (await app.RunAsync("opened")).Should().Contain("github.com");
        await app.RunAsync("click", "button:Close");
    }

    [Fact]
    public async Task ViewLogs_ShouldDefaultToShareableFilterAndOpenTheFolder()
    {
        var folder = Path.Combine(app.Root, "Local", "Jo3ba", "logs");
        var file = Path.Combine(folder, "downloader-test.log");
        await File.WriteAllTextAsync(file, "first stage\nsecond stage\n");
        await app.RunAsync("menu", "More options", "View Logs");
        try
        {
            await app.RunAsync("wait", "#LogText", "--value", "app-");
            await app.RunAsync("set", "combobox:Log source", "Full log");
            await app.RunAsync("wait", "#LogText", "--value", "jo3ba-");
            await app.RunAsync("set", "combobox:Log source", "Downloader log");
            await app.RunAsync("wait", "#LogText", "--value", "first stage");
            await app.RunAsync("type", "#LogFilter", "SECOND");
            await AppFixture.EventuallyAsync(async () =>
                (await app.RunAsync("get", "#LogText")).Trim() == "second stage", "only matching lines are shown");
            await File.AppendAllTextAsync(file, "second attempt\n");
            await app.RunAsync("click", "button:Refresh");
            await app.RunAsync("wait", "#LogText", "--value", "second attempt");
            await app.RunAsync("click", "button:Open log folder");
            (await app.RunAsync("opened")).Should().Contain("logs");
        }
        finally
        {
            await app.RunAsync("click", "button:Close");
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Scanner_ShouldFindFilesOnDisk()
    {
        await app.RunAsync("open", "scanner");
        await app.RunAsync("pick", app.Downloads);
        await app.RunAsync("click", "button:Browse...");
        (await app.RunAsync("get", "textbox:Folder to scan")).Should().Be(app.Downloads);

        await app.RunAsync("click", "button:Start Scan", "--no-wait");
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("text")).Contains("Scan Complete"), "the scan is complete", seconds: 60);
        await app.RunAsync("click", "button:Close");
    }

    [Fact]
    public async Task Import_ShouldGoThroughTheWizard()
    {
        await app.RunAsync("click", "Import from Tartube");
        (await app.RunAsync("windows")).Should().Contain("Import from Tartube");
        (await app.FailAsync("click", "button:Queue", "--window", "Jo3ba")).Should().Contain("must be closed first");

        var file = Path.Combine(app.Root, "not-a-database.json");
        await File.WriteAllTextAsync(file, "{}");
        await app.RunAsync("pick", file);
        await app.RunAsync("click", "button:Browse...");
        (await app.RunAsync("get", "textbox:Tartube Database File")).Should().Be(file);
        await app.RunAsync("click", "button:Close");
        (await app.RunAsync("windows")).Should().NotContain("Import from Tartube");
    }

    [Fact]
    public async Task StatusBar_ShouldExpandAndCollapse()
    {
        var bar = (await app.RunAsync("tree")).Split('\n').Last(l => l.Contains("button")).Trim().Split(' ')[0];
        var before = (await app.RunAsync("text")).Length;
        await app.RunAsync("click", bar);
        (await app.RunAsync("text")).Length.Should().BeGreaterThan(before);
        bar = (await app.RunAsync("tree")).Split('\n').First(l => l.Contains("Click to expand") || l.Contains("Ready") || l.Contains("active")).Trim().Split(' ')[0];
        await app.RunAsync("click", bar);
    }

    [Fact]
    public async Task Welcome_ShouldRememberItsChoices()
    {
        await app.RunAsync("open", "welcome");
        await app.RunAsync("check", "Don't show this welcome screen again");
        await app.RunAsync("click", "button:Get Started");
        app.ReadSettings().HasShownWelcomeScreen.Should().BeTrue();
        await app.TryRunAsync("close", "Welcome");
    }

    [Fact]
    public async Task Error_ShouldShowDetailsAndCopyThem()
    {
        await app.RunAsync("open", "error");
        await app.RunAsync("click", "expander:Technical Details");
        (await app.RunAsync("text")).Should().Contain("No details");
        if (!AppFixture.IsVisible)
        {
            // A visible application shares the clipboard with whoever is watching
            await app.RunAsync("click", "button:Copy Error");
            (await app.RunAsync("clipboard")).Should().Contain("example error");
        }

        await app.RunAsync("click", "button:Close");
    }

    [Fact]
    public async Task Clipboard_ShouldOfferCopiedVideos()
    {
        await app.RunAsync("open", "settings", "General");
        var watching = (await app.RunAsync("get", "Watch the clipboard for video links")).Trim();
        await app.RunAsync("set", "Watch the clipboard for video links", "on");
        (await app.RunAsync("get", "Hide the notice after")).Should().NotBeNullOrWhiteSpace();
        await app.RunAsync("set", "Watch the clipboard for video links", "off");
        await app.RunAsync("wait", "Hide the notice after", "--gone");
        await app.RunAsync("set", "Watch the clipboard for video links", watching);
        await app.RunAsync("home");
    }

    [Fact]
    public async Task ThemeAndLayoutSettings_ShouldApplyAndPersist()
    {
        await app.RunAsync("open", "settings", "General");
        try
        {
            await app.RunAsync("set", "combobox:Theme", "Deep Ocean");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("get", "combobox:Theme")).Contains("Deep Ocean"),
                "General settings show Deep Ocean");
            app.ReadSettings().Theme.Should().Be("DeepOcean");

            await app.RunAsync("set", "Layout style", "Archival Deck (B)");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("get", "Layout style")).Contains("Archival Deck"),
                "General settings show Archival Deck");
            app.ReadSettings().UiLayout.Should().Be("ArchivalDeck");

            await app.RunAsync("set", "Layout style", "Three-Pane Studio (C)");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("get", "Layout style")).Contains("Studio"),
                "General settings show Studio");
            app.ReadSettings().UiLayout.Should().Be("Studio");
        }
        finally
        {
            await app.TryRunAsync("set", "combobox:Theme", "Classic Dark");
            await app.TryRunAsync("set", "Layout style", "Cinema Vault (A)");
            await app.TryRunAsync("home");
        }
    }

    [Fact]
    public async Task RepairSplitDownloads_ShouldFindSplitPairsAndCloseCleanly()
    {
        var splitDir = Path.Combine(app.Downloads, "_e2e_split_test");
        Directory.CreateDirectory(splitDir);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(splitDir, "Split Demo.f137.mp4"), new byte[2048]);
            await File.WriteAllBytesAsync(Path.Combine(splitDir, "Split Demo.f140.m4a"), new byte[1024]);

            await app.RunAsync("click", "button:Tools");
            await app.RunAsync("click", "menuitem:Repair Split");
            await app.RunAsync("wait", "button:Scan Folders", "--timeout", "30");
            var beforeScanText = await app.RunAsync("text");
            beforeScanText.Should().NotContain("Split Demo", "opening Repair Split should not auto-scan before the user clicks Scan Folders");

            await app.RunAsync("click", "button:Scan Folders");
            await app.RunAsync("wait", "text:Split Demo", "--timeout", "30");
            var text = await app.RunAsync("text");
            text.Should().Contain("Split Demo");
            text.Should().Contain("Repair Selected (1)");
            await app.RunAsync("click", "button:Close");
        }
        finally
        {
            try
            {
                if (Directory.Exists(splitDir))
                    Directory.Delete(splitDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public async Task AppShortcuts_ShouldNavigateAndOpenAndDismissAddDownload()
    {
        await app.RunAsync("press", "Ctrl+D2");
        await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text")).Contains("Queue & Operations"), "Ctrl+2 opens Queue");

        await app.RunAsync("press", "Ctrl+D3");
        await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text")).Contains("new today"), "Ctrl+3 opens Subscriptions");

        await app.RunAsync("press", "Ctrl+D1");
        await AppFixture.EventuallyAsync(async () => (await app.RunAsync("text")).Contains("Per page:"), "Ctrl+1 returns to Library");

        await app.RunAsync("press", "Ctrl+N");
        await app.RunAsync("wait", "textbox:URL");
        await app.RunAsync("press", "Escape");
        await app.RunAsync("wait", "textbox:URL", "--gone");
    }
}
