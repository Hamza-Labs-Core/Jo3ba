using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Unit tests for DownloadQueueManager
/// </summary>
public class DownloadQueueManagerTests : IAsyncLifetime
{
    private MakeItOfflineDbContext _context = null!;
    private TestDbContextFactory _contextFactory = null!;
    private IDownloadQueueRepository _queueRepository = null!;
    private IVideoRepository _videoRepository = null!;
    private DownloadService _downloadService = null!;
    private ILoggerService _logger = null!;
    private IDownloadThrottleService _throttleService = null!;
    private DownloadQueueManager _queueManager = null!;
    private AppSettings _settings = null!;

    public async Task InitializeAsync()
    {
        // Create in-memory database for testing
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;

        _context = new MakeItOfflineDbContext(options);
        await _context.Database.EnsureCreatedAsync();
        _contextFactory = new TestDbContextFactory(options);

        _queueRepository = new DownloadQueueRepository(_contextFactory);
        _videoRepository = new VideoRepository(_contextFactory);
        _logger = new TestLoggerService();

        _settings = new AppSettings
        {
            MaxConcurrentDownloads = 3,
            DownloadFolder = "/tmp/test-downloads",
            YtDlpPath = "yt-dlp",
            FFmpegPath = "ffmpeg",
            PerDomainConcurrentLimit = 2,
            DelayBetweenDownloadsMs = 100
        };

        _downloadService = new DownloadService(_settings, _videoRepository, _logger);
        _throttleService = new DownloadThrottleService(_settings, _logger);

        _queueManager = new DownloadQueueManager(
            _queueRepository,
            _downloadService,
            _logger,
            _throttleService,
            _settings);

        // Give a moment for initialization
        await Task.Delay(100);
    }

