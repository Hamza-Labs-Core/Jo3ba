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
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;
using DownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

public class ConfirmationPromptSettingsTests : IDisposable
{
    private readonly string _tempDir;
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly VideoRepository _repository;

    public ConfirmationPromptSettingsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mio_confirm_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "test.db");
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        _contextFactory = new SimpleFactory(options);
        using var db = _contextFactory.CreateDbContext();
        db.Database.EnsureCreated();
        _repository = new VideoRepository(_contextFactory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch
        {
            // Best-effort cleanup of temp SQLite files.
        }
    }

    private sealed class SimpleFactory(DbContextOptions<MakeItOfflineDbContext> options)
        : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext() => new(options);
    }

    [Fact]
    public void ConfirmationToggles_DefaultToTrue_AndResetWithGeneralSection()
    {
        var settings = new AppSettings();
        settings.ConfirmBeforeDeleteVideo.Should().BeTrue();
        settings.ConfirmBeforeRemoveChannel.Should().BeTrue();
        settings.ConfirmBeforeClearQueue.Should().BeTrue();

        settings.ConfirmBeforeDeleteVideo = false;
        settings.ConfirmBeforeRemoveChannel = false;
        settings.ConfirmBeforeClearQueue = false;
        settings.DeleteVideoFilesWithoutAsking = true;
        settings.DeleteChannelFilesWithoutAsking = true;

        SettingsDefaults.Reset(settings, SettingsSection.General);

        settings.DeleteVideoFilesWithoutAsking.Should().BeFalse();
        settings.DeleteChannelFilesWithoutAsking.Should().BeFalse();
        settings.ConfirmBeforeDeleteVideo.Should().BeTrue();
        settings.ConfirmBeforeRemoveChannel.Should().BeTrue();
        settings.ConfirmBeforeClearQueue.Should().BeTrue();
    }

    [Fact]
    public async Task RequestDeleteVideo_WhenConfirmationDisabled_DeletesImmediatelyWithoutDialog()
    {
        var video = new Video
        {
            Title = "Instant Delete Test",
            Url = "https://youtube.com/watch?v=instdel1",
            Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete
        };
        await _repository.AddAsync(video);

        var settings = new AppSettings { ConfirmBeforeDeleteVideo = false };
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);
        await vm.RefreshCurrentPageAsync();
        await TestWait.ForIdleAsync(vm);

        await vm.RequestDeleteVideoCommand.ExecuteAsync(video);

        vm.IsDeleteConfirmOpen.Should().BeFalse();
        vm.VideoPendingDelete.Should().BeNull();
        (await _repository.GetByIdAsync(video.Id)).Should().BeNull();
    }

    [Fact]
    public async Task RequestRemoveChannel_WhenConfirmationDisabled_RemovesImmediatelyWithoutDialog()
    {
        var channel = new Channel
        {
            Name = "Temp Channel",
            Url = "https://youtube.com/@tempchan"
        };
        await using (var db = await _contextFactory.CreateDbContextAsync())
        {
            db.Channels.Add(channel);
            await db.SaveChangesAsync();
        }

        var settings = new AppSettings { ConfirmBeforeRemoveChannel = false };
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);
        await vm.RefreshCurrentPageAsync();
        await TestWait.ForIdleAsync(vm);

        await vm.RequestRemoveChannelCommand.ExecuteAsync(channel);

        vm.IsRemoveChannelConfirmOpen.Should().BeFalse();
        vm.ChannelPendingRemoval.Should().BeNull();
        await using (var verifyDb = await _contextFactory.CreateDbContextAsync())
        {
            (await verifyDb.Channels.FindAsync(channel.Id)).Should().BeNull();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestDeleteVideo_WithoutAsking_ShouldDeleteTheFilesOnlyWhenSettingsSaySo(bool deleteFiles)
    {
        new AppSettings().DeleteVideoFilesWithoutAsking.Should().BeFalse("the safe choice is the default");
        var file = Path.Combine(_tempDir, "clip.mp4");
        await File.WriteAllTextAsync(file, "video");
        var video = new Video { Title = "Clip", Url = "https://example.com/clip", FilePath = file, Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete };
        await _repository.AddAsync(video);
        var trash = new MakeItOffline.Tests.Services.FakeTrash();
        var vm = new LibraryViewModel(_repository, _contextFactory,
            settings: new AppSettings { ConfirmBeforeDeleteVideo = false, DeleteVideoFilesWithoutAsking = deleteFiles })
        {
            VideoRemover = new LibraryVideoRemover(_contextFactory, trash, new Mock<ILoggerService>().Object, () => _tempDir)
        };
        await TestWait.ForIdleAsync(vm);

        await vm.RequestDeleteVideoCommand.ExecuteAsync(video);

        vm.IsDeleteConfirmOpen.Should().BeFalse();
        (await _repository.GetByIdAsync(video.Id)).Should().BeNull();
        File.Exists(file).Should().Be(!deleteFiles);
        trash.Trashed.Should().HaveCount(deleteFiles ? 1 : 0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RequestRemovePlaylist_FromTheLibrarySidebar_RemovesThePlaylistAndKeepsNoRow(bool confirm)
    {
        var playlist = new Playlist
        {
            Name = "Temp Playlist",
            Url = "https://youtube.com/playlist?list=PLtemp"
        };
        await using (var db = await _contextFactory.CreateDbContextAsync())
        {
            db.Playlists.Add(playlist);
            await db.SaveChangesAsync();
        }

        var settings = new AppSettings { ConfirmBeforeRemoveChannel = confirm };
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);
        await vm.RefreshCurrentPageAsync();
        await TestWait.ForIdleAsync(vm);
        var row = vm.StandalonePlaylists.Single(p => p.Id == playlist.Id);

        await vm.RequestRemovePlaylistCommand.ExecuteAsync(row);
        if (confirm)
        {
            vm.IsRemovePlaylistConfirmOpen.Should().BeTrue();
            vm.PlaylistPendingRemoval.Should().BeSameAs(row);
            await vm.ConfirmRemovePlaylistCommand.ExecuteAsync(null);
        }

        vm.IsRemovePlaylistConfirmOpen.Should().BeFalse();
        vm.StandalonePlaylists.Should().NotContain(p => p.Id == playlist.Id);
        vm.FilteredLibraries.Should().NotContain(i => i.Playlist != null && i.Playlist.Id == playlist.Id);
        await using var verifyDb = await _contextFactory.CreateDbContextAsync();
        (await verifyDb.Playlists.FindAsync(playlist.Id)).Should().BeNull();
    }

    [Fact]
    public async Task ShowClearAllConfirmDialog_WhenConfirmationDisabled_ClearsQueueImmediately()
    {
        var items = new ObservableCollection<DownloadItem>
        {
            new() { Url = "https://youtube.com/watch?v=q1", Status = DownloadStatus.Queued }
        };
        var queueManager = new Mock<IDownloadQueueManager>();
        queueManager.SetupGet(q => q.QueueItems).Returns(items);
        queueManager.SetupProperty(q => q.MaxConcurrentDownloads, 3);
        queueManager.Setup(q => q.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics { TotalItems = 1 });

        var settings = new AppSettings { ConfirmBeforeClearQueue = false };
        var vm = new QueueViewModel(
            queueManager.Object,
            new Mock<ILoggerService>().Object,
            new Mock<IBatchImportService>().Object,
            settings: settings).WithoutTimers();

        await vm.ShowClearAllConfirmDialogCommand.ExecuteAsync(null);

        vm.IsClearAllConfirmDialogOpen.Should().BeFalse();
        queueManager.Verify(q => q.ClearAllAsync(), Times.Once);
    }

    [Fact]
    public async Task ShowClearAllConfirmDialog_WhenConfirmationEnabled_OpensDialogWithoutClearing()
    {
        var items = new ObservableCollection<DownloadItem>
        {
            new() { Url = "https://youtube.com/watch?v=q2", Status = DownloadStatus.Queued }
        };
        var queueManager = new Mock<IDownloadQueueManager>();
        queueManager.SetupGet(q => q.QueueItems).Returns(items);
        queueManager.SetupProperty(q => q.MaxConcurrentDownloads, 3);
        queueManager.Setup(q => q.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics { TotalItems = 1 });

        var settings = new AppSettings { ConfirmBeforeClearQueue = true };
        var vm = new QueueViewModel(
            queueManager.Object,
            new Mock<ILoggerService>().Object,
            new Mock<IBatchImportService>().Object,
            settings: settings).WithoutTimers();

        await vm.ShowClearAllConfirmDialogCommand.ExecuteAsync(null);

        vm.IsClearAllConfirmDialogOpen.Should().BeTrue();
        queueManager.Verify(q => q.ClearAllAsync(), Times.Never);
    }
}
