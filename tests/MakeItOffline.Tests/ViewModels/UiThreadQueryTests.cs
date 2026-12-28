using System;
using System.Collections.Generic;
using System.Diagnostics;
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
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// A finished or failed download refreshes the Subscriptions rows and counts the Library views again. Those queries
/// run synchronously in SQLite (see <c>SqliteAsyncBlocksCallerTests</c>), so on the window's thread they froze the
/// app for seconds. The fakes here block like SQLite does; the refresh must hand the caller back at once.
/// </summary>
public sealed class UiThreadQueryTests
{
    /// <summary>Longer than any test machine needs to start a task; far shorter than the blocked query.</summary>
    private static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan Blocked = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task QueryAsync_OnTheUiThread_ReturnsToTheCallerWhileTheQueryRuns()
    {
        using var release = new ManualResetEventSlim();
        var caller = Environment.CurrentManagedThreadId;
        var ranOn = 0;
        var watch = Stopwatch.StartNew();

        var task = UiThread.QueryAsync("test", () =>
        {
            ranOn = Environment.CurrentManagedThreadId;
            release.Wait(Blocked);
            return Task.FromResult(42);
        }, () => true);

        watch.Elapsed.Should().BeLessThan(Quick);
        task.IsCompleted.Should().BeFalse();
        release.Set();
        (await task).Should().Be(42);
        ranOn.Should().NotBe(caller);
    }

    [Fact]
    public async Task QueryAsync_OffTheUiThread_RunsWhereItIsCalled()
    {
        var caller = Environment.CurrentManagedThreadId;
        var ranOn = 0;

        var task = UiThread.QueryAsync("test", () =>
        {
            ranOn = Environment.CurrentManagedThreadId;
            return Task.FromResult(1);
        }, () => false);

        task.IsCompleted.Should().BeTrue();
        (await task).Should().Be(1);
        ranOn.Should().Be(caller);
    }

    [Fact]
    public void QueryAsync_WithoutARunningApp_IsNotOnTheUiThread()
    {
        UiThread.IsCurrent.Should().BeFalse("unit tests have no Avalonia application");
    }

    [Fact]
    public async Task Subscriptions_DownloadEnded_DoesNotBlockTheUiThreadWhileCounting()
    {
        var service = new Mock<ISubscriptionService>();
        using var release = new ManualResetEventSlim();
        var block = false;
        var pending = 3;
        service.Setup(s => s.GetAllChannelSubscriptionsAsync()).Returns(() =>
        {
            if (block)
                release.Wait(Blocked); // SQLite runs the query before the task is returned
            return Task.FromResult<IEnumerable<Channel>>(new[] { new Channel { Id = 1, Name = "A", Url = "a", PendingDownloadCount = pending } });
        });
        service.Setup(s => s.GetAllPlaylistSubscriptionsAsync()).ReturnsAsync(Array.Empty<Playlist>());
        service.Setup(s => s.GetSubscriptionStatsAsync()).ReturnsAsync(() => new SubscriptionStats { TotalPendingDownloads = pending });
        var queue = new Mock<IDownloadQueueManager>();
        var settings = new AppSettings();
        var vm = new SubscriptionsViewModel(service.Object, new BackgroundPollingService(service.Object, settings), settings, queue: queue.Object)
        {
            IsOnUiThread = () => true
        };
        await WaitUntilAsync(() => vm.Channels.Count == 1 && vm.Stats?.TotalPendingDownloads == 3);

        block = true;
        pending = 2;
        var watch = Stopwatch.StartNew();
        queue.Raise(q => q.DownloadEnded += null, queue.Object, new DownloadItem { Status = MakeItOffline.Avalonia.Models.DownloadStatus.Complete });
        watch.Elapsed.Should().BeLessThan(Quick, "the counting runs on a background thread");
        vm.Channels.Single().PendingDownloadCount.Should().Be(3, "the rows change only once the query is done");

        release.Set();
        await WaitUntilAsync(() => vm.Channels.Single().PendingDownloadCount == 2 && vm.Stats?.TotalPendingDownloads == 2);
        vm.Channels.Single().PendingDownloadCount.Should().Be(2);
        vm.Stats!.TotalPendingDownloads.Should().Be(2);
    }

