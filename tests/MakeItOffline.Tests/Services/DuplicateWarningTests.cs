using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using MatchType = MakeItOffline.Avalonia.Models.MatchType;
using DataStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;
using QueueStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The duplicate warning of Add Download: the library by video ID (any address form), the queue, and channel
/// addresses, with the channel and playlist of the match.
/// </summary>
public sealed class DuplicateWarningTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoRepository _videos;
    private readonly ChannelRepository _channels;
    private readonly ObservableCollection<DownloadItem> _queueItems = [];
    private readonly DuplicateDetectionService _service;

    public DuplicateWarningTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _videos = new VideoRepository(_factory);
        _channels = new ChannelRepository(_factory);
        var queue = new Mock<IDownloadQueueManager>();
        queue.SetupGet(q => q.QueueItems).Returns(_queueItems);
        _service = new DuplicateDetectionService(_videos, Mock.Of<IHashService>(), Mock.Of<ILoggerService>(), queue.Object, _channels);
    }

    public void Dispose() => _connection.Dispose();

    private async Task<Video> SeedAsync(string url, string title = "Known talk", string? file = "C:/lib/Speaker/Known talk.mp4")
    {
        await using var context = _factory.CreateDbContext();
        var channel = new Channel { Url = "https://www.youtube.com/@speaker", Name = "Speaker", ExtraUrls = "https://www.youtube.com/channel/UCabcdefghijklmnopqrstuv" };
        var playlist = new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Lectures" };
        var video = new Video { Url = url, Title = title, Channel = channel, FilePath = file, Status = DataStatus.Complete, CreatedAt = DateTime.UtcNow };
        context.Videos.Add(video);
        context.Playlists.Add(playlist);
        context.Set<PlaylistVideo>().Add(new PlaylistVideo { Playlist = playlist, Video = video, Position = 1 });
        await context.SaveChangesAsync();
        return video;
    }

    [Theory]
    [InlineData("https://youtu.be/dQw4w9WgXcQ")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=10s")]
    [InlineData("https://m.youtube.com/watch?feature=share&v=dQw4w9WgXcQ")]
    public async Task OtherAddressFormsOfALibraryVideo_ShouldMatchWithItsChannelPlaylistAndFile(string url)
    {
        await SeedAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ");

        var result = await _service.CheckForDuplicatesAsync(url);

        var match = result.Matches.Should().ContainSingle().Subject;
        match.VideoTitle.Should().Be("Known talk");
        match.Source.Should().Be("Channel: Speaker · Playlist: Lectures");
        match.FilePath.Should().Be("C:/lib/Speaker/Known talk.mp4");
    }

    [Fact]
    public async Task AQueuedItem_ShouldCountAsADuplicateByVideoId()
    {
        _queueItems.Add(new DownloadItem { Url = "https://www.youtube.com/watch?v=queued00001", Title = "Waiting", Status = QueueStatus.Queued, Source = "Channel: X" });
        _queueItems.Add(new DownloadItem { Url = "https://www.youtube.com/watch?v=failed00001", Title = "Failed", Status = QueueStatus.Failed });

        var queued = await _service.CheckForDuplicatesAsync("https://youtu.be/queued00001");
        var failed = await _service.CheckForDuplicatesAsync("https://youtu.be/failed00001");

        queued.Matches.Should().ContainSingle(m => m.MatchType == MatchType.Queued && m.VideoTitle == "Waiting" && m.Source == "Channel: X");
        failed.HasDuplicates.Should().BeFalse("a failed download is retried, not a duplicate");
    }

    [Fact]
    public async Task AnyAddressOfAChannel_ShouldMatchIt()
    {
        await SeedAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ");

        var result = await _service.CheckForDuplicatesAsync("https://youtube.com/channel/UCabcdefghijklmnopqrstuv/");

        result.Matches.Should().ContainSingle(m => m.MatchType == MatchType.Channel && m.VideoTitle == "Speaker");
    }

    [Fact]
    public async Task ANewVideo_ShouldNotMatch()
    {
        await SeedAsync("https://www.youtube.com/watch?v=dQw4w9WgXcQ");

        (await _service.CheckForDuplicatesAsync("https://www.youtube.com/watch?v=aaaaaaaaaaa")).HasDuplicates.Should().BeFalse();
    }

    [Fact]
    public void Warning_ShouldNameTheMatchItsSourceAndFile()
    {
        var result = new DuplicateCheckResult
        {
            CheckedUrl = "u",
            Matches =
            [
                new DuplicateMatch { VideoTitle = "Known talk", VideoUrl = "u", MatchType = MatchType.VideoId, Confidence = 95, Source = "Channel: Speaker", FilePath = "C:/lib/Known talk.mp4" }
            ]
        };

        MakeItOffline.Avalonia.ViewModels.QueueViewModel.DescribeDuplicate(result)
            .Should().Be("'Known talk' is already in your library. Channel: Speaker. File: C:/lib/Known talk.mp4");
    }
}
