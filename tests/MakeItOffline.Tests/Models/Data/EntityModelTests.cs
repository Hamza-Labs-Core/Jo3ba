using System;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Models.Data;

public class VideoEntityTests
{
    [Theory]
    [InlineData(DownloadStatus.Queued, null, true)]
    [InlineData(DownloadStatus.Failed, "", true)]
    [InlineData(DownloadStatus.Downloading, null, false)]
    [InlineData(DownloadStatus.Complete, null, false)]
    [InlineData(DownloadStatus.Complete, "file.mp4", false)]
    [InlineData(DownloadStatus.Queued, "imported.mp4", false)]
    public void DownloadAction_OnlyAppearsForVideosNeedingADownload(DownloadStatus status, string? path, bool visible)
    {
        var video = new Video { Url = "video", Title = "Test", Status = status, FilePath = path };
        video.ShowDownloadAction.Should().Be(visible);
        video.Url = "";
        video.ShowDownloadAction.Should().BeFalse();
    }

    [Fact]
    public void Video_ShouldHaveRequiredProperties()
    {
        // Arrange & Act
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        // Assert
        video.Url.Should().Be("https://example.com/video");
        video.Title.Should().Be("Test Video");
        video.Status.Should().Be(DownloadStatus.Queued);
        video.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Video_ShouldInitializeCollections()
    {
        // Arrange & Act
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        // Assert
        video.PlaylistVideos.Should().NotBeNull();
        video.PlaylistVideos.Should().BeEmpty();
        video.Tags.Should().NotBeNull();
        video.Tags.Should().BeEmpty();
    }

    [Fact]
    public void Video_ShouldAllowNullableProperties()
    {
        // Arrange & Act
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Description = null,
            ThumbnailUrl = null,
            FilePath = null,
            FileSizeBytes = null,
            Duration = null,
            Format = null,
            Quality = null,
            Uploader = null,
            UploadDate = null,
            ViewCount = null,
            LikeCount = null,
            DownloadedAt = null,
            ErrorMessage = null,
            ChannelId = null,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        // Assert
        video.Description.Should().BeNull();
        video.ThumbnailUrl.Should().BeNull();
        video.FilePath.Should().BeNull();
        video.ChannelId.Should().BeNull();
    }

    [Fact]
    public void Video_ShouldSupportAllDownloadStatuses()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        // Act & Assert
        video.Status = DownloadStatus.Downloading;
        video.Status.Should().Be(DownloadStatus.Downloading);

        video.Status = DownloadStatus.Complete;
        video.Status.Should().Be(DownloadStatus.Complete);

        video.Status = DownloadStatus.Failed;
        video.Status.Should().Be(DownloadStatus.Failed);

        video.Status = DownloadStatus.Cancelled;
        video.Status.Should().Be(DownloadStatus.Cancelled);

        video.Status = DownloadStatus.Paused;
        video.Status.Should().Be(DownloadStatus.Paused);
    }

    [Fact]
    public void Video_ShouldSupportChannelRelationship()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://example.com/channel",
            Name = "Test Channel",
            CreatedAt = DateTime.UtcNow
        };

        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Channel = channel,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        // Act & Assert
        video.Channel.Should().NotBeNull();
        video.Channel!.Name.Should().Be("Test Channel");
    }

    [Fact]
    public void Video_ShouldSupportTagsCollection()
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

        // Act
        video.Tags.Add(tag1);
        video.Tags.Add(tag2);

        // Assert
        video.Tags.Should().HaveCount(2);
        video.Tags.Should().Contain(tag1);
        video.Tags.Should().Contain(tag2);
    }
}

public class ChannelEntityTests
{
    [Fact]
    public void Channel_ShouldHaveRequiredProperties()
    {
        // Arrange & Act
        var channel = new Channel
        {
            Url = "https://example.com/channel",
            Name = "Test Channel",
            CreatedAt = DateTime.UtcNow
        };

        // Assert
        channel.Url.Should().Be("https://example.com/channel");
        channel.Name.Should().Be("Test Channel");
        channel.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Channel_ShouldInitializeCollections()
    {
        // Arrange & Act
        var channel = new Channel
        {
            Url = "https://example.com/channel",
            Name = "Test Channel",
            CreatedAt = DateTime.UtcNow
        };

        // Assert
        channel.Videos.Should().NotBeNull();
        channel.Videos.Should().BeEmpty();
        channel.Playlists.Should().NotBeNull();
        channel.Playlists.Should().BeEmpty();
    }

    [Fact]
    public void Channel_ShouldSupportSubscriptionSettings()
    {
        // Arrange & Act
        var channel = new Channel
        {
            Url = "https://example.com/channel",
            Name = "Test Channel",
            IsSubscribed = true,
            AutoDownload = true,
            CreatedAt = DateTime.UtcNow
        };

        // Assert
        channel.IsSubscribed.Should().BeTrue();
        channel.AutoDownload.Should().BeTrue();
    }

    [Fact]
    public void Channel_ShouldSupportVideosCollection()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://example.com/channel",
            Name = "Test Channel",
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

        // Act
        channel.Videos.Add(video1);
        channel.Videos.Add(video2);

        // Assert
        channel.Videos.Should().HaveCount(2);
        channel.Videos.Should().Contain(video1);
        channel.Videos.Should().Contain(video2);
    }
}