    [Fact]
    public async Task Library_CountingTheViewsAfterADownload_DoesNotBlockTheUiThread()
    {
        var repository = new Mock<IVideoRepository>();
        using var release = new ManualResetEventSlim();
        var counts = new SystemViewCounts(7, 1, 0, 0, 0, 0, 7, 1, 0, 0, 0);
        repository.Setup(r => r.GetSystemViewCountsAsync(It.IsAny<LibraryFilter?>(), It.IsAny<DateTime?>())).Returns(() =>
        {
            release.Wait(Blocked);
            return Task.FromResult(counts);
        });
        repository.Setup(r => r.GetNewCountsByChannelAsync()).ReturnsAsync(new Dictionary<int, int> { [4] = 1 });
        release.Set();
        var library = new LibraryViewModel(repository.Object);
        await WaitUntilAsync(() => !library.IsLoading);
        release.Reset();
        library.IsOnUiThread = () => true;

        var watch = Stopwatch.StartNew();
        var refresh = library.RefreshCompletedDownloadAsync("https://example.com/v");
        watch.Elapsed.Should().BeLessThan(Quick, "the counting runs on a background thread");
        refresh.IsCompleted.Should().BeFalse();

        release.Set();
        await refresh;
        library.SystemViewCounts.Should().Be(counts);
        library.NewCountsByChannel.Should().ContainKey(4);
    }

    [Fact]
    public async Task Library_PageLoad_RunsItsQueriesOffTheUiThread()
    {
        var repository = new Mock<IVideoRepository>();
        var caller = 0;
        var countedOn = 0;
        var pagedOn = 0;
        repository.Setup(r => r.CountAsync(It.IsAny<LibraryFilter>())).Returns(() =>
        {
            countedOn = Environment.CurrentManagedThreadId;
            return Task.FromResult(1);
        });
        repository.Setup(r => r.GetPageAsync(It.IsAny<LibraryFilter>(), It.IsAny<VideoSortBy>(), It.IsAny<bool>(), It.IsAny<int>(),
                It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                pagedOn = Environment.CurrentManagedThreadId;
                return Task.FromResult<IReadOnlyList<Video>>(new[] { new Video { Id = 1, Url = "u", Title = "t" } });
            });
        var library = new LibraryViewModel(repository.Object);
        await WaitUntilAsync(() => !library.IsLoading && library.Videos.Count == 1);
        library.IsOnUiThread = () => true;

        caller = Environment.CurrentManagedThreadId;
        await library.RefreshCurrentPageAsync();

        library.Videos.Should().ContainSingle();
        countedOn.Should().NotBe(caller);
        pagedOn.Should().NotBe(caller);
    }

    [Fact]
    public async Task Library_ManyDownloadsFinishingTogether_ShouldCountOnceMore_NotOnceEach()
    {
        var repository = new Mock<IVideoRepository>();
        using var release = new ManualResetEventSlim(true);
        var asked = 0;
        repository.Setup(r => r.GetSystemViewCountsAsync(It.IsAny<LibraryFilter?>(), It.IsAny<DateTime?>())).Returns(() =>
        {
            var number = Interlocked.Increment(ref asked);
            release.Wait(Blocked);
            return Task.FromResult(new SystemViewCounts(number, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        });
        repository.Setup(r => r.GetNewCountsByChannelAsync()).ReturnsAsync(new Dictionary<int, int>());
        var library = new LibraryViewModel(repository.Object);
        await WaitUntilAsync(() => !library.IsLoading);
        library.IsOnUiThread = () => true;
        release.Reset();
        var before = asked;

        var refreshes = Enumerable.Range(0, 9).Select(_ => library.RefreshSystemViewCountsAsync()).ToList();
        release.Set();
        await Task.WhenAll(refreshes);

        asked.Should().Be(before + 2, "the second count sees what all of them changed");
        library.SystemViewCounts.All.Should().Be(asked, "the newest count is shown");
    }

    [Fact]
    public async Task Library_Sidebar_IsReadOffTheUiThread()
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(connection).Options;
        await using (var context = new MakeItOfflineDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            context.Channels.Add(new Channel { Name = "Channel", Url = "https://example.com/c" });
            await context.SaveChangesAsync();
        }

        var threads = new System.Collections.Concurrent.ConcurrentQueue<int>();
        var factory = new Mock<IDbContextFactory<MakeItOfflineDbContext>>();
        MakeItOfflineDbContext Create()
        {
            threads.Enqueue(Environment.CurrentManagedThreadId);
            return new MakeItOfflineDbContext(options);
        }

        factory.Setup(f => f.CreateDbContext()).Returns(Create);
        factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Create);
        var library = new LibraryViewModel(new Mock<IVideoRepository>().Object, contextFactory: factory.Object);
        await WaitUntilAsync(() => library.Channels.Count == 1 && !library.IsLoading);
        library.IsOnUiThread = () => true;
        threads.Clear();

        var caller = Environment.CurrentManagedThreadId;
        await library.LoadChannelsAsync();

        library.Channels.Should().ContainSingle();
        threads.Should().NotBeEmpty().And.NotContain(caller, "a query on the window's thread freezes the window");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(10);
    }
}
