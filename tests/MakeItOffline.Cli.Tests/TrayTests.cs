using FluentAssertions;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Settings → Window and tray and → Notifications. In tests there is no tray icon and no OS notification; the app
/// records what it would have shown.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class TrayTests(AppFixture app) : IAsyncLifetime
{
    private const string Items = "#QueueItemsControl";

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.DismissNoticesAsync();
    }

    public async Task DisposeAsync()
    {
        await app.RunAsync("vm", "run", "Tray.ShowWindow");
        await AppFixture.EventuallyAsync(async () => (await app.RunAsync("status")).StartsWith("ready"), "the window is shown");
        await app.DismissNoticesAsync();
        await app.RunAsync("open", "settings", "General");
        await app.RunAsync("set", "Close to tray", "on");
        await app.RunAsync("set", "Download finished", "on");
        await app.RunAsync("set", "Only when the window is hidden or not focused", "on");
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        await app.RunAsync("home");
    }

    [Fact]
    public async Task TitleBar_ShouldMaximizeAndRestore()
    {
        if (!OperatingSystem.IsWindows())
            return;

        await app.RunAsync("click", "button:Maximize window");
        await app.RunAsync("wait", "button:Restore window");
        await app.RunAsync("click", "button:Restore window");
        await app.RunAsync("wait", "button:Maximize window");
    }

    [Fact]
    public async Task CloseToTray_ShouldKeepTheAppRunning_AndTheTrayShowsTheWindowAgain()
    {
        await app.RunAsync("open", "settings", "General");
        await app.RunAsync("set", "Close to tray", "on");
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        app.ReadSettings().Window.CloseToTray.Should().BeTrue();
        await app.RunAsync("home");

        if (OperatingSystem.IsWindows())
            await app.RunAsync("click", "button:Close window");
        else
            (await app.RunAsync("close")).Should().StartWith("Closed");
        (await app.RunAsync("status")).Should().Be("starting", "the window is hidden, the app still answers");
        (await app.RunAsync("vm", "get", "Tray.LastNotification")).Should().Contain("Still running in the tray");
        app.ReadSettings().Window.TrayNoticeShown.Should().BeTrue("the notice is shown once");

        await app.RunAsync("vm", "run", "Tray.ShowHideWindow");
        await AppFixture.EventuallyAsync(async () => (await app.RunAsync("status")).StartsWith("ready"), "the tray shows the window");

        await app.RunAsync("vm", "run", "Tray.OpenDownloadsFolder");
        var opened = await app.RunAsync("opened");
        await using var context = app.OpenDatabase();
        var channelFolders = context.Channels.Select(c => c.DownloadFolder).ToList();
        var expected = MakeItOffline.Avalonia.ViewModels.SubscriptionsViewModel.LibraryFolder(
            channelFolders, app.Downloads, MakeItOffline.Avalonia.Services.Import.TartubeLocator.FindDataDirectory());
        opened.Should().Be(expected);
    }

    [Fact]
    public async Task AFinishedDownload_ShouldBeAnOsNotification_UnlessItsSwitchIsOff()
    {
        await app.RunAsync("open", "settings", "General");
        await app.RunAsync("set", "Only when the window is hidden or not focused", "off");
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        await app.RunAsync("home");

        await DownloadAsync("notify00001");
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("vm", "get", "Tray.LastNotification")).Contains("Fake video notify00001"),
            "the finished download is notified", 30, () => app.RunAsync("vm", "get", "Tray.LastNotification"));
        (await app.RunAsync("vm", "get", "Tray.LastNotification")).Should().Contain("Download finished");

        await app.RunAsync("open", "settings", "General");
        await app.RunAsync("set", "Download finished", "off");
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        await app.RunAsync("home");
        var count = await app.RunAsync("vm", "get", "Tray.NotificationCount");

        await DownloadAsync("notify00002");
        await Task.Delay(TimeSpan.FromSeconds(6));
        (await app.RunAsync("vm", "get", "Tray.NotificationCount")).Should().Be(count, "Download finished is switched off");
        (await app.RunAsync("vm", "get", "Tray.LastNotification")).Should().NotContain("notify00002");
    }

    private async Task DownloadAsync(string id)
    {
        await app.RunAsync("open", "queue");
        await app.RunAsync("click", "tab:Downloads");
        await app.RunAsync("click", "Add multiple URLs");
        await app.RunAsync("type", "textbox:URLs", $"https://www.youtube.com/watch?v={id}");
        await app.RunAsync("click", "button:Add All");
        await app.RunAsync("click", "Start queue");
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("rows", Items)).Split('\n').Any(l => l.Contains(id) && l.Contains("Complete")),
            $"{id} is downloaded", 60);
        await app.RunAsync("vm", "run", "Queue.ClearAll");
        await app.RunAsync("home");
    }
}
