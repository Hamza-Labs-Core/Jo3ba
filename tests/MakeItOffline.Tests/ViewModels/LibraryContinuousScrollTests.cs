using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

public sealed class LibraryContinuousScrollTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly VideoRepository _repository;

    public LibraryContinuousScrollTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();

        _contextFactory = new TestDbContextFactory(options);
        _repository = new VideoRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private async Task SeedVideosAsync(int count, int? channelId = null, string titlePrefix = "Video")
    {
        var baseTime = DateTime.UtcNow;
        var batch = new List<Video>(count);
        for (int i = 0; i < count; i++)
        {
            batch.Add(new Video
            {
                Url = $"https://example.com/{titlePrefix.ToLowerInvariant()}-{channelId ?? 0}-{i}",
                Title = $"{titlePrefix} {i:D4}",
                Uploader = channelId.HasValue ? $"Channel {channelId}" : "Uploader",
                ChannelId = channelId,
                Status = DownloadStatus.Complete,
                CreatedAt = baseTime.AddMinutes(-i),
                DownloadedAt = baseTime.AddMinutes(-i)
            });
        }

        await _repository.AddBatchAsync(batch);
    }

    private static async Task WaitUntilIdleAsync(LibraryViewModel vm)
    {
        await TestWait.ForIdleAsync(vm);
        await TestWait.UntilAsync(() => !vm.IsLoadingMore, "the next chunk finishes loading");
    }

    [Fact]
    public async Task DefaultMode_IsPaged_AndContinuousScrollIsFalse()
    {
        await SeedVideosAsync(60);
        var settings = new AppSettings();
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);
        await WaitUntilIdleAsync(vm);

        settings.ContinuousScrollMode.Should().BeFalse("paged mode must remain the default for backward compatibility");
        vm.ContinuousScrollMode.Should().BeFalse();
        vm.IsPagedMode.Should().BeTrue();
        vm.Videos.Should().HaveCount(25);
        vm.TotalCount.Should().Be(60);
        vm.CanGoNext.Should().BeTrue();
    }

    [Fact]
    public async Task EnableContinuousScrollMode_LoadsFirstChunk_AndUpdatesStatusText()
    {
        await SeedVideosAsync(120);
        var settings = new AppSettings { ContinuousScrollMode = true };
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);
        await WaitUntilIdleAsync(vm);

        vm.ContinuousScrollMode.Should().BeTrue();
        vm.IsPagedMode.Should().BeFalse();
        vm.Videos.Should().HaveCount(25);
        vm.LoadedCount.Should().Be(25);
        vm.TotalCount.Should().Be(120);
        vm.HasMoreChunks.Should().BeTrue();
        vm.CanLoadMoreChunks.Should().BeTrue();
        vm.ContinuousScrollStatusText.Should().Be("Showing 25 of 120 videos");
    }

    [Fact]
    public async Task LoadNextChunkAsync_AppendsIncrementally_WithoutDuplicates()
    {
        await SeedVideosAsync(70);
        var settings = new AppSettings { ContinuousScrollMode = true };
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);
        await WaitUntilIdleAsync(vm);

        await vm.LoadNextChunkAsync();
        vm.Videos.Should().HaveCount(50);
        vm.LoadedCount.Should().Be(50);
        vm.HasMoreChunks.Should().BeTrue();
        vm.ContinuousScrollStatusText.Should().Be("Showing 50 of 70 videos");

        await vm.LoadNextChunkAsync();
        vm.Videos.Should().HaveCount(70);
        vm.LoadedCount.Should().Be(70);
        vm.HasMoreChunks.Should().BeFalse();
        vm.CanLoadMoreChunks.Should().BeFalse();
        vm.Videos.Select(v => v.Id).Should().OnlyHaveUniqueItems();

        // Calling again at end of feed is a clean no-op
        await vm.LoadNextChunkAsync();
        vm.Videos.Should().HaveCount(70);
    }

    [Fact]
    public async Task LoadNextChunkAsync_WhenCancelled_DoesNotAppendStaleChunk()
    {
        await SeedVideosAsync(80);
        var settings = new AppSettings { ContinuousScrollMode = true };
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);
        await WaitUntilIdleAsync(vm);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await vm.LoadNextChunkAsync(cts.Token);

        vm.Videos.Should().HaveCount(25);
        vm.LoadedCount.Should().Be(25);
        vm.IsLoadingMore.Should().BeFalse();
    }

    [Fact]
    public async Task ContinuousScrollMode_ChangingSearchOrChannelFilter_ResetsFeedCleanly()
    {
        var channel = new Channel
        {
            Name = "Science Channel",
            Url = "https://example.com/c/science",
            CreatedAt = DateTime.UtcNow
        };
        _context.Channels.Add(channel);
        await _context.SaveChangesAsync();

        await SeedVideosAsync(40, channelId: null, titlePrefix: "General");
        await SeedVideosAsync(35, channelId: channel.Id, titlePrefix: "Quantum");

        var settings = new AppSettings { ContinuousScrollMode = true };
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);
        await WaitUntilIdleAsync(vm);

        await vm.LoadNextChunkAsync();
        vm.Videos.Should().HaveCount(50);

        // Switch to channel filter: must reset and load chunk 1 of that channel only
        vm.SelectedChannel = channel;
        await WaitUntilIdleAsync(vm);

        vm.TotalCount.Should().Be(35);
        vm.Videos.Should().HaveCount(25);
        vm.Videos.Should().OnlyContain(v => v.ChannelId == channel.Id);

        // Load second chunk of the filtered channel
        await vm.LoadNextChunkAsync();
        vm.Videos.Should().HaveCount(35);
        vm.HasMoreChunks.Should().BeFalse();

        // Clear channel and apply search query
        vm.SelectedChannel = null;
        await WaitUntilIdleAsync(vm);
        vm.SearchQuery = "Quantum";
        await WaitUntilIdleAsync(vm);

        vm.TotalCount.Should().Be(35);
        vm.Videos.Should().HaveCount(25);
        vm.Videos.Should().OnlyContain(v => v.Title.Contains("Quantum", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ContinuousScrollMode_SwitchingSortOrder_ResetsFeedFromStart()
    {
        await SeedVideosAsync(60, titlePrefix: "Item");
        var settings = new AppSettings { ContinuousScrollMode = true };
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);
        await WaitUntilIdleAsync(vm);

        await vm.LoadNextChunkAsync();
        vm.Videos.Should().HaveCount(50);

        await vm.ChangeSortCommand.ExecuteAsync(VideoSortBy.Title);
        await WaitUntilIdleAsync(vm);

        vm.Videos.Should().HaveCount(25);
        vm.LoadedCount.Should().Be(25);
        vm.Videos.First().Title.Should().Be("Item 0059");
    }

    [Fact]
    public async Task LoadNextChunkAsync_EnforcesBoundedMemoryWindow_WhenMaxInMemoryExceeded()
    {
        await SeedVideosAsync(90);
        var settings = new AppSettings { ContinuousScrollMode = true };
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings)
        {
            MaxInMemoryVideos = 40
        };
        await WaitUntilIdleAsync(vm);

        vm.Videos.Should().HaveCount(25);

        await vm.LoadNextChunkAsync(); // 25 + 25 = 50 -> bounded to 40
        vm.Videos.Count.Should().BeLessOrEqualTo(40);
        vm.Videos.Select(v => v.Id).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task ContinuousScrollMode_SyncsWithAppSettings_AndResetsWithSettingsDefaults()
    {
        await SeedVideosAsync(60);
        var settings = new AppSettings { ContinuousScrollMode = false };
        var vm = new LibraryViewModel(_repository, _contextFactory, settings: settings);
        await WaitUntilIdleAsync(vm);

        vm.ContinuousScrollMode.Should().BeFalse();

        // Toggling in Settings updates LibraryViewModel
        settings.ContinuousScrollMode = true;
        await WaitUntilIdleAsync(vm);
        vm.ContinuousScrollMode.Should().BeTrue();

        // Toggling in LibraryViewModel updates Settings
        vm.ToggleContinuousScrollModeCommand.Execute(null);
        await WaitUntilIdleAsync(vm);
        settings.ContinuousScrollMode.Should().BeFalse();
        vm.ContinuousScrollMode.Should().BeFalse();

        // SettingsDefaults.Reset restores default (false)
        settings.ContinuousScrollMode = true;
        SettingsDefaults.Reset(settings, SettingsSection.General);
        settings.ContinuousScrollMode.Should().BeFalse();
    }
}
