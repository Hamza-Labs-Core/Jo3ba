using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using DownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;
using DownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;
using VideoStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Downloading a library video again: its old copy goes only once the library has the new file, and comes back, with the
/// entry's path, size and status, after anything else. Real queue, download service, database and files; fake yt-dlp.
/// </summary>
public sealed class RedownloadTests : IAsyncLifetime
{
    private const string Url = "https://www.youtube.com/watch?v=redownload1";
    private static readonly DateTime OldTime = new(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Redownload", Guid.NewGuid().ToString("N"));
    private readonly TestLoggerService _logger = new();
    private readonly FakeYtDlpRunner _runner = new() { FetchHandler = (_, _, _) => Task.FromResult(new RunResult<VideoData>(false, ["ERROR: no metadata in tests"], null!)) };
    private readonly List<DownloadQueueManager> _queues = [];
    private TestDbContextFactory _factory = null!;
    private VideoRepository _videos = null!;
    private AppSettings _settings = null!;
    private Video _video = null!;

    private string OldFile => PathOf("Talk.mp4");

    private string PathOf(string name) => Path.Combine(_folder, name);

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_folder}.db;Pooling=False").Options;
        _factory = new TestDbContextFactory(options);
        await using (var context = _factory.CreateDbContext())
            await context.Database.EnsureCreatedAsync();
        _videos = new VideoRepository(_factory);
        _settings = new AppSettings { DownloadFolder = _folder, FFmpegPath = "ffmpeg-missing", DelayBetweenDownloadsMs = 0 };
        _settings.Download.DownloadDubs = false;
        _settings.Pacing.MaxRetries = 0;

