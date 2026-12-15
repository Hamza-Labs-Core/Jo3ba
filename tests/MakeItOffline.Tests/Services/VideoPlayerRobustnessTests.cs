using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The player copes with real libraries: dubs as separate files, long Arabic paths, disconnected drives,
/// resume positions and videos that never finish.
/// </summary>
public sealed class VideoPlayerRobustnessTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Player", Guid.NewGuid().ToString("N"));

    public VideoPlayerRobustnessTests() => Directory.CreateDirectory(_folder);

    [Fact]
    public async Task StopDuringLoad_PreventsDelayedAutoplay()
    {
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var history = new TaskCompletionSource<WatchHistory?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var repository = new Mock<IWatchHistoryRepository>();
        var (vm, player) = CreatePlayer(60, historyRepository: repository);
        repository.Setup(h => h.GetByVideoIdAsync(7)).Callback(() => reading.SetResult()).Returns(history.Task);
        var loading = vm.LoadVideoAsync(new Video { Id = 7, Title = "Clip", Url = "u", FilePath = Touch("Clip.webm") }, autoplay: true);
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await vm.StopCommand.ExecuteAsync(null);
        history.SetResult(null);
        await loading;
        player.Verify(p => p.Play(), Times.Never);

        await vm.PlayCommand.ExecuteAsync(null);
        player.Verify(p => p.Play(), Times.Once);
    }

    [Fact]
    public async Task PlayAfterStop_WaitsForNativeStopWithoutBlockingTheUi()
    {
        var (vm, player) = CreatePlayer(60);
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var finish = new System.Threading.ManualResetEventSlim();
        player.Setup(p => p.Stop()).Callback(() =>
        {
            stopping.SetResult();
            finish.Wait(TimeSpan.FromSeconds(10));
        });

        var stop = vm.StopCommand.ExecuteAsync(null);
        await stopping.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var play = vm.TogglePlayPauseCommand.ExecuteAsync(null);
        try
        {
            play.IsCompleted.Should().BeFalse();
            player.Verify(p => p.TogglePlayPause(), Times.Never);
        }
        finally
        {
            finish.Set();
        }
        await Task.WhenAll(stop, play).WaitAsync(TimeSpan.FromSeconds(5));
        player.Verify(p => p.TogglePlayPause(), Times.Once);
    }

    [Fact]
    public void FindDubbedAudioFiles_ShouldOfferDubsButNotDownloadPartsOrOtherVideos()
    {
        var video = Touch("سورة الملك I القارئ： يوسف فهد.webm");
        Touch("سورة الملك I القارئ： يوسف فهد.es.webm");
        Touch("سورة الملك I القارئ： يوسف فهد.en-US.m4a");
        Touch("سورة الملك I القارئ： يوسف فهد.f251.webm");
        Touch("سورة الملك I القارئ： يوسف فهد.temp.webm");
        Touch("سورة الملك I القارئ： يوسف فهد.ar.vtt");
        Touch("سورة الملك I القارئ： يوسف فهد الجزء الثاني.es.webm");

        VideoPlayerService.FindDubbedAudioFiles(video).Select(Path.GetFileName).Should().Equal(
            "سورة الملك I القارئ： يوسف فهد.en-US.m4a",
            "سورة الملك I القارئ： يوسف فهد.es.webm");
    }

    [Fact]
    public void ToVlcPath_ShouldPrefixLongWindowsPathsOnly()
    {
        var shortPath = @"O:\Backup\Youtube\Channel\Video.webm";
        var longPath = @"O:\Backup\Youtube\" + new string('ع', 260) + ".webm";

        VideoPlayerService.ToVlcPath(shortPath).Should().Be(shortPath);
        if (OperatingSystem.IsWindows())
            VideoPlayerService.ToVlcPath(longPath).Should().Be(@"\\?\" + longPath);
    }

    [Fact]
    public async Task CheckVideoFile_ShouldTellAMissingDriveFromAMissingFile()
    {
        var existing = Touch("Video.webm");

        (await VideoPlayerViewModel.CheckVideoFileAsync(existing)).Should().BeNull();
        (await VideoPlayerViewModel.CheckVideoFileAsync(Path.Combine(_folder, "Gone.webm")))
            .Should().Contain("was not found").And.Contain("Gone.webm");
        (await VideoPlayerViewModel.CheckVideoFileAsync(null)).Should().Contain("no downloaded file");
        if (OperatingSystem.IsWindows())
        {
            var missingDrive = Enumerable.Range('D', 23).Select(letter => $"{(char)letter}:\\")
                .FirstOrDefault(root => !Directory.Exists(root));
            if (missingDrive != null)
                (await VideoPlayerViewModel.CheckVideoFileAsync(missingDrive + @"Youtube\Video.webm"))
                    .Should().Contain($"The drive {missingDrive}").And.Contain("not connected");
        }
    }

    [Fact]
    public async Task Load_ShouldResumeOncePlayingAndKeepTryingUntilThere()
    {
        var (vm, player) = CreatePlayer(duration: 600, history: new WatchHistory { VideoId = 1, LastPositionSeconds = 120, PercentComplete = 20 });
        await vm.LoadVideoAsync(new Video { Id = 1, Url = "u", Title = "T", FilePath = Touch("Video.webm") });

        player.Raise(p => p.StateChanged += null, new PlayerStateChangedEventArgs { OldState = PlayerState.Loading, NewState = PlayerState.Playing });
        Flush();
        player.Verify(p => p.Seek(120), Times.Once, "it seeks to the saved position once playback runs");

        // The first seek was not honoured yet: it is sent again on the next position update
        player.Raise(p => p.PositionChanged += null, new PositionChangedEventArgs { PositionSeconds = 1, DurationSeconds = 600 });
        Flush();
        player.Verify(p => p.Seek(120), Times.Exactly(2));

        player.Raise(p => p.PositionChanged += null, new PositionChangedEventArgs { PositionSeconds = 120.5, DurationSeconds = 600 });
        player.Raise(p => p.PositionChanged += null, new PositionChangedEventArgs { PositionSeconds = 125, DurationSeconds = 600 });
        Flush();
        player.Verify(p => p.Seek(It.IsAny<double>()), Times.Exactly(2), "once there, it stops jumping");
    }

    [Theory]
    [InlineData(96, 300)]
    [InlineData(10, 3)]
    public async Task Load_ShouldNotResumeANearlyFinishedOrBarelyStartedVideo(double percent, double position)
    {
        var (vm, player) = CreatePlayer(duration: 600, history: new WatchHistory { VideoId = 1, LastPositionSeconds = position, PercentComplete = percent });
        await vm.LoadVideoAsync(new Video { Id = 1, Url = "u", Title = "T", FilePath = Touch("Video.webm") });

        player.Raise(p => p.StateChanged += null, new PlayerStateChangedEventArgs { NewState = PlayerState.Playing });
        Flush();

        player.Verify(p => p.Seek(It.IsAny<double>()), Times.Never);
    }

    [Fact]
    public async Task EndReached_ShouldMarkWatchedOnlyWhenPlaybackReallyGotToTheEnd()
    {
        var history = new Mock<IWatchHistoryRepository>();
        var (vm, player) = CreatePlayer(duration: 600, historyRepository: history);
        await vm.LoadVideoAsync(new Video { Id = 7, Url = "u", Title = "T", FilePath = Touch("Video.webm") });

        player.Raise(p => p.PositionChanged += null, new PositionChangedEventArgs { PositionSeconds = 30, DurationSeconds = 600 });
        player.Raise(p => p.EndReached += null, EventArgs.Empty);
        Flush();
        history.Verify(h => h.SetWatchedAsync(7, true), Times.Never, "a video that stopped early is not watched");

        player.Raise(p => p.PositionChanged += null, new PositionChangedEventArgs { PositionSeconds = 595, DurationSeconds = 600 });
        player.Raise(p => p.EndReached += null, EventArgs.Empty);
        Flush();
        history.Verify(h => h.SetWatchedAsync(7, true), Times.Once);
    }

    [Fact]
    public void Tracks_ShouldAppearAsTheyAreFoundAndOfferAChoiceOnlyWhenThereIsOne()
    {
        var (vm, player) = CreatePlayer(duration: 600);
        player.SetupGet(p => p.AudioTracks).Returns(["Arabic", "Spanish"]);
        player.SetupGet(p => p.SubtitleTracks).Returns(["Off"]);
        player.SetupGet(p => p.SelectedAudioTrack).Returns(0);

        player.Raise(p => p.TracksChanged += null, EventArgs.Empty);
        Flush();

        vm.AvailableAudioTracks.Should().HaveCount(2);
        vm.HasAudioTrackChoice.Should().BeTrue();
        vm.HasSubtitleChoice.Should().BeFalse();
        vm.SelectedAudioTrack.Should().Be(0);
        player.VerifySet(p => p.SelectedAudioTrack = It.IsAny<int>(), Times.Never, "showing the current track does not change it");

        vm.SelectedAudioTrack = 1;
        player.VerifySet(p => p.SelectedAudioTrack = 1, Times.Once);
    }

    [Fact]
    public void TrackLabels_ShouldUseDownloadLanguageAndCompanionTagWhenBothStreamsSayEnglish()
    {
        var file = Touch("Episode.webm");
        var dub = Touch("Episode.en-GB.webm");
        File.WriteAllText(Path.ChangeExtension(file, ".info.json"), """{"language":"ar"}""");
        var labels = PlayerTrackLabels.Read(file, [dub]);
        labels.Audio(["Track 1 - [English]"])
            .Should().Equal("Arabic · Main", "English (GB) · Dub");
    }

    [Fact]
    public void TrackLabels_ShouldListAllDubsBeforeOpeningAnyCompanionFiles()
    {
        var file = Touch("Episode.webm");
        using (var info = File.CreateText(Path.ChangeExtension(file, ".info.json")))
        {
            info.Write("""{"formats":[{"language":"en"}],""");
            info.Write(new string(' ', 9 * 1024 * 1024));
            info.Write("\"language\":\"ar\"}");
        }
        var languages = "bn bs de en es fa fil fr hi it ja ko ms no pt ru sw th tr ur zh-Hans".Split(' ');
        var labels = PlayerTrackLabels.Read(file, languages.Select(tag => $"Episode.{tag}.webm").ToArray());
        var tracks = labels.Audio(["Track 1 - [English]"]);
        tracks.Should().HaveCount(22).And.OnlyHaveUniqueItems();
        tracks[0].Should().Be("Arabic · Main");
        tracks[4].Should().Be("English · Dub");
        tracks[11].Should().Be("Japanese · Dub");
        tracks[20].Should().Be("Urdu · Dub");
        tracks[21].Should().Contain("Simplified");
        labels.Audio(["Original", "Commentary"])[..2].Should().Equal("Original", "Commentary");
    }

    [Fact]
    public void TrackLabels_ShouldAvoidGuessingSourcesForAmbiguousTracksOrUnreadableMetadata()
    {
        var file = Touch("Episode.webm");
        File.WriteAllText(Path.ChangeExtension(file, ".info.json"), "{");
        var labels = PlayerTrackLabels.Read(file, []);
        labels.Audio(["Track 1 - [English]", "Track 2 - [English]", "Commentary", null])
            .Should().Equal("English · Track 1", "English · Track 2", "Commentary", "Track 4");
        labels.Audio(["Track 1 - [Arabic]"]).Should().Equal("Arabic");
    }

    [Fact]
    public void Captions_ShouldFollowLateTrackSelectionAndToggleBackToTheLastLanguage()
    {
        var (vm, player) = CreatePlayer(60);
        player.SetupGet(p => p.SubtitleTracks).Returns(["Off", "English", "Spanish"]);
        player.SetupProperty(p => p.SelectedSubtitleTrack, 0);
        player.Raise(p => p.TracksChanged += null, EventArgs.Empty);
        Flush();
        vm.CaptionsEnabled.Should().BeFalse();
        player.Object.SelectedSubtitleTrack = 2;
        player.Raise(p => p.TracksChanged += null, EventArgs.Empty);
        Flush();
        vm.CaptionsEnabled.Should().BeTrue();
        vm.SelectedSubtitleTrack.Should().Be(2);
        vm.CaptionsEnabled = false;
        player.Object.SelectedSubtitleTrack.Should().Be(0);
        vm.CaptionsEnabled = true;
        player.Object.SelectedSubtitleTrack.Should().Be(2);
        vm.SelectedSubtitleTrack = 0;
        vm.CaptionsEnabled.Should().BeFalse();
        player.VerifySet(p => p.SelectedAudioTrack = It.IsAny<int>(), Times.Never);
    }

    [Fact]
    public async Task Load_ShouldStartAtFullVolumeAndShowTheRealMuteState()
    {
        var (vm, player) = CreatePlayer(duration: 600);
        player.SetupGet(p => p.IsMuted).Returns(true);

        await vm.LoadVideoAsync(new Video { Id = 1, Url = "u", Title = "T", FilePath = Touch("Video.webm") });

        player.VerifySet(p => p.Volume = 1.0, Times.AtLeastOnce);
        vm.IsMuted.Should().BeTrue();
    }

    [Fact]
    public async Task ClickOnVideo_ShouldPlayOrPause_AfterWaitingForASecondClick()
    {
        var (vm, player) = CreatePlayer(duration: 60);
        vm.DoubleClickWait = TimeSpan.FromMilliseconds(50);

        await vm.VideoAreaClickedAsync(1);

        player.Verify(p => p.TogglePlayPause(), Times.Once);
        vm.IsFullscreen.Should().BeFalse();
    }

    [Fact]
    public async Task DoubleClickOnVideo_ShouldOnlyToggleFullscreen()
    {
        var (vm, player) = CreatePlayer(duration: 60);
        vm.DoubleClickWait = TimeSpan.FromSeconds(5);
        var fullscreen = new List<bool>();
        vm.FullscreenRequested += (_, on) => fullscreen.Add(on);

        // The first click of a double click is still waiting when the second one comes
        var first = vm.VideoAreaClickedAsync(1);
        await vm.VideoAreaClickedAsync(2);
        await first;

        player.Verify(p => p.TogglePlayPause(), Times.Never);
        vm.IsFullscreen.Should().BeTrue();
        fullscreen.Should().Equal(true);

        // A second double click leaves fullscreen
        await vm.VideoAreaClickedAsync(2);
        vm.IsFullscreen.Should().BeFalse();
        player.Verify(p => p.TogglePlayPause(), Times.Never);
    }

    [Fact]
    public async Task ClickOnVideo_ShouldDoNothing_WhenThePlayerClosesBeforeItsWaitEnds()
    {
        var (vm, player) = CreatePlayer(duration: 60);
        vm.DoubleClickWait = TimeSpan.FromMilliseconds(200);

        var click = vm.VideoAreaClickedAsync(1);
        vm.Dispose();
        await click;

        player.Verify(p => p.TogglePlayPause(), Times.Never);
    }

    private (VideoPlayerViewModel Vm, Mock<IVideoPlayerService> Player) CreatePlayer(
        double duration,
        WatchHistory? history = null,
        Mock<IWatchHistoryRepository>? historyRepository = null)
    {
        var player = new Mock<IVideoPlayerService>();
        player.SetupGet(p => p.Duration).Returns(duration);
        player.SetupGet(p => p.State).Returns(PlayerState.Playing);
        player.SetupGet(p => p.AudioTracks).Returns([]);
        player.SetupGet(p => p.SubtitleTracks).Returns([]);
        historyRepository ??= new Mock<IWatchHistoryRepository>();
        historyRepository.Setup(h => h.GetByVideoIdAsync(It.IsAny<int>())).ReturnsAsync(history);
        var vm = new VideoPlayerViewModel(player.Object, historyRepository.Object, new Mock<ILogger<VideoPlayerViewModel>>().Object);
        _created.Add(vm);
        return (vm, player);
    }

    private readonly List<VideoPlayerViewModel> _created = [];

    /// <summary>Player events reach the view model through the UI dispatcher; run what was posted.</summary>
    private static void Flush() => global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();

    private string Touch(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "x");
        return path;
    }

    public void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }
}
