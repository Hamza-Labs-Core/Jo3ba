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
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

public sealed class PlaybackQueueTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "PlaybackQueue", Guid.NewGuid().ToString("N"));
    private readonly List<VideoPlayerViewModel> _created = [];

    public PlaybackQueueTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        try
        {
            if (Directory.Exists(_folder))
                Directory.Delete(_folder, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task PlayOnline_UsesAStreamAndRepeatsItWithoutLookingForAFile()
    {
        var (vm, player) = CreatePlayer(100);
        var video = new Video { Id = 21, Title = "Online", Url = "https://example.org/watch/21" };
        var uri = new Uri("https://example.org/stream.mp4");
        var resolver = new DownloadAndWatch(() => "yt-dlp", (_, args, _) =>
        {
            args.Should().Contain("--simulate").And.Contain("--get-url").And.Contain(video.Url);
            return Task.FromResult((0, uri.AbsoluteUri));
        });

        video.CanPlay.Should().BeTrue();
        video.PlayMenuLabel.Should().Be("Play online");
        await vm.LoadOnlineAsync(video, resolver);
        vm.HasError.Should().BeFalse();
        vm.IsLoading.Should().BeFalse();
        player.Verify(p => p.LoadStream(uri), Times.Once);
        player.Verify(p => p.Play(), Times.Once);
        vm.CycleRepeatModeCommand.Execute(null);
        vm.CycleRepeatModeCommand.Execute(null);
        player.Raise(p => p.EndReached += null, EventArgs.Empty);
        await WaitUntilAsync(() => player.Invocations.Count(i => i.Method.Name == nameof(IVideoPlayerService.LoadStream)) == 2);
        player.Verify(p => p.LoadMedia(It.IsAny<string>()), Times.Never);
        video.FilePath.Should().BeNull();
        video.IsDownloaded.Should().BeFalse();
    }

    [Fact]
    public async Task OnlineStartupFailure_RefreshesTheAddressOnceAndKeepsSafeDetails()
    {
        var (vm, player) = CreatePlayer(1760);
        var video = new Video { Id = 46, Title = "Stream", Url = "https://www.youtube.com/watch?v=online00001" };
        var attempts = 0;
        var resolver = new DownloadAndWatch(() => "yt-dlp", (_, _, _) =>
            Task.FromResult((0, $"https://media.example/{++attempts}?sig=private")));

        await vm.SelectVideoAsync(p => p.LoadOnlineAsync(video, resolver));
        player.Raise(p => p.ErrorOccurred += null, new PlayerErrorEventArgs { Message = "it ended before playing" });
        await WaitUntilAsync(() => player.Invocations.Count(i => i.Method.Name == nameof(IVideoPlayerService.Play)) == 2);
        player.Verify(p => p.LoadStream(It.Is<Uri>(u => u.AbsolutePath == "/2")), Times.Once);
        vm.HasError.Should().BeFalse();

        player.Raise(p => p.ErrorOccurred += null, new PlayerErrorEventArgs
        {
            Message = "start timed out at https://media.example/file?sig=private"
        });
        await WaitUntilAsync(() => vm.HasError);
        vm.ErrorMessage.Should().Contain("online stream").And.NotContain("damaged");
        vm.StreamErrorDetails.Should().Contain("online00001").And.Contain("media.example")
            .And.Contain("start timed out").And.NotContain("private").And.NotContain("https://");
        attempts.Should().Be(2);
        video.IsDownloaded.Should().BeFalse();
    }

    [Fact]
    public async Task SwitchingVideos_CancelsTheAutomaticStreamRetry()
    {
        var (vm, player) = CreatePlayer(100);
        var online = new Video { Title = "Stream", Url = "https://example.org/watch" };
        var local = MakeVideos(1).Single();
        var attempts = 0;
        var retryStarted = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolver = new DownloadAndWatch(() => "yt-dlp", async (_, _, token) =>
        {
            if (++attempts > 1)
            {
                retryStarted.SetResult(token);
                await Task.Delay(Timeout.Infinite, token);
            }
            return (0, "https://media.example/stream");
        });
        await vm.SelectVideoAsync(p => p.LoadOnlineAsync(online, resolver));
        player.Raise(p => p.ErrorOccurred += null, new PlayerErrorEventArgs { Message = "it ended before playing" });
        await WaitUntilAsync(() => retryStarted.Task.IsCompleted);
        var retryToken = await retryStarted.Task;
        var switching = vm.SelectVideoAsync(p => p.LoadVideoAsync(local, autoplay: true));
        // The cancelled retry resumes on Avalonia's dispatcher to release the selection lock.
        await WaitUntilAsync(() => switching.IsCompleted);
        await switching;
        retryToken.IsCancellationRequested.Should().BeTrue();
        attempts.Should().Be(2);
        vm.VideoTitle.Should().Be(local.Title);
        vm.HasError.Should().BeFalse();
        vm.StreamErrorDetails.Should().BeNull();
        player.Verify(p => p.LoadStream(It.IsAny<Uri>()), Times.Once);
        player.Verify(p => p.LoadMedia(local.FilePath!), Times.Once);
    }

    [Fact]
    public async Task OnlineFailureAfterProgress_DoesNotRestartTheVideo()
    {
        var (vm, player) = CreatePlayer(200);
        var video = new Video { Title = "Stream", Url = "https://example.org/watch" };
        var resolver = new DownloadAndWatch(() => "yt-dlp", (_, _, _) => Task.FromResult((0, "https://media.example/1")));
        await vm.LoadOnlineAsync(video, resolver);
        player.Raise(p => p.PositionChanged += null, new PositionChangedEventArgs { PositionSeconds = 40, DurationSeconds = 200 });
        player.Raise(p => p.ErrorOccurred += null, new PlayerErrorEventArgs { Message = "connection lost" });
        await WaitUntilAsync(() => vm.HasError);
        vm.StreamErrorDetails.Should().Contain("connection lost");
        player.Verify(p => p.Play(), Times.Once);
    }

    [Fact]
    public async Task PlayOnline_NoStreamGivesBrowserInstructionsWithoutStartingPlayback()
    {
        var (vm, player) = CreatePlayer(0);
        var video = new Video { Title = "Live", Url = "https://example.org/live", LiveStatus = VideoLiveStatus.Live };
        var resolver = new DownloadAndWatch(() => "yt-dlp", (_, _, _) => Task.FromResult((1, "unavailable")));
        await vm.LoadOnlineAsync(video, resolver);
        vm.HasError.Should().BeTrue();
        vm.ErrorMessage.Should().Contain("Open in browser");
        vm.StreamErrorDetails.Should().Contain("exit code 1").And.Contain("unavailable");
        vm.CopyDetailsLabel.Should().Be("Copy details");
        player.Verify(p => p.Play(), Times.Never);

        await vm.LoadOnlineAsync(video, new DownloadAndWatch(() => "yt-dlp", (_, _, _) =>
            Task.FromResult((0, "https://example.org/movie.mp4"))));
        vm.StreamErrorDetails.Should().BeNull();
        vm.HasError.Should().BeFalse();
    }

    [Fact]
    public async Task NewSelection_SavesPlayingVideoAndStartsAtTheSelectedQueueItem()
    {
        var history = new Mock<IWatchHistoryRepository>();
        var (vm, player) = CreatePlayer(100, history);
        var videos = MakeVideos(3);
        await vm.SelectVideoAsync(p => p.LoadVideoAsync(videos[0], autoplay: true));
        player.SetupGet(p => p.Position).Returns(32);
        await vm.SelectVideoAsync(p => p.LoadQueueAsync(videos, startIndex: 1, autoplay: true));

        history.Verify(h => h.UpdatePositionAsync(1, 32, 100, It.IsAny<double>()), Times.Once);
        player.Verify(p => p.Stop(), Times.Once);
        player.Verify(p => p.LoadMedia(videos[1].FilePath!), Times.Once);
        player.Verify(p => p.Play(), Times.Exactly(2));
        vm.VideoTitle.Should().Be(videos[1].Title);
        vm.QueuePositionText.Should().Be("2 / 3");
    }

    [Fact]
    public async Task NewSelection_CancelsPendingStreamAndSkipsSupersededSelections()
    {
        var (vm, player) = CreatePlayer(100);
        var online = new Video { Id = 9, Title = "Online", Url = "https://example.org/watch/9" };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolver = new DownloadAndWatch(() => "yt-dlp", async (_, _, token) =>
        {
            started.SetResult();
            await finish.Task;
            token.ThrowIfCancellationRequested();
            return (0, "https://example.org/stale.mp4");
        });
        var videos = MakeVideos(2);
        var pending = vm.SelectVideoAsync(p => p.LoadOnlineAsync(online, resolver));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var earlier = vm.SelectVideoAsync(p => p.LoadVideoAsync(videos[0], autoplay: true));
        var latest = vm.SelectVideoAsync(p => p.LoadVideoAsync(videos[1], autoplay: true));
        finish.SetResult();
        await Task.WhenAll(pending, earlier, latest).WaitAsync(TimeSpan.FromSeconds(5));

        player.Verify(p => p.LoadStream(It.IsAny<Uri>()), Times.Never);
        player.Verify(p => p.LoadMedia(videos[0].FilePath!), Times.Never);
        player.Verify(p => p.LoadMedia(videos[1].FilePath!), Times.Once);
        player.Verify(p => p.Play(), Times.Once);
        vm.VideoTitle.Should().Be(videos[1].Title);
        vm.HasError.Should().BeFalse();
        vm.IsLoading.Should().BeFalse();
    }

    [Fact]
    public async Task ClosingPlayer_CancelsPendingOnlineLookup()
    {
        var (vm, player) = CreatePlayer(0);
        var video = new Video { Title = "Online", Url = "https://example.org/watch/21" };
        var resolver = new DownloadAndWatch(() => "yt-dlp", async (_, _, token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(20), token);
            return (0, "https://example.org/late.mp4");
        });
        var pending = vm.LoadOnlineAsync(video, resolver);
        vm.IsLoading.Should().BeTrue();
        await vm.StopAndSaveAsync();
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
        vm.HasError.Should().BeFalse();
        player.Verify(p => p.LoadStream(It.IsAny<Uri>()), Times.Never);
    }

    [Fact]
    public void PlayOnline_LeavesLocalVideosOfflineAndDisablesUpcomingOrInvalidAddresses()
    {
        var video = MakeVideo(1, "Local", "movie.mp4");
        video.PlayOnline.Should().BeFalse();
        video.CanPlay.Should().BeTrue();
        video.FilePath = null;
        video.LiveStatus = VideoLiveStatus.Upcoming;
        video.CanPlay.Should().BeFalse();
        video.LiveStatus = VideoLiveStatus.NotLive;
        video.Url = "file:///private";
        video.CanPlay.Should().BeFalse();
    }

    [Fact]
    public void PlaybackQueue_SequentialAndRepeatModes_WorkAsExpected()
    {
        var videos = MakeVideos(3);
        var queue = new PlaybackQueue(videos, startIndex: 0);

        queue.HasQueue.Should().BeTrue();
        queue.Current.Should().BeSameAs(videos[0]);
        queue.UpNext.Should().BeSameAs(videos[1]);
        queue.PositionLabel.Should().Be("1 / 3");
        queue.CanGoPrevious.Should().BeFalse();
        queue.CanGoNext.Should().BeTrue();

        queue.MoveNext(fromAutoAdvance: false).Should().BeSameAs(videos[1]);
        queue.PositionLabel.Should().Be("2 / 3");
        queue.CanGoPrevious.Should().BeTrue();

        // Repeat One: auto-advance repeats current, manual Next advances
        queue.RepeatMode = RepeatMode.One;
        queue.MoveNext(fromAutoAdvance: true).Should().BeSameAs(videos[1]);
        queue.MoveNext(fromAutoAdvance: false).Should().BeSameAs(videos[2]);

        // End of queue with Repeat Off returns null
        queue.RepeatMode = RepeatMode.Off;
        queue.CanGoNext.Should().BeFalse();
        queue.MoveNext(fromAutoAdvance: true).Should().BeNull();

        // Repeat All wraps forward and backward
        queue.RepeatMode = RepeatMode.All;
        queue.CanGoNext.Should().BeTrue();
        queue.MoveNext(fromAutoAdvance: true).Should().BeSameAs(videos[0]);
        queue.CanGoPrevious.Should().BeTrue();
        queue.MovePrevious().Should().BeSameAs(videos[2]);
    }

    [Fact]
    public void PlaybackQueue_Shuffle_KeepsCurrentFirstAndRestoresOriginalOrderWhenDisabled()
    {
        var videos = MakeVideos(8);
        var queue = new PlaybackQueue(videos, startIndex: 3, random: new Random(42));
        queue.Current.Should().BeSameAs(videos[3]);

        queue.SetShuffle(true);
        queue.IsShuffled.Should().BeTrue();
        queue.Current.Should().BeSameAs(videos[3], "the currently playing video stays first when shuffle turns on");
        queue.CurrentIndex.Should().Be(0);
        queue.ActiveOrder.Should().HaveCount(8);
        queue.ActiveOrder.Select(v => v.Id).Should().BeEquivalentTo(videos.Select(v => v.Id));
        queue.ActiveOrder.Select(v => v.Id).Should().NotEqual(videos.Select(v => v.Id));

        // Advance one item in shuffled order, then disable shuffle -> keeps playing same video in original order
        var shuffledSecond = queue.MoveNext(fromAutoAdvance: false)!;
        queue.SetShuffle(false);
        queue.IsShuffled.Should().BeFalse();
        queue.Current.Should().BeSameAs(shuffledSecond);
        queue.ActiveOrder.Select(v => v.Id).Should().Equal(videos.Select(v => v.Id));
    }

    [Fact]
    public async Task VideoPlayerViewModel_AutoAdvancesOnEndReached_AndMarksWatched()
    {
        var v1 = MakeVideo(1, "Episode 1", Touch("ep1.mp4"));
        var v2 = MakeVideo(2, "Episode 2", Touch("ep2.mp4"));
        var v3 = MakeVideo(3, "Episode 3", Touch("ep3.mp4"));

        var history = new Mock<IWatchHistoryRepository>();
        var (vm, player) = CreatePlayer(duration: 100, historyRepository: history);

        await vm.LoadQueueAsync([v1, v2, v3], startIndex: 0, shuffle: false, autoplay: true, playAll: true);

        vm.HasQueue.Should().BeTrue();
        vm.VideoTitle.Should().Be("Episode 1");
        vm.QueuePositionText.Should().Be("1 / 3");
        vm.UpNextTitle.Should().Be("Up next: Episode 2");
        vm.CanPlayNext.Should().BeTrue();
        vm.CanPlayPrevious.Should().BeFalse();

        // Simulate playing to the end of Episode 1
        player.Raise(p => p.PositionChanged += null, new PositionChangedEventArgs { PositionSeconds = 98, DurationSeconds = 100 });
        Flush();
        player.Raise(p => p.EndReached += null, EventArgs.Empty);
        Flush();
        await WaitUntilAsync(() => player.Invocations.Any(i =>
            i.Method.Name == nameof(IVideoPlayerService.LoadMedia) &&
            Equals(i.Arguments[0], v2.FilePath)));

        history.Verify(h => h.SetWatchedAsync(1, true), Times.Once);
        vm.VideoTitle.Should().Be("Episode 2");
        vm.QueuePositionText.Should().Be("2 / 3");
        vm.UpNextTitle.Should().Be("Up next: Episode 3");
        player.Verify(p => p.LoadMedia(v2.FilePath!), Times.Once);
    }

    [Fact]
    public async Task GrowingQueue_PlaysAVideoThatComesAfterTheLastOneEnded_AndStopsWhenAnotherIsPlayed()
    {
        var videos = MakeVideos(5);
        var (vm, player) = CreatePlayer(duration: 100);
        var later = System.Threading.Channels.Channel.CreateUnbounded<Video>();
        await vm.SelectVideoAsync(p => p.LoadGrowingQueueAsync([videos[0]], later.Reader));

        // One comes while the first plays: it waits for its turn
        later.Writer.TryWrite(videos[1]);
        await WaitUntilAsync(() => vm.QueuePositionText == "1 / 2");
        player.Verify(p => p.LoadMedia(videos[1].FilePath!), Times.Never);
        player.Raise(p => p.EndReached += null, EventArgs.Empty);
        await WaitUntilAsync(() => player.Invocations.Count(i => i.Method.Name == nameof(IVideoPlayerService.Play)) == 2);
        vm.VideoTitle.Should().Be(videos[1].Title);
        await Task.Delay(50);

        // The list ended before the next one came
        player.Raise(p => p.EndReached += null, EventArgs.Empty);
        Flush();
        await Task.Delay(50);
        Flush();
        later.Writer.TryWrite(videos[2]);
        await WaitUntilAsync(() => vm.VideoTitle == videos[2].Title);
        vm.QueuePositionText.Should().Be("3 / 3");

        // Another video is chosen: the rest no longer joins
        await vm.SelectVideoAsync(p => p.LoadVideoAsync(videos[3], autoplay: true));
        later.Writer.TryWrite(videos[4]);
        await Task.Delay(50);
        Flush();
        vm.HasQueue.Should().BeFalse();
        vm.VideoTitle.Should().Be(videos[3].Title);
    }

    [Fact]
    public async Task VideoPlayerViewModel_RepeatOne_ReplaysFromStartIgnoringSavedPosition()
    {
        var v1 = MakeVideo(1, "Solo Loop", Touch("solo.mp4"));
        var history = new Mock<IWatchHistoryRepository>();
        history.Setup(h => h.GetByVideoIdAsync(1)).ReturnsAsync(new WatchHistory { VideoId = 1, LastPositionSeconds = 80, PercentComplete = 80 });
        var (vm, player) = CreatePlayer(duration: 100, historyRepository: history);

        await vm.LoadQueueAsync([v1], startIndex: 0);
        vm.CycleRepeatModeCommand.Execute(null); // Off -> All
        vm.CycleRepeatModeCommand.Execute(null); // All -> One
        vm.RepeatMode.Should().Be(RepeatMode.One);

        player.Raise(p => p.PositionChanged += null, new PositionChangedEventArgs { PositionSeconds = 99, DurationSeconds = 100 });
        Flush();
        player.Invocations.Clear();

        player.Raise(p => p.EndReached += null, EventArgs.Empty);
        Flush();
        await WaitUntilAsync(() => player.Invocations.Any(i => i.Method.Name == nameof(IVideoPlayerService.LoadMedia)));

        player.Verify(p => p.LoadMedia(v1.FilePath!), Times.Once);
        player.Raise(p => p.StateChanged += null, new PlayerStateChangedEventArgs { OldState = PlayerState.Loading, NewState = PlayerState.Playing });
        Flush();
        player.Verify(p => p.Seek(It.IsAny<double>()), Times.Never, "Repeat One must replay from 00:00, not jump to saved resume position");
    }

    [Fact]
    public async Task VideoPlayerViewModel_AutoAdvance_SkipsMissingFileAndPlaysNextValid()
    {
        var v1 = MakeVideo(1, "Ep 1", Touch("e1.mp4"));
        var v2 = MakeVideo(2, "Ep 2 Missing", Path.Combine(_folder, "missing.mp4"));
        var v3 = MakeVideo(3, "Ep 3", Touch("e3.mp4"));

        var (vm, player) = CreatePlayer(duration: 100);
        await vm.LoadQueueAsync([v1, v2, v3], startIndex: 0, playAll: true);

        player.Raise(p => p.PositionChanged += null, new PositionChangedEventArgs { PositionSeconds = 98, DurationSeconds = 100 });
        Flush();
        player.Raise(p => p.EndReached += null, EventArgs.Empty);
        Flush();
        await WaitUntilAsync(() => player.Invocations.Any(i =>
            i.Method.Name == nameof(IVideoPlayerService.LoadMedia) &&
            Equals(i.Arguments[0], v3.FilePath)));

        vm.VideoTitle.Should().Be("Ep 3");
        vm.HasError.Should().BeFalse();
        player.Verify(p => p.LoadMedia(v3.FilePath!), Times.Once);
    }

    [Fact]
    public async Task VideoPlayerViewModel_ByDefault_DoesNotAdvanceOnEnd()
    {
        var v1 = MakeVideo(1, "First", Touch("f1.mp4"));
        var v2 = MakeVideo(2, "Second", Touch("f2.mp4"));
        var (vm, player) = CreatePlayer(duration: 100);

        await vm.LoadQueueAsync([v1, v2], startIndex: 0);
        vm.AutoPlayNext.Should().BeFalse();

        player.Raise(p => p.PositionChanged += null, new PositionChangedEventArgs { PositionSeconds = 98, DurationSeconds = 100 });
        Flush();
        player.Raise(p => p.EndReached += null, EventArgs.Empty);
        Flush();
        // Playing the next video must not happen, so there is no signal to wait for: give a wrong start time to show
        await Task.Delay(50);
        Flush();

        vm.VideoTitle.Should().Be("First");
        player.Verify(p => p.LoadMedia(v2.FilePath!), Times.Never);
    }

    [Fact]
    public async Task VideoPlayerViewModel_RepeatAll_AdvancesWithoutAutoPlay()
    {
        var v1 = MakeVideo(1, "First", Touch("r1.mp4"));
        var v2 = MakeVideo(2, "Second", Touch("r2.mp4"));
        var (vm, player) = CreatePlayer(duration: 100);

        await vm.LoadQueueAsync([v1, v2], startIndex: 0);
        vm.CycleRepeatModeCommand.Execute(null); // Off -> All
        player.Raise(p => p.EndReached += null, EventArgs.Empty);

        await WaitUntilAsync(() => vm.VideoTitle == "Second");
        vm.AutoPlayNext.Should().BeFalse();
    }

    [Fact]
    public async Task VideoPlayerViewModel_RemembersAutoPlay_ButNotFromPlayAllOrShuffle()
    {
        Video[] videos = [MakeVideo(1, "First", Touch("m1.mp4")), MakeVideo(2, "Second", Touch("m2.mp4"))];
        var settings = new AppSettings();
        settings.AutoPlayNext.Should().BeFalse();
        var (vm, _) = CreatePlayer(duration: 100, settings: settings);

        await vm.LoadQueueAsync(videos, playAll: true);
        vm.AutoPlayNext.Should().BeTrue();
        await vm.LoadQueueAsync(videos, shuffle: true);
        vm.AutoPlayNext.Should().BeTrue();
        settings.AutoPlayNext.Should().BeFalse("Play All and Shuffle are not a choice for later videos");

        await vm.LoadQueueAsync(videos);
        vm.AutoPlayNext.Should().BeFalse();

        vm.AutoPlayNext = true;
        settings.AutoPlayNext.Should().BeTrue();
        var (next, _) = CreatePlayer(duration: 100, settings: settings);
        await next.LoadQueueAsync(videos);
        next.AutoPlayNext.Should().BeTrue();
    }

    [Fact]
    public async Task VideoPlayerViewModel_NextAndPreviousCommands_NavigateQueue()
    {
        var v1 = MakeVideo(1, "One", Touch("one.mp4"));
        var v2 = MakeVideo(2, "Two", Touch("two.mp4"));
        var (vm, _) = CreatePlayer(duration: 100);

        await vm.LoadQueueAsync([v1, v2], startIndex: 0);
        await vm.PlayNextCommand.ExecuteAsync(null);
        vm.VideoTitle.Should().Be("Two");
        vm.CanPlayPrevious.Should().BeTrue();
        vm.CanPlayNext.Should().BeFalse();

        await vm.PlayPreviousCommand.ExecuteAsync(null);
        vm.VideoTitle.Should().Be("One");
    }

    [Fact]
    public async Task VideoRepository_PlaylistOrder_PreservesExactPlaylistPositionsForPlaybackQueue()
    {
        await using var connection = TestDatabase.InMemory();
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(connection.ConnectionString).Options;
        await using (var init = new MakeItOfflineDbContext(options))
        {
            await init.Database.EnsureCreatedAsync();
            var playlist = new Playlist { Name = "Course", Url = "https://youtube.com/playlist?list=course1", CreatedAt = DateTime.UtcNow };
            init.Playlists.Add(playlist);
            var a = MakeVideo(0, "Third in upload date, first in playlist", Touch("p1.mp4"));
            var b = MakeVideo(0, "First in upload date, second in playlist", Touch("p2.mp4"));
            var c = MakeVideo(0, "Second in upload date, third in playlist", Touch("p3.mp4"));
            init.Videos.AddRange(a, b, c);
            await init.SaveChangesAsync();

            init.PlaylistVideos.AddRange(
                new PlaylistVideo { PlaylistId = playlist.Id, Playlist = playlist, VideoId = a.Id, Video = a, Position = 1 },
                new PlaylistVideo { PlaylistId = playlist.Id, Playlist = playlist, VideoId = b.Id, Video = b, Position = 2 },
                new PlaylistVideo { PlaylistId = playlist.Id, Playlist = playlist, VideoId = c.Id, Video = c, Position = 3 });
            await init.SaveChangesAsync();
        }

        var factory = new TestDbContextFactory(options);
        var repo = new VideoRepository(factory);
        var playlistId = (await factory.CreateDbContext().Playlists.SingleAsync()).Id;
        var ordered = await repo.GetPageAsync(new LibraryFilter { PlaylistId = playlistId, Downloaded = true }, VideoSortBy.PlaylistOrder, descending: false, skip: 0, take: 100);

        ordered.Select(v => v.Title).Should().Equal(
            "Third in upload date, first in playlist",
            "First in upload date, second in playlist",
            "Second in upload date, third in playlist");
    }

    private List<Video> MakeVideos(int count) =>
        Enumerable.Range(1, count).Select(i => MakeVideo(i, $"Video {i}", Touch($"v{i}.mp4"))).ToList();

    private static Video MakeVideo(int id, string title, string path) => new()
    {
        Id = id,
        Url = $"https://www.youtube.com/watch?v=vid{id:D8}",
        Title = title,
        FilePath = path,
        Status = DownloadStatus.Complete,
        CreatedAt = DateTime.UtcNow
    };

    private (VideoPlayerViewModel Vm, Mock<IVideoPlayerService> Player) CreatePlayer(
        double duration,
        Mock<IWatchHistoryRepository>? historyRepository = null,
        AppSettings? settings = null)
    {
        var player = new Mock<IVideoPlayerService>();
        player.SetupGet(p => p.Duration).Returns(duration);
        player.SetupGet(p => p.State).Returns(PlayerState.Playing);
        player.SetupGet(p => p.AudioTracks).Returns([]);
        player.SetupGet(p => p.SubtitleTracks).Returns([]);
        historyRepository ??= new Mock<IWatchHistoryRepository>();
        var vm = new VideoPlayerViewModel(player.Object, historyRepository.Object, new Mock<ILogger<VideoPlayerViewModel>>().Object, settings);
        _created.Add(vm);
        return (vm, player);
    }

    private static void Flush() => global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();

    private static Task WaitUntilAsync(Func<bool> predicate) => TestWait.UntilAsync(() =>
    {
        // Work posted to the UI thread runs only when flushed
        Flush();
        return predicate();
    });

    private string Touch(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "x");
        return path;
    }

    private sealed class TestDbContextFactory(DbContextOptions<MakeItOfflineDbContext> options) : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext() => new(options);
    }
}