        await File.WriteAllTextAsync(OldFile, "the old copy");
        _video = await _videos.AddAsync(new Video
        {
            Url = Url,
            Title = "Talk",
            Status = VideoStatus.Complete,
            FilePath = OldFile,
            FileSizeBytes = 12,
            DownloadedAt = OldTime
        });
    }

    public async Task DisposeAsync()
    {
        foreach (var queue in _queues)
            await queue.StopQueueAsync();
        try
        {
            Directory.Delete(_folder, true);
            File.Delete(_folder + ".db");
        }
        catch (IOException)
        {
        }
    }

    private RedownloadKeeper Keeper() => new(_factory, _videos, _logger, () => _folder)
    {
        MoveRetryDelay = TimeSpan.FromMilliseconds(5),
        RetryInterval = TimeSpan.FromMilliseconds(200)
    };

    private async Task<DownloadQueueManager> QueueAsync(bool paused = false)
    {
        var service = new DownloadService(_settings, _videos, _logger, null, _runner, null) { OldCopies = Keeper(), TartubeLibraryFolder = () => null };
        var queue = new DownloadQueueManager(new DownloadQueueRepository(_factory), service, _logger, new DownloadThrottleService(_settings, _logger), _settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title })
        };
        _queues.Add(queue);
        await TestWait.ForAsync(queue.QueueLoaded);
        if (paused)
            await queue.PauseAllAsync();
        return queue;
    }

    private static Task AddAsync(DownloadQueueManager queue, string url = Url) =>
        queue.AddToQueueAsync(url, DownloadPriority.Normal, null, null, null, false, null, new DownloadChoices(IsRedownload: true));

    private Task<Video> EntryAsync(int? id = null) => _videos.GetByIdAsync(id ?? _video.Id)!;

    private async Task<int> RecordsAsync()
    {
        await using var context = _factory.CreateDbContext();
        return await context.RedownloadCopies.CountAsync();
    }

    /// <summary>Downloads the video again and waits until the re-download is settled.</summary>
    private async Task<DownloadItem> RunAsync()
    {
        var queue = await QueueAsync();
        await AddAsync(queue);
        var item = queue.QueueItems.Single();
        await SettledAsync(item);
        return item;
    }

    private Task SettledAsync(DownloadItem item) => TestWait.UntilAsync(async () =>
        item.Status is not (DownloadStatus.Queued or DownloadStatus.Downloading) && item.RedownloadedVideoId == null && await RecordsAsync() == 0,
        "the re-download is settled");

    private void Saves(string name, string content = "the new copy!") => _runner.DownloadHandler = (_, _, _, _, _) =>
    {
        File.Exists(PathOf(name)).Should().BeFalse("yt-dlp skips a video whose file is there");
        File.WriteAllText(PathOf(name), content);
        return Task.FromResult(new RunResult<string>(true, [], PathOf(name)));
    };

    private TaskCompletionSource Hangs(Action? whileRunning = null)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _runner.DownloadHandler = async (_, _, _, ct, _) =>
        {
            whileRunning?.Invoke();
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new RunResult<string>(false, [], null!);
        };
        return started;
    }

    private async Task ShouldBeAsBeforeAsync()
    {
        (await File.ReadAllTextAsync(OldFile)).Should().Be("the old copy");
        Directory.GetFiles(_folder, "*.old*").Should().BeEmpty();
        var entry = await EntryAsync();
        entry.Status.Should().Be(VideoStatus.Complete);
        entry.FilePath.Should().Be(OldFile);
        entry.FileSizeBytes.Should().Be(12);
        entry.DownloadedAt.Should().Be(OldTime);
    }

    [Fact]
    public async Task Success_UnderTheSameName_ShouldReplaceTheOldFile()
    {
        Saves("Talk.mp4");

        (await RunAsync()).Status.Should().Be(DownloadStatus.Complete);

        (await File.ReadAllTextAsync(OldFile)).Should().Be("the new copy!");
        Directory.GetFiles(_folder).Should().Equal(OldFile);
        var entry = await EntryAsync();
        entry.Status.Should().Be(VideoStatus.Complete);
        entry.FileSizeBytes.Should().Be(13);
    }

    [Fact]
    public async Task Success_UnderAnotherNameAndContainer_ShouldRemoveTheOldFile()
    {
        Saves("Talk, renamed.webm");

        await RunAsync();

        Directory.GetFiles(_folder).Should().Equal(PathOf("Talk, renamed.webm"));
        (await EntryAsync()).FilePath.Should().Be(PathOf("Talk, renamed.webm"));
    }

    [Fact]
    public async Task ARedownload_ShouldLeaveTheArchiveOut_AndAnOrdinaryDownloadNot()
    {
        _settings.Download.UseDownloadArchive = true;
        _settings.Download.DownloadArchivePath = PathOf("archive.txt");
        Saves("Talk.mp4");
        await RunAsync();
        _runner.DownloadCalls.Single().Options!.ToString().Should().Contain("--no-download-archive").And.NotContain("--download-archive ");

        _runner.DownloadCalls.Clear();
        Saves("Other.mp4");
        var queue = await QueueAsync();
        await queue.AddToQueueAsync("https://www.youtube.com/watch?v=ordinary001");
        await TestWait.UntilAsync(() => queue.QueueItems.Last().Status == DownloadStatus.Complete);
        _runner.DownloadCalls.Single().Options!.ToString().Should().Contain("--download-archive ").And.NotContain("--no-download-archive");
    }

    [Fact]
    public async Task WhileItWaitsInTheQueue_TheVideoShouldStayPlayable()
    {
        var queue = await QueueAsync(paused: true);

        await AddAsync(queue);

        await ShouldBeAsBeforeAsync();
        (await RecordsAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Failure_ShouldPutTheOldCopyBack()
    {
        var aside = false;
        _runner.DownloadHandler = (_, _, _, _, _) =>
        {
            aside |= !File.Exists(OldFile) && File.Exists(OldFile + ".old");
            return Task.FromResult(new RunResult<string>(false, ["ERROR: [youtube] redownload1: Video unavailable"], null!));
        };

        (await RunAsync()).Status.Should().Be(DownloadStatus.Failed);

        aside.Should().BeTrue("the old file makes room while yt-dlp runs");
        await ShouldBeAsBeforeAsync();
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("pause")]
    [InlineData("remove")]
    [InlineData("clear")]
    public async Task StoppingIt_ShouldPutTheOldCopyBack(string how)
    {
        var started = Hangs();
        var queue = await QueueAsync();
        await AddAsync(queue);
        var item = queue.QueueItems.Single();
        await TestWait.ForAsync(started.Task);
        File.Exists(OldFile).Should().BeFalse();

        await (how switch
        {
            "cancel" => queue.CancelDownloadAsync(item.QueueId),
            "pause" => queue.PauseDownloadAsync(item.QueueId),
            "remove" => queue.RemoveFromQueueAsync(item.QueueId),
            _ => queue.ClearAllAsync()
        });

        await TestWait.UntilAsync(async () => await RecordsAsync() == 0 && item.RedownloadedVideoId == null, "the old copy is back");
        await ShouldBeAsBeforeAsync();
    }

    [Fact]
    public async Task PausedAndResumed_ShouldStillReplaceTheOldFile()
    {
        var started = Hangs();
        var queue = await QueueAsync();
        await AddAsync(queue);
        var item = queue.QueueItems.Single();
        await TestWait.ForAsync(started.Task);
        await queue.PauseDownloadAsync(item.QueueId);
        await TestWait.UntilAsync(async () => await RecordsAsync() == 0 && item.RedownloadedVideoId == null);

        Saves("Talk.mp4");
        await queue.ResumeDownloadAsync(item.QueueId);
        await TestWait.UntilAsync(() => item.Status == DownloadStatus.Complete);
        await SettledAsync(item);

        (await File.ReadAllTextAsync(OldFile)).Should().Be("the new copy!");
        Directory.GetFiles(_folder).Should().ContainSingle();
    }

    [Fact]
    public async Task SuccessWithoutAFile_ShouldFail_AndPutTheOldCopyBack()
    {
        _runner.DownloadHandler = (_, _, _, _, _) => Task.FromResult(new RunResult<string>(true, [], PathOf("Nothing.mp4")));

        (await RunAsync()).Status.Should().Be(DownloadStatus.Failed);

        await ShouldBeAsBeforeAsync();
    }

    [Fact]
    public async Task AnotherVideosFileWithTheNewName_ShouldNotBeTakenForTheNewFile()
    {
        var foreign = PathOf("Same title.mp4");
        await File.WriteAllTextAsync(foreign, "another video");
        File.SetCreationTimeUtc(foreign, OldTime);
        File.SetLastWriteTimeUtc(foreign, OldTime);
        _runner.DownloadHandler = async (_, _, output, _, _) =>
        {
            output!.Report($"[download] {foreign} has already been downloaded");
            await Task.Delay(200);
            return new RunResult<string>(true, [], foreign);
        };

        (await RunAsync()).Status.Should().Be(DownloadStatus.Failed);

        await ShouldBeAsBeforeAsync();
        (await File.ReadAllTextAsync(foreign)).Should().Be("another video");
    }

    [Fact]
    public async Task NameTakenMeanwhile_ShouldNotBeOverwritten()
    {
        _runner.DownloadHandler = (_, _, _, _, _) =>
        {
            File.WriteAllText(OldFile, "somebody else's");
            return Task.FromResult(new RunResult<string>(false, ["ERROR: Video unavailable"], null!));
        };

        await RunAsync();

        (await File.ReadAllTextAsync(OldFile)).Should().Be("somebody else's");
        (await File.ReadAllTextAsync(PathOf("Talk (2).mp4"))).Should().Be("the old copy");
        var entry = await EntryAsync();
        entry.FilePath.Should().Be(PathOf("Talk (2).mp4"));
        entry.Status.Should().Be(VideoStatus.Complete);
    }

    [Fact]
    public async Task OldFileMissing_ShouldDownloadAndNeverFailOverIt()
    {
        File.Delete(OldFile);
        Saves("Talk.mp4");

        (await RunAsync()).Status.Should().Be(DownloadStatus.Complete);

        (await EntryAsync()).FilePath.Should().Be(OldFile);
    }

    [Fact]
    public async Task OldFileMissing_AndAFailure_ShouldLeaveTheEntryAsItWas()
    {
        File.Delete(OldFile);

        (await RunAsync()).Status.Should().Be(DownloadStatus.Failed);

        var entry = await EntryAsync();
        entry.FilePath.Should().Be(OldFile);
        entry.Status.Should().Be(VideoStatus.Complete);
    }

    [Theory]
    [InlineData("Talk.mp4", "Talk (2).mp4")]
    [InlineData("New name.mp4", "Talk.mp4")]
    public async Task AFileSharedWithAnotherVideo_ShouldStayForThatVideo(string saved, string kept)
    {
        var other = await _videos.AddAsync(new Video { Url = "https://example.org/same-file", Title = "Same file", Status = VideoStatus.Complete, FilePath = OldFile });
        Saves(saved);

        await RunAsync();

        (await EntryAsync()).FilePath.Should().Be(PathOf(saved));
        (await File.ReadAllTextAsync(PathOf(saved))).Should().Be("the new copy!");
        (await EntryAsync(other.Id)).FilePath.Should().Be(PathOf(kept));
        (await File.ReadAllTextAsync(PathOf(kept))).Should().Be("the old copy");
    }

    [Fact]
    public async Task SideFiles_ShouldComeBackAfterAFailure_AndBeReplacedAfterSuccess()
    {
        await File.WriteAllTextAsync(PathOf("Talk.jpg"), "old picture");
        await File.WriteAllTextAsync(PathOf("Talk.en.srt"), "old subtitles");
        _runner.DownloadHandler = (_, _, _, _, _) =>
        {
            File.Exists(PathOf("Talk.jpg")).Should().BeFalse();
            return Task.FromResult(new RunResult<string>(false, ["ERROR: Video unavailable"], null!));
        };
        await RunAsync();
        (await File.ReadAllTextAsync(PathOf("Talk.jpg"))).Should().Be("old picture");
        (await File.ReadAllTextAsync(PathOf("Talk.en.srt"))).Should().Be("old subtitles");

        _runner.DownloadHandler = (_, _, _, _, _) =>
        {
            File.WriteAllText(OldFile, "the new copy!");
            File.WriteAllText(PathOf("Talk.jpg"), "new picture");
            return Task.FromResult(new RunResult<string>(true, [], OldFile));
        };
        var item = _queues.Single().QueueItems.Single();
        await _queues.Single().RetryDownloadAsync(item.QueueId);
        await TestWait.UntilAsync(() => item.Status == DownloadStatus.Complete);
        await SettledAsync(item);

        (await File.ReadAllTextAsync(PathOf("Talk.jpg"))).Should().Be("new picture");
        (await File.ReadAllTextAsync(PathOf("Talk.en.srt"))).Should().Be("old subtitles", "the site gave none this time");
        Directory.GetFiles(_folder, "*.old*").Should().BeEmpty();
    }

    [Fact]
    public async Task AFileInUse_ShouldNotBeTouched_AndTheEntryStays()
    {
        if (!OperatingSystem.IsWindows())
            return; // Other systems rename a file that is open
        await using (new FileStream(OldFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var item = await RunAsync();
            item.Status.Should().Be(DownloadStatus.Failed);
            item.ErrorMessage.Should().Contain(OldFile);
        }

        _runner.DownloadCalls.Should().BeEmpty();
        await ShouldBeAsBeforeAsync();
    }

    [Fact]
    public async Task AFileInUse_ShouldBeSetAsideByTheRetryOnceItIsFree()
    {
        if (!OperatingSystem.IsWindows())
            return; // Other systems rename a file that is open
        _settings.Pacing.MaxRetries = 1;
        _settings.Pacing.RetryWaitSeconds = 2;
        Saves("Talk.mp4");
        var inUse = new FileStream(OldFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        var queue = await QueueAsync();
        await AddAsync(queue);
        var item = queue.QueueItems.Single();
        await TestWait.UntilAsync(async () =>
        {
            await using var context = _factory.CreateDbContext();
            return await context.RedownloadCopies.AnyAsync(r => r.Files != null);
        }, "it is about to set the file aside");
        await Task.Delay(300);
        await inUse.DisposeAsync();
        await TestWait.UntilAsync(() => item.Status == DownloadStatus.Complete);
        await SettledAsync(item);

        (await File.ReadAllTextAsync(OldFile)).Should().Be("the new copy!");
        Directory.GetFiles(_folder).Should().ContainSingle();
    }

    [Fact]
    public async Task AnOldCopyInUseWhenItShouldGoBack_ShouldGoBackLater()
    {
        if (!OperatingSystem.IsWindows())
            return; // Other systems rename a file that is open
        FileStream? inUse = null;
        _runner.DownloadHandler = (_, _, _, _, _) =>
        {
            inUse ??= new FileStream(OldFile + ".old", FileMode.Open, FileAccess.Read, FileShare.Read);
            return Task.FromResult(new RunResult<string>(false, ["ERROR: Video unavailable"], null!));
        };
        var queue = await QueueAsync();
        await AddAsync(queue);
        var item = queue.QueueItems.Single();
        await TestWait.UntilAsync(() => item.Status == DownloadStatus.Failed && item.RedownloadedVideoId == null);
        await Task.Delay(100);
        (await RecordsAsync()).Should().Be(1);

        await inUse!.DisposeAsync();

        await TestWait.UntilAsync(async () => await RecordsAsync() == 0, "it is tried again");
        await ShouldBeAsBeforeAsync();
    }

    /// <summary>The state the app leaves when it ends at once, after the old file was set aside.</summary>
    private async Task CrashWhileDownloadingAsync()
    {
        var keeper = Keeper();
        var video = await EntryAsync();
        await keeper.BeginAsync(video, Guid.NewGuid());
        await keeper.SetAsideAsync(video);
        File.Exists(OldFile).Should().BeFalse();
        var entry = (await _videos.GetByIdForEditAsync(_video.Id))!;
        entry.Status = VideoStatus.Downloading;
        await _videos.UpdateAsync(entry);
    }

    [Fact]
    public async Task AppEndedDuringIt_TheNextStartShouldPutTheOldCopyBack()
    {
        await CrashWhileDownloadingAsync();

        await QueueAsync(paused: true);

        (await RecordsAsync()).Should().Be(0);
        await ShouldBeAsBeforeAsync();
    }

    [Fact]
    public async Task AppEndedBetweenTwoRenames_TheNextStartShouldPutBothBack()
    {
        await File.WriteAllTextAsync(PathOf("Talk.jpg"), "old picture");
        await CrashWhileDownloadingAsync();
        File.Move(PathOf("Talk.jpg.old"), PathOf("Talk.jpg"));

        await QueueAsync(paused: true);

        (await RecordsAsync()).Should().Be(0);
        await ShouldBeAsBeforeAsync();
        (await File.ReadAllTextAsync(PathOf("Talk.jpg"))).Should().Be("old picture");
    }

    [Fact]
    public async Task AppEndedAfterTheNewFileWasSaved_TheNextStartShouldRemoveTheOldCopy()
    {
        await CrashWhileDownloadingAsync();
        await File.WriteAllTextAsync(OldFile, "the new copy!");
        var entry = (await _videos.GetByIdForEditAsync(_video.Id))!;
        entry.Status = VideoStatus.Complete;
        entry.DownloadedAt = DateTime.UtcNow;
        await _videos.UpdateAsync(entry);

        await QueueAsync(paused: true);

        (await RecordsAsync()).Should().Be(0);
        Directory.GetFiles(_folder).Should().Equal(OldFile);
        (await File.ReadAllTextAsync(OldFile)).Should().Be("the new copy!");
    }

    [Fact]
    public async Task DriveNotConnectedAtTheNextStart_ShouldPutTheFileBackOnceItIs()
    {
        await CrashWhileDownloadingAsync();
        var unplugged = _folder + "-unplugged";
        _settings.DownloadFolder = Path.Combine(unplugged, "other");
        Directory.Move(_folder, unplugged);
        try
        {
            await QueueAsync(paused: true);
            (await RecordsAsync()).Should().Be(1);
            (await EntryAsync()).Status.Should().Be(VideoStatus.Complete);
        }
        finally
        {
            Directory.Move(unplugged, _folder);
        }

        await TestWait.UntilAsync(async () => await RecordsAsync() == 0, "it is tried again");
        await ShouldBeAsBeforeAsync();
    }

    [Fact]
    public async Task ARedownload_ShouldStayOneAfterARestart_AndNotAsARecording()
    {
        await AddAsync(await QueueAsync(paused: true));

        var restarted = await QueueAsync(paused: true);
        restarted.QueueItems.Single().IsRedownload.Should().BeTrue();

        await restarted.AddRecordingAsync(Url, null, waitForStream: false, startsAt: null);
        restarted.QueueItems.Single().IsRedownload.Should().BeFalse("a recording never replaces a file");
    }

    [Fact]
    public async Task ARedownloadOfAVideoAlreadyWaiting_ShouldMakeThatOneARedownload()
    {
        var queue = await QueueAsync(paused: true);
        await queue.AddToQueueAsync(Url);
        queue.QueueItems.Single().IsRedownload.Should().BeFalse();

        await AddAsync(queue);

        queue.QueueItems.Single().IsRedownload.Should().BeTrue();
        await using var context = _factory.CreateDbContext();
        (await context.DownloadQueue.SingleAsync()).IsRedownload.Should().BeTrue();
    }
}
