using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

[Collection(SqlitePoolCollection.Name)]
public class InitializationServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _settingsPath;

    public InitializationServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "InitService", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, true);
            }
            catch
            {
                // Ignore best-effort cleanup
            }
        }
    }

    [Fact]
    public async Task WorkAfterTheStart_ShouldRunOneStepAfterTheOther_AndGoOnAfterAFailure()
    {
        var log = new System.Collections.Generic.List<string>();
        Func<Task> Step(string name) => async () =>
        {
            log.Add($"{name} starts");
            await Task.Delay(20);
            log.Add($"{name} ends");
        };

        await InitializationService.RunAfterStartAsync(
            [("a", Step("a")), ("fail", () => throw new InvalidOperationException("no")), ("b", Step("b"))], TimeSpan.Zero);

        Assert.Equal(["a starts", "a ends", "b starts", "b ends"], log);
    }

    [Fact]
    public async Task InitializeAsync_WithMinimalServices_ShouldCompleteAllStepsAndUpdateSplash()
    {
        var splash = new SplashViewModel();
        var services = new ServiceCollection();
        services.AddSingleton(new SettingsService(_settingsPath));
        var provider = services.BuildServiceProvider();

        var initService = new InitializationService(splash, provider);

        await initService.InitializeAsync();

        splash.IsLoading.Should().BeFalse();
        splash.StatusMessage.Should().Be("Ready");
        splash.ProgressText.Should().Be("100%");
        splash.ProgressValue.Should().Be(splash.ProgressMaximum);
    }

    [Fact]
    public async Task InitializeAsync_WhenAutoUpdateEnabledAndUpdateSucceeds_ShouldAutoUpdateAndNotifySuccess()
    {
        var splash = new SplashViewModel();
        var settingsService = new SettingsService(_settingsPath);
        var settings = new AppSettings
        {
            MaxConcurrentDownloads = 4,
            Update = new UpdateSettings
            {
                CheckForUpdatesOnStartup = true,
                AutoUpdateYtDlp = true
            }
        };

        var mockUpdate = new Mock<IUpdateService>();
        mockUpdate.Setup(u => u.CheckYtDlpUpdateAsync()).ReturnsAsync(new UpdateCheckResult
        {
            UpdateAvailable = true,
            CurrentVersion = "2025.01.01",
            LatestVersion = "2026.11.01"
        });
        mockUpdate.Setup(u => u.UpdateYtDlpAsync(null)).ReturnsAsync(true);

        var mockNotify = new Mock<INotificationService>();
        var mockClipboard = new Mock<IClipboardMonitorService>();
        var mockQueue = new Mock<IDownloadQueueManager>();

        var services = new ServiceCollection();
        services.AddSingleton(settingsService);
        services.AddSingleton(settings);
        services.AddSingleton(mockUpdate.Object);
        services.AddSingleton(mockNotify.Object);
        services.AddSingleton(mockClipboard.Object);
        services.AddSingleton(mockQueue.Object);

        var initService = new InitializationService(splash, services.BuildServiceProvider());

        await initService.InitializeAsync();

        splash.IsLoading.Should().BeFalse();
        mockUpdate.Verify(u => u.CheckYtDlpUpdateAsync(), Times.Once);
        mockUpdate.Verify(u => u.UpdateYtDlpAsync(null), Times.Once);
        mockNotify.Verify(n => n.ShowInfo("Updating yt-dlp", It.Is<string>(s => s.Contains("2026.11.01")), It.IsAny<int>()), Times.Once);
        mockNotify.Verify(n => n.ShowSuccess("yt-dlp Updated", It.Is<string>(s => s.Contains("2026.11.01")), It.IsAny<int>()), Times.Once);
        mockClipboard.Verify(c => c.StartMonitoringAsync(), Times.Once);
        File.Exists(_settingsPath).Should().BeTrue();
    }

    [Fact]
    public async Task InitializeAsync_WhenAutoUpdateFails_ShouldNotifyWarningAndStillComplete()
    {
        var splash = new SplashViewModel();
        var settings = new AppSettings
        {
            Update = new UpdateSettings
            {
                CheckForUpdatesOnStartup = true,
                AutoUpdateYtDlp = true
            }
        };

        var mockUpdate = new Mock<IUpdateService>();
        mockUpdate.Setup(u => u.CheckYtDlpUpdateAsync()).ReturnsAsync(new UpdateCheckResult
        {
            UpdateAvailable = true,
            CurrentVersion = "2025.01.01",
            LatestVersion = "2026.11.01"
        });
        mockUpdate.Setup(u => u.UpdateYtDlpAsync(null)).ReturnsAsync(false);

        var mockNotify = new Mock<INotificationService>();

        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddSingleton(mockUpdate.Object);
        services.AddSingleton(mockNotify.Object);

        var initService = new InitializationService(splash, services.BuildServiceProvider());

        await initService.InitializeAsync();

        splash.IsLoading.Should().BeFalse();
        mockNotify.Verify(n => n.ShowWarning("Update Failed", It.IsAny<string>(), It.IsAny<int>()), Times.Once);
    }

    [Fact]
    public async Task InitializeAsync_WhenAutoUpdateDisabledAndUpdateAvailable_ShouldShowUpdateNotificationWithWorkingCallback()
    {
        var splash = new SplashViewModel();
        var settings = new AppSettings
        {
            Update = new UpdateSettings
            {
                CheckForUpdatesOnStartup = true,
                AutoUpdateYtDlp = false
            }
        };

        var mockUpdate = new Mock<IUpdateService>();
        mockUpdate.Setup(u => u.CheckYtDlpUpdateAsync()).ReturnsAsync(new UpdateCheckResult
        {
            UpdateAvailable = true,
            CurrentVersion = "2025.01.01",
            LatestVersion = "2026.11.01"
        });
        mockUpdate.SetupSequence(u => u.UpdateYtDlpAsync(null))
            .ReturnsAsync(true)
            .ReturnsAsync(false);

        var successNotified = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var errorNotified = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        Action? capturedCallback = null;
        var mockNotify = new Mock<INotificationService>();
        mockNotify.Setup(n => n.ShowUpdate(
                "yt-dlp Update Available",
                It.IsAny<string>(),
                It.IsAny<Action>(),
                "Update Now"))
            .Callback<string, string, Action, string>((_, _, action, _) => capturedCallback = action);
        mockNotify.Setup(n => n.ShowSuccess("yt-dlp Updated", It.IsAny<string>(), It.IsAny<int>()))
            .Callback(() => successNotified.TrySetResult(true));
        mockNotify.Setup(n => n.ShowError("Update Failed", It.IsAny<string>(), It.IsAny<int>()))
            .Callback(() => errorNotified.TrySetResult(true));

        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddSingleton(mockUpdate.Object);
        services.AddSingleton(mockNotify.Object);

        var initService = new InitializationService(splash, services.BuildServiceProvider());

        await initService.InitializeAsync();

        capturedCallback.Should().NotBeNull();

        // Trigger callback once for success, once for failure
        capturedCallback!();
        await TestWait.ForAsync(successNotified.Task);

        capturedCallback!();
        await TestWait.ForAsync(errorNotified.Task);

        mockNotify.Verify(n => n.ShowSuccess("yt-dlp Updated", It.IsAny<string>(), It.IsAny<int>()), Times.Once);
        mockNotify.Verify(n => n.ShowError("Update Failed", It.IsAny<string>(), It.IsAny<int>()), Times.Once);
    }

    [Fact]
    public async Task InitializeAsync_WhenUpdateCheckFailsOrAlreadyUpToDate_ShouldContinueGracefully()
    {
        var splash = new SplashViewModel();
        var settings = new AppSettings
        {
            Update = new UpdateSettings { CheckForUpdatesOnStartup = true }
        };

        var mockUpdate = new Mock<IUpdateService>();
        mockUpdate.Setup(u => u.CheckYtDlpUpdateAsync()).ReturnsAsync(new UpdateCheckResult
        {
            ErrorMessage = "Network unreachable"
        });

        var mockNotify = new Mock<INotificationService>();
        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddSingleton(mockUpdate.Object);
        services.AddSingleton(mockNotify.Object);

        var initService = new InitializationService(splash, services.BuildServiceProvider());

        await initService.InitializeAsync();

        splash.IsLoading.Should().BeFalse();
        mockNotify.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task InitializeAsync_WhenNonCriticalBackgroundServiceThrows_ShouldLogAndContinue()
    {
        var splash = new SplashViewModel();
        var mockClipboard = new Mock<IClipboardMonitorService>();
        mockClipboard.Setup(c => c.StartMonitoringAsync()).ThrowsAsync(new InvalidOperationException("Clipboard unavailable"));

        var services = new ServiceCollection();
        services.AddSingleton(mockClipboard.Object);

        var initService = new InitializationService(splash, services.BuildServiceProvider());

        await initService.InitializeAsync();

        splash.IsLoading.Should().BeFalse();
        splash.StatusMessage.Should().Be("Ready");
    }

    [Fact]
    public async Task InitializeAsync_WhenCriticalStepFails_ShouldThrowInitializationException()
    {
        var splash = new SplashViewModel();
        var mockProvider = new Mock<IServiceProvider>();
        mockProvider.Setup(p => p.GetService(typeof(SettingsService)))
            .Throws(new InvalidOperationException("Corrupted settings provider"));

        var initService = new InitializationService(splash, mockProvider.Object);

        Func<Task> act = () => initService.InitializeAsync();

        var ex = await act.Should().ThrowAsync<InitializationException>();
        ex.Which.Message.Should().Contain("Loading configuration");
        ex.Which.InnerException.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public void InitializationException_ShouldSupportMessageOnlyConstructor()
    {
        var ex = new InitializationException("Startup failed");

        ex.Message.Should().Be("Startup failed");
        ex.InnerException.Should().BeNull();
    }

    [Fact]
    public async Task InitializeAsync_ShouldPrepareTheBackupBeforeTheDatabaseIsOpened()
    {
        var databasePath = Path.Combine(_tempDir, "makeitoffline.db");
        var existedWhenPrepared = (bool?)null;
        var scheduled = new TaskCompletionSource();
        var backups = new Mock<IBackupService>();
        backups.Setup(b => b.PrepareDatabaseAsync(It.IsAny<System.Threading.CancellationToken>()))
            .Callback(() => existedWhenPrepared = File.Exists(databasePath))
            .ReturnsAsync(new StartupBackupReport(null, null));
        backups.Setup(b => b.RunScheduledBackupAsync(It.IsAny<System.Threading.CancellationToken>()))
            .Callback(() => scheduled.TrySetResult())
            .ReturnsAsync((BackupResult?)null);
        var services = new ServiceCollection();
        services.AddSingleton(new SettingsService(_settingsPath));
        services.AddSingleton(new DatabaseService(databasePath));
        services.AddSingleton(backups.Object);

        await new InitializationService(new SplashViewModel(), services.BuildServiceProvider()).InitializeAsync();

        existedWhenPrepared.Should().BeFalse("the backup and restore run before the database is created or migrated");
        File.Exists(databasePath).Should().BeTrue();
        await scheduled.Task.WaitAsync(TestWait.Timeout);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task InitializeAsync_WhenTheSchemaWouldChange_ShouldKeepABackupOfTheDatabaseBeforeIt()
    {
        var databasePath = Path.Combine(_tempDir, "makeitoffline.db");
        await new DatabaseService(databasePath).InitializeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "ALTER TABLE Channels DROP COLUMN DownloadFolder";
            await command.ExecuteNonQueryAsync();
        }

        var settings = new AppSettings();
        var folder = Path.Combine(_tempDir, "backups");
        var backups = new BackupService(settings, new Mock<ILoggerService>().Object, databasePath, folder, null);
        var services = new ServiceCollection();
        services.AddSingleton(new SettingsService(_settingsPath));
        services.AddSingleton(new DatabaseService(databasePath));
        services.AddSingleton<IBackupService>(backups);

        await new InitializationService(new SplashViewModel(), services.BuildServiceProvider()).InitializeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var before = Directory.GetFiles(folder, "*-before-schema-change.db").Should().ContainSingle().Subject;
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={before};Pooling=False;Mode=ReadOnly"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Channels') WHERE name = 'DownloadFolder'";
            Convert.ToInt32(await command.ExecuteScalarAsync()).Should().Be(0, "the backup is from before the repair");
        }
    }

    [Fact]
    public void ReportStartupBackup_ShouldTellTheUserAboutARestoreAndAFailedBackup()
    {
        var notifications = new Mock<INotificationService>();
        var shown = new System.Collections.Generic.List<AppNotification>();
        notifications.Setup(n => n.ShowEvent(MakeItOffline.Avalonia.Services.DesktopNotifications.AppEvent.BackupFailed,
                It.IsAny<AppNotification>(), It.IsAny<bool>(), It.IsAny<string?>()))
            .Callback<MakeItOffline.Avalonia.Services.DesktopNotifications.AppEvent, AppNotification, bool, string?>((_, n, _, _) => shown.Add(n));

        InitializationService.ReportStartupBackup(
            new StartupBackupReport(
                BackupResult.Failed("The backup could not replace the library, so your library was not changed: locked"),
                BackupResult.Failed("The backup failed: disk full")),
            notifications.Object);

        shown.Should().HaveCount(2);
        // Errors carry Copy / Copy log / Open log folder, and also show as an OS notification when allowed
        shown.Should().OnlyContain(n => n.Type == NotificationType.Error && n.HasLogActions && n.Details != null);
        shown[0].Title.Should().Be("Restore Failed");
        shown[0].Message.Should().Contain("your library was not changed").And.Contain("Settings → Library & storage");
        shown[1].Title.Should().Be("Backup Failed");
    }

    [Fact]
    public void ReportStartupBackup_ShouldConfirmARestore()
    {
        var notifications = new Mock<INotificationService>();

        InitializationService.ReportStartupBackup(
            new StartupBackupReport(new BackupResult(true, "Restored the library from the backup (1 channels, 2 videos)."), null),
            notifications.Object);

        notifications.Verify(n => n.ShowSuccess("Library Restored", It.Is<string>(m => m.Contains("Restored")), 15), Times.Once);
    }

    [Fact]
    public async Task WorkThatHangs_ShouldNotHoldUpTheStart()
    {
        var hangs = new TaskCompletionSource();

        await InitializationService.WithoutHoldingUpStartAsync(hangs.Task, "test", TimeSpan.FromMilliseconds(20)).WaitAsync(TimeSpan.FromSeconds(20));

        hangs.Task.IsCompleted.Should().BeFalse();
    }
}
