using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

[Collection(SqlitePoolCollection.Name)]
public class UiRedesignLayoutTests : IDisposable
{
    private readonly string _tempDir;
    private readonly IsolatedDbFactory _contextFactory;
    private readonly SettingsService _settingsService;
    private readonly VideoRepository _videoRepository;
    private readonly ChannelRepository _channelRepository;
    private readonly PlaylistRepository _playlistRepository;
    private readonly Mock<IDownloadQueueManager> _mockQueueManager;
    private readonly BackgroundJobService _backgroundJobService;

    public UiRedesignLayoutTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "UiRedesign", Guid.NewGuid().ToString("N"));
        var downloadDir = Path.Combine(_tempDir, "downloads");
        Directory.CreateDirectory(downloadDir);

        _contextFactory = new IsolatedDbFactory(Path.Combine(_tempDir, "test.db"));
        using (var db = _contextFactory.CreateDbContext())
        {
            db.Database.EnsureCreated();
        }

        _videoRepository = new VideoRepository(_contextFactory);
        _channelRepository = new ChannelRepository(_contextFactory);
        _playlistRepository = new PlaylistRepository(_contextFactory);

        _settingsService = new SettingsService(Path.Combine(_tempDir, "settings.json"));
        _settingsService.Settings.DownloadFolder = downloadDir;

        _mockQueueManager = new Mock<IDownloadQueueManager>();
        _mockQueueManager.SetupGet(m => m.QueueItems).Returns(new ObservableCollection<DownloadItem>());
        _mockQueueManager.Setup(m => m.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics());

        _backgroundJobService = new BackgroundJobService();
    }

    private MainWindowViewModel CreateMainWindowViewModel() => new(
        _contextFactory,
        _videoRepository,
        _settingsService,
        _channelRepository,
        _playlistRepository,
        _mockQueueManager.Object,
        _backgroundJobService,
        new FakeYtDlpRunner());

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, true); } catch { }
        }
    }

    [Fact]
    public void UiLayoutInfo_ShouldExposeAllThreeRedesignDirections_WithCinemaVaultDefault()
    {
        UiLayoutInfo.All.Should().HaveCount(3);
        UiLayoutInfo.Parse(null).Should().Be(UiLayoutMode.CinemaVault);
        UiLayoutInfo.Parse("unknown").Should().Be(UiLayoutMode.CinemaVault);
        UiLayoutInfo.Parse("CinemaVault").Should().Be(UiLayoutMode.CinemaVault);
        UiLayoutInfo.Parse("ArchivalDeck").Should().Be(UiLayoutMode.ArchivalDeck);
        UiLayoutInfo.Parse("studio").Should().Be(UiLayoutMode.Studio);
    }

    [Fact]
    public async Task LibraryViewModel_SetUiLayout_ShouldConfigureLayoutSpecificBehavior()
    {
        await _videoRepository.AddAsync(new Video
        {
            Title = "First",
            Url = "https://example.com/1",
            WatchPercent = 0,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
        });
        await _videoRepository.AddAsync(new Video
        {
            Title = "In Progress",
            Url = "https://example.com/2",
            WatchPercent = 42,
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
        });

        var vm = new LibraryViewModel(_videoRepository, _contextFactory, settings: _settingsService.Settings);
        await vm.RefreshCurrentPageAsync();
        await TestWait.ForIdleAsync(vm);

        var videoA = vm.Videos.First(v => v.Title == "First");
        var videoB = vm.Videos.First(v => v.Title == "In Progress");
        // WatchPercent is [NotMapped] (populated from playback history during load)
        videoB.WatchPercent = 42;

        // Inspector never silently acts on an unselected row
        vm.SelectedVideo.Should().BeNull();
        vm.InspectorVideo.Should().BeNull();
        vm.HasInspectorVideo.Should().BeFalse();

        // Direction A: Cinema Vault — Featured banner on, inspector open, 4-col cards
        vm.SetUiLayout(UiLayoutMode.CinemaVault);
        vm.IsCinemaVaultLayout.Should().BeTrue();
        vm.ShowFeaturedBanner.Should().BeTrue();
        vm.ShowDockedQuickBar.Should().BeFalse();
        vm.IsInspectorOpen.Should().BeTrue();
        vm.ShowInspectorPanel.Should().BeTrue();
        vm.FeaturedVideo.Should().BeSameAs(videoB, "partly watched video should be featured for quick resume");
        vm.CardWidth.Should().BeLessThan(260);

        // User's manual inspector toggle is preserved if the same layout is re-applied
        vm.ToggleInspectorCommand.Execute(null);
        vm.IsInspectorOpen.Should().BeFalse();
        vm.SetUiLayout(UiLayoutMode.CinemaVault);
        vm.IsInspectorOpen.Should().BeFalse();

        // Direction B: Archival Deck — Featured banner off, docked quick bar on, inspector collapsed until requested
        vm.SetUiLayout(UiLayoutMode.ArchivalDeck);
        vm.IsArchivalDeckLayout.Should().BeTrue();
        vm.ShowFeaturedBanner.Should().BeFalse();
        vm.ShowDockedQuickBar.Should().BeTrue();
        vm.IsInspectorOpen.Should().BeFalse();
        vm.ShowInspectorPanel.Should().BeFalse();

        vm.SelectVideoForInspectorCommand.Execute(videoA);
        vm.SelectedVideo.Should().BeSameAs(videoA);
        vm.InspectorVideo.Should().BeSameAs(videoA);
        vm.HasInspectorVideo.Should().BeTrue();
        vm.IsInspectorOpen.Should().BeTrue();
        vm.ShowInspectorPanel.Should().BeTrue();

        // Direction C: Three-Pane Studio — Spacious 3-col cards, inspector open
        vm.SetUiLayout(UiLayoutMode.Studio);
        vm.IsStudioLayout.Should().BeTrue();
        vm.ShowFeaturedBanner.Should().BeFalse();
        vm.ShowDockedQuickBar.Should().BeFalse();
        vm.IsInspectorOpen.Should().BeTrue();
        vm.CardWidth.Should().BeGreaterThan(260);
    }

    [Fact]
    public void LibraryViewModel_SegmentedGridAndListCommands_ShouldSwitchViewModes()
    {
        var vm = new LibraryViewModel(_videoRepository, _contextFactory, settings: _settingsService.Settings);
        vm.IsListViewMode.Should().BeTrue();
        vm.IsGridViewMode.Should().BeFalse();

        vm.SetGridViewModeCommand.Execute(null);
        vm.CurrentViewMode.Should().Be(ViewMode.Gallery);
        vm.IsGridViewMode.Should().BeTrue();
        vm.IsListViewMode.Should().BeFalse();

        vm.SetListViewModeCommand.Execute(null);
        vm.CurrentViewMode.Should().Be(ViewMode.List);
        vm.IsListViewMode.Should().BeTrue();
    }

    [Fact]
    public void LibraryViewModel_ToggleInspector_ShouldFlipInspectorVisibility()
    {
        var vm = new LibraryViewModel(_videoRepository, _contextFactory, settings: _settingsService.Settings);
        var initial = vm.IsInspectorOpen;

        vm.ToggleInspectorCommand.Execute(null);
        vm.IsInspectorOpen.Should().Be(!initial);

        vm.ToggleInspectorCommand.Execute(null);
        vm.IsInspectorOpen.Should().Be(initial);
    }

    [Fact]
    public void ThemeInfo_ShouldProvideValidColorSwatchBrushes()
    {
        var theme = new ThemeInfo("DeepOcean", "Deep Ocean", "Dark blue", "#002438", "#30C5F1");
        theme.PreviewBackgroundBrush.Should().NotBeNull();
        theme.PreviewAccentBrush.Should().NotBeNull();
    }

    [Fact]
    public void MainWindowViewModel_ShouldSwitchAllThreeLayoutsAndThemesCleanly()
    {
        var vm = CreateMainWindowViewModel();
        try
        {
            vm.SelectedLayout.Mode.Should().Be(UiLayoutMode.CinemaVault);
            vm.IsCinemaVaultLayout.Should().BeTrue();
            vm.UsesTopNavTabs.Should().BeFalse();
            vm.AvailableThemes.Should().HaveCount(8);

            vm.SelectLayoutCommand.Execute(UiLayoutInfo.FromId("ArchivalDeck"));
            vm.IsArchivalDeckLayout.Should().BeTrue();
            vm.UsesTopNavTabs.Should().BeTrue();
            vm.ShowMainLeftRail.Should().BeFalse();
            vm.Settings.UiLayout.Should().Be("ArchivalDeck");

            vm.SelectLayoutCommand.Execute(UiLayoutInfo.FromId("Studio"));
            vm.IsStudioLayout.Should().BeTrue();
            vm.UsesTopNavTabs.Should().BeTrue();
            vm.Settings.UiLayout.Should().Be("Studio");

            vm.SelectLayoutCommand.Execute(UiLayoutInfo.FromId("CinemaVault"));
            vm.NavigateToQueueCommand.Execute(null);
            vm.ShowMainLeftRail.Should().BeTrue();

            vm.SelectThemeCommand.Execute(vm.AvailableThemes[1]);
            vm.ActiveThemeDisplayName.Should().Be(vm.AvailableThemes[1].DisplayName);
            vm.Settings.Theme.Should().Be(vm.AvailableThemes[1].Id);

            // Resetting General settings restores UiLayout to its default
            vm.Settings.UiLayout = "Studio";
            SettingsDefaults.Reset(vm.Settings, SettingsSection.General);
            vm.Settings.UiLayout.Should().Be("CinemaVault");
        }
        finally
        {
            vm.StopShellTimers();
        }
    }

    private sealed class IsolatedDbFactory(string dbPath) : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
            return new MakeItOfflineDbContext(options);
        }
    }
}
