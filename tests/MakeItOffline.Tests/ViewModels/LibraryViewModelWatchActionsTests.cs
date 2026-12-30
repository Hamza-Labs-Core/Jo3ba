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
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using ItemStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>Watching, opening, converting and correcting the selected videos of the Library.</summary>
// SystemShell.LastOpened is shared: these classes take turns
[Collection("SystemShell")]
public sealed class LibraryViewModelWatchActionsTests : IDisposable, IAsyncLifetime
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly LibraryViewModel _viewModel;
    private readonly VideoRepository _repository;
    private readonly Mock<ILivestreamRecorder> _recorder = new();
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly ObservableCollection<DownloadItem> _items = [];
    private readonly bool _suppressed = SystemShell.IsSuppressed;
    private readonly string _folder = Directory.CreateTempSubdirectory("jo3ba-watch-").FullName;

    public LibraryViewModelWatchActionsTests()
    {
        SystemShell.IsSuppressed = true;
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _repository = new VideoRepository(factory);
        _queue.SetupGet(q => q.QueueItems).Returns(_items);
        _viewModel = new LibraryViewModel(_repository, factory, mirrorService: new MirrorService(new AppSettings()))
        {
            Recorder = _recorder.Object,
            WatchQueue = () => _queue.Object
        };
    }

    public Task InitializeAsync() => TestWait.ForIdleAsync(_viewModel);

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        SystemShell.IsSuppressed = _suppressed;
        _context.Dispose();
        _connection.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private Video Seed(string id, Action<Video>? change = null)
    {
        var video = new Video { Url = $"https://www.youtube.com/watch?v={id}", Title = id };
        change?.Invoke(video);
        _context.Videos.Add(video);
        _context.SaveChanges();
        return video;
    }

    private void Select(params Video[] videos)
    {
        _viewModel.IsSelectionMode = true;
        foreach (var video in videos)
            _viewModel.SelectedVideos.Add(video);
    }

    private string FileNamed(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "x");
        return path;
    }

    private Task<Video> SavedAsync(Video video) => _context.Videos.AsNoTracking().SingleAsync(v => v.Id == video.Id);

    [Fact]
    public async Task OpenInBrowser_ClearsNewAndWatchLater_OfTheSelectionOnly()
    {
        var first = Seed("aaaaaaaaaaa", v => v.IsNew = v.IsWatchLater = true);
        var other = Seed("bbbbbbbbbbb", v => v.IsNew = v.IsWatchLater = true);
        Select(first);

        await _viewModel.OpenInBrowserCommand.ExecuteAsync(null);

        SystemShell.LastOpened.Should().Contain("watch?v=aaaaaaaaaaa");
        (await SavedAsync(first)).Should().Match<Video>(v => !v.IsNew && !v.IsWatchLater);
        (await SavedAsync(other)).Should().Match<Video>(v => v.IsNew && v.IsWatchLater);
    }

    [Fact]
    public async Task DownloadTemporarily_QueuesOnlyWhatIsNotDownloaded_IntoTheTemporaryFolder()
    {
        var listed = Seed("aaaaaaaaaaa");
        var removed = Seed("bbbbbbbbbbb", v => (v.Status, v.FileRemovedAt) = (Avalonia.Models.Data.DownloadStatus.Complete, DateTime.UtcNow));
        var downloaded = Seed("ccccccccccc", v => (v.Status, v.FilePath) = (Avalonia.Models.Data.DownloadStatus.Complete, FileNamed("c.mp4")));
        var live = Seed("ddddddddddd", v => v.LiveStatus = VideoLiveStatus.Live);
        var temporary = Seed("eeeeeeeeeee", v => v.IsTemporary = true);
        Select(listed, removed, downloaded, live, temporary);

        await _viewModel.DownloadTemporarilyCommand.ExecuteAsync(null);

        foreach (var video in new[] { listed, removed })
        {
            _queue.Verify(q => q.AddToQueueAsync(video.Url, Avalonia.Models.DownloadPriority.Normal, null, null, null, false,
                It.Is<string?>(f => f!.EndsWith(TemporaryVideos.FolderName)), new DownloadChoices(true, null, null, false, null, null, false, false)), Times.Once);
        }

        _queue.Verify(q => q.AddToQueueAsync(It.IsAny<string>(), It.IsAny<Avalonia.Models.DownloadPriority>(), It.IsAny<string?>(), It.IsAny<int?>(),
            It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<DownloadChoices>()), Times.Exactly(2));
        _viewModel.SelectedVideos.Should().BeEmpty();
    }

    [Fact]
    public async Task OpenInBrowser_StopsAtTheLimit_AndSaysSo()
    {
        var videos = Enumerable.Range(0, LibraryViewModel.MaxOpened + 2).Select(i => Seed($"limit{i:D6}")).ToArray();
        Select(videos);

        await _viewModel.OpenInBrowserCommand.ExecuteAsync(null);

        SystemShell.LastOpened.Should().Contain($"limit{LibraryViewModel.MaxOpened - 1:D6}");
        _viewModel.ActionResult.Should().Contain($"{videos.Length}");
    }

    [Fact]
    public async Task OpenInBrowser_InSelectMode_IgnoresTheHighlightedVideo()
    {
        var highlighted = Seed("highlighted", v => v.IsNew = true);
        _viewModel.SelectedVideo = highlighted;
        _viewModel.IsSelectionMode = true;

        await _viewModel.OpenInBrowserCommand.ExecuteAsync(null);

        (await SavedAsync(highlighted)).IsNew.Should().BeTrue();
    }

    [Fact]
    public async Task OpenOnMirror_OpensTheChosenMirror_NotTheActiveOne()
    {
        var video = Seed("aaaaaaaaaaa");
        var mirror = _viewModel.Mirrors.Single(m => m.Kind == MirrorKind.Piped);

        await _viewModel.OpenOnMirrorCommand.ExecuteAsync(new MirrorTarget(mirror, video));

        SystemShell.LastOpened.Should().StartWith("https://piped.video/watch?v=aaaaaaaaaaa");
    }

    [Fact]
    public async Task OpenOnMirror_WithoutAYouTubeVideo_Explains()
    {
        var video = Seed("other", v => v.Url = "https://vimeo.com/1");

        await _viewModel.OpenOnMirrorCommand.ExecuteAsync(new MirrorTarget(_viewModel.Mirrors[0], video));

        _viewModel.IsActionError.Should().BeTrue();
        _viewModel.ActionResult.Should().Be(Loc.T("Library.NoMirrorPage"));
    }

    [Fact]
    public void Mirrors_LeavesOutDisabledAndInvalidOnes()
    {
        var settings = new AppSettings();
        settings.Mirror.Instances[0].IsEnabled = false;
        settings.Mirror.Instances[1].BaseUrl = "ftp://nope";

        new MirrorService(settings).GetMirrors().Select(m => m.Id).Should().Equal("piped-video");
    }

    [Fact]
    public void SelectedForPlayback_KeepsTheOrderOfTheSelection_WithoutVideosThatHaveNoFile()
    {
        var a = Seed("aaaaaaaaaaa", v => v.FilePath = FileNamed("a.mp4"));
        var b = Seed("bbbbbbbbbbb");
        var c = Seed("ccccccccccc", v => v.FilePath = FileNamed("c.mp4"));
        Select(c, b, a);

        _viewModel.SelectedForPlayback().Should().Equal(c, a);
    }

    [Fact]
    public async Task DownloadAndWatchSelected_GivesEachVideoWhenItIsReady_AndLeavesOutTheOneThatFailed()
    {
        var have = Seed("aaaaaaaaaaa", v => v.FilePath = FileNamed("a.mp4"));
        var good = Seed("bbbbbbbbbbb");
        var bad = Seed("ccccccccccc");
        Select(good, have, bad);

        var watch = (await _viewModel.DownloadAndWatchSelectedAsync().WaitAsync(TimeSpan.FromSeconds(10)))!;
        _queue.Verify(q => q.AddToQueueAsync(have.Url, It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>()), Times.Never);
        watch.Ready.Should().Equal([have], "it plays at once");
        watch.Chosen.Should().Equal(good, have, bad);
        _viewModel.SelectedVideos.Should().BeEmpty();

        _queue.Raise(q => q.DownloadEnded += null, _queue.Object,
            new DownloadItem { Url = good.Url, Status = ItemStatus.Complete, FilePath = FileNamed("b.mp4") });
        (await watch.Later.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).Should().BeSameAs(good, "the other download still runs");
        watch.Later.Completion.IsCompleted.Should().BeFalse();
        _queue.Raise(q => q.DownloadEnded += null, _queue.Object, new DownloadItem { Url = bad.Url, Status = ItemStatus.Failed });

        await watch.Later.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        _viewModel.IsActionError.Should().BeTrue();
    }

    [Fact]
    public async Task DownloadAndWatchSelected_Temporarily_PutsTheFilesInTheTemporaryFolder()
    {
        var video = Seed("ddddddddddd");
        Select(video);

        (await _viewModel.DownloadAndWatchSelectedAsync(temporary: true).WaitAsync(TimeSpan.FromSeconds(10)))!.Ready.Should().BeEmpty();

        _queue.Verify(q => q.AddToQueueAsync(video.Url, It.IsAny<MakeItOffline.Avalonia.Models.DownloadPriority>(), null, null, null, false,
            It.Is<string>(f => !string.IsNullOrEmpty(f)), It.Is<DownloadChoices>(c => c.IsTemporary)), Times.Once);
    }

    [Fact]
    public async Task WaitForFile_EndsWhenTheDownloadIsTakenOffTheQueue_ButNotWhenItMoves()
    {
        var item = new DownloadItem { Url = "https://example.com/1", Status = ItemStatus.Queued };
        _items.Add(item);
        var wait = DownloadAndWatch.WaitForFileAsync(_queue.Object, item.Url);

        _items.Remove(item);
        _items.Add(item);
        await Task.Delay(DownloadAndWatch.RemovedGrace + TimeSpan.FromMilliseconds(300));
        wait.IsCompleted.Should().BeFalse();

        _items.Remove(item);
        (await wait.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeNull();
    }

    [Fact]
    public void OpenSelectedFolders_OpensTheFolderOfTheFiles_OrExplains()
    {
        Select(Seed("aaaaaaaaaaa"));
        _viewModel.OpenSelectedFoldersCommand.Execute(null);
        _viewModel.ActionResult.Should().Be(Loc.T("Library.SelectionHasNoFiles"));

        Select(Seed("bbbbbbbbbbb", v => v.FilePath = FileNamed("b.mp4")));
        _viewModel.OpenSelectedFoldersCommand.Execute(null);
        SystemShell.LastOpened.Should().Be(_folder);
    }

    [Fact]
    public void Convert_OpensTheDialogForTheSelectedVideosWithAFile()
    {
        Select(Seed("aaaaaaaaaaa", v => v.FilePath = FileNamed("a.mp4")), Seed("bbbbbbbbbbb"), Seed("ccccccccccc", v => v.FilePath = FileNamed("c.mp4")));

        _viewModel.OpenConvertVideoCommand.Execute(null);

        _viewModel.ConvertDialog.IsOpen.Should().BeTrue();
        _viewModel.ConvertDialog.TargetVideoTitle.Should().Be(Loc.F("ConvertVideoDialog.VideosTarget", 2));
    }

    [Fact]
    public async Task NotALivestream_CorrectsEverySelectedVideo()
    {
        var a = Seed("aaaaaaaaaaa", v => v.LiveStatus = VideoLiveStatus.Live);
        var b = Seed("bbbbbbbbbbb", v => v.LiveStatus = VideoLiveStatus.Upcoming);
        Select(a, b);

        await _viewModel.MarkNotLivestreamCommand.ExecuteAsync(null);

        (await SavedAsync(a)).IsWaitingLivestream.Should().BeFalse();
        (await SavedAsync(b)).IsWaitingLivestream.Should().BeFalse();
        _viewModel.SelectedVideos.Should().BeEmpty();
    }

    [Fact]
    public async Task FinishRecording_OfTheSelection_CountsWhatWasKept_AndGoesOnAfterAnError()
    {
        var a = Seed("aaaaaaaaaaa");
        var b = Seed("bbbbbbbbbbb");
        var c = Seed("ccccccccccc");
        Select(a, b, c);
        _recorder.Setup(r => r.FinishAsync(a)).ThrowsAsync(new IOException("locked"));
        _recorder.Setup(r => r.FinishAsync(b)).ReturnsAsync("b.mp4");
        _recorder.Setup(r => r.FinishAsync(c)).ReturnsAsync((string?)null);

        await _viewModel.FinishRecordingCommand.ExecuteAsync(null);

        _recorder.Verify(r => r.FinishAsync(It.IsAny<Video>()), Times.Exactly(3));
        _viewModel.IsActionError.Should().BeTrue();
        _viewModel.ActionResult.Should().Contain("locked");
    }
}
