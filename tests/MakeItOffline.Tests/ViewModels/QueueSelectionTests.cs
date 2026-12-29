using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
using DownloadStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>Several downloads of the Queue at once: the ticked ones, or all of one channel or playlist.</summary>
public sealed class QueueSelectionTests : IDisposable
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _factory;
    private readonly ObservableCollection<DownloadItem> _items = [];
    private readonly Mock<IDownloadQueueManager> _queue = new();
    private readonly QueueViewModel _view;

    public QueueSelectionTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _queue.SetupGet(q => q.QueueItems).Returns(_items);
        _queue.Setup(q => q.GetStatisticsAsync()).ReturnsAsync(new DownloadQueueStatistics());
        _view = new QueueViewModel(_queue.Object, new Mock<ILoggerService>().Object, new Mock<IBatchImportService>().Object).WithoutTimers();
        _view.SourceVideos = () => new VideoRepository(_factory);
    }

    public void Dispose() => _connection.Dispose();

    private DownloadItem Add(string name, DownloadStatus status = DownloadStatus.Queued, UnlistedSource? unlisted = null)
    {
        var item = new DownloadItem { Url = "https://example.com/" + name, Title = name, Status = status, Unlisted = unlisted, SkipLibrary = unlisted != null };
        _items.Add(item);
        return item;
    }

    /// <summary>The names the queue was asked to change with this method, in order.</summary>
    private List<string> Asked(string method) => _queue.Invocations.Where(i => i.Method.Name == method)
        .Select(i => _items.Single(q => q.QueueId == (Guid)i.Arguments[0]).Title).ToList();

    [Fact]
    public async Task Actions_ShouldChangeTheTickedDownloads_ThatTheyFit()
    {
        var running = Add("running", DownloadStatus.Downloading);
        var waiting = Add("waiting");
        var failed = Add("failed", DownloadStatus.Failed);
        var paused = Add("paused", DownloadStatus.Paused);
        Add("not ticked");
        _view.HasSelection.Should().BeFalse();
        foreach (var item in new[] { running, waiting, failed, paused })
            item.IsSelected = true;
        _view.SelectedCount.Should().Be(4);

        await _view.PauseSelectedCommand.ExecuteAsync(null);
        await _view.ResumeSelectedCommand.ExecuteAsync(null);
        await _view.RetrySelectedCommand.ExecuteAsync(null);
        await _view.CancelSelectedCommand.ExecuteAsync(null);
        await _view.MoveSelectedToTopCommand.ExecuteAsync(null);
        await _view.RemoveSelectedCommand.ExecuteAsync(null);

        Asked(nameof(IDownloadQueueManager.PauseDownloadAsync)).Should().Equal("running");
        Asked(nameof(IDownloadQueueManager.ResumeDownloadAsync)).Should().Equal("paused");
        Asked(nameof(IDownloadQueueManager.RetryDownloadAsync)).Should().Equal("failed");
        Asked(nameof(IDownloadQueueManager.CancelDownloadAsync)).Should().Equal(["waiting", "paused", "running"], "a freed place must not start one that goes too");
        Asked(nameof(IDownloadQueueManager.MoveToTopAsync)).Should().Equal(["paused", "failed", "waiting", "running"], "each goes to the top, so the order stays");
        Asked(nameof(IDownloadQueueManager.RemoveFromQueueAsync)).Should().Equal("waiting", "failed", "paused", "running");
    }

    [Fact]
    public async Task OneThatFails_ShouldNotKeepTheOthers()
    {
        var first = Add("first");
        Add("second");
        _queue.Setup(q => q.CancelDownloadAsync(first.QueueId)).ThrowsAsync(new InvalidOperationException("no"));
        _view.SelectAllDownloadsCommand.Execute(null);

        await _view.CancelSelectedCommand.ExecuteAsync(null);

        Asked(nameof(IDownloadQueueManager.CancelDownloadAsync)).Should().Equal("first", "second");
    }

    [Fact]
    public void Count_ShouldFollowTheQueue()
    {
        var first = Add("first");
        Add("second");
        _view.SelectAllDownloadsCommand.Execute(null);
        _view.SelectedCount.Should().Be(2);

        _items.Remove(first);
        _view.SelectedCount.Should().Be(1);

        _view.ClearSelectionCommand.Execute(null);
        _view.HasSelection.Should().BeFalse();
        _items.Should().OnlyContain(i => !i.IsSelected);
    }

    [Fact]
    public async Task Sources_ShouldHoldTheirDownloads_AndCancelThem()
    {
        int channelId;
        await using (var context = _factory.CreateDbContext())
        {
            var now = DateTime.UtcNow;
            var channel = new Channel { Url = "https://example.com/c1", Name = "Speaker", CreatedAt = now };
            var other = new Channel { Url = "https://example.com/c2", Name = "Other", CreatedAt = now };
            var playlist = new Playlist { Url = "https://example.com/p", Name = "Lectures", CreatedAt = now };
            Video Of(string name, Channel? of) => new() { Url = "https://example.com/" + name, Title = name, Channel = of, CreatedAt = now };
            var one = Of("one", channel);
            context.Videos.AddRange(one, Of("two", channel), Of("done", channel), Of("recording", channel));
            var elsewhere = Of("elsewhere", other);
            context.Videos.Add(elsewhere);
            context.PlaylistVideos.AddRange(
                new PlaylistVideo { Playlist = playlist, Video = one, Position = 0, AddedAt = now },
                new PlaylistVideo { Playlist = playlist, Video = elsewhere, Position = 1, AddedAt = now });
            await context.SaveChangesAsync();
            channelId = channel.Id;
        }

        var first = Add("one", DownloadStatus.Downloading);
        Add("two");
        Add("done", DownloadStatus.Complete);
        var recording = Add("recording", DownloadStatus.Downloading);
        recording.IsLiveRecording = true;
        Add("elsewhere").IsSelected = true;
        var single = Add("not in the library");
        Add("unlisted", unlisted: new UnlistedSource(channelId, null));

        var sources = await _view.GetSourcesOfAsync(first);

        sources.Select(s => s.Name).Should().Equal("Speaker", "Lectures");
        sources[0].Items.Select(i => i.Title).Should().Equal("one", "two", "done", "recording", "unlisted");
        sources[1].Items.Select(i => i.Title).Should().Equal("one", "elsewhere");
        (await _view.GetSourcesOfAsync(single)).Should().BeEmpty();

        _view.SelectSource(sources[0]);
        _items.Where(i => i.IsSelected).Should().Equal(sources[0].Items);

        await _view.CancelSourceAsync(sources[0]);
        Asked(nameof(IDownloadQueueManager.CancelDownloadAsync)).Should().Equal(["two", "unlisted", "one"], "what is being recorded is not thrown away");
    }
}
