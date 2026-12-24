using System.Collections.ObjectModel;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

[Collection("SystemShell")]
public sealed class TrayViewModelTests
{
    private readonly ObservableCollection<DownloadItem> _items = [];
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly Mock<ITrayHost> _host = new();
    private readonly AppSettings _settings = new();

    public TrayViewModelTests()
    {
        _queue.SetupGet(q => q.QueueItems).Returns(_items);
        _host.Setup(h => h.CheckAllSubscriptionsAsync()).Returns(Task.CompletedTask);
    }

    private TrayViewModel Create() => new(_queue.Object, _settings, _host.Object);

    [Fact]
    public void ToolTip_ShouldCountDownloadingAndQueued()
    {
        var tray = Create();
        tray.ToolTipText.Should().Be("Jo3ba — no downloads");

        _items.Add(new DownloadItem { Url = "a", Status = DownloadStatus.Downloading });
        _items.Add(new DownloadItem { Url = "b", Status = DownloadStatus.Queued });
        var waiting = new DownloadItem { Url = "c", Status = DownloadStatus.Queued };
        _items.Add(waiting);
        tray.ToolTipText.Should().Be("Jo3ba — 1 downloading, 2 queued");

        waiting.Status = DownloadStatus.Downloading;
        tray.ToolTipText.Should().Be("Jo3ba — 2 downloading, 1 queued");
    }

    [Fact]
    public async Task Commands_ShouldPauseResumeAndCheckAll()
    {
        var tray = Create();

        await tray.PauseAllCommand.ExecuteAsync(null);
        await tray.ResumeAllCommand.ExecuteAsync(null);
        await tray.CheckAllSubscriptionsCommand.ExecuteAsync(null);

        _queue.Verify(q => q.PauseAllAsync(), Times.Once);
        _queue.Verify(q => q.ResumeAllAsync(), Times.Once);
        _host.Verify(h => h.CheckAllSubscriptionsAsync(), Times.Once);
    }

    [Fact]
    public async Task DownloadAll_ShouldLetTheQueueGoOn_AndDownloadEverySubscription_AndStopShouldEndBoth()
    {
        _host.Setup(h => h.DownloadAllSubscriptionsAsync()).Returns(Task.CompletedTask);
        var tray = Create();

        await tray.DownloadAllCommand.ExecuteAsync(null);
        _queue.Verify(q => q.ResumeAllAsync(), Times.Once);
        _host.Verify(h => h.DownloadAllSubscriptionsAsync(), Times.Once);

        await tray.StopCommand.ExecuteAsync(null);
        _host.Verify(h => h.StopChecks(), Times.Once);
        _queue.Verify(q => q.PauseAllAsync(), Times.Once);
    }

    [Fact]
    public void ShowHide_ShouldToggleTheWindow_AndQuitShouldQuit()
    {
        var tray = Create();
        _host.SetupGet(h => h.IsWindowVisible).Returns(true);
        tray.ShowHideWindowCommand.Execute(null);
        _host.Verify(h => h.HideWindow(), Times.Once);

        _host.SetupGet(h => h.IsWindowVisible).Returns(false);
        tray.ShowHideWindowCommand.Execute(null);
        _host.Verify(h => h.ShowWindow(null), Times.Once);

        tray.AddDownloadCommand.Execute(null);
        _host.Verify(h => h.ShowAddDownload(), Times.Once);
        tray.QuitCommand.Execute(null);
        _host.Verify(h => h.Quit(), Times.Once);
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    public void CloseToTray_ShouldNeedTheSettingTheIconAndATray(bool closeToTray, bool showIcon, bool trayAvailable, bool expected)
    {
        var before = TrayViewModel.IsTrayAvailable;
        try
        {
            _settings.Window.CloseToTray = closeToTray;
            _settings.Window.MinimizeToTray = closeToTray;
            _settings.Window.ShowTrayIcon = showIcon;
            TrayViewModel.IsTrayAvailable = trayAvailable;

            var tray = Create();

            tray.ShouldHideOnClose.Should().Be(expected);
            tray.ShouldHideOnMinimize.Should().Be(expected);
        }
        finally
        {
            TrayViewModel.IsTrayAvailable = before;
        }
    }

    [Fact]
    public void OpenDownloadsFolder_ShouldOpenTheAppsDownloadFolder()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MakeItOfflineTests", "tray-downloads");
        _settings.DownloadFolder = folder;
        var suppressed = SystemShell.IsSuppressed;
        SystemShell.IsSuppressed = true;
        try
        {
            Create().OpenDownloadsFolderCommand.Execute(null);
            SystemShell.LastOpened.Should().Be(folder);
        }
        finally
        {
            SystemShell.IsSuppressed = suppressed;
        }
    }

    [Fact]
    public void WindowSettings_CloseToTray_ShouldDefaultToTrue()
    {
        var defaults = new WindowSettings();
        defaults.ShowTrayIcon.Should().BeTrue();
        defaults.CloseToTray.Should().BeTrue();
    }

    [Fact]
    public void SettingsService_Migrate_ShouldEnableCloseToTrayOnceAndRespectExplicitOptOut()
    {
        var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MakeItOfflineTests", "tray-migrate-" + System.Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(tempDir);
        var path = System.IO.Path.Combine(tempDir, "settings.json");
        try
        {
            // Legacy settings file from before CloseToTray defaulted to true
            System.IO.File.WriteAllText(path, """
            {
              "Window": {
                "ShowTrayIcon": true,
                "MinimizeToTray": false,
                "CloseToTray": false,
                "TrayNoticeShown": false
              }
            }
            """);

            var service = new SettingsService(path);
            service.Settings.Window.CloseToTray.Should().BeTrue("legacy settings inherit CloseToTray = true once");
            service.Settings.Window.CloseToTrayDefaultApplied.Should().BeTrue();

            // User explicitly turns CloseToTray off and saves
            service.Settings.Window.CloseToTray = false;
            service.SaveSettings();

            var reloaded = new SettingsService(path);
            reloaded.Settings.Window.CloseToTray.Should().BeFalse("explicit opt-out must be respected on reload");
            reloaded.Settings.Window.CloseToTrayDefaultApplied.Should().BeTrue();
        }
        finally
        {
            if (System.IO.Directory.Exists(tempDir))
                try { System.IO.Directory.Delete(tempDir, true); } catch { }
        }
    }
}
