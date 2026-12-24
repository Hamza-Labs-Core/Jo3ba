using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Livestreams and metadata refresh in the Library: asking before queueing a stream, recording it, and refreshing
/// the metadata of one video or the selected ones.
/// </summary>
public sealed class LibraryViewModelLivestreamTests : IDisposable, IAsyncLifetime
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly VideoRepository _repository;
    private readonly LibraryViewModel _viewModel;
    private readonly Mock<ILivestreamRecorder> _recorder = new();
    private readonly Mock<IMetadataRefreshService> _refresh = new();

    public LibraryViewModelLivestreamTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        var factory = new TestDbContextFactory(options);
        _repository = new VideoRepository(factory);
        _viewModel = new LibraryViewModel(_repository, factory)
        {
            Recorder = _recorder.Object,
            MetadataRefresh = _refresh.Object
        };
        _recorder.Setup(r => r.RecordAsync(It.IsAny<Video>())).ReturnsAsync(true);
    }

    /// <summary>
    /// The view model loads its videos and tags in the background: a test that sets tags before that load ends would
    /// see them replaced by the (empty) ones from the database, and would share the only connection with it.
    /// </summary>
    public Task InitializeAsync() => TestWait.ForIdleAsync(_viewModel);

    Task IAsyncLifetime.DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private static Video Stream(VideoLiveStatus status) => new()
    {
        Id = 7,
        Url = "https://www.youtube.com/watch?v=livenow0001",
        Title = "A stream",
        LiveStatus = status
    };

    [Theory]
    [InlineData(VideoLiveStatus.Upcoming, "Record when it starts")]
    [InlineData(VideoLiveStatus.Live, "Record now")]
    public async Task AddToQueue_OnAStream_ShouldAskFirst(VideoLiveStatus status, string recordLabel)
    {
        await _viewModel.AddToQueueCommand.ExecuteAsync(Stream(status));

        _viewModel.IsLivestreamQueueConfirmOpen.Should().BeTrue();
        _viewModel.RecordChoiceLabel.Should().Be(recordLabel);
        _viewModel.LivestreamQueueQuestion.Should().Contain("A stream");
    }

    [Fact]
    public async Task AddToQueue_OnAFinishedStream_ShouldNotAsk()
    {
        await _viewModel.AddToQueueCommand.ExecuteAsync(Stream(VideoLiveStatus.WasLive));

        _viewModel.IsLivestreamQueueConfirmOpen.Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddToQueue_DownloadsAVideoAgainWhoseFileWasDeleted(bool deleted)
    {
        var queue = new Mock<MakeItOffline.Avalonia.Services.IDownloadQueueManager>();
        _viewModel.WatchQueue = () => queue.Object;
        var video = Stream(default);
        if (deleted)
            (video.Status, video.FileRemovedAt) = (DownloadStatus.Complete, DateTime.UtcNow);

        await _viewModel.AddToQueueCommand.ExecuteAsync(video);

        queue.Verify(q => q.AddToQueueAsync(video.Url, MakeItOffline.Avalonia.Models.DownloadPriority.Normal, null, null, null, false, null,
            It.Is<MakeItOffline.Avalonia.Models.DownloadChoices>(c => c.IsRedownload)), Times.Exactly(deleted ? 1 : 0));
        queue.Verify(q => q.AddToQueueAsync(video.Url, MakeItOffline.Avalonia.Models.DownloadPriority.Normal), Times.Exactly(deleted ? 0 : 1));
    }

    [Fact]
    public async Task StreamChoices_PersistAcrossReloadsAndCanBeCleared()
    {
        var video = await _repository.AddAsync(Stream(VideoLiveStatus.Upcoming));
        _viewModel.Videos.Add(video);
        _viewModel.OpenStreamChoicesCommand.Execute(video);
        _viewModel.StreamChoices!.Alarm.Should().Be(0, "a new stream follows the settings");
        _viewModel.StreamChoices.Alarm = 1;
        _viewModel.StreamChoices.Record = 2;
        await _viewModel.SaveStreamChoicesCommand.ExecuteAsync(null);

        _viewModel.IsStreamChoicesOpen.Should().BeFalse();
        var expected = LivestreamActions.Default with { Alarm = true, Record = false };
        _viewModel.Videos[0].LiveActions.Should().Be(expected);
        await _repository.UpdateAsync(video);
        (await _repository.GetByIdAsync(video.Id))!.LiveActions.Should().Be(expected, "a stale metadata edit keeps the choices");

        _viewModel.OpenStreamChoicesCommand.Execute(_viewModel.Videos[0]);
        _viewModel.StreamChoices!.Alarm.Should().Be(1);
        _viewModel.StreamChoices.Record.Should().Be(2);
        _viewModel.StreamChoices.Alarm = _viewModel.StreamChoices.Record = 0;
        await _viewModel.SaveStreamChoicesCommand.ExecuteAsync(null);
        (await _repository.GetByIdAsync(video.Id))!.LiveActions.Should().Be(LivestreamActions.Default);
    }

    [Fact]
    public async Task StreamChoices_RefuseAStreamThatEndedWhileTheDialogWasOpen()
    {
        var video = await _repository.AddAsync(Stream(VideoLiveStatus.Upcoming));
        _viewModel.OpenStreamChoicesCommand.Execute(video);
        await _repository.UpdateLiveStatusAsync(video.Id, VideoLiveStatus.WasLive, null);
        _viewModel.StreamChoices!.Alarm = 1;
        await _viewModel.SaveStreamChoicesCommand.ExecuteAsync(null);
        _viewModel.IsActionError.Should().BeTrue();
        (await _repository.GetByIdAsync(video.Id))!.LiveActions.Should().Be(LivestreamActions.Default);
    }

    [Fact]
    public async Task NotALivestream_CanBeTakenBack()
    {
        var video = await _repository.AddAsync(Stream(VideoLiveStatus.Live));
        _viewModel.Videos.Add(video);
        await _viewModel.MarkNotLivestreamCommand.ExecuteAsync(video);
        _viewModel.Videos[0].IsWaitingLivestream.Should().BeFalse();
        _viewModel.Videos[0].IsLiveStatusCorrected.Should().BeTrue();
        await _viewModel.MarkLivestreamCommand.ExecuteAsync(_viewModel.Videos[0]);
        _viewModel.Videos[0].IsWaitingLivestream.Should().BeTrue();
    }

    [Fact]
    public async Task CancelAllAlerts_SaysHowManyStreams()
    {
        await _viewModel.CancelAllStreamAlertsCommand.ExecuteAsync(null);
        _viewModel.ActionResult.Should().Contain("no upcoming or live streams");
        await _repository.AddAsync(Stream(VideoLiveStatus.Upcoming));
        await _viewModel.CancelAllStreamAlertsCommand.ExecuteAsync(null);
        _viewModel.ActionResult.Should().Contain("1 streams");
    }

    [Fact]
    public async Task FinishRecording_WithNothingRecorded_SaysSo()
    {
        await _viewModel.FinishRecordingCommand.ExecuteAsync(Stream(VideoLiveStatus.Live));
        _viewModel.IsActionError.Should().BeTrue();
        _viewModel.ActionResult.Should().Contain("Nothing was recorded");
    }

    [Fact]
    public async Task RecordChoice_ShouldRecordTheStreamAndClose()
    {
        var stream = Stream(VideoLiveStatus.Live);
        await _viewModel.AddToQueueCommand.ExecuteAsync(stream);

        await _viewModel.RecordLivestreamToQueueCommand.ExecuteAsync(null);

        _viewModel.IsLivestreamQueueConfirmOpen.Should().BeFalse();
        _recorder.Verify(r => r.RecordAsync(stream), Times.Once);
        _viewModel.ActionResult.Should().Contain("Recording \"A stream\"");
    }

    [Fact]
    public async Task CancelAndQueueAnyway_ShouldCloseTheQuestionWithoutRecording()
    {
        await _viewModel.AddToQueueCommand.ExecuteAsync(Stream(VideoLiveStatus.Upcoming));
        _viewModel.CancelLivestreamQueueCommand.Execute(null);
        _viewModel.IsLivestreamQueueConfirmOpen.Should().BeFalse();

        await _viewModel.AddToQueueCommand.ExecuteAsync(Stream(VideoLiveStatus.Upcoming));
        await _viewModel.QueueLivestreamAnywayCommand.ExecuteAsync(null);

        _viewModel.IsLivestreamQueueConfirmOpen.Should().BeFalse("queueing anyway does not ask again");
        _recorder.Verify(r => r.RecordAsync(It.IsAny<Video>()), Times.Never);
    }

    [Fact]
    public async Task RecordFromTheMenu_OnAnOrdinaryVideo_ShouldSayThereIsNothingToRecord()
    {
        await _viewModel.RecordLivestreamCommand.ExecuteAsync(Stream(VideoLiveStatus.NotLive));

        _recorder.Verify(r => r.RecordAsync(It.IsAny<Video>()), Times.Never);
        _viewModel.IsActionError.Should().BeTrue();
    }

    [Fact]
    public async Task RefreshMetadata_OfOneVideo_ShouldRefreshItAndShowTheResult()
    {
        _refresh.Setup(r => r.RefreshAsync(It.IsAny<IReadOnlyList<int>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MetadataRefreshResult(1, 0, 0, ["[1/1] Refreshed: Old → New"]));

        await _viewModel.RefreshMetadataCommand.ExecuteAsync(Stream(VideoLiveStatus.NotLive));

        _refresh.Verify(r => r.RefreshAsync(It.Is<IReadOnlyList<int>>(ids => ids.Count == 1 && ids[0] == 7), "A stream", It.IsAny<CancellationToken>()), Times.Once);
        _viewModel.ActionResult.Should().StartWith("Refreshed 1").And.Contain("Old → New");
        _viewModel.IsRefreshingMetadata.Should().BeFalse();
    }

    [Fact]
    public async Task RefreshMetadata_FromTheToolbar_ShouldRefreshTheSelectedVideos()
    {
        _refresh.Setup(r => r.RefreshAsync(It.IsAny<IReadOnlyList<int>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MetadataRefreshResult(2, 0, 0, []));
        _viewModel.SelectedVideos.Add(new Video { Id = 1, Url = "a", Title = "a" });
        _viewModel.SelectedVideos.Add(new Video { Id = 2, Url = "b", Title = "b" });

        await _viewModel.RefreshMetadataCommand.ExecuteAsync(null);

        _refresh.Verify(r => r.RefreshAsync(It.Is<IReadOnlyList<int>>(ids => ids.Count == 2), "2 videos", It.IsAny<CancellationToken>()), Times.Once);
        _viewModel.SelectedVideos.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MetadataOfManyVideos_ShouldBeReadOffTheUiThread_UntilItIsCancelled(bool fromFiles)
    {
        using var started = new ManualResetEventSlim();
        var caller = Environment.CurrentManagedThreadId;
        var worker = caller;
        async Task WorkAsync(CancellationToken token)
        {
            worker = Environment.CurrentManagedThreadId;
            started.Set();
            await Task.Delay(Timeout.Infinite, token);
        }

        _refresh.Setup(r => r.ReloadFromFilesAsync(It.IsAny<IReadOnlyList<int>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (IReadOnlyList<int> _, string _, CancellationToken token) =>
            {
                await WorkAsync(token);
                return new MetadataReloadResult(0, 0, []);
            });
        _refresh.Setup(r => r.RefreshAsync(It.IsAny<IReadOnlyList<int>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (IReadOnlyList<int> _, string _, CancellationToken token) =>
            {
                await WorkAsync(token);
                return new MetadataRefreshResult(0, 0, 0, []);
            });
        _viewModel.SelectedVideos.Add(new Video { Id = 1, Url = "a", Title = "a" });
        _viewModel.SelectedVideos.Add(new Video { Id = 2, Url = "b", Title = "b" });

        var running = (fromFiles ? _viewModel.ReloadMetadataCommand : _viewModel.RefreshMetadataCommand).ExecuteAsync(null);
        started.Wait(TimeSpan.FromSeconds(20)).Should().BeTrue();
        worker.Should().NotBe(caller);
        _viewModel.IsRefreshingMetadata.Should().BeTrue();
        _viewModel.CancelMetadataRefreshCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(20));

        _viewModel.IsRefreshingMetadata.Should().BeFalse();
        _viewModel.IsActionError.Should().BeFalse();
        _viewModel.ActionResult.Should().StartWith("Cancelled");
    }

    [Fact]
    public async Task ReloadMetadata_ShouldReadTheFilesOfOneVideoOrOfTheSelection()
    {
        _refresh.Setup(r => r.ReloadFromFilesAsync(It.IsAny<IReadOnlyList<int>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MetadataReloadResult(1, 1, ["[1/2] Reloaded: a"]));

        await _viewModel.ReloadMetadataCommand.ExecuteAsync(Stream(VideoLiveStatus.NotLive));

        _refresh.Verify(r => r.ReloadFromFilesAsync(It.Is<IReadOnlyList<int>>(ids => ids.Count == 1 && ids[0] == 7), "A stream", It.IsAny<CancellationToken>()), Times.Once);
        _viewModel.ActionResult.Should().StartWith("Reloaded 1, 1 not reloaded").And.Contain("Reloaded: a");

        _viewModel.SelectedVideos.Add(new Video { Id = 1, Url = "a", Title = "a" });
        _viewModel.SelectedVideos.Add(new Video { Id = 2, Url = "b", Title = "b" });
        await _viewModel.ReloadMetadataCommand.ExecuteAsync(null);

        _refresh.Verify(r => r.ReloadFromFilesAsync(It.Is<IReadOnlyList<int>>(ids => ids.Count == 2), "2 videos", It.IsAny<CancellationToken>()), Times.Once);
        _refresh.Verify(r => r.RefreshAsync(It.IsAny<IReadOnlyList<int>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _viewModel.SelectedVideos.Should().BeEmpty();
    }
}
