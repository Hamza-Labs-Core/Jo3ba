using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Services;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Data;

public class VideoRepositoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly VideoRepository _repository;

    public VideoRepositoryTests()
    {
        // Create in-memory database
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);

        _repository = new VideoRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task LibrarySwitches_EditorKeepsVideoAndFolderSwitchesIndependentForLivestreams()
    {
        var folder = new Folder { Name = "Streams" };
        var video = new Video { Url = "https://example.org/live", Title = "Stream", LiveStatus = VideoLiveStatus.Live };
        _context.AddRange(folder, video);
        await _context.SaveChangesAsync();
        var playlist = new Playlist { Url = "list", Name = "Streams", LibraryFolderId = folder.Id };
        _context.PlaylistVideos.Add(new PlaylistVideo { Video = video, Playlist = playlist });
        await _context.SaveChangesAsync();
        var editor = new LibraryDownloadOptionsViewModel(_contextFactory, new TestLoggerService(), () => null);
        await editor.EditCommand.ExecuteAsync(new FolderViewModel(folder));
        editor.DontDownload = true;
        await editor.SaveCommand.ExecuteAsync(null);

        var watched = (await _repository.GetWatchedLivestreamsAsync(10)).Single();
        watched.SkipAutomaticDownload.Should().BeTrue();
        watched.DontDownload.Should().BeFalse();
        await editor.EditCommand.ExecuteAsync(video);
        editor.DontDownload.Should().BeFalse();
        editor.DontCheck = true;
        await editor.SaveCommand.ExecuteAsync(null);
        (await _repository.GetWatchedLivestreamsAsync(10)).Should().BeEmpty();

        await editor.EditCommand.ExecuteAsync(video);
        editor.DontCheck.Should().BeTrue();
        editor.DontCheck = false;
        editor.CancelCommand.Execute(null);
        (await _repository.GetByIdAsync(video.Id))!.DontCheck.Should().BeTrue();
    }

    [Fact]
    public async Task LibraryDownloadOptions_ShouldInheritEachChoiceAndAllowClearingAVideoOverride()
    {
        var parent = new Folder { Name = "Parent" };
        var child = new Folder { Name = "Child", ParentFolder = parent, VpnRoute = "Direct" };
        var video = new Video { Url = "https://example.org/item", Title = "Item", Folder = child };
        _context.AddRange(video, new DownloadProfile { Name = "Audio" }, new DownloadProfile { Name = "HD" });
        await _context.SaveChangesAsync();
        var editor = new LibraryDownloadOptionsViewModel(_contextFactory, new TestLoggerService(), () => null);

        await editor.EditCommand.ExecuteAsync(new FolderViewModel(parent));
        editor.Profile = editor.Profiles.Single(p => p.Name == "Audio");
        await editor.SaveCommand.ExecuteAsync(null);
        editor.IsOpen.Should().BeFalse();
        var inherited = await _repository.GetDownloadDefaultsAsync(video.Url);
        inherited!.FolderProfile!.Name.Should().Be("Audio");
        inherited.Route.Should().Be("Direct");

        await editor.EditCommand.ExecuteAsync(video);
        editor.Profile = editor.Profiles.Single(p => p.Name == "HD");
        await editor.SaveCommand.ExecuteAsync(null);
        var own = await _repository.GetDownloadDefaultsAsync(video.Url);
        own!.ProfileName.Should().Be("HD");
        own.FolderProfile.Should().BeNull();
        own.Route.Should().Be("Direct");

        await editor.EditCommand.ExecuteAsync(video);
        editor.Profile!.Name.Should().Be("HD");
        editor.Profile = editor.Profiles[0];
        await editor.SaveCommand.ExecuteAsync(null);
        (await _repository.GetDownloadDefaultsAsync(video.Url))!.ProfileName.Should().Be("Audio");
        (await _repository.GetByIdAsync(video.Id))!.FolderId.Should().Be(child.Id);
    }

    [Fact]
    public async Task SourceDefaults_ShouldComeFromTheChannelOrPlaylist_ElseItsLibraryFolder()
    {
        var folder = new Folder { Name = "Root", VpnRoute = "North", DownloadProfile = new DownloadProfile { Name = "HD" } };
        _context.Add(folder);
        await _context.SaveChangesAsync();
        var channel = new Channel { Url = "https://example.org/c", Name = "Channel", LibraryFolderId = folder.Id, VpnRoute = "Direct", DownloadFolder = "C:/talks" };
        var playlist = new Playlist { Url = "https://example.org/list", Name = "List", LibraryFolderId = folder.Id, DownloadProfile = new DownloadProfile { Name = "Music" } };
        _context.AddRange(channel, playlist);
        await _context.SaveChangesAsync();

        var ofChannel = await _repository.GetSourceDefaultsAsync(isChannel: true, channel.Id);
        ofChannel!.Url.Should().Be(channel.Url);
        ofChannel.Profile!.Name.Should().Be("HD");
        ofChannel.Route.Should().Be("Direct");
        ofChannel.DownloadFolder.Should().Be("C:/talks");
        var ofPlaylist = await _repository.GetSourceDefaultsAsync(isChannel: false, playlist.Id);
        ofPlaylist!.Profile!.Name.Should().Be("Music");
        ofPlaylist.Route.Should().Be("North");
        (await _repository.GetSourceDefaultsAsync(isChannel: true, 999)).Should().BeNull();
    }

    [Fact]
    public async Task LibraryDownloadOptions_ShouldFollowTheFoldersOfSubscriptionsAndPreferMoreSpecificChoices()
    {
        var root = new Folder { Name = "Root", VpnRoute = "North", DownloadProfile = new DownloadProfile { Name = "HD" } };
        _context.Add(root);
        await _context.SaveChangesAsync();
        var channel = new Channel { Url = "https://example.org/c", Name = "Channel", LibraryFolderId = root.Id };
        var video = new Video { Url = "https://example.org/v", Title = "Talk", Channel = channel };
        var playlist = new Playlist { Url = "https://example.org/list", Name = "List", LibraryFolderId = root.Id };
        var other = new Video { Url = "https://example.org/p", Title = "In playlist" };
        _context.Add(video);
        _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = other });
        await _context.SaveChangesAsync();

        (await _repository.GetDownloadDefaultsAsync(video.Url))!.Route.Should().Be("North");
        (await _repository.GetDownloadDefaultsAsync(other.Url))!.FolderProfile!.Name.Should().Be("HD");
        channel.VpnRoute = "Direct";
        playlist.DownloadProfile = new DownloadProfile { Name = "Music" };
        await _context.SaveChangesAsync();
        (await _repository.GetDownloadDefaultsAsync(video.Url))!.Route.Should().Be("Direct");
        (await _repository.GetDownloadDefaultsAsync(other.Url))!.ProfileName.Should().Be("Music");
        video.VpnRoute = "South";
        await _context.SaveChangesAsync();
        (await _repository.GetDownloadDefaultsAsync(video.Url))!.Route.Should().Be("South");
    }

    [Fact]
    public async Task GetDownloadDefaults_ShouldNameTheChannelOrPlaylistADownloadBelongsTo()
    {
        var channel = new Channel { Url = "https://example.org/c", Name = "Channel" };
        var plain = new Playlist { Url = "https://example.org/a", Name = "A plain" };
        var profiled = new Playlist { Url = "https://example.org/b", Name = "B with a profile" };
        var video = new Video { Url = "https://example.org/v", Title = "Talk", Channel = channel };
        var listed = new Video { Url = "https://example.org/l", Title = "Only listed" };
        var alone = new Video { Url = "https://example.org/alone", Title = "Alone" };
        _context.AddRange(alone,
            new PlaylistVideo { Playlist = plain, Video = video }, new PlaylistVideo { Playlist = profiled, Video = video },
            new PlaylistVideo { Playlist = plain, Video = listed });
        await _context.SaveChangesAsync();
        async Task<string?> KeyAsync(Video of) => (await _repository.GetDownloadDefaultsAsync(of.Url))!.SourceKey;

        (await KeyAsync(alone)).Should().BeNull();
        (await KeyAsync(listed)).Should().Be($"playlist:{plain.Id}");
        (await KeyAsync(video)).Should().Be($"channel:{channel.Id}");
        profiled.DownloadProfile = new DownloadProfile { Name = "Music" };
        await _context.SaveChangesAsync();
        (await KeyAsync(video)).Should().Be($"playlist:{profiled.Id}", "its profile is the one that is used");
        channel.DownloadProfile = new DownloadProfile { Name = "HD" };
        await _context.SaveChangesAsync();
        (await KeyAsync(video)).Should().Be($"channel:{channel.Id}");
    }

    [Fact]
    public async Task GetPlaylistProfileAsync_ShouldReturnTheFirstPlaylistWithAProfile()
    {
        var mp3 = new DownloadProfile { Name = "Audio Only (MP3)", AudioOnly = true, AudioFormat = "mp3" };
        var hd = new DownloadProfile { Name = "720p", VideoQuality = "720" };
        var video = new Video { Url = "https://www.youtube.com/watch?v=inplaylists", Title = "In playlists", CreatedAt = DateTime.UtcNow };
        var lonely = new Video { Url = "https://www.youtube.com/watch?v=noplaylist", Title = "No playlist", CreatedAt = DateTime.UtcNow };
        _context.AddRange(mp3, hd, video, lonely);
        foreach (var (name, profile) in new[] { ("A without profile", (DownloadProfile?)null), ("C talks", hd), ("B music", mp3) })
        {
            _context.PlaylistVideos.Add(new PlaylistVideo
            {
                Playlist = new Playlist { Name = name, Url = $"https://www.youtube.com/playlist?list={name.Replace(' ', '_')}", DownloadProfile = profile, CreatedAt = DateTime.UtcNow },
                Video = video,
                AddedAt = DateTime.UtcNow
            });
        }
        await _context.SaveChangesAsync();

        var found = await _repository.GetPlaylistProfileAsync(video.Id);

        found.Should().NotBeNull();
        found!.PlaylistName.Should().Be("B music");
        found.Profile.Name.Should().Be("Audio Only (MP3)");
        (await _repository.GetPlaylistProfileAsync(lonely.Id)).Should().BeNull();
    }

    [Fact]
    public async Task AddAsync_ShouldAddVideoToDatabase()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video1",
            Title = "Test Video",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };

        // Act
        var result = await _repository.AddAsync(video);

        // Assert
        result.Id.Should().BeGreaterThan(0);
        result.Url.Should().Be("https://example.com/video1");
        result.Title.Should().Be("Test Video");
    }

    [Fact]
    public async Task GetByIdAsync_WhenVideoExists_ShouldReturnVideo()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/video2",
            Title = "Test Video 2",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        // Act
        var result = await _repository.GetByIdAsync(video.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Id.Should().Be(video.Id);
        result.Title.Should().Be("Test Video 2");
    }

    [Fact]
    public async Task GetByIdAsync_WhenVideoDoesNotExist_ShouldReturnNull()
    {
        // Act
        var result = await _repository.GetByIdAsync(999);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task GetByUrlAsync_WhenVideoExists_ShouldReturnVideo()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/unique-url",
            Title = "Unique Video",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        // Act
        var result = await _repository.GetByUrlAsync("https://example.com/unique-url");

        // Assert
        result.Should().NotBeNull();
        result!.Url.Should().Be("https://example.com/unique-url");
    }

    [Fact]
    public async Task GetByUrlAsync_WhenVideoDoesNotExist_ShouldReturnNull()
    {
        // Act
        var result = await _repository.GetByUrlAsync("https://example.com/nonexistent");

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task GetAllAsync_ShouldReturnAllVideos()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/v1",
            Title = "Video 1",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/v2",
            Title = "Video 2",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/v3",
            Title = "Video 3",
            Status = DownloadStatus.Failed,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _repository.GetAllAsync();

        // Assert
        results.Should().HaveCount(3);
    }

    [Fact]
    public async Task GetAllAsync_ShouldReturnVideosOrderedByCreatedAtDescending()
    {
        // Arrange
        var now = DateTime.UtcNow;
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/oldest",
            Title = "Oldest",
            Status = DownloadStatus.Queued,
            CreatedAt = now.AddHours(-2)
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/newest",
            Title = "Newest",
            Status = DownloadStatus.Queued,
            CreatedAt = now
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/middle",
            Title = "Middle",
            Status = DownloadStatus.Queued,
            CreatedAt = now.AddHours(-1)
        });

        // Act
        var results = (await _repository.GetAllAsync()).ToList();

        // Assert
        results[0].Title.Should().Be("Newest");
        results[1].Title.Should().Be("Middle");
        results[2].Title.Should().Be("Oldest");
    }

    [Fact]
    public async Task GetByStatusAsync_ShouldReturnOnlyVideosWithMatchingStatus()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/queued1",
            Title = "Queued 1",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/complete1",
            Title = "Complete 1",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/queued2",
            Title = "Queued 2",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _repository.GetByStatusAsync(DownloadStatus.Queued);

        // Assert
        results.Should().HaveCount(2);
        results.Should().OnlyContain(v => v.Status == DownloadStatus.Queued);
    }

    [Fact]
    public async Task GetByChannelIdAsync_ShouldReturnVideosForChannel()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://example.com/channel1",
            Name = "Test Channel",
            CreatedAt = DateTime.UtcNow
        };
        _context.Channels.Add(channel);
        await _context.SaveChangesAsync();

        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/v1",
            Title = "Video 1",
            Status = DownloadStatus.Queued,
            ChannelId = channel.Id,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/v2",
            Title = "Video 2",
            Status = DownloadStatus.Queued,
            ChannelId = channel.Id,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/v3",
            Title = "Video 3",
            Status = DownloadStatus.Queued,
            ChannelId = null,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _repository.GetByChannelIdAsync(channel.Id);

        // Assert
        results.Should().HaveCount(2);
        results.Should().OnlyContain(v => v.ChannelId == channel.Id);
    }

    [Fact]
    public async Task UpdateAsync_ShouldUpdateVideoProperties()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/updatetest",
            Title = "Original Title",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);

        // Act
        video.Title = "Updated Title";
        video.Status = DownloadStatus.Complete;
        video.DownloadedAt = DateTime.UtcNow;
        await _repository.UpdateAsync(video);

        // Assert
        var result = await _repository.GetByIdAsync(video.Id);
        result.Should().NotBeNull();
        result!.Title.Should().Be("Updated Title");
        result.Status.Should().Be(DownloadStatus.Complete);
        result.DownloadedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task DeleteAsync_ShouldRemoveVideo()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/deletetest",
            Title = "To Delete",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(video);
        var videoId = video.Id;

        // Act
        await _repository.DeleteAsync(videoId);

        // Assert
        var result = await _repository.GetByIdAsync(videoId);
        result.Should().BeNull();
    }

    [Fact]
    public async Task DeleteAsync_WhenVideoDoesNotExist_ShouldNotThrow()
    {
        // Act
        Func<Task> act = async () => await _repository.DeleteAsync(999);

        // Assert
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExistsAsync_WhenVideoExists_ShouldReturnTrue()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/exists",
            Title = "Exists",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var exists = await _repository.ExistsAsync("https://example.com/exists");

        // Assert
        exists.Should().BeTrue();
    }

    [Fact]
    public async Task ExistsAsync_WhenVideoDoesNotExist_ShouldReturnFalse()
    {
        // Act
        var exists = await _repository.ExistsAsync("https://example.com/doesnotexist");

        // Assert
        exists.Should().BeFalse();
    }

    [Fact]
    public async Task GetByIdAsync_ShouldIncludeChannelAndTags()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://example.com/channel",
            Name = "Test Channel",
            CreatedAt = DateTime.UtcNow
        };
        _context.Channels.Add(channel);

        var tag1 = new Tag { Name = "Tag1" };
        var tag2 = new Tag { Name = "Tag2" };
        _context.Tags.AddRange(tag1, tag2);
        await _context.SaveChangesAsync();

        var video = new Video
        {
            Url = "https://example.com/withrelations",
            Title = "Video with Relations",
            Status = DownloadStatus.Queued,
            ChannelId = channel.Id,
            CreatedAt = DateTime.UtcNow
        };
        video.Tags.Add(tag1);
        video.Tags.Add(tag2);
        await _repository.AddAsync(video);

        // Act
        var result = await _repository.GetByIdAsync(video.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Channel.Should().NotBeNull();
        result.Channel!.Name.Should().Be("Test Channel");
        result.Tags.Should().HaveCount(2);
        result.Tags.Should().Contain(t => t.Name == "Tag1");
        result.Tags.Should().Contain(t => t.Name == "Tag2");
    }

    [Fact]
    public async Task AddAsync_WithNullChannel_ShouldSucceed()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/nochannel",
            Title = "No Channel",
            Status = DownloadStatus.Queued,
            ChannelId = null,
            CreatedAt = DateTime.UtcNow
        };

        // Act
        var result = await _repository.AddAsync(video);

        // Assert
        result.Id.Should().BeGreaterThan(0);
        result.ChannelId.Should().BeNull();
        result.Channel.Should().BeNull();
    }

    [Fact]
    public async Task GetAllAsync_WhenNoVideos_ShouldReturnEmptyList()
    {
        // Act
        var results = await _repository.GetAllAsync();

        // Assert
        results.Should().BeEmpty();
    }

    [Fact]
    public async Task GetByStatusAsync_WhenNoMatchingVideos_ShouldReturnEmptyList()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/queued",
            Title = "Queued",
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _repository.GetByStatusAsync(DownloadStatus.Complete);

        // Assert
        results.Should().BeEmpty();
    }

    #region Favorites Tests

    [Fact]
    public async Task ToggleFavoriteAsync_WhenNotFavorite_ShouldSetToFavorite()
    {
        // Arrange
        var video = new Video
        {
            Url = "https://example.com/favorite",
            Title = "Video to Favorite",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = false,
            FavoriteChangedAt = null
        };
        await _repository.AddAsync(video);

        // Act
        await _repository.ToggleFavoriteAsync(video.Id);

        // Assert
        var result = await _repository.GetByIdAsync(video.Id);
        result.Should().NotBeNull();
        result!.IsFavorite.Should().BeTrue();
        result.FavoriteChangedAt.Should().NotBeNull();
        result.FavoriteChangedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task ToggleFavoriteAsync_WhenFavorite_ShouldUnsetFavorite()
    {
        // Arrange
        var now = DateTime.UtcNow;
        var video = new Video
        {
            Url = "https://example.com/unfavorite",
            Title = "Video to Unfavorite",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = true,
            FavoriteChangedAt = now.AddHours(-1)
        };
        await _repository.AddAsync(video);

        // Act
        await _repository.ToggleFavoriteAsync(video.Id);

        // Assert
        var result = await _repository.GetByIdAsync(video.Id);
        result.Should().NotBeNull();
        result!.IsFavorite.Should().BeFalse();
        result.FavoriteChangedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task GetFavoritesAsync_ShouldReturnOnlyFavoriteVideos()
    {
        // Arrange
        var now = DateTime.UtcNow;
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/fav1",
            Title = "Favorite 1",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = true,
            FavoriteChangedAt = now.AddHours(-3)
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/notfav",
            Title = "Not Favorite",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = false,
            FavoriteChangedAt = null
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/fav2",
            Title = "Favorite 2",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = true,
            FavoriteChangedAt = now.AddHours(-1)
        });

        // Act
        var results = (await _repository.GetFavoritesAsync(skip: 0, take: 10)).ToList();

        // Assert
        results.Should().HaveCount(2);
        results.Should().OnlyContain(v => v.IsFavorite);
    }

    [Fact]
    public async Task GetFavoritesAsync_ShouldOrderByFavoriteChangedAtDescending()
    {
        // Arrange
        var now = DateTime.UtcNow;
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/oldest",
            Title = "Oldest Favorite",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = true,
            FavoriteChangedAt = now.AddHours(-5)
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/newest",
            Title = "Newest Favorite",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = true,
            FavoriteChangedAt = now
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/middle",
            Title = "Middle Favorite",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = true,
            FavoriteChangedAt = now.AddHours(-2)
        });

        // Act
        var results = (await _repository.GetFavoritesAsync(skip: 0, take: 10)).ToList();

        // Assert
        results[0].Title.Should().Be("Newest Favorite");
        results[1].Title.Should().Be("Middle Favorite");
        results[2].Title.Should().Be("Oldest Favorite");
    }

    [Fact]
    public async Task GetFavoritesAsync_ShouldSupportPagination()
    {
        // Arrange
        var now = DateTime.UtcNow;
        for (int i = 0; i < 10; i++)
        {
            await _repository.AddAsync(new Video
            {
                Url = $"https://example.com/fav{i}",
                Title = $"Favorite {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow,
                IsFavorite = true,
                FavoriteChangedAt = now.AddHours(-i)
            });
        }

        // Act
        var firstPage = (await _repository.GetFavoritesAsync(skip: 0, take: 5)).ToList();
        var secondPage = (await _repository.GetFavoritesAsync(skip: 5, take: 5)).ToList();

        // Assert
        firstPage.Should().HaveCount(5);
        secondPage.Should().HaveCount(5);
        firstPage.Should().NotIntersectWith(secondPage);
    }

    [Fact]
    public async Task GetFavoritesCountAsync_ShouldReturnCorrectCount()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/fav1",
            Title = "Favorite 1",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = true,
            FavoriteChangedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/notfav",
            Title = "Not Favorite",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = false,
            FavoriteChangedAt = null
        });
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/fav2",
            Title = "Favorite 2",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = true,
            FavoriteChangedAt = DateTime.UtcNow
        });

        // Act
        var count = await _repository.GetFavoritesCountAsync();

        // Assert
        count.Should().Be(2);
    }

    [Fact]
    public async Task GetFavoritesCountAsync_WhenNoFavorites_ShouldReturnZero()
    {
        // Arrange
        await _repository.AddAsync(new Video
        {
            Url = "https://example.com/notfav",
            Title = "Not Favorite",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow,
            IsFavorite = false,
            FavoriteChangedAt = null
        });

        // Act
        var count = await _repository.GetFavoritesCountAsync();

        // Assert
        count.Should().Be(0);
    }

    [Fact]
    public async Task ToggleFavoriteAsync_WithInvalidId_ShouldThrowException()
    {
        // Act
        Func<Task> act = async () => await _repository.ToggleFavoriteAsync(999);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    #endregion

    [Theory]
    [InlineData(VideoSortBy.DateDownloaded)]
    [InlineData(VideoSortBy.DateCreated)]
    [InlineData(VideoSortBy.Title)]
    [InlineData(VideoSortBy.FileSize)]
    [InlineData(VideoSortBy.Duration)]
    [InlineData(VideoSortBy.Uploader)]
    [InlineData(VideoSortBy.HasThumbnail)]
    public async Task GetPagedAsync_ShouldSupportEverySortOrder(VideoSortBy sortBy)
    {
        foreach (var minutes in new[] { 90, 5, 600 })
        {
            await _repository.AddAsync(new Video
            {
                Url = $"https://example.com/{minutes}",
                Title = $"Video {minutes}",
                Duration = TimeSpan.FromMinutes(minutes),
                Status = DownloadStatus.Queued,
                CreatedAt = DateTime.UtcNow
            });
        }

        var ascending = (await _repository.GetPagedAsync(0, 10, sortBy, descending: false)).ToList();
        var descending = (await _repository.GetPagedAsync(0, 10, sortBy, descending: true)).ToList();

        ascending.Should().HaveCount(3);
        descending.Should().HaveCount(3);
        if (sortBy == VideoSortBy.Duration)
        {
            ascending.Select(v => v.Duration!.Value.TotalMinutes).Should().Equal(5, 90, 600);
            descending.Select(v => v.Duration!.Value.TotalMinutes).Should().Equal(600, 90, 5);
        }
    }
}
