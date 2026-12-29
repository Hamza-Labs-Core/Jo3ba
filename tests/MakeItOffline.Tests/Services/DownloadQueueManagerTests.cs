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
using MakeItOffline.Tests.Helpers;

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

        // The persisted queue loads in the background
        await TestWait.ForAsync(_queueManager.QueueLoaded);

        // Adding to a queue that is not paused starts real downloads in the background, which would change the
        // items while a test looks at them. Tests that want the queue running start it themselves.
        await _queueManager.PauseAllAsync();
    }

    [Fact]
    public async Task RemoveVideosFromQueue_ShouldTakeOnlyTheVideosDownloadsOff()
    {
        const string removed = "https://example.org/removed";
        const string failed = "https://example.org/failed";
        const string done = "https://example.org/done";
        const string classic = "https://example.org/classic";
        const string other = "https://example.org/other";
        foreach (var url in new[] { removed, failed, done, other })
            await _queueManager.AddToQueueAsync(url);
        await _queueManager.AddToQueueAsync(classic, DownloadPriority.Normal, null, null, null, true, "/tmp/classic");
        _queueManager.QueueItems.Single(q => q.Url == failed).Status = DownloadStatus.Failed;
        _queueManager.QueueItems.Single(q => q.Url == done).Status = DownloadStatus.Complete;

        var count = await _queueManager.RemoveVideosFromQueueAsync([removed, failed, done, classic]);

        Assert.Equal(2, count);
        Assert.Equal([done, other, classic], _queueManager.QueueItems.Select(q => q.Url));
        Assert.Equal(3, await _context.DownloadQueue.AsNoTracking().CountAsync());
    }

    [Fact]
    public async Task CancelAndRemove_DuringThePauseBetweenDownloads_ShouldNotWaitForIt_AndNothingStarts()
    {
        _settings.DelayBetweenDownloadsMs = 3000;
        _settings.PerDomainConcurrentLimit = 3;
        var started = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (url, _, _, ct, _) =>
            {
                started.Enqueue(url);
                first.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("The download was not stopped");
            }
        };
        var service = new DownloadService(_settings, _videoRepository, _logger, null, runner);
        var queue = new DownloadQueueManager(_queueRepository, service, _logger, _throttleService, _settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title })
        };
        try
        {
            await queue.AddToQueueAsync("https://example.org/first");
            await TestWait.ForAsync(first.Task);
            await queue.AddToQueueAsync("https://example.org/cancelled");
            await queue.AddToQueueAsync("https://example.org/removed");
            await Task.Delay(1200);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            await queue.CancelDownloadAsync(queue.QueueItems[1].QueueId);
            await queue.RemoveVideosFromQueueAsync(["https://example.org/removed"]);
            Assert.True(watch.ElapsedMilliseconds < 1000, $"It waited {watch.ElapsedMilliseconds} ms");

            await Task.Delay(3000);
            Assert.Equal(["https://example.org/first"], started);
            Assert.Equal(DownloadStatus.Cancelled, queue.QueueItems[1].Status);
        }
        finally
        {
            await queue.ClearAllAsync();
        }
    }

    [Fact]
    public async Task ASchedulesSpeedLimitForAllDownloads_ShouldBeDividedByItsOwnNumberAtOnce()
    {
        _settings.MaxConcurrentDownloads = 4;
        _settings.DelayBetweenDownloadsMs = 0;
        _settings.Bandwidth.LimitIsForAllDownloads = true;
        var command = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) =>
            {
                command.TrySetResult(options!.ToString());
                return Task.FromResult(new YoutubeDLSharp.RunResult<string>(false, ["ERROR: [generic] x: Video unavailable"], null!));
            }
        };
        var service = new DownloadService(_settings, _videoRepository, _logger, null, runner);
        var queue = new DownloadQueueManager(_queueRepository, service, _logger, _throttleService, _settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title })
        };
        try
        {
            await queue.AddBatchToQueueAsync([new PendingDownload("https://example.org/scheduled", null, null)],
                BatchLimits.None.Running(2, 600, DownloadPriority.Normal));

            await TestWait.ForAsync(command.Task);
            Assert.Contains("--limit-rate \"300K\"", await command.Task);
        }
        finally
        {
            await queue.ClearAllAsync();
        }
    }

    [Theory]
    [InlineData(2, new[] { "a1", "a2" })]
    [InlineData(null, new[] { "a1", "a2", "a3", "a4" })]
    public async Task SkipPlaylistAfterErrors_ShouldTakeTheRestOfTheListOffTheQueue(int? errors, string[] tried)
    {
        _settings.MaxConcurrentDownloads = 1;
        _settings.DelayBetweenDownloadsMs = 0;
        var profile = new MakeItOffline.Avalonia.Models.Data.DownloadProfile { Name = "Stops", SkipPlaylistAfterErrors = errors };
        var failing = new MakeItOffline.Avalonia.Models.Data.Channel { Url = "https://example.org/a", Name = "A", DownloadProfile = profile };
        var other = new MakeItOffline.Avalonia.Models.Data.Channel { Url = "https://example.org/b", Name = "B", DownloadProfile = profile };
        string[] ids = ["a1", "a2", "b1", "a3", "a4", "b2"];
        foreach (var id in ids)
            _context.Add(new MakeItOffline.Avalonia.Models.Data.Video { Url = $"https://example.org/{id}", Title = id, Channel = id[0] == 'a' ? failing : other });
        await _context.SaveChangesAsync();
        var started = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (url, _, _, _, _) =>
            {
                started.Enqueue(url.Split('/')[^1]);
                return Task.FromResult(new YoutubeDLSharp.RunResult<string>(false, ["ERROR: [generic] x: Video unavailable"], null!));
            }
        };
        var service = new DownloadService(_settings, _videoRepository, _logger, null, runner);
        var queue = new DownloadQueueManager(_queueRepository, service, _logger, _throttleService, _settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title })
        };
        try
        {
            await TestWait.ForAsync(queue.QueueLoaded);
            await queue.PauseAllAsync();
            foreach (var id in ids)
                await queue.AddToQueueAsync($"https://example.org/{id}");
            await queue.ResumeAllAsync();
            for (var i = 0; i < 200 && queue.QueueItems.ToList().Any(q => q.Status is DownloadStatus.Queued or DownloadStatus.Downloading); i++)
                await Task.Delay(100);

            Assert.Equal(tried, started.Where(id => id[0] == 'a').OrderBy(id => id));
            Assert.Equal(["b1", "b2"], started.Where(id => id[0] == 'b').OrderBy(id => id));
            Assert.Equal(errors != null, queue.QueueItems.Any(q => q.ProgressInfo.Contains("the 2 waiting were taken off the queue")));
            Assert.Equal(started.Count, await _context.DownloadQueue.AsNoTracking().CountAsync());
        }
        finally
        {
            await queue.ClearAllAsync();
        }
    }

    [Fact]
    public async Task UpdateBeforeDownloads_ShouldHoldTheFirstDownloadUntilYtDlpIsUpdated()
    {
        _settings.Update.UpdateYtDlpBeforeDownloads = true;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, ct, _) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                throw new InvalidOperationException("The download was not stopped");
            }
        };
        var updating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new DownloadService(_settings, _videoRepository, _logger, null, runner);
        var queue = new DownloadQueueManager(_queueRepository, service, _logger, _throttleService, _settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title }),
            BeforeDownloads = new YtDlpBeforeDownloads(() =>
            {
                updating.TrySetResult();
                return updated.Task;
            }, _logger)
        };
        try
        {
            await queue.AddToQueueAsync("https://example.org/first");
            await TestWait.ForAsync(updating.Task);
            await Task.Delay(1500);
            Assert.False(started.Task.IsCompleted, "The download started during the update");
            Assert.Equal(DownloadStatus.Queued, queue.QueueItems[0].Status);

            updated.SetResult(true);
            await TestWait.ForAsync(started.Task);
        }
        finally
        {
            updated.TrySetResult(true);
            await queue.ClearAllAsync();
        }
    }

    [Fact]
    public async Task RemoveVideosFromQueue_ShouldKeepARecordingInProgress()
    {
        await _queueManager.AddToQueueAsync("https://example.org/live");
        var item = _queueManager.QueueItems.Single();
        item.IsLiveRecording = true;
        item.Status = DownloadStatus.Downloading;

        Assert.Equal(0, await _queueManager.RemoveVideosFromQueueAsync([item.Url]));
        Assert.Single(_queueManager.QueueItems);
    }

    [Fact]
    public async Task RemoveVideosFromQueue_ShouldStopARunningDownloadBeforeItReturns_SoTheVideoStaysRemoved()
    {
        const string url = "https://example.org/running";
        var video = await _videoRepository.AddAsync(new MakeItOffline.Avalonia.Models.Data.Video { Url = url, Title = "Running", CreatedAt = DateTime.UtcNow });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = false;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, ct, _) =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                finally
                {
                    await Task.Delay(300, CancellationToken.None);
                    stopped = true;
                }
                throw new InvalidOperationException("The download was not stopped");
            }
        };
        var service = new DownloadService(_settings, _videoRepository, _logger, null, runner);
        var queue = new DownloadQueueManager(_queueRepository, service, _logger, _throttleService, _settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title })
        };
        try
        {
            await queue.AddToQueueAsync(url);
            await TestWait.ForAsync(started.Task);

            Assert.Equal(1, await queue.RemoveVideosFromQueueAsync([url]));

            Assert.True(stopped);
            Assert.Empty(queue.QueueItems);
            await _videoRepository.DeleteAsync(video.Id);
            await Task.Delay(500);
            Assert.Empty(await _context.Videos.AsNoTracking().ToListAsync());
        }
        finally
        {
            await queue.StopQueueAsync();
        }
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
            var item = await TestWait.ForAsync(ended.Task);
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
                await TestWait.ForAsync(restored.QueueLoaded);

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

    /// <summary>A read timeout on a direct connection: a network error the queue retries, not a VPN route failure.</summary>
    private const string DirectReadTimedOut =
        "ERROR: [download] Got error: HTTPSConnectionPool(host='rr2---.googlevideo.com', port=443): Read timed out. Giving up after 10 retries";

    [Fact]
    public async Task AnUncheckableFinishedFile_IsNotRetriedAutomatically_AndKeepsItsParts()
    {
        // The error is retryable, so the queue would try again, and with Keep partial downloads off the next attempt
        // would start by deleting the parts. The run recorded a finished file that cannot be proven either way
        var directory = System.IO.Directory.CreateTempSubdirectory();
        var final = System.IO.Path.Combine(directory.FullName, "Talk.mp4");
        var part = System.IO.Path.Combine(directory.FullName, "Talk.f251.webm.part");
        _settings.KeepPartialDownloads = false;
        var runner = new MakeItOffline.Tests.Helpers.FakeYtDlpRunner
        {
            FetchHandler = (_, _, _) => Task.FromResult(new YoutubeDLSharp.RunResult<YoutubeDLSharp.Metadata.VideoData>(true, [],
                new YoutubeDLSharp.Metadata.VideoData { ID = "wZDwbsrpICA", Title = "Talk", Duration = 100 })),
            DownloadHandler = (_, _, output, _, options) =>
            {
                output!.Report($"[download] Destination: {part[..^".part".Length]}");
                System.IO.File.WriteAllText(part, "audio piece");
                System.IO.File.WriteAllText(final, "video");
                var record = System.Text.RegularExpressions.Regex.Match(options!.ToString(),
                    "--print-to-file after_move:filepath \"(?<file>[^\"]+)\"").Groups["file"].Value;
                System.IO.File.WriteAllText(record, final);
                // A plain network timeout (no SOCKS gateway in it): retryable, and not a route failure
                return Task.FromResult(new YoutubeDLSharp.RunResult<string>(false, [DirectReadTimedOut], null!));
            }
        };
        Assert.Equal(YtDlpErrorType.NetworkError, DownloadService.ParseYtDlpError([DirectReadTimedOut], "https://www.youtube.com/watch?v=wZDwbsrpICA"));
        // ffprobe cannot read the file: the check is inconclusive
        var service = new DownloadService(_settings, _videoRepository, _logger, null, runner)
        {
            TartubeLibraryFolder = () => null,
            CompletionVerifier = new CompletedDownloadVerifier(FakeMediaProbe.Answering(null))
        };
        var queue = new DownloadQueueManager(_queueRepository, service, _logger, _throttleService, _settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title }),
            RetryDelay = TimeSpan.FromMilliseconds(10)
        };
        var ended = new TaskCompletionSource<DownloadItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.DownloadEnded += (_, item) => ended.TrySetResult(item);
        try
        {
            await queue.AddToQueueAsync("https://www.youtube.com/watch?v=wZDwbsrpICA", DownloadPriority.Normal,
                VpnRoutes.Direct, null, null, true, directory.FullName);
            var item = await ended.Task.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.True(DownloadService.IsRetryableError(item.ErrorType), $"the error ({item.ErrorType}) would normally be retried");
            Assert.Equal(DownloadStatus.Failed, item.Status);
            Assert.True(item.KeepUnprovenFiles);
            Assert.Single(runner.DownloadCalls);
            Assert.True(System.IO.File.Exists(part), "the parts of an unproven file are kept whatever the setting");
            Assert.True(System.IO.File.Exists(final));
            Assert.Equal(new System.IO.FileInfo(part).Length, item.PartialBytes);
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

    /// <summary>A queue whose downloads always fail with the given error, and which ends each with its item.</summary>
    private (DownloadQueueManager Queue, TaskCompletionSource<DownloadItem> Ended, MakeItOffline.Tests.Helpers.FakeYtDlpRunner Runner)
        FailingQueue(string error)
    {
        var runner = new MakeItOffline.Tests.Helpers.FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, _) => Task.FromResult(new YoutubeDLSharp.RunResult<string>(false, [error], null!))
        };
        var service = new DownloadService(_settings, _videoRepository, _logger, null, runner);
        var queue = new DownloadQueueManager(_queueRepository, service, _logger, _throttleService, _settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title }),
            RetryDelay = TimeSpan.FromMilliseconds(10)
        };
        var ended = new TaskCompletionSource<DownloadItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.DownloadEnded += (_, item) => ended.TrySetResult(item);
        return (queue, ended, runner);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(4, 5)]
    public async Task FailedDownload_ShouldBeTriedAsOftenAsSettingsSay(int retries, int attempts)
    {
        // Settings → Downloads → Advanced: failed downloads (Tartube issue 735)
        var directory = System.IO.Directory.CreateTempSubdirectory();
        _settings.Pacing.MaxRetries = retries;
        var (queue, ended, _) = FailingQueue("ERROR: something unexpected happened");
        try
        {
            await queue.AddToQueueAsync("https://example.org/fails", DownloadPriority.Normal, null, null, null, true, directory.FullName);
            var item = await ended.Task.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(DownloadStatus.Failed, item.Status);
            Assert.Equal(attempts, item.RetryCount);
        }
        finally
        {
            await queue.StopQueueAsync();
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task FailedDownload_ShouldHoldNewStartsForTheWaitAfterAFailure()
    {
        // Tartube issue 795: a wait after a failed download, not only between downloads
        var directory = System.IO.Directory.CreateTempSubdirectory();
        _settings.Pacing.MaxRetries = 0;
        _settings.Pacing.WaitAfterFailedSeconds = 120;
        var (queue, ended, _) = FailingQueue("ERROR: something unexpected happened");
        try
        {
            Assert.Equal(DateTime.MinValue, queue.NoStartsBefore);
            var before = DateTime.UtcNow;
            await queue.AddToQueueAsync("https://example.org/fails", DownloadPriority.Normal, null, null, null, true, directory.FullName);
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await TestWait.UntilAsync(() => queue.NoStartsBefore > DateTime.MinValue, "the failure holds new starts");

            Assert.InRange(queue.NoStartsBefore, before.AddSeconds(110), DateTime.UtcNow.AddSeconds(121));
        }
        finally
        {
            await queue.StopQueueAsync();
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task RateLimitedDownload_ShouldWaitTheMinutesSet_AndHoldItsSite()
    {
        var directory = System.IO.Directory.CreateTempSubdirectory();
        _settings.Pacing.RateLimitWaitMinutes = 1;
        const string tooMany = "ERROR: [generic] x: Unable to download webpage: HTTP Error 429: Too Many Requests";
        Assert.Equal(YtDlpErrorType.RateLimited, DownloadService.ParseYtDlpError([tooMany], "https://example.org/limited"));
        var (queue, _, runner) = FailingQueue(tooMany);
        try
        {
            await queue.AddToQueueAsync("https://example.org/limited", DownloadPriority.Normal, null, null, null, true, directory.FullName);
            await TestWait.UntilAsync(() => queue.QueueItems.Any(q => q.Url == "https://example.org/limited"), "the download is queued");
            var item = queue.QueueItems.Single(q => q.Url == "https://example.org/limited");
            await TestWait.UntilAsync(() => item.ProgressInfo.StartsWith("Trying again in", StringComparison.Ordinal),
                "the download waits for its retry", TimeSpan.FromSeconds(30));

            Assert.Equal("Trying again in 60 seconds...", item.ProgressInfo);
            Assert.True(queue.IsRateLimited(item.Domain, DateTime.UtcNow));
            Assert.False(queue.IsRateLimited("other.example", DateTime.UtcNow));
            Assert.False(queue.IsRateLimited(item.Domain, DateTime.UtcNow.AddMinutes(2)));
            Assert.Single(runner.DownloadCalls);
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
        await _queueManager.AddToQueueAsync(url); // Duplicate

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

        // Assert
        Assert.Equal(3, _queueManager.QueueItems.Count);
    }

    [Fact]
    public async Task RemoveFromQueueAsync_ShouldRemoveItem()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        var queueId = _queueManager.QueueItems[0].QueueId;

        // Act
        await _queueManager.RemoveFromQueueAsync(queueId);

        // Assert
        Assert.Empty(_queueManager.QueueItems);
    }

    [Fact]
    public async Task SetPriorityAsync_ShouldUpdatePriority()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        var queueId = _queueManager.QueueItems[0].QueueId;

        // Act
        await _queueManager.SetPriorityAsync(queueId, DownloadPriority.High);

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

        var secondItemId = _queueManager.QueueItems[1].QueueId;
        var secondItemUrl = _queueManager.QueueItems[1].Url;

        // Act
        await _queueManager.MoveToTopAsync(secondItemId);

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

        var firstItemId = _queueManager.QueueItems[0].QueueId;
        var firstItemUrl = _queueManager.QueueItems[0].Url;

        // Act
        await _queueManager.MoveToBottomAsync(firstItemId);

        // Assert
        Assert.Equal(firstItemUrl, _queueManager.QueueItems[^1].Url);
    }

    [Fact]
    public async Task MoveUpAsync_ShouldMoveItemUp()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await _queueManager.AddToQueueAsync("https://example.com/video2");

        var secondItemId = _queueManager.QueueItems[1].QueueId;
        var secondItemUrl = _queueManager.QueueItems[1].Url;

        // Act
        await _queueManager.MoveUpAsync(secondItemId);

        // Assert
        Assert.Equal(secondItemUrl, _queueManager.QueueItems[0].Url);
    }

    [Fact]
    public async Task MoveDownAsync_ShouldMoveItemDown()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await _queueManager.AddToQueueAsync("https://example.com/video2");

        var firstItemId = _queueManager.QueueItems[0].QueueId;
        var firstItemUrl = _queueManager.QueueItems[0].Url;

        // Act
        await _queueManager.MoveDownAsync(firstItemId);

        // Assert
        Assert.Equal(firstItemUrl, _queueManager.QueueItems[1].Url);
    }

    [Fact]
    public async Task GetStatisticsAsync_ShouldReturnCorrectCounts()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1");
        await _queueManager.AddToQueueAsync("https://example.com/video2");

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

        _queueManager.QueueItems[0].Status = DownloadStatus.Complete;

        // Act
        await _queueManager.ClearCompletedAsync();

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

        // Act
        await _queueManager.ClearAllAsync();

        // Assert
        Assert.Empty(_queueManager.QueueItems);
    }

    /// <param name="holdStop">When given, ending the process blocks until it is set, like a yt-dlp that is slow to exit.</param>
    private async Task<(DownloadItem Item, TaskCompletionSource<DownloadStatus> StatusWhenStopped)> AddRunningItemAsync(ManualResetEventSlim? holdStop = null)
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
            holdStop?.Wait(TestWait.Timeout);
        });
        return (item, statusWhenStopped);
    }

    [Fact]
    public async Task ClearAllAsync_ShouldStopRunningDownloads()
    {
        var (item, stopped) = await AddRunningItemAsync();

        await _queueManager.ClearAllAsync();

        Assert.True(item.CancellationTokenSource!.IsCancellationRequested);
        Assert.Equal(DownloadStatus.Cancelled, await TestWait.ForAsync(stopped.Task));
        Assert.Empty(_queueManager.QueueItems);
    }

    [Fact]
    public async Task ShutdownAsync_ShouldStopDownloadsAndKeepThemForTheNextStart()
    {
        var (item, stopped) = await AddRunningItemAsync();

        await _queueManager.ShutdownAsync();

        Assert.Equal(DownloadStatus.Queued, await TestWait.ForAsync(stopped.Task));
        Assert.Equal(DownloadStatus.Queued, item.Status);
        Assert.Single(_queueManager.QueueItems);
    }

    [Fact]
    public async Task PauseDownloadAsync_ShouldNotWaitForTheProcessToEnd()
    {
        using var holdStop = new ManualResetEventSlim();
        var (item, stopped) = await AddRunningItemAsync(holdStop);

        try
        {
            // The process does not end until the test lets it, so a pause that waited for it would never return
            await TestWait.ForAsync(_queueManager.PauseDownloadAsync(item.QueueId));

            Assert.Equal(DownloadStatus.Paused, await TestWait.ForAsync(stopped.Task));
            Assert.Equal(DownloadStatus.Paused, item.Status);
        }
        finally
        {
            holdStop.Set();
        }
    }

    [Fact]
    public async Task PauseAll_ShouldHoldTheQueueSoNothingNewStartsUntilResumed()
    {
        var (item, stopped) = await AddRunningItemAsync();
        await _queueManager.StartQueueAsync();

        await _queueManager.PauseAllAsync();
        Assert.Equal(DownloadStatus.Paused, await TestWait.ForAsync(stopped.Task));
        Assert.True(_queueManager.IsPausedByUser);

        // A video found by a subscription check must not start while everything is paused
        await _queueManager.AddToQueueAsync("https://example.com/found-while-paused");
        // Something that must not happen has no signal to wait for: give a wrongly started download time to show
        await Task.Delay(300);
        var found = _queueManager.QueueItems.Single(q => q.Url.EndsWith("found-while-paused"));
        Assert.Equal(DownloadStatus.Queued, found.Status);
        Assert.Equal(DownloadStatus.Paused, item.Status);

        await _queueManager.ResumeAllAsync();
        Assert.False(_queueManager.IsPausedByUser);
    }

    [Fact]
    public async Task StopQueue_ShouldKeepTheQueueStopped_WhenAVideoIsAddedLater()
    {
        // The setup of these tests holds the queue
        await _queueManager.StartQueueAsync();
        Assert.False(_queueManager.IsPausedByUser);
        var changes = 0;
        _queueManager.PausedByUserChanged += (_, _) => changes++;

        await _queueManager.StopQueueAsync();
        await _queueManager.StopQueueAsync();
        Assert.True(_queueManager.IsPausedByUser);
        Assert.Equal(1, changes);

        await _queueManager.AddToQueueAsync("https://example.com/found-while-stopped");
        // Something that must not happen has no signal to wait for: give a wrongly started download time to show
        await Task.Delay(300);
        Assert.Equal(DownloadStatus.Queued, _queueManager.QueueItems.Single().Status);

        await _queueManager.StartQueueAsync();
        Assert.False(_queueManager.IsPausedByUser);
        Assert.Equal(2, changes);
    }

    private sealed class Drive(double freeGb) : IDriveInfoProvider
    {
        public double FreeGb { get; set; } = freeGb;

        public DriveSpace? Get(string root) => new(root, DiskSpace.GbToBytes(FreeGb), DiskSpace.GbToBytes(100));
    }

    [Fact]
    public async Task ADriveThatFillsUpDuringADownload_ShouldPauseIt()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MakeItOfflineTests", Guid.NewGuid().ToString("N"));
        _settings.DownloadFolder = folder;
        _settings.PauseDownloadsBelowFreeGb = 2;
        var drive = new Drive(50);
        var stopped = false;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = async (_, _, _, token, _) =>
            {
                drive.FreeGb = 0.5;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), token);
                }
                catch (OperationCanceledException)
                {
                    stopped = true;
                    throw;
                }

                return new YoutubeDLSharp.RunResult<string>(true, [], string.Empty);
            }
        };
        var service = new DownloadService(_settings, _videoRepository, _logger, null, runner) { DriveSpace = drive };
        var queue = new DownloadQueueManager(_queueRepository, service, _logger, _throttleService, _settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title }),
            DiskSpaceInterval = TimeSpan.FromMilliseconds(50)
        };
        await TestWait.ForAsync(queue.QueueLoaded);
        try
        {
            await queue.AddToQueueAsync("https://example.com/fills-the-drive");
            await TestWait.UntilAsync(() => stopped);

            Assert.Equal(DownloadStatus.Paused, queue.QueueItems.Single().Status);
            Assert.True(queue.IsPausedForDiskSpace);
        }
        finally
        {
            await queue.StopQueueAsync();
            if (System.IO.Directory.Exists(folder))
                System.IO.Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData(1.5, 2, false, false)] // Below the limit: running downloads may finish
    [InlineData(0.9, 2, false, true)]
    [InlineData(0.9, 2, true, true)]
    [InlineData(0.1, 0, false, false)] // Limit off
    public async Task ARunningDownload_ShouldStopWhenHalfOfTheReserveIsUsed(double freeGb, double limitGb, bool recording, bool stops)
    {
        _settings.PauseDownloadsBelowFreeGb = limitGb;
        _downloadService.DriveSpace = new Drive(freeGb);
        var messages = new System.Collections.Generic.List<string>();
        _queueManager.PausedForDiskSpace += (_, message) => messages.Add(message);
        using var process = new System.Threading.CancellationTokenSource();
        var item = new DownloadItem
        {
            Url = "https://example.com/big",
            Status = DownloadStatus.Downloading,
            IsLiveRecording = recording,
            WritesTo = [System.IO.Path.GetTempPath()],
            CancellationTokenSource = process
        };
        _queueManager.QueueItems.Add(item);

        Assert.Equal(stops, await _queueManager.StopWhenDriveIsFullAsync(item));

        Assert.Equal(stops, process.IsCancellationRequested);
        Assert.Equal(stops, _queueManager.IsPausedForDiskSpace);
        Assert.Equal(stops ? 1 : 0, messages.Count);
        Assert.Equal(stops && recording, item.StopRecordingRequested);
        Assert.Equal(stops && !recording ? DownloadStatus.Paused : DownloadStatus.Downloading, item.Status);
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
        using var holdStop = new ManualResetEventSlim();
        var (item, stopped) = await AddRunningItemAsync(holdStop);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signals = 0;
        _queueManager.DownloadCancelled += (_, _) =>
        {
            Interlocked.Increment(ref signals);
            cancelled.TrySetResult();
        };
        _queueManager.DownloadEnded += (_, _) => Interlocked.Add(ref signals, 100);

        try
        {
            // The process does not end until the test lets it, so a cancel that waited for it would never return
            await TestWait.ForAsync(_queueManager.CancelDownloadAsync(item.QueueId));

            Assert.Equal(DownloadStatus.Cancelled, await TestWait.ForAsync(stopped.Task));
        }
        finally
        {
            holdStop.Set();
        }

        await TestWait.ForAsync(cancelled.Task);
        Assert.Equal(1, signals);
    }

    [Fact]
    public async Task CancellingAWaitingDownload_ShouldSayThatItWasCancelled_NotThatItEnded()
    {
        var signals = new System.Collections.Generic.List<string>();
        _queueManager.DownloadCancelled += (_, item) => signals.Add("cancelled " + item.Url);
        _queueManager.DownloadEnded += (_, item) => signals.Add("ended " + item.Url);
        await _queueManager.PauseAllAsync();
        await _queueManager.AddToQueueAsync("https://example.com/waits");

        await _queueManager.CancelDownloadAsync(_queueManager.QueueItems.Single().QueueId);

        Assert.Equal(["cancelled https://example.com/waits"], signals);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task AVideoWithoutAnAddress_ShouldNeverBeQueued(string url)
    {
        await _queueManager.PauseAllAsync();

        await _queueManager.AddToQueueAsync(url);
        var batch = await _queueManager.AddBatchToQueueAsync([new PendingDownload(url, null, null)], new BatchLimits());

        Assert.Empty(_queueManager.QueueItems);
        Assert.Equal(0, batch.Queued);
    }

    [Fact]
    public async Task QueuePersistence_ShouldSurviveRestart()
    {
        // Arrange
        await _queueManager.AddToQueueAsync("https://example.com/video1", DownloadPriority.High);
        await _queueManager.AddToQueueAsync("https://example.com/video2", DownloadPriority.Normal);

        // Simulate app restart - create new queue manager with same repository
        var newThrottleService = new DownloadThrottleService(_settings, _logger);
        var newQueueManager = new DownloadQueueManager(
            _queueRepository,
            _downloadService,
            _logger,
            newThrottleService,
            _settings);

        await TestWait.ForAsync(newQueueManager.QueueLoaded);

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
        await TestWait.ForAsync(restarted.QueueLoaded);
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
