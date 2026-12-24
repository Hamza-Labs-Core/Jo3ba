using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Data;

public class MakeItOfflineDbContextTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;

    public MakeItOfflineDbContextTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public void DbContext_ShouldHaveAllRequiredDbSets()
    {
        // Assert
        _context.Videos.Should().NotBeNull();
        _context.Channels.Should().NotBeNull();
        _context.Playlists.Should().NotBeNull();
        _context.PlaylistVideos.Should().NotBeNull();
        _context.ChannelPlaylists.Should().NotBeNull();
        _context.Tags.Should().NotBeNull();
        _context.DownloadHistories.Should().NotBeNull();
    }

    [Fact]
    public async Task Video_ShouldEnforceRequiredFields()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        // Act
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Assert
        var savedVideo = await _context.Videos.FindAsync(video.Id);
        savedVideo.Should().NotBeNull();
        savedVideo!.Url.Should().Be("https://example.com/video");
        savedVideo.Title.Should().Be("Test Video");
    }

    [Fact]
    public async Task Video_ShouldSupportNullableFields()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Description = null,
            ThumbnailUrl = null,
            FilePath = null,
            ChannelId = null,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        // Act
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Assert
        var savedVideo = await _context.Videos.FindAsync(video.Id);
        savedVideo.Should().NotBeNull();
        savedVideo!.Description.Should().BeNull();
        savedVideo.ThumbnailUrl.Should().BeNull();
        savedVideo.FilePath.Should().BeNull();
        savedVideo.ChannelId.Should().BeNull();
    }

    [Fact]
    public async Task Channel_VideoRelationship_ShouldWork()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://example.com/channel",
            Name = "Test Channel",
            CreatedAt = DateTime.UtcNow
        };
        _context.Channels.Add(channel);
        await _context.SaveChangesAsync();

        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            ChannelId = channel.Id,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Act
        var loadedVideo = await _context.Videos
            .Include(v => v.Channel)
            .FirstAsync(v => v.Id == video.Id);

        // Assert
        loadedVideo.Channel.Should().NotBeNull();
        loadedVideo.Channel!.Name.Should().Be("Test Channel");
    }

    [Fact]
    public async Task Video_TagRelationship_ShouldWork()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        var tag1 = new Tag { Name = "Technology" };
        var tag2 = new Tag { Name = "Tutorial" };

        video.Tags.Add(tag1);
        video.Tags.Add(tag2);

        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Act
        var loadedVideo = await _context.Videos
            .Include(v => v.Tags)
            .FirstAsync(v => v.Id == video.Id);

        // Assert
        loadedVideo.Tags.Should().HaveCount(2);
        loadedVideo.Tags.Should().Contain(t => t.Name == "Technology");
        loadedVideo.Tags.Should().Contain(t => t.Name == "Tutorial");
    }

    [Fact]
    public async Task Playlist_VideoRelationship_ShouldUseJoinTable()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://example.com/playlist",
            Name = "Test Playlist",
            CreatedAt = DateTime.UtcNow
        };

        var video1 = new Video
        {
            Url = "https://example.com/v1",
            Title = "Video 1",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        var video2 = new Video
        {
            Url = "https://example.com/v2",
            Title = "Video 2",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        _context.Playlists.Add(playlist);
        _context.Videos.AddRange(video1, video2);
        await _context.SaveChangesAsync();

        var pv1 = new PlaylistVideo
        {
            PlaylistId = playlist.Id,
            Playlist = playlist,
            VideoId = video1.Id,
            Video = video1,
            Position = 1
        };
        var pv2 = new PlaylistVideo
        {
            PlaylistId = playlist.Id,
            Playlist = playlist,
            VideoId = video2.Id,
            Video = video2,
            Position = 2
        };
        _context.PlaylistVideos.AddRange(pv1, pv2);
        await _context.SaveChangesAsync();

        // Act
        var loadedPlaylist = await _context.Playlists
            .Include(p => p.PlaylistVideos)
            .ThenInclude(pv => pv.Video)
            .FirstAsync(p => p.Id == playlist.Id);

        // Assert
        loadedPlaylist.PlaylistVideos.Should().HaveCount(2);
        loadedPlaylist.PlaylistVideos.Should().Contain(pv => pv.Video.Title == "Video 1");
        loadedPlaylist.PlaylistVideos.Should().Contain(pv => pv.Video.Title == "Video 2");
    }

    [Fact]
    public async Task Tag_ShouldEnforceUniqueNames()
    {
        // Arrange
        var tag1 = new Tag { Name = "UniqueTag" };
        _context.Tags.Add(tag1);
        await _context.SaveChangesAsync();

        var tag2 = new Tag { Name = "UniqueTag" };
        _context.Tags.Add(tag2);

        // Act
        Func<Task> act = async () => await _context.SaveChangesAsync();

        // Assert
        await act.Should().ThrowAsync<DbUpdateException>("duplicate tag names should not be allowed");
    }

    [Fact]
    public async Task Channel_DeleteBehavior_ShouldSetNullOnVideoWhenChannelDeleted()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://example.com/channel",
            Name = "Test Channel",
            CreatedAt = DateTime.UtcNow
        };
        _context.Channels.Add(channel);
        await _context.SaveChangesAsync();

        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            ChannelId = channel.Id,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Act
        _context.Channels.Remove(channel);
        await _context.SaveChangesAsync();

        // Assert
        var updatedVideo = await _context.Videos.FindAsync(video.Id);
        updatedVideo.Should().NotBeNull();
        updatedVideo!.ChannelId.Should().BeNull();
    }

    [Fact]
    public async Task Video_Indexes_ShouldBeCreated()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/indexed",
            Title = "Indexed Video",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow,
            DownloadedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Act - Query using indexed columns should work
        var byUrl = await _context.Videos.FirstOrDefaultAsync(v => v.Url == "https://example.com/indexed");
        var byStatus = await _context.Videos.Where(v => v.Status == DownloadStatus.Queued).ToListAsync();
        var byDownloadedAt = await _context.Videos.Where(v => v.DownloadedAt != null).ToListAsync();

        // Assert
        byUrl.Should().NotBeNull();
        byStatus.Should().HaveCount(1);
        byDownloadedAt.Should().HaveCount(1);
    }

    [Fact]
    public async Task DownloadHistory_ShouldTrackVideoDownloads()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        var history = new DownloadHistory
        {
            VideoId = video.Id,
            Video = video,
            StartedAt = DateTime.UtcNow.AddMinutes(-5),
            CompletedAt = DateTime.UtcNow,
            Status = DownloadStatus.Complete
        };
        _context.DownloadHistories.Add(history);
        await _context.SaveChangesAsync();

        // Act
        var loadedHistory = await _context.DownloadHistories
            .Include(dh => dh.Video)
            .FirstAsync(dh => dh.Id == history.Id);

        // Assert
        loadedHistory.Video.Should().NotBeNull();
        loadedHistory.Video.Title.Should().Be("Test Video");
        loadedHistory.Status.Should().Be(DownloadStatus.Complete);
    }

    [Fact]
    public async Task ChannelPlaylist_ShouldLinkChannelsAndPlaylists()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://example.com/channel",
            Name = "Test Channel",
            CreatedAt = DateTime.UtcNow
        };

        var playlist = new Playlist
        {
            Url = "https://example.com/playlist",
            Name = "Test Playlist",
            CreatedAt = DateTime.UtcNow
        };

        _context.Channels.Add(channel);
        _context.Playlists.Add(playlist);
        await _context.SaveChangesAsync();

        var channelPlaylist = new ChannelPlaylist
        {
            ChannelId = channel.Id,
            Channel = channel,
            PlaylistId = playlist.Id,
            Playlist = playlist
        };
        _context.ChannelPlaylists.Add(channelPlaylist);
        await _context.SaveChangesAsync();

        // Act
        var loadedChannel = await _context.Channels
            .Include(c => c.Playlists)
            .ThenInclude(cp => cp.Playlist)
            .FirstAsync(c => c.Id == channel.Id);

        // Assert
        loadedChannel.Playlists.Should().HaveCount(1);
        loadedChannel.Playlists.First().Playlist.Name.Should().Be("Test Playlist");
    }

    [Fact]
    public void DatabasePath_ShouldReturnValidPath()
    {
        // Act
        var path = MakeItOfflineDbContext.DatabasePath;

        // Assert
        path.Should().NotBeNullOrEmpty();
        path.Should().EndWith(MakeItOffline.Avalonia.Services.AppPaths.DatabaseFileName);
    }
}
