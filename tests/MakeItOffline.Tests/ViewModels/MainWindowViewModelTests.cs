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
    public void InterfaceLanguage_ShouldOfferTheComputersLanguageAndKeepThatChoice()
    {
        using var localization = new LocalizationService(_settingsService.Settings, Mock.Of<ILoggerService>());
        var viewModel = CreateViewModel();
        viewModel.InitializeLocalization(localization);
        viewModel.AvailableLanguages.Select(language => language.Code).Should().Equal("system", "en", "en-US", "ar", "es", "fr", "de", "nl", "ru", "tr", "vi", "ta", "ja", "ko", "zh-Hans", "zh-Hant");
        viewModel.SelectedLanguage!.Code.Should().Be("system", "it is a new installation");

        viewModel.SelectedLanguage = viewModel.AvailableLanguages.Single(language => language.Code == "fr");
        new SettingsService(_settingsPath).Settings.Language.Should().Be("fr");

        var told = new List<string?>();
        viewModel.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        viewModel.SelectedLanguage = viewModel.AvailableLanguages[0];
        new SettingsService(_settingsPath).Settings.Language.Should().Be("system");
        viewModel.SelectedLanguage!.Code.Should().Be("system");
        told.Should().Contain(nameof(viewModel.SelectedLanguage));
    }

    [Fact]
    public async Task ListFormats_WhenOnlyTheSubtitlesFail_ShouldSayWhatWasFoundAndWhatWentWrong()
    {
        const string json = "{\"formats\":[{\"format_id\":\"22\",\"ext\":\"mp4\"}]}";
        var ytDlp = Path.Combine(_tempDir, OperatingSystem.IsWindows() ? "yt-dlp.cmd" : "yt-dlp");
        await File.WriteAllTextAsync(ytDlp, OperatingSystem.IsWindows()
            ? $"@echo off\r\necho %* | findstr /C:force-ipv4 >nul && (echo ERROR: no subtitles here 1>&2 & exit /b 1)\r\necho {json}\r\n"
            : $"#!/bin/sh\ncase \"$*\" in *force-ipv4*) echo 'ERROR: no subtitles here' >&2; exit 1;; esac\necho '{json}'\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(ytDlp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var viewModel = CreateViewModel();
        viewModel.Settings.YtDlpPath = ytDlp;
        viewModel.Settings.Download.SubtitleListingArguments = "--force-ipv4";
        viewModel.NewDownloadUrl = "https://example.com/watch";

        await viewModel.ListFormatsCommand.ExecuteAsync(null);

        viewModel.HasAvailableFormats.Should().BeTrue();
        viewModel.FormatListStatus.Should().Contain(Loc.F("Download.FoundFormatsAndSubtitles", 1, 0)).And.Contain("no subtitles here");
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
    public async Task InstallStreamlink_ShouldUseTheProgramAndSaveIt()
    {
        var program = Path.Combine(_tempDir, "streamlink.exe");
        File.WriteAllText(program, "x");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var viewModel = CreateViewModel();
        var installing = false;
        viewModel.InstallStreamlinkProgram = () =>
        {
            installing = viewModel.IsInstallingStreamlink;
            return Task.FromResult(new StreamlinkInstallResult(true, program, "installed"));
        };

        await viewModel.InstallStreamlinkCommand.ExecuteAsync(null);

        installing.Should().BeTrue();
        viewModel.IsInstallingStreamlink.Should().BeFalse();
        viewModel.StreamlinkStatusText.Should().Be("installed");
        viewModel.StreamlinkInstallWorked.Should().BeTrue();
        viewModel.SettingsScreen.StreamlinkFound.Should().Contain(program);
        new SettingsService(_settingsPath).Settings.Download.StreamlinkPath.Should().Be(program);
    }

    [Fact]
    public async Task InstallStreamlink_ThatFails_ShouldSayWhyAndKeepThePath()
    {
        var viewModel = CreateViewModel();
        viewModel.Settings.Download.StreamlinkPath = "mine";
        viewModel.InstallStreamlinkProgram = () => Task.FromResult(new StreamlinkInstallResult(false, null, "no build"));

        await viewModel.InstallStreamlinkCommand.ExecuteAsync(null);

        viewModel.StreamlinkInstallFailed.Should().BeTrue();
        viewModel.StreamlinkStatusText.Should().Be("no build");
        viewModel.Settings.Download.StreamlinkPath.Should().Be("mine");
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
    public async Task AddDownloadCommand_OnAChannelsPage_ShouldOpenAddInSubscriptions()
    {
        const string channel = "https://www.youtube.com/@someone";
        var vm = CreateViewModel();
        vm.ShowAddDownloadDialogCommand.Execute(null);
        vm.NewDownloadUrl = channel;
        vm.SelectedVpnRoute = VpnRoutes.Direct;

        await vm.AddDownloadCommand.ExecuteAsync(null);

        vm.IsAddDownloadDialogOpen.Should().BeFalse();
        var subscriptions = vm.CurrentContentViewModel.Should().BeOfType<SubscriptionsViewModel>().Subject;
        subscriptions.IsAddSubscriptionDialogOpen.Should().BeTrue();
        subscriptions.NewSubscriptionUrl.Should().Be(channel);
        subscriptions.SelectedVpnRoute.Should().Be(VpnRoutes.Direct);
        _mockQueueManager.Verify(q => q.AddToQueueAsync(channel, It.IsAny<DownloadPriority>(), It.IsAny<string?>()), Times.Never);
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

        var expected = new DownloadChoices(false, "137+140", null, false, "My talk");
        _mockQueueManager.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=typed1", DownloadPriority.Normal,
            It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>(), false, It.IsAny<string?>(),
            expected), Times.Once);
        viewModel.DownloadFormatString.Should().BeEmpty();
        viewModel.DownloadFileName.Should().BeEmpty();
    }

    [Fact]
    public async Task AddDownloadCommand_WithoutDownloading_ShouldQueueOnlyACheck()
    {
        var viewModel = CreateViewModel();
        viewModel.ShowAddDownloadDialogCommand.Execute(null);
        viewModel.NewDownloadUrl = " https://www.youtube.com/watch?v=only1 ";
        viewModel.SelectedVpnRoute = VpnRoutes.Direct;
        viewModel.DownloadFileName = "left from before";
        viewModel.AddWithoutDownloading = true;

        await viewModel.AddDownloadCommand.ExecuteAsync(null);

        var expected = new DownloadChoices { CheckOnly = true };
        _mockQueueManager.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=only1", DownloadPriority.Normal,
            VpnRoutes.Direct, null, null, false, null, expected), Times.Once);
        viewModel.IsAddDownloadDialogOpen.Should().BeFalse();
        viewModel.ShowAddDownloadDialogCommand.Execute(null);
        viewModel.AddWithoutDownloading.Should().BeFalse("the next download is an ordinary one");
    }

    [Fact]
    public async Task AddDownloadCommand_WhenQueueingFails_ShouldKeepWhatWasEnteredAndSayWhy()
    {
        _mockQueueManager.Setup(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>(),
                It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<DownloadChoices>()))
            .ThrowsAsync(new InvalidOperationException("The database is locked"));
        var viewModel = CreateViewModel();
        viewModel.ShowAddDownloadDialogCommand.Execute(null);
        viewModel.NewDownloadUrl = "https://www.youtube.com/watch?v=fails";
        viewModel.DownloadFileName = "My talk";
        viewModel.ClipStartTime = "0:30";

        await viewModel.AddDownloadCommand.ExecuteAsync(null);

        viewModel.IsAddDownloadDialogOpen.Should().BeTrue();
        viewModel.NewDownloadUrl.Should().Be("https://www.youtube.com/watch?v=fails");
        viewModel.DownloadFileName.Should().Be("My talk");
        viewModel.ClipStartTime.Should().Be("0:30");
        viewModel.HasAddDownloadError.Should().BeTrue();
        viewModel.AddDownloadError.Should().Contain("The database is locked");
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
    [EnglishNumbers]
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
    public async Task DropZone_WithALinkThatIsInTheQueue_ShouldSaySo()
    {
        const string waiting = "https://www.youtube.com/watch?v=a", fresh = "https://www.youtube.com/watch?v=b";
        _mockQueueManager.SetupGet(m => m.QueueItems).Returns([new DownloadItem { Url = waiting, Status = DownloadStatus.Queued }]);
        var viewModel = CreateViewModel();
        viewModel.Settings.Download.DropZones.Add(new DropZone { Name = "Music" });
        viewModel.RefreshDropZones();
        var zone = viewModel.DropZoneRows.Single();

        (await viewModel.DropOnZoneAsync([waiting], zone.Id)).Should().Be(0);
        viewModel.DropZoneMessage.Should().Be(Loc.T("Queue.AlreadyInTheQueue"));

        (await viewModel.DropOnZoneAsync([waiting, fresh], zone.Id)).Should().Be(1);
        viewModel.DropZoneMessage.Should().Contain("Music").And.EndWith(Loc.F("CustomDownloads.AlreadyQueued", 1));
        _mockQueueManager.Verify(m => m.AddToQueueAsync(waiting, It.IsAny<DownloadPriority>(), It.IsAny<string?>(),
            It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddDownload_OutsideTheLibraryOrAsAClip_OfALinkInTheQueue_ShouldStayOpenAndSaySo(bool outside)
    {
        const string waiting = "https://example.org/waiting";
        _mockQueueManager.SetupGet(m => m.QueueItems).Returns([new DownloadItem { Url = waiting, Status = DownloadStatus.Paused }]);
        var viewModel = CreateViewModel();
        viewModel.OpenAddDownloadWithUrl(waiting);
        viewModel.SkipLibrary = outside;
        if (!outside)
            (viewModel.ClipStartTime, viewModel.ClipEndTime) = ("0:10", "0:20");

        await viewModel.AddDownloadCommand.ExecuteAsync(null);

        viewModel.IsAddDownloadDialogOpen.Should().BeTrue();
        viewModel.AddDownloadError.Should().Be(Loc.T("Queue.AlreadyInTheQueue"));
        viewModel.NewDownloadUrl.Should().Be(waiting);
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

    // ===== DL58: custom downloads =====

    [Fact]
    public void CustomDownloadRow_EditsShouldGoStraightToSettings_AndShowProblems()
    {
        var viewModel = CreateViewModel();
        viewModel.AddCustomDownloadCommand.Execute(null);
        var row = viewModel.CustomDownloadRows.Single();

        row.Name = " Podcasts ";
        row.CheckFirst = false;
        row.FromMirror = true;
        row.MinWaitSeconds = 30;
        row.MaxWaitSeconds = 10;
        row.OnlyWithSubtitles = true;
        row.SubtitleLanguages = "en";
        row.LivestreamsIndex = (int)CustomDownloadLivestreams.Skip;

        var set = viewModel.Settings.CustomDownloads.Single();
        set.Name.Should().Be("Podcasts");
        set.CheckFirst.Should().BeFalse();
        set.FromMirror.Should().BeTrue();
        set.MinWaitSeconds.Should().Be(30);
        set.OnlyWithSubtitles.Should().BeTrue();
        set.SubtitleLanguages.Should().Be("en");
        set.Livestreams.Should().Be(CustomDownloadLivestreams.Skip);
        row.Problem.Should().NotBeNull("the longest wait is shorter than the shortest");

        row.MaxWaitSeconds = 60;
        row.Problem.Should().BeNull();
    }

    [Fact]
    public void CustomDownload_Removed_ShouldLeaveSettings()
    {
        var viewModel = CreateViewModel();
        viewModel.AddCustomDownloadCommand.Execute(null);
        var row = viewModel.CustomDownloadRows.Single();

        viewModel.RemoveCustomDownloadCommand.Execute(row);

        viewModel.CustomDownloadRows.Should().BeEmpty();
        viewModel.Settings.CustomDownloads.Should().BeEmpty();
    }

    [Fact]
    public void CustomDownloadChooser_ShouldListTheNamedSets_AndSayWhenThereAreNone()
    {
        var viewModel = CreateViewModel();
        viewModel.OpenCustomDownload(CustomDownloadTargets.Channel(1), "Seeded channel");

        viewModel.IsCustomDownloadOpen.Should().BeTrue();
        viewModel.HasNoCustomDownloads.Should().BeTrue();
        viewModel.RunCustomDownloadCommand.CanExecute(null).Should().BeFalse();

        viewModel.Settings.CustomDownloads.Add(new CustomDownload { Name = "Mirror first", FromMirror = true });
        viewModel.Settings.CustomDownloads.Add(new CustomDownload { Name = " " });
        viewModel.OpenCustomDownload(CustomDownloadTargets.Channel(1), "Seeded channel");

        viewModel.CustomDownloadTarget.Should().Be("Seeded channel");
        viewModel.CustomDownloadChoices.Select(c => c.Name).Should().Equal("Mirror first");
        viewModel.SelectedCustomDownload!.Name.Should().Be("Mirror first");
        viewModel.RunCustomDownloadCommand.CanExecute(null).Should().BeTrue();

        viewModel.CloseCustomDownloadCommand.Execute(null);
        viewModel.IsCustomDownloadOpen.Should().BeFalse();
    }

    [Fact]
    public async Task CustomDownloadChooser_Run_ShouldQueueTheVideosWithTheSet()
    {
        var viewModel = CreateViewModel();
        var set = new CustomDownload { Name = "Known only", CheckFirst = false, ProfileId = 2 };
        viewModel.Settings.CustomDownloads.Add(set);
        var subscriptions = new Mock<ISubscriptionService>();
        subscriptions.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(
            [new MakeItOffline.Avalonia.Models.Data.Channel { Id = 4, Name = "Four", Url = "https://www.youtube.com/@four", IsSubscribed = true }]);
        subscriptions.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync([]);
        subscriptions.Setup(s => s.GetPendingDownloadsAsync(4, null)).ReturnsAsync([new PendingDownload("https://www.youtube.com/watch?v=k1", null, null)]);
        viewModel.CustomDownloadRunner = new CustomDownloadRunner(subscriptions.Object, null, _mockQueueManager.Object, null, new Mock<ILoggerService>().Object);

        viewModel.OpenCustomDownload(CustomDownloadTargets.Channel(4), "Four");
        await viewModel.RunCustomDownloadCommand.ExecuteAsync(null);

        _mockQueueManager.Verify(q => q.AddToQueueAsync("https://www.youtube.com/watch?v=k1", DownloadPriority.Normal, null, 2, null, false, null,
            It.Is<DownloadChoices>(c => c.CustomDownloadId == set.Id)), Times.Once);
        viewModel.CustomDownloadMessage.Should().Contain("Known only").And.Contain("1");
        viewModel.IsCustomDownloadRunning.Should().BeFalse();
    }

    [Fact]
    public async Task CustomDownloadChooser_WhileItRuns_ShouldKeepItsTargetAndMessage_AndStop()
    {
        var viewModel = CreateViewModel();
        viewModel.Settings.CustomDownloads.Add(new CustomDownload { Name = "Mine" });
        var subscriptions = new Mock<ISubscriptionService>();
        subscriptions.Setup(s => s.GetAllChannelSubscriptionsAsync()).ReturnsAsync(
            [new MakeItOffline.Avalonia.Models.Data.Channel { Id = 4, Name = "Four", Url = "https://www.youtube.com/@four", IsSubscribed = true }]);
        subscriptions.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync([]);
        var checks = new Mock<IChannelCheckRunner>();
        checks.Setup(c => c.CheckChannelAsync(4, It.IsAny<CheckTrigger>(), It.IsAny<CancellationToken>()))
            .Returns(async (int _, CheckTrigger _, CancellationToken token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return null!;
            });
        viewModel.CustomDownloadRunner = new CustomDownloadRunner(subscriptions.Object, checks.Object, _mockQueueManager.Object, null, new Mock<ILoggerService>().Object);
        viewModel.OpenCustomDownload(CustomDownloadTargets.Channel(4), "Four");
        viewModel.RunCustomDownloadCancelCommand.CanExecute(null).Should().BeFalse("nothing runs");

        var run = viewModel.RunCustomDownloadCommand.ExecuteAsync(null);
        var message = viewModel.CustomDownloadMessage;
        viewModel.CloseCustomDownloadCommand.Execute(null);
        viewModel.OpenCustomDownload(CustomDownloadTargets.Channel(5), "Five");

        viewModel.IsCustomDownloadOpen.Should().BeTrue();
        viewModel.CustomDownloadTarget.Should().Be("Four", "that is what runs");
        viewModel.CustomDownloadMessage.Should().Be(message).And.NotBeNullOrEmpty();
        viewModel.RunCustomDownloadCancelCommand.Execute(null);
        await run;

        viewModel.IsCustomDownloadRunning.Should().BeFalse();
        viewModel.CustomDownloadTarget.Should().Be("Four");
        viewModel.CustomDownloadMessage.Should().Be("Stopped. Videos already in the queue stay there.");
        viewModel.OpenCustomDownload(CustomDownloadTargets.Channel(5), "Five");
        viewModel.CustomDownloadTarget.Should().Be("Five");
        viewModel.CustomDownloadMessage.Should().BeNull();
    }

    [Fact]
    public async Task CustomDownloadChooser_Run_OfASetWithAProblem_ShouldSayWhyAndQueueNothing()
    {
        var viewModel = CreateViewModel();
        viewModel.Settings.CustomDownloads.Add(new CustomDownload { Name = "Waits", MinWaitSeconds = 50, MaxWaitSeconds = 5 });
        viewModel.OpenCustomDownload(CustomDownloadTargets.Channel(4), "Four");

        await viewModel.RunCustomDownloadCommand.ExecuteAsync(null);

        viewModel.CustomDownloadMessage.Should().NotBeNullOrWhiteSpace();
        _mockQueueManager.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>(),
            It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<DownloadChoices>()), Times.Never);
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
