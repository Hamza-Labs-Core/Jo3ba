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
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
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

    [Fact]
    public async Task AlarmChoice_PersistsAcrossReloadsAndCanBeCleared()
    {
        var video = await _repository.AddAsync(Stream(VideoLiveStatus.Upcoming));
        _viewModel.Videos.Add(video);
        await _viewModel.EnableStreamAlarmCommand.ExecuteAsync(video);
        _viewModel.Videos[0].HasAlarm.Should().BeTrue();
        await _repository.UpdateAsync(video);
        (await _repository.GetByIdAsync(video.Id))!.HasAlarm.Should().BeTrue("a stale metadata edit keeps the alarm");
        await _viewModel.MuteStreamAlarmCommand.ExecuteAsync(_viewModel.Videos[0]);
        _viewModel.Videos[0].IsAlarmMuted.Should().BeTrue();
        await _viewModel.ResetStreamAlarmCommand.ExecuteAsync(_viewModel.Videos[0]);
        (await _repository.GetByIdAsync(video.Id))!.UsesDefaultAlarm.Should().BeTrue();
    }

    [Fact]
    public async Task AlarmChoice_RefusesAStreamThatStartedWhileTheMenuWasOpen()
    {
        var video = await _repository.AddAsync(Stream(VideoLiveStatus.Upcoming));
        await _repository.UpdateLiveStatusAsync(video.Id, VideoLiveStatus.Live, null);
        await _viewModel.EnableStreamAlarmCommand.ExecuteAsync(video);
        _viewModel.IsActionError.Should().BeTrue();
        (await _repository.GetByIdAsync(video.Id))!.UsesDefaultAlarm.Should().BeTrue();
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
}