public class TagEntityTests
{
    [Fact]
    public void Tag_ShouldHaveRequiredName()
    {
        // Arrange & Act
        var tag = new Tag
        {
            Name = "Technology"
        };

        // Assert
        tag.Name.Should().Be("Technology");
    }

    [Fact]
    public void Tag_ShouldSupportOptionalColor()
    {
        // Arrange & Act
        var tag = new Tag
        {
            Name = "Technology",
            Color = "#FF5733"
        };

        // Assert
        tag.Color.Should().Be("#FF5733");
    }

    [Fact]
    public void Tag_ShouldInitializeVideosCollection()
    {
        // Arrange & Act
        var tag = new Tag
        {
            Name = "Technology"
        };

        // Assert
        tag.Videos.Should().NotBeNull();
        tag.Videos.Should().BeEmpty();
    }

    [Fact]
    public void Tag_ShouldSupportVideosRelationship()
    {
        // Arrange
        var tag = new Tag { Name = "Technology" };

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

        // Act
        tag.Videos.Add(video1);
        tag.Videos.Add(video2);

        // Assert
        tag.Videos.Should().HaveCount(2);
        tag.Videos.Should().Contain(video1);
        tag.Videos.Should().Contain(video2);
    }
}

public class PlaylistEntityTests
{
    [Fact]
    public void Playlist_ShouldHaveRequiredProperties()
    {
        // Arrange & Act
        var playlist = new Playlist
        {
            Url = "https://example.com/playlist",
            Name = "Test Playlist",
            CreatedAt = DateTime.UtcNow
        };

        // Assert
        playlist.Url.Should().Be("https://example.com/playlist");
        playlist.Name.Should().Be("Test Playlist");
        playlist.CreatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Playlist_ShouldInitializeCollection()
    {
        // Arrange & Act
        var playlist = new Playlist
        {
            Url = "https://example.com/playlist",
            Name = "Test Playlist",
            CreatedAt = DateTime.UtcNow
        };

        // Assert
        playlist.PlaylistVideos.Should().NotBeNull();
        playlist.PlaylistVideos.Should().BeEmpty();
    }

    [Fact]
    public void Playlist_ShouldSupportSubscriptionSettings()
    {
        // Arrange & Act
        var playlist = new Playlist
        {
            Url = "https://example.com/playlist",
            Name = "Test Playlist",
            IsSubscribed = true,
            AutoDownload = true,
            CreatedAt = DateTime.UtcNow
        };

        // Assert
        playlist.IsSubscribed.Should().BeTrue();
        playlist.AutoDownload.Should().BeTrue();
    }
}

public class DownloadHistoryEntityTests
{
    [Fact]
    public void DownloadHistory_ShouldTrackDownloadAttempt()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        };

        // Act
        var history = new DownloadHistory
        {
            VideoId = 1,
            Video = video,
            StartedAt = DateTime.UtcNow.AddMinutes(-5),
            CompletedAt = DateTime.UtcNow,
            Status = DownloadStatus.Complete,
            BytesDownloaded = 1024000,
            ErrorMessage = null
        };

        // Assert
        history.VideoId.Should().Be(1);
        history.Status.Should().Be(DownloadStatus.Complete);
        history.BytesDownloaded.Should().Be(1024000);
        history.ErrorMessage.Should().BeNull();
    }

    [Fact]
    public void DownloadHistory_ShouldSupportFailedDownload()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Failed,
            CreatedAt = DateTime.UtcNow
        };

        // Act
        var history = new DownloadHistory
        {
            VideoId = 1,
            Video = video,
            StartedAt = DateTime.UtcNow.AddMinutes(-5),
            CompletedAt = DateTime.UtcNow,
            Status = DownloadStatus.Failed,
            ErrorMessage = "Network error"
        };

        // Assert
        history.Status.Should().Be(DownloadStatus.Failed);
        history.ErrorMessage.Should().Be("Network error");
    }
}

public class PlaylistVideoEntityTests
{
    [Fact]
    public void PlaylistVideo_ShouldLinkPlaylistAndVideo()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://example.com/playlist",
            Name = "Test Playlist",
            CreatedAt = DateTime.UtcNow
        };

        var video = new Video
        {
            Url = "https://example.com/video",
            Title = "Test Video",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        // Act
        var playlistVideo = new PlaylistVideo
        {
            PlaylistId = 1,
            Playlist = playlist,
            VideoId = 1,
            Video = video,
            Position = 5,
            AddedAt = DateTime.UtcNow
        };

        // Assert
        playlistVideo.PlaylistId.Should().Be(1);
        playlistVideo.VideoId.Should().Be(1);
        playlistVideo.Position.Should().Be(5);
        playlistVideo.AddedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(1));
    }
}