    [Fact]
    public async Task ClassicDownload_CompletesAndPersistsFileWithoutAddingVideo()
    {
        var directory = System.IO.Directory.CreateTempSubdirectory();
        var file = System.IO.Path.Combine(directory.FullName, "classic.mp4");
        var runner = new MakeItOffline.Tests.Helpers.FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, ct, _) =>
            {
                await System.IO.File.WriteAllTextAsync(file, "media", ct);
                return new YoutubeDLSharp.RunResult<string>(true, [], file);
            }
        };
        var service = new DownloadService(_settings, _videoRepository, _logger, null, runner);
        _settings.Download.UseDownloadArchive = true;
        var queue = new DownloadQueueManager(_queueRepository, service, _logger, _throttleService, _settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title })
        };
        var ended = new TaskCompletionSource<DownloadItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.DownloadEnded += (_, item) => ended.TrySetResult(item);
        try
        {
            await queue.AddToQueueAsync("https://example.org/one", DownloadPriority.Normal, null, null, null, true, directory.FullName);
            var item = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(DownloadStatus.Complete, item.Status);
            Assert.Equal(100, item.Progress);
            Assert.Equal(file, item.FilePath);
            Assert.Equal(directory.FullName, System.IO.Path.GetDirectoryName(runner.DownloadCalls.Single().Options!.Output));
            var row = await _context.DownloadQueue.AsNoTracking().SingleAsync();
            Assert.DoesNotContain("--download-archive", runner.DownloadCalls.Single().Options!.ToString());
            Assert.Null(row.VideoId);
            Assert.True(row.SkipLibrary);
            Assert.Equal(directory.FullName, row.SaveFolder);
            Assert.Equal(file, row.OutputFilePath);
            Assert.Empty(await _context.Videos.ToListAsync());

            var restored = new DownloadQueueManager(_queueRepository, service, _logger, _throttleService, _settings);
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (restored.QueueItems.Count == 0 && DateTime.UtcNow < deadline)
                    await Task.Delay(25);

                var completed = Assert.Single(restored.QueueItems);
                Assert.True(completed.SkipLibrary);
                Assert.Equal(DownloadStatus.Complete, completed.Status);
                Assert.Equal("Complete", completed.ProgressInfo);
                Assert.False(completed.IsWaitingForStream);
                Assert.Equal(file, completed.FilePath);
                Assert.Equal(100, completed.Progress);
                Assert.Equal(item.FileSizeBytes, completed.DownloadedBytes);
            }
            finally
            {
                await restored.StopQueueAsync();
            }
        }
        finally
        {
            await queue.StopQueueAsync();
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task AutomaticRetry_ShouldRunEachAttemptAsARunOfItsOwnOnTheSameTerminal()
    {
        var directory = System.IO.Directory.CreateTempSubdirectory();
        var file = System.IO.Path.Combine(directory.FullName, "retried.mp4");
        var terminal = new TerminalInstance { Title = "Retried" };
        var firstRun = terminal.RunId;
        var runner = new MakeItOffline.Tests.Helpers.FakeYtDlpRunner
        {
            // Fails until the queue starts a new run on the terminal for its automatic retry
            DownloadHandler = async (_, _, output, ct, _) =>
            {
                if (terminal.RunId == firstRun)
                {
                    output?.Report("line of the first try");
                    return new YoutubeDLSharp.RunResult<string>(false, ["ERROR: something unexpected happened"], null!);
                }
                output?.Report("line of the second try");
                await System.IO.File.WriteAllTextAsync(file, "media", ct);
                return new YoutubeDLSharp.RunResult<string>(true, [], file);
            }
        };
        var service = new DownloadService(_settings, _videoRepository, _logger, null, runner);
        var acquired = 0;
        var queue = new DownloadQueueManager(_queueRepository, service, _logger, _throttleService, _settings)
        {
            AcquireTerminalAsync = _ =>
            {
                Interlocked.Increment(ref acquired);
                return Task.FromResult<TerminalInstance?>(terminal);
            },
            RetryDelay = TimeSpan.FromMilliseconds(10)
        };
        var ended = new TaskCompletionSource<DownloadItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.DownloadEnded += (_, item) => ended.TrySetResult(item);
        try
        {
            await queue.AddToQueueAsync("https://example.org/retried", DownloadPriority.Normal, null, null, null, true, directory.FullName);
            var item = await ended.Task.WaitAsync(TimeSpan.FromSeconds(20));
            terminal.Flush();

            Assert.Equal(DownloadStatus.Complete, item.Status);
            Assert.Equal(1, acquired);
            var attempts = item.Attempts.ToList();
            Assert.True(attempts.Count >= 2, $"expected an automatic retry, got {attempts.Count} attempt(s)");
            Assert.Equal(attempts.Count, attempts.Select(a => a.RunId).Distinct().Count());
            Assert.Equal(terminal.RunId, item.LatestAttempt!.RunId);
            Assert.Contains("line of the first try", attempts[0].GetOutput());
            Assert.Contains("line of the second try", item.GetOutput());
            Assert.DoesNotContain("line of the first try", item.GetOutput());
            Assert.DoesNotContain("line of the first try", terminal.Output);
        }
        finally
        {
            await queue.StopQueueAsync();
            directory.Delete(true);
        }
    }

    public async Task DisposeAsync()
    {
        await _queueManager.StopQueueAsync();
        await _context.DisposeAsync();
    }

    [Fact]
    public async Task AddToQueueAsync_ShouldAddItem()
    {
        // Arrange
        var url = "https://example.com/video1";

        // Act
        await _queueManager.AddToQueueAsync(url);
        await Task.Delay(100); // Wait for UI thread

        // Assert
        Assert.Single(_queueManager.QueueItems);
        Assert.Equal(url, _queueManager.QueueItems[0].Url);
        Assert.Equal(DownloadStatus.Queued, _queueManager.QueueItems[0].Status);
        Assert.Equal(DownloadPriority.Normal, _queueManager.QueueItems[0].Priority);
    }

    [Fact]
    public async Task AddToQueueAsync_ShouldShowTheChannelAndPlaylistsTheVideoBelongsTo()
    {
        var channel = new MakeItOffline.Avalonia.Models.Data.Channel { Url = "https://youtube.com/@speaker", Name = "Speaker", CreatedAt = DateTime.UtcNow };
        var video = new MakeItOffline.Avalonia.Models.Data.Video { Url = "https://example.com/known", Title = "Talk", Channel = channel, CreatedAt = DateTime.UtcNow };
        var playlist = new MakeItOffline.Avalonia.Models.Data.Playlist { Url = "https://youtube.com/playlist?list=PL1", Name = "Lectures", CreatedAt = DateTime.UtcNow };
        _context.PlaylistVideos.Add(new MakeItOffline.Avalonia.Models.Data.PlaylistVideo { Playlist = playlist, Video = video, AddedAt = DateTime.UtcNow });
        await _context.SaveChangesAsync();

        await _queueManager.AddToQueueAsync("https://example.com/known");
        await _queueManager.AddToQueueAsync("https://example.com/unknown");

        Assert.Equal("Channel: Speaker · Playlist: Lectures", _queueManager.QueueItems.Single(i => i.Url.EndsWith("known") && !i.Url.EndsWith("unknown")).Source);
        Assert.Null(_queueManager.QueueItems.Single(i => i.Url.EndsWith("unknown")).Source);
    }

    [Theory]
    [InlineData("Speaker", new string[0], "Channel: Speaker")]
    [InlineData(null, new[] { "Lectures" }, "Playlist: Lectures")]
    [InlineData("Speaker", new[] { "B", "A", "C", "A" }, "Channel: Speaker · Playlists: A, B +1 more")]
    [InlineData(" ", new string[0], null)]
    public void DescribeSource_ShouldNameTheChannelAndPlaylists(string? channel, string[] playlists, string? expected)
    {
        Assert.Equal(expected, VideoRepository.DescribeSource(channel, playlists));
    }

    [Fact]
    public async Task AddToQueueAsync_ShouldNotAddDuplicates()
    {
        // Arrange
        var url = "https://example.com/video1";

        // Act
        await _queueManager.AddToQueueAsync(url);
        await Task.Delay(100);
        await _queueManager.AddToQueueAsync(url); // Duplicate
        await Task.Delay(100);

        // Assert
        Assert.Single(_queueManager.QueueItems);
    }

    [Fact]
    public async Task AddToQueueAsync_ShouldSetPriority()
    {
        // Arrange
        var url = "https://example.com/video1";

        // Act
        await _queueManager.AddToQueueAsync(url, DownloadPriority.High);
        await Task.Delay(100);

        // Assert
        Assert.Equal(DownloadPriority.High, _queueManager.QueueItems[0].Priority);
    }

    [Fact]
    public async Task AddBatchToQueueAsync_ShouldAddMultipleItems()
    {
        // Arrange
        var urls = new[]
        {
            "https://example.com/video1",
            "https://example.com/video2",
            "https://example.com/video3"
        };

        // Act
        await _queueManager.AddBatchToQueueAsync(urls);
        await Task.Delay(300);

        // Assert
        Assert.Equal(3, _queueManager.QueueItems.Count);
    }

    [Fact]
    public async Task RemoveFromQueueAsync_ShouldRemoveItem()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await Task.Delay(100);
        var queueId = _queueManager.QueueItems[0].QueueId;

        // Act
        await _queueManager.RemoveFromQueueAsync(queueId);
        await Task.Delay(100);

        // Assert
        Assert.Empty(_queueManager.QueueItems);
    }

    [Fact]
    public async Task SetPriorityAsync_ShouldUpdatePriority()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await Task.Delay(100);
        var queueId = _queueManager.QueueItems[0].QueueId;

        // Act
        await _queueManager.SetPriorityAsync(queueId, DownloadPriority.High);
        await Task.Delay(100);

        // Assert
        Assert.Equal(DownloadPriority.High, _queueManager.QueueItems[0].Priority);
    }

    [Fact]
    public async Task MoveToTopAsync_ShouldMoveItemToTop()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await _queueManager.AddToQueueAsync("https://example.com/video2");
        await _queueManager.AddToQueueAsync("https://example.com/video3");
        await Task.Delay(300);

        var secondItemId = _queueManager.QueueItems[1].QueueId;
        var secondItemUrl = _queueManager.QueueItems[1].Url;

        // Act
        await _queueManager.MoveToTopAsync(secondItemId);
        await Task.Delay(100);

        // Assert
        Assert.Equal(secondItemUrl, _queueManager.QueueItems[0].Url);
    }

    [Fact]
    public async Task MoveToBottomAsync_ShouldMoveItemToBottom()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await _queueManager.AddToQueueAsync("https://example.com/video2");
        await _queueManager.AddToQueueAsync("https://example.com/video3");
        await Task.Delay(300);

        var firstItemId = _queueManager.QueueItems[0].QueueId;
        var firstItemUrl = _queueManager.QueueItems[0].Url;

        // Act
        await _queueManager.MoveToBottomAsync(firstItemId);
        await Task.Delay(100);

        // Assert
        Assert.Equal(firstItemUrl, _queueManager.QueueItems[^1].Url);
    }

    [Fact]
    public async Task MoveUpAsync_ShouldMoveItemUp()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await _queueManager.AddToQueueAsync("https://example.com/video2");
        await Task.Delay(200);

        var secondItemId = _queueManager.QueueItems[1].QueueId;
        var secondItemUrl = _queueManager.QueueItems[1].Url;

        // Act
        await _queueManager.MoveUpAsync(secondItemId);
        await Task.Delay(100);

        // Assert
        Assert.Equal(secondItemUrl, _queueManager.QueueItems[0].Url);
    }

    [Fact]
    public async Task MoveDownAsync_ShouldMoveItemDown()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await _queueManager.AddToQueueAsync("https://example.com/video2");
        await Task.Delay(200);

        var firstItemId = _queueManager.QueueItems[0].QueueId;
        var firstItemUrl = _queueManager.QueueItems[0].Url;

        // Act
        await _queueManager.MoveDownAsync(firstItemId);
        await Task.Delay(100);

        // Assert
        Assert.Equal(firstItemUrl, _queueManager.QueueItems[1].Url);
    }

    [Fact]
    public async Task GetStatisticsAsync_ShouldReturnCorrectCounts()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await _queueManager.AddToQueueAsync("https://example.com/video2");
        await Task.Delay(200);

        // Act
        var stats = await _queueManager.GetStatisticsAsync();

        // Assert
        Assert.Equal(2, stats.TotalItems);
        Assert.Equal(2, stats.QueuedItems);
        Assert.Equal(0, stats.ActiveItems);
    }

    [Fact]
    public async Task ClearCompletedAsync_ShouldRemoveCompletedItems()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await _queueManager.AddToQueueAsync("https://example.com/video2");
        await Task.Delay(200);

        _queueManager.QueueItems[0].Status = DownloadStatus.Complete;

        // Act
        await _queueManager.ClearCompletedAsync();
        await Task.Delay(100);

        // Assert
        Assert.Single(_queueManager.QueueItems);
        Assert.NotEqual(DownloadStatus.Complete, _queueManager.QueueItems[0].Status);
    }

    [Fact]
    public async Task ClearAllAsync_ShouldRemoveAllItems()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await _queueManager.AddToQueueAsync("https://example.com/video2");
        await Task.Delay(200);

        // Act
        await _queueManager.ClearAllAsync();
        await Task.Delay(100);

        // Assert
        Assert.Empty(_queueManager.QueueItems);
    }

    private async Task<(DownloadItem Item, TaskCompletionSource<DownloadStatus> StatusWhenStopped)> AddRunningItemAsync(TimeSpan stopDuration)
    {
        await _queueManager.AddToQueueAsync("https://example.com/running");
        await _queueManager.StopQueueAsync();
        var item = _queueManager.QueueItems.Single();
        var statusWhenStopped = new TaskCompletionSource<DownloadStatus>(TaskCreationOptions.RunContinuationsAsynchronously);

        item.Status = DownloadStatus.Downloading;
        item.CancellationTokenSource = new CancellationTokenSource();
        item.CancellationTokenSource.Token.Register(() =>
        {
            // Ending the yt-dlp process can take a long time
            statusWhenStopped.TrySetResult(item.Status);
            Thread.Sleep(stopDuration);
        });
        return (item, statusWhenStopped);
    }

    [Fact]
    public async Task ClearAllAsync_ShouldStopRunningDownloads()
    {
        var (item, stopped) = await AddRunningItemAsync(TimeSpan.Zero);

        await _queueManager.ClearAllAsync();

        Assert.True(item.CancellationTokenSource!.IsCancellationRequested);
        Assert.Equal(DownloadStatus.Cancelled, await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(_queueManager.QueueItems);
    }

    [Fact]
    public async Task ShutdownAsync_ShouldStopDownloadsAndKeepThemForTheNextStart()
    {
        var (item, stopped) = await AddRunningItemAsync(TimeSpan.Zero);

        await _queueManager.ShutdownAsync();

        Assert.Equal(DownloadStatus.Queued, await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(DownloadStatus.Queued, item.Status);
        Assert.Single(_queueManager.QueueItems);
    }

    [Fact]
    public async Task PauseDownloadAsync_ShouldNotWaitForTheProcessToEnd()
    {
        var (item, stopped) = await AddRunningItemAsync(TimeSpan.FromSeconds(5));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await _queueManager.PauseDownloadAsync(item.QueueId);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Pausing took {watch.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(DownloadStatus.Paused, await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(DownloadStatus.Paused, item.Status);
    }

    [Fact]
    public async Task PauseAll_ShouldHoldTheQueueSoNothingNewStartsUntilResumed()
    {
        var (item, stopped) = await AddRunningItemAsync(TimeSpan.Zero);
        await _queueManager.StartQueueAsync();

        await _queueManager.PauseAllAsync();
        Assert.Equal(DownloadStatus.Paused, await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(_queueManager.IsPausedByUser);

        // A video found by a subscription check must not start while everything is paused
        await _queueManager.AddToQueueAsync("https://example.com/found-while-paused");
        await Task.Delay(300);
        var found = _queueManager.QueueItems.Single(q => q.Url.EndsWith("found-while-paused"));
        Assert.Equal(DownloadStatus.Queued, found.Status);
        Assert.Equal(DownloadStatus.Paused, item.Status);

        await _queueManager.ResumeAllAsync();
        Assert.False(_queueManager.IsPausedByUser);
    }

    [Fact]
    public async Task AFullDrive_ShouldPauseTheQueueOnce_AndResumeAllShouldCheckThoseDownloadsAgain()
    {
        await _queueManager.AddToQueueAsync("https://example.com/full-1");
        await _queueManager.AddToQueueAsync("https://example.com/full-2");
        await _queueManager.StartQueueAsync();
        var messages = new System.Collections.Generic.List<string>();
        _queueManager.PausedForDiskSpace += (_, message) => messages.Add(message);
        foreach (var item in _queueManager.QueueItems)
        {
            item.Status = DownloadStatus.Failed;
            item.ErrorType = YtDlpErrorType.InsufficientDiskSpace;
            item.ErrorMessage = "Not enough free space on D:";
        }

        // Two downloads hit the full drive at the same time: one message
        _queueManager.PauseForDiskSpace(_queueManager.QueueItems[0]);
        _queueManager.PauseForDiskSpace(_queueManager.QueueItems[1]);

        Assert.Equal(["Not enough free space on D:"], messages);
        Assert.True(_queueManager.IsPausedForDiskSpace);
        Assert.True(_queueManager.IsPausedByUser);

        await _queueManager.ResumeAllAsync();

        Assert.False(_queueManager.IsPausedForDiskSpace);
        Assert.False(_queueManager.IsPausedByUser);
        Assert.DoesNotContain(_queueManager.QueueItems, q => q.Status == DownloadStatus.Failed);
        await _queueManager.StopQueueAsync();
    }

    [Fact]
    public async Task CancelDownloadAsync_ShouldNotWaitForTheProcessToEnd()
    {
        var (item, stopped) = await AddRunningItemAsync(TimeSpan.FromSeconds(5));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        await _queueManager.CancelDownloadAsync(item.QueueId);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Cancelling took {watch.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(DownloadStatus.Cancelled, await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task QueuePersistence_ShouldSurviveRestart()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1", DownloadPriority.High);
        await _queueManager.AddToQueueAsync("https://example.com/video2", DownloadPriority.Normal);
        await Task.Delay(200);

        // Simulate app restart - create new queue manager with same repository
        var newThrottleService = new DownloadThrottleService(_settings, _logger);
        var newQueueManager = new DownloadQueueManager(
            _queueRepository,
            _downloadService,
            _logger,
            newThrottleService,
            _settings);

        await Task.Delay(200); // Wait for loading

        // Assert
        Assert.Equal(2, newQueueManager.QueueItems.Count);
        Assert.Equal("https://example.com/video1", newQueueManager.QueueItems[0].Url);
        Assert.Equal(DownloadPriority.High, newQueueManager.QueueItems[0].Priority);

        // Cleanup
        await newQueueManager.StopQueueAsync();
    }

    [Fact]
    public async Task AddToQueueAsync_WithAProfile_ShouldShowItAndKeepItAcrossARestart()
    {
        var profile = new MakeItOffline.Avalonia.Models.Data.DownloadProfile { Name = "Audio Only (MP3)", AudioOnly = true, AudioFormat = "mp3" };
        _context.DownloadProfiles.Add(profile);
        await _context.SaveChangesAsync();
        var profiles = new ProfileRepository(_contextFactory);
        var downloads = new DownloadService(_settings, _videoRepository, _logger, null, null, profiles);
        var manager = new DownloadQueueManager(_queueRepository, downloads, _logger, new DownloadThrottleService(_settings, _logger), _settings);
        await manager.PauseAllAsync();

        await manager.AddToQueueAsync("https://example.com/with-profile", DownloadPriority.Normal, null, profile.Id);
        await manager.AddToQueueAsync("https://example.com/without-profile", DownloadPriority.Normal, null, null);

        var added = manager.QueueItems.Single(i => i.Url.EndsWith("with-profile"));
        Assert.Equal(profile.Id, added.ProfileId);
        Assert.Equal("Profile: Audio Only (MP3)", added.ProfileDisplay);
        Assert.Null(manager.QueueItems.Single(i => i.Url.EndsWith("without-profile")).ProfileDisplay);

        var restarted = new DownloadQueueManager(_queueRepository, downloads, _logger, new DownloadThrottleService(_settings, _logger), _settings);
        await Task.Delay(300);
        var restored = restarted.QueueItems.Single(i => i.Url.EndsWith("with-profile"));
        Assert.Equal(profile.Id, restored.ProfileId);
        Assert.Equal("Profile: Audio Only (MP3)", restored.ProfileDisplay);
        Assert.Null(restarted.QueueItems.Single(i => i.Url.EndsWith("without-profile")).ProfileId);

        await restarted.StopQueueAsync();
        await manager.StopQueueAsync();
    }

    [Fact]
    public async Task AddToQueueAsync_WithAProfileThatNoLongerExists_ShouldQueueWithoutAProfileName()
    {
        var downloads = new DownloadService(_settings, _videoRepository, _logger, null, null, new ProfileRepository(_contextFactory));
        var manager = new DownloadQueueManager(_queueRepository, downloads, _logger, new DownloadThrottleService(_settings, _logger), _settings);
        await manager.PauseAllAsync();

        await manager.AddToQueueAsync("https://example.com/deleted-profile", DownloadPriority.Normal, null, 4242);

        var added = manager.QueueItems.Single(i => i.Url.EndsWith("deleted-profile"));
        Assert.Equal(4242, added.ProfileId);
        Assert.Null(added.ProfileDisplay);
        await manager.StopQueueAsync();
    }

    [Fact]
    public async Task MaxConcurrentDownloads_ShouldBeRespected()
    {
        // Arrange
        _queueManager.MaxConcurrentDownloads = 2;

        // Act & Assert
        Assert.Equal(2, _queueManager.MaxConcurrentDownloads);
    }

    [Fact]
    public async Task ActiveDownloadCount_ShouldBeZeroInitially()
    {
        // Assert
        Assert.Equal(0, _queueManager.ActiveDownloadCount);
    }

    [Fact]
    public async Task AddToQueueAsync_ShouldExtractDomain()
    {
        // Arrange
        var url = "https://www.youtube.com/watch?v=test123";

        // Act
        await _queueManager.AddToQueueAsync(url);
        await Task.Delay(100);

        // Assert
        Assert.Single(_queueManager.QueueItems);
        Assert.Equal("www.youtube.com", _queueManager.QueueItems[0].Domain);
    }

    [Fact]
    public async Task GetStatisticsAsync_ShouldIncludeDomainStatistics()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://www.youtube.com/watch?v=test1");
        await _queueManager.AddToQueueAsync("https://www.youtube.com/watch?v=test2");
        await _queueManager.AddToQueueAsync("https://vimeo.com/video1");
        await Task.Delay(300);

        // Act
        var stats = await _queueManager.GetStatisticsAsync();

        // Assert
        Assert.Equal(3, stats.TotalItems);
        Assert.NotNull(stats.DomainQueueCounts);
        Assert.Equal(2, stats.DomainQueueCounts["www.youtube.com"]);
        Assert.Equal(1, stats.DomainQueueCounts["vimeo.com"]);
    }

    [Fact]
    public async Task AddToQueueAsync_WithInvalidUrl_ShouldUseUnknownDomain()
    {
        // Arrange
        var invalidUrl = "not-a-valid-url";

        // Act
        await _queueManager.AddToQueueAsync(invalidUrl);
        await Task.Delay(100);

        // Assert
        Assert.Single(_queueManager.QueueItems);
        Assert.Equal("unknown", _queueManager.QueueItems[0].Domain);
    }
}

/// <summary>
/// Test implementation of ILoggerService
/// </summary>
public class TestLoggerService : ILoggerService
{
    public void LogDebug(string message, params object[] args) { }
    public void LogInformation(string message, params object[] args) { }
    public void LogWarning(string message, params object[] args) { }
    public void LogError(Exception ex, string message, params object[] args) { }
    public void LogError(string message, params object[] args) { }
    public void LogVerbose(string message, params object[] args) { }
    public void LogFatal(Exception ex, string message, params object[] args) { }
    public void LogPerformance(string operation, TimeSpan duration, object? additionalData = null) { }
    public void LogWithContext(string message, object context, params object[] args) { }
}
