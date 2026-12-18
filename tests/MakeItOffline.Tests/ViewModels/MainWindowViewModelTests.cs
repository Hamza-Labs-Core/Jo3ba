using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Tests.ViewModels;

[Collection(SqlitePoolCollection.Name)]
public class MainWindowViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;
    private readonly string _settingsPath;
    private readonly string _downloadDir;
    private readonly TestSqliteDbContextFactory _contextFactory;
    private readonly VideoRepository _videoRepository;
    private readonly ChannelRepository _channelRepository;
    private readonly PlaylistRepository _playlistRepository;
    private readonly SettingsService _settingsService;
    private readonly Mock<IDownloadQueueManager> _mockQueueManager;
    private readonly BackgroundJobService _backgroundJobService;
    private readonly FakeYtDlpRunner _fakeRunner;

    public MainWindowViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "MainWindowVM", Guid.NewGuid().ToString("N"));
        _downloadDir = Path.Combine(_tempDir, "downloads");
        Directory.CreateDirectory(_downloadDir);

        _dbPath = Path.Combine(_tempDir, "test.db");
        _settingsPath = Path.Combine(_tempDir, "settings.json");

        _contextFactory = new TestSqliteDbContextFactory(_dbPath);
        using (var db = _contextFactory.CreateDbContext())
        {
            db.Database.EnsureCreated();
        }

        _videoRepository = new VideoRepository(_contextFactory);
        _channelRepository = new ChannelRepository(_contextFactory);
        _playlistRepository = new PlaylistRepository(_contextFactory);

        _settingsService = new SettingsService(_settingsPath);
        _settingsService.Settings.DownloadFolder = _downloadDir;

        _mockQueueManager = new Mock<IDownloadQueueManager>();
        _mockQueueManager.SetupGet(m => m.QueueItems).Returns(new ObservableCollection<DownloadItem>());
        _mockQueueManager.Setup(m => m.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics());

        _backgroundJobService = new BackgroundJobService();
        _fakeRunner = new FakeYtDlpRunner();
    }

    private MainWindowViewModel CreateViewModel(FakeYtDlpRunner? runner = null)
    {
        return new MainWindowViewModel(
            _contextFactory,
            _videoRepository,
            _settingsService,
            _channelRepository,
            _playlistRepository,
            _mockQueueManager.Object,
            _backgroundJobService,
            runner ?? _fakeRunner);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, true);
            }
            catch
            {
                // Ignore best-effort cleanup issues on locked temp handles
            }
        }
    }

    [Fact]
    public void ManagedVpnRoutes_ShouldBeANewListAfterAChange_SoTheSettingsListShowsImportsAfterARemove()
    {
        var viewModel = CreateViewModel();
        var empty = viewModel.ManagedVpnRoutes;

        // The gateway manager adds to the settings list in place, as an import does after the last one was removed
        viewModel.Settings.ManagedVpnRoutes.Add(new ManagedVpnRoute { Name = "one" });

        viewModel.ManagedVpnRoutes.Should().NotBeSameAs(empty, "a binding skips a list it already has");
        viewModel.ManagedVpnRoutes.Select(r => r.Name).Should().Equal("one");
        empty.Should().BeEmpty();
    }

    [Fact]
    public void SponsorBlock_AfterSettingsAreCopiedIn_ShouldWriteIntoTheCurrentDownloadSettings()
    {
        var viewModel = CreateViewModel();
        _ = viewModel.SponsorBlock;

        // Saving copies the saved values into the same settings object, download settings included
        viewModel.Settings.CopyFrom(new AppSettings());
        viewModel.SponsorBlock.SelectedMode = MakeItOffline.Avalonia.ViewModels.Settings.SponsorBlockOptions.RemoveLabel;

        viewModel.Settings.Download.SponsorBlockMode.Should().Be(SponsorBlockMode.Remove);
    }

    [Fact]
    public async Task UpdateYtDlp_ShouldUpdateAndShowTheNewVersion()
    {
        var viewModel = CreateViewModel();
        viewModel.Settings.Update.InstalledYtDlpVersion = "2025.01.01";
        var updater = new Mock<IUpdateService>();
        updater.Setup(u => u.UpdateYtDlpAsync(It.IsAny<IProgress<double>?>())).ReturnsAsync(true);
        updater.Setup(u => u.GetInstalledYtDlpVersionAsync()).ReturnsAsync("2026.11.20");
        viewModel.YtDlpUpdater = updater.Object;

        await viewModel.UpdateYtDlpCommand.ExecuteAsync(null);

        updater.Verify(u => u.UpdateYtDlpAsync(It.IsAny<IProgress<double>?>()), Times.Once);
        viewModel.Settings.Update.InstalledYtDlpVersion.Should().Be("2026.11.20");
        viewModel.YtDlpUpdateStatusText.Should().Be("Updated yt-dlp from 2025.01.01 to 2026.11.20.");
        viewModel.IsUpdatingYtDlp.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateYtDlp_ShouldSayWhenItIsAlreadyTheLatest()
    {
        var viewModel = CreateViewModel();
        viewModel.Settings.Update.InstalledYtDlpVersion = "2026.11.20";
        var updater = new Mock<IUpdateService>();
        updater.Setup(u => u.UpdateYtDlpAsync(It.IsAny<IProgress<double>?>())).ReturnsAsync(true);
        updater.Setup(u => u.GetInstalledYtDlpVersionAsync()).ReturnsAsync("2026.11.20");
        viewModel.YtDlpUpdater = updater.Object;

        await viewModel.UpdateYtDlpCommand.ExecuteAsync(null);

        viewModel.YtDlpUpdateStatusText.Should().Be("yt-dlp 2026.11.20 is the latest version.");
        viewModel.YtDlpUpdateWorked.Should().BeTrue("the result is shown in the success colour");
        viewModel.YtDlpUpdateFailed.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateYtDlp_ShouldSayUpdatingOnTheButtonWhileItRuns()
    {
        var viewModel = CreateViewModel();
        var finish = new TaskCompletionSource<bool>();
        var updater = new Mock<IUpdateService>();
        updater.Setup(u => u.UpdateYtDlpAsync(It.IsAny<IProgress<double>?>())).Returns(finish.Task);
        updater.Setup(u => u.GetInstalledYtDlpVersionAsync()).ReturnsAsync("2026.11.20");
        viewModel.YtDlpUpdater = updater.Object;
        viewModel.YtDlpUpdateButtonText.Should().Be("Update yt-dlp");

        var running = viewModel.UpdateYtDlpCommand.ExecuteAsync(null);

        viewModel.YtDlpUpdateButtonText.Should().Be("Updating…");
        viewModel.UpdateYtDlpCommand.CanExecute(null).Should().BeFalse();
        viewModel.YtDlpUpdateStatusText.Should().Be("Updating yt-dlp…");
        finish.SetResult(true);
        await running;
        viewModel.YtDlpUpdateButtonText.Should().Be("Update yt-dlp");
    }

    private static StagedAppUpdate Staged() => new()
    {
        Version = "0.9.0-beta",
        FromVersion = "0.8.0-beta",
        StagingDirectory = "staging",
        ExtractedDirectory = "staging/app",
        ExecutableName = "MakeItOffline",
        StagedExecutablePath = "staging/app/MakeItOffline"
    };

    [Fact]
    public async Task RestartAndUpdate_ShouldShowThatTheAppIsClosingBeforeItCloses()
    {
        var viewModel = CreateViewModel();
        viewModel.RestartPaintDelay = TimeSpan.Zero;
        var shutdowns = 0;
        viewModel.ShutdownOverride = () => shutdowns++;
        bool? restartingWhenLaunched = null;
        string? statusWhenLaunched = null;
        var updater = new Mock<IAppUpdateService>();
        updater.SetupGet(u => u.StagedUpdate).Returns(Staged());
        string? error = null;
        updater.Setup(u => u.LaunchUpdateAndShutdown(It.IsAny<StagedAppUpdate>(), It.IsAny<Action>(), out error))
            .Callback(() =>
            {
                restartingWhenLaunched = viewModel.IsRestartingForUpdate;
                statusWhenLaunched = viewModel.AppUpdateStatusText;
            })
            .Returns(true);
        viewModel.AppUpdater = updater.Object;

        await viewModel.RestartAndApplyAppUpdateCommand.ExecuteAsync(null);

        restartingWhenLaunched.Should().BeTrue();
        statusWhenLaunched.Should().Be("Closing to install v0.9.0-beta. The app opens again by itself in a few seconds.");
        viewModel.RestartForUpdateButtonText.Should().Be("Restarting…");
        viewModel.RestartAndApplyAppUpdateCommand.CanExecute(null).Should().BeFalse("a second press must not start a second updater");
    }

    [Fact]
    public async Task RestartAndUpdate_WhenTheUpdaterCannotStart_ShouldSayWhyAndAllowAnotherTry()
    {
        var viewModel = CreateViewModel();
        viewModel.RestartPaintDelay = TimeSpan.Zero;
        viewModel.ShutdownOverride = () => { };
        var updater = new Mock<IAppUpdateService>();
        updater.SetupGet(u => u.StagedUpdate).Returns(Staged());
        var error = "The app's folder can't be written to.";
        updater.Setup(u => u.LaunchUpdateAndShutdown(It.IsAny<StagedAppUpdate>(), It.IsAny<Action>(), out error)).Returns(false);
        viewModel.AppUpdater = updater.Object;

        await viewModel.RestartAndApplyAppUpdateCommand.ExecuteAsync(null);

        viewModel.AppUpdateStatusText.Should().Be("The app's folder can't be written to.");
        viewModel.IsRestartingForUpdate.Should().BeFalse();
        viewModel.RestartForUpdateButtonText.Should().Be("Restart & Update");
    }

    [Fact]
    public async Task UpdateYtDlp_ShouldSayWhenItFails()
    {
        var viewModel = CreateViewModel();
        var updater = new Mock<IUpdateService>();
        updater.Setup(u => u.UpdateYtDlpAsync(It.IsAny<IProgress<double>?>())).ReturnsAsync(false);
        viewModel.YtDlpUpdater = updater.Object;

        await viewModel.UpdateYtDlpCommand.ExecuteAsync(null);

        viewModel.YtDlpUpdateStatusText.Should().Contain("failed");
        viewModel.IsUpdatingYtDlp.Should().BeFalse();
        viewModel.YtDlpUpdateFailed.Should().BeTrue("the result is shown in the error colour");
    }

    [Fact]
    public void Constructor_ShouldInitializeWithDefaultValues()
    {
        // Act
        var viewModel = CreateViewModel();

        // Assert
        viewModel.Title.Should().Be("Jo3ba");
        viewModel.CurrentView.Should().Be("Library");
        viewModel.IsLibraryActive.Should().BeTrue();
        viewModel.IsQueueActive.Should().BeFalse();
        viewModel.IsSubscriptionsActive.Should().BeFalse();
        viewModel.IsAddDownloadDialogOpen.Should().BeFalse();
        viewModel.DownloadItems.Should().NotBeNull();
        viewModel.DownloadItems.Should().BeEmpty();
        viewModel.Settings.Should().NotBeNull();
    }

    [Fact]
    public void ShowAddDownloadDialogCommand_ShouldOpenDialog()
    {
        // Arrange
        var viewModel = CreateViewModel();

        // Act
        viewModel.ShowAddDownloadDialogCommand.Execute(null);

        // Assert
        viewModel.IsAddDownloadDialogOpen.Should().BeTrue();
        viewModel.NewDownloadUrl.Should().BeEmpty();
    }

    [Fact]
    public void CloseAddDownloadDialogCommand_ShouldCloseDialog()
    {
        // Arrange
        var viewModel = CreateViewModel();
        viewModel.ShowAddDownloadDialogCommand.Execute(null);

        // Act
        viewModel.CloseAddDownloadDialogCommand.Execute(null);

        // Assert
        viewModel.IsAddDownloadDialogOpen.Should().BeFalse();
    }

    [Fact]
    public async Task AddDownloadCommand_ClassicAppliesOnceAndLeavesDefaultFolderAlone()
    {
        var vm = CreateViewModel();
        var original = vm.Settings.DownloadFolder;
        vm.OpenAddDownloadWithUrl("https://example.org/classic");
        vm.SelectedVpnRoute = VpnRoutes.Direct;
        vm.SkipLibrary = true;
        vm.SaveFolder = "one-off";
        await vm.AddDownloadCommand.ExecuteAsync(null);
        _mockQueueManager.Verify(q => q.AddToQueueAsync("https://example.org/classic", DownloadPriority.Normal,
            VpnRoutes.Direct, null, null, true, "one-off"), Times.Once);
        vm.Settings.DownloadFolder.Should().Be(original);
        vm.ShowAddDownloadDialogCommand.Execute(null);
        vm.SkipLibrary.Should().BeFalse();
        vm.SaveFolder.Should().Be(DownloadService.AppDownloadFolder(vm.Settings));
    }

    [Fact]
    public async Task AddDownloadCommand_WithDirectRoute_ShouldPassTheSelectionToTheQueue()
    {
        var viewModel = CreateViewModel();
        viewModel.ShowAddDownloadDialogCommand.Execute(null);
        viewModel.NewDownloadUrl = "https://www.youtube.com/watch?v=test123";
        viewModel.SelectedVpnRoute = VpnRoutes.Direct;

        await viewModel.AddDownloadCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(
            q => q.AddToQueueAsync("https://www.youtube.com/watch?v=test123", DownloadPriority.Normal, VpnRoutes.Direct), Times.Once);
    }

    [Fact]
    public async Task AddDownloadCommand_WithATypedFormatAndAFileName_ShouldPassThemAsTheDownloadsChoices()
    {
        var viewModel = CreateViewModel();
        viewModel.ShowAddDownloadDialogCommand.Execute(null);
        viewModel.NewDownloadUrl = "https://www.youtube.com/watch?v=typed1";
        viewModel.DownloadFormatString = " 137+140 ";
        viewModel.DownloadFileName = " My talk.mp4 ";

        viewModel.PickedChoices().Should().Be(new DownloadChoices(FormatSelector: "137+140", FileName: "My talk"));

        await viewModel.AddDownloadCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=typed1", DownloadPriority.Normal,
            It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>(), false, It.IsAny<string?>(),
            new DownloadChoices(false, "137+140", null, false, "My talk")), Times.Once);
        viewModel.DownloadFormatString.Should().BeEmpty();
        viewModel.DownloadFileName.Should().BeEmpty();
    }

    [Fact]
    public async Task AddDownloadCommand_WithAFormatThatIsNotAllowed_ShouldNotQueueIt()
    {
        var viewModel = CreateViewModel();
        viewModel.ShowAddDownloadDialogCommand.Execute(null);
        viewModel.NewDownloadUrl = "https://www.youtube.com/watch?v=typed2";
        viewModel.DownloadFormatString = "137+140(";

        await viewModel.AddDownloadCommand.ExecuteAsync(null);

        viewModel.HasAddDownloadOptionsError.Should().BeTrue();
        _mockQueueManager.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>(),
            It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<DownloadChoices>()), Times.Never);
    }

    [Fact]
    public async Task AddDownloadCommand_WithAProfile_ShouldPassTheProfileToTheQueue()
    {
        int profileId;
        await using (var db = _contextFactory.CreateDbContext())
        {
            var profile = new MakeItOffline.Avalonia.Models.Data.DownloadProfile { Name = "720p", VideoQuality = "720", IsBuiltIn = true };
            db.DownloadProfiles.Add(profile);
            await db.SaveChangesAsync();
            profileId = profile.Id;
        }

        var viewModel = CreateViewModel();
        viewModel.ShowAddDownloadDialogCommand.Execute(null);
        await viewModel.ProfileChoicesLoaded;

        viewModel.AvailableProfiles.Select(p => p.Name).Should().Equal(ProfileChoice.UseSettings.Name, "720p");
        viewModel.SelectedProfile.Should().Be(ProfileChoice.UseSettings, "a download uses settings unless a profile is chosen");

        viewModel.SelectedProfile = viewModel.AvailableProfiles.Single(p => p.Name == "720p");
        viewModel.NewDownloadUrl = "https://www.youtube.com/watch?v=profile1";
        await viewModel.AddDownloadCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(
            q => q.AddToQueueAsync("https://www.youtube.com/watch?v=profile1", DownloadPriority.Normal, null, profileId), Times.Once);
    }

    [Fact]
    public void AddDownloadCommand_WithEmptyUrl_ShouldNotAddItem()
    {
        // Arrange
        var viewModel = CreateViewModel();
        viewModel.NewDownloadUrl = "";

        // Act
        viewModel.AddDownloadCommand.Execute(null);

        // Assert
        viewModel.DownloadItems.Should().BeEmpty();
    }

    [Fact]
    public async Task AddDownloadCommand_WithValidUrl_ShouldAddToTheQueueAndShowIt()
    {
        var viewModel = CreateViewModel();
        viewModel.ShowAddDownloadDialogCommand.Execute(null);
        viewModel.NewDownloadUrl = " https://www.youtube.com/watch?v=test123 ";

        await viewModel.AddDownloadCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(
            q => q.AddToQueueAsync("https://www.youtube.com/watch?v=test123", It.IsAny<DownloadPriority>(), null), Times.Once);
        viewModel.IsAddDownloadDialogOpen.Should().BeFalse();
        viewModel.NewDownloadUrl.Should().BeEmpty();
        viewModel.CurrentView.Should().Be("Queue");
    }

    [Fact]
    public void CancelDownloadCommand_ShouldUpdateItemStatus()
    {
        // Arrange
        var viewModel = CreateViewModel();
        var item = new DownloadItem
        {
            Url = "https://example.com/video",
            Status = DownloadStatus.Downloading
        };
        viewModel.DownloadItems.Add(item);

        // Act
        viewModel.CancelDownloadCommand.Execute(item);

        // Assert
        item.Status.Should().Be(DownloadStatus.Cancelled);
        item.ProgressInfo.Should().Be("Cancelled");
    }

    [Fact]
    public void CancelDownloadCommand_WithNullItem_ShouldNotThrow()
    {
        // Arrange
        var viewModel = CreateViewModel();

        // Act
        Action act = () => viewModel.CancelDownloadCommand.Execute(null);

        // Assert
        act.Should().NotThrow();
    }

    [Fact]
    public async Task RetryDownloadCommand_ShouldResetItemStatusAndInvokeDownload()
    {
        // Arrange
        var downloadStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (url, _, _, _, _) =>
            {
                downloadStarted.TrySetResult(true);
                return Task.FromResult(new RunResult<string>(false, new[] { "ERROR: failed" }, null!));
            }
        };

        var viewModel = CreateViewModel(runner);
        var item = new DownloadItem
        {
            Url = "https://example.com/video",
            Status = DownloadStatus.Failed,
            Progress = 50,
            ProgressInfo = "Failed"
        };
        viewModel.DownloadItems.Add(item);

        // Act
        viewModel.RetryDownloadCommand.Execute(item);

        // Assert
        item.Progress.Should().Be(0);
        await TestWait.ForAsync(downloadStarted.Task);
        runner.DownloadCalls.Should().ContainSingle(c => c.Url == "https://example.com/video");
    }

    [Fact]
    public void RetryDownloadCommand_WithNullItem_ShouldNotThrow()
    {
        // Arrange
        var viewModel = CreateViewModel();

        // Act
        Action act = () => viewModel.RetryDownloadCommand.Execute(null);

        // Assert
        act.Should().NotThrow();
    }

    [Fact]
    public void RemoveDownloadCommand_ShouldRemoveItem()
    {
        // Arrange
        var viewModel = CreateViewModel();
        var item = new DownloadItem { Url = "https://example.com/video" };
        viewModel.DownloadItems.Add(item);

        // Act
        viewModel.RemoveDownloadCommand.Execute(item);

        // Assert
        viewModel.DownloadItems.Should().BeEmpty();
    }

    [Fact]
    public void RemoveDownloadCommand_WithNullItem_ShouldNotThrow()
    {
        // Arrange
        var viewModel = CreateViewModel();

        // Act
        Action act = () => viewModel.RemoveDownloadCommand.Execute(null);

        // Assert
        act.Should().NotThrow();
    }

    [Fact]
    public void NavigationCommands_ShouldUpdateCurrentViewAndActiveFlags()
    {
        // Arrange
        var viewModel = CreateViewModel();

        // Act & Assert
        viewModel.NavigateToDownloadsCommand.Execute(null);
        viewModel.CurrentView.Should().Be("Downloads");

        viewModel.NavigateToQueueCommand.Execute(null);
        viewModel.CurrentView.Should().Be("Queue");
        viewModel.IsQueueActive.Should().BeTrue();

        viewModel.NavigateToSubscriptionsCommand.Execute(null);
        viewModel.CurrentView.Should().Be("Subscriptions");
        viewModel.IsSubscriptionsActive.Should().BeTrue();

        // Channels and Playlists are tabs of Subscriptions
        viewModel.NavigateToPlaylistsCommand.Execute(null);
        viewModel.CurrentView.Should().Be("Subscriptions");
        viewModel.CurrentContentViewModel.Should().BeOfType<SubscriptionsViewModel>().Which.SelectedTabIndex.Should().Be(SubscriptionsViewModel.PlaylistsTab);

        viewModel.NavigateToChannelsCommand.Execute(null);
        viewModel.CurrentView.Should().Be("Subscriptions");
        viewModel.CurrentContentViewModel.Should().BeOfType<SubscriptionsViewModel>().Which.SelectedTabIndex.Should().Be(SubscriptionsViewModel.ChannelsTab);

        viewModel.NavigateToLibraryCommand.Execute(null);
        viewModel.CurrentView.Should().Be("Library");
        viewModel.IsLibraryActive.Should().BeTrue();

        viewModel.NavigateToSettingsCommand.Execute(null);
        viewModel.IsSettingsOverlayVisible.Should().BeTrue();

        viewModel.CloseSettingsOverlayCommand.Execute(null);
        viewModel.IsSettingsOverlayVisible.Should().BeFalse();
    }

    [Fact]
    public void OpenSettingsAt_ShouldShowSettingsOnThatPage()
    {
        var viewModel = CreateViewModel();

        // As the welcome screen does for "Open download settings"
        viewModel.OpenSettingsAt(SettingsSection.Downloads);

        viewModel.IsSettingsOverlayVisible.Should().BeTrue();
        viewModel.SettingsScreen.SelectedCategory!.Section.Should().Be(SettingsSection.Downloads);
    }

    [Fact]
    public async Task SaveSettingsCommand_ShouldPersistSettingsToIsolatedFile()
    {
        // Arrange
        var viewModel = CreateViewModel();
        viewModel.Settings.MaxConcurrentDownloads = 5;
        viewModel.Settings.PreferredQuality = "1080p";
        viewModel.Settings.DownloadFolder = _downloadDir;

        // Act
        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        // Assert
        File.Exists(_settingsPath).Should().BeTrue();
        var verifier = new SettingsService(_settingsPath);
        var loaded = await verifier.LoadSettingsAsync();
        loaded.MaxConcurrentDownloads.Should().Be(5);
        loaded.PreferredQuality.Should().Be("1080p");
        viewModel.SettingsScreen.SaveState.Should().Be(SettingsSaveState.Saved);
        viewModel.SettingsScreen.SaveStatusText.Should().Be(MakeItOffline.Avalonia.ViewModels.Settings.SettingsViewModel.SavedText);
    }

    [Fact]
    public async Task ResetAll_ShouldResetToDefaultsInIsolatedFile()
    {
        // Arrange
        var viewModel = CreateViewModel();
        viewModel.Settings.MaxConcurrentDownloads = 10;
        viewModel.Settings.DarkMode = false;
        viewModel.Settings.DownloadFolder = _downloadDir;
        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        // Act
        viewModel.SettingsScreen.ResetAllCommand.Execute(null);
        await viewModel.SaveSettingsCommand.ExecuteAsync(null);

        // Assert
        viewModel.Settings.MaxConcurrentDownloads.Should().Be(3);
        viewModel.Settings.DarkMode.Should().BeTrue();
        (await new SettingsService(_settingsPath).LoadSettingsAsync()).MaxConcurrentDownloads.Should().Be(3);
    }

    [Fact]
    public void Settings_ShouldBeObservableAndUpdateDisplayProperties()
    {
        // Arrange
        var viewModel = CreateViewModel();

        // Act
        viewModel.Settings = new AppSettings
        {
            MaxConcurrentDownloads = 7,
            Bandwidth = new BandwidthSettings { LimitEnabled = true, LimitKbps = 2048 },
            Subtitle = new SubtitleSettings { AutoDownload = true, DownloadAllLanguages = true }
        };

        // Assert
        viewModel.Settings.MaxConcurrentDownloads.Should().Be(7);
        viewModel.BandwidthDisplay.Should().Be("2.0 MB/s");
        viewModel.SubtitleLanguagesDisplay.Should().Be("All available languages");
    }

    [Fact]
    public void InitializeThemeService_ShouldPopulateThemesAndApplySelection()
    {
        // Arrange
        var viewModel = CreateViewModel();
        var mockTheme = new Mock<IThemeService>();
        var themes = new List<ThemeInfo>
        {
            new("ClassicDark", "Classic Dark", "Default dark theme"),
            new("Midnight", "Midnight", "Midnight theme")
        };
        mockTheme.SetupGet(t => t.AvailableThemes).Returns(themes);

        // Act
        viewModel.InitializeThemeService(mockTheme.Object);
        viewModel.SelectedTheme = themes[1];

        // Assert
        viewModel.AvailableThemes.Should().HaveCount(2);
        mockTheme.Verify(t => t.SetTheme("Midnight"), Times.AtLeastOnce);
    }

    [Fact]
    public void DownloadItems_ShouldBeObservableCollection()
    {
        // Arrange
        var viewModel = CreateViewModel();

        // Act
        var item = new DownloadItem { Url = "https://test.com" };
        viewModel.DownloadItems.Add(item);

        // Assert
        viewModel.DownloadItems.Should().Contain(item);
    }

    // ===== ST8: help pages =====

    [Fact]
    public void Help_ShouldListTheSectionsAndFindByWords()
    {
        var viewModel = CreateViewModel();
        viewModel.LoadHelpSections = () =>
        [
            new HelpSection("Download videos", 2, "download-videos", "Paste a link."),
            new HelpSection("Subscriptions", 2, "subscriptions", "Channels are checked for new videos."),
        ];

        viewModel.OpenHelpCommand.Execute(null);

        viewModel.IsHelpOpen.Should().BeTrue();
        viewModel.HelpSections.Select(s => s.Title).Should().Equal("Download videos", "Subscriptions");
        viewModel.SelectedHelpSection!.Title.Should().Be("Download videos");

        viewModel.HelpSearch = "checked channels";
        viewModel.HelpSections.Select(s => s.Title).Should().Equal("Subscriptions");
        viewModel.SelectedHelpSection!.Title.Should().Be("Subscriptions");

        viewModel.HelpSearch = "nothing like this";
        viewModel.HasNoHelpSections.Should().BeTrue();
        viewModel.SelectedHelpSection.Should().BeNull();

        viewModel.CloseHelpCommand.Execute(null);
        viewModel.IsHelpOpen.Should().BeFalse();
    }

    [Fact]
    public void Help_OpenOnline_ShouldOpenTheSectionOnGitHub()
    {
        SystemShell.IsSuppressed = true;
        var viewModel = CreateViewModel();
        viewModel.LoadHelpSections = () => [new HelpSection("Updates", 2, "updates", "Jo3ba updates itself.")];
        viewModel.OpenHelpCommand.Execute(null);

        viewModel.OpenHelpOnlineCommand.Execute(null);

        SystemShell.LastOpened.Should().Be(HelpPages.GuideUrl + "#updates");
    }

    // ===== DL59: drop zones =====

    [Fact]
    public async Task DropZone_ShouldQueueEachLinkWithItsProfileAndFolder()
    {
        var viewModel = CreateViewModel();
        var folder = Path.Combine(_tempDir, "music");
        viewModel.Settings.Download.DropZones.Add(new DropZone { Name = "Music", ProfileId = 7, Folder = folder });
        viewModel.RefreshDropZones();
        var zone = viewModel.DropZoneRows.Single();

        viewModel.IsUrlDragOver = true;
        viewModel.ShowDropZones.Should().BeTrue();

        var queued = await viewModel.DropOnZoneAsync(["https://www.youtube.com/watch?v=a", "https://www.youtube.com/watch?v=b"], zone.Id);

        queued.Should().Be(2);
        viewModel.IsUrlDragOver.Should().BeFalse();
        _mockQueueManager.Verify(m => m.AddToQueueAsync(It.IsAny<string>(), DownloadPriority.Normal, null, 7, null, false, folder), Times.Exactly(2));
        viewModel.DropZoneMessage.Should().Contain("Music").And.Contain("2");
    }

    [Fact]
    public async Task DropZone_ThatWasRemoved_ShouldQueueNothing()
    {
        var viewModel = CreateViewModel();
        viewModel.AddDropZoneCommand.Execute(null);
        var row = viewModel.DropZoneRows.Single();
        viewModel.Settings.Download.DropZones.Should().ContainSingle(z => z.Id == row.Id);

        viewModel.RemoveDropZoneCommand.Execute(row);
        var queued = await viewModel.DropOnZoneAsync(["https://www.youtube.com/watch?v=a"], row.Id);

        queued.Should().Be(0);
        viewModel.Settings.Download.DropZones.Should().BeEmpty();
        viewModel.ShowDropZones.Should().BeFalse();
        _mockQueueManager.Verify(m => m.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>(),
            It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public void DropZoneRow_EditsShouldGoStraightToSettings()
    {
        var viewModel = CreateViewModel();
        viewModel.AddDropZoneCommand.Execute(null);
        var row = viewModel.DropZoneRows.Single();

        row.Name = "Podcasts";
        row.Folder = "/podcasts";

        var zone = viewModel.Settings.Download.DropZones.Single();
        zone.Name.Should().Be("Podcasts");
        zone.Folder.Should().Be("/podcasts");
    }

    private sealed class TestSqliteDbContextFactory : IDbContextFactory<MakeItOfflineDbContext>
    {
        private readonly DbContextOptions<MakeItOfflineDbContext> _options;

        public TestSqliteDbContextFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
        }

        public MakeItOfflineDbContext CreateDbContext() => new(_options);
    }
}
