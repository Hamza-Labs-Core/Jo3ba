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
using Xunit;

namespace MakeItOffline.Tests.Data;

public class PlaylistRepositoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly PlaylistRepository _repository;

    public PlaylistRepositoryTests()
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

        _repository = new PlaylistRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task AddAsync_ShouldAddPlaylistToDatabase()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLtest",
            Name = "Test Playlist",
            PlaylistId = "PLtest",
            CreatedAt = DateTime.UtcNow
        };

        // Act
        var result = await _repository.AddAsync(playlist);

        // Assert
        result.Id.Should().BeGreaterThan(0);
        result.Url.Should().Be("https://youtube.com/playlist?list=PLtest");
        result.Name.Should().Be("Test Playlist");
        result.PlaylistId.Should().Be("PLtest");
    }

    [Fact]
    public async Task GetByIdAsync_WhenPlaylistExists_ShouldReturnPlaylist()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL123",
            Name = "Test",
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(playlist);

        // Act
        var result = await _repository.GetByIdAsync(playlist.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Id.Should().Be(playlist.Id);
        result.Name.Should().Be("Test");
    }

    [Fact]
    public async Task GetByIdAsync_WhenPlaylistDoesNotExist_ShouldReturnNull()
    {
        // Act
        var result = await _repository.GetByIdAsync(999);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task GetByUrlAsync_WhenPlaylistExists_ShouldReturnPlaylist()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLunique",
            Name = "Unique Playlist",
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(playlist);

        // Act
        var result = await _repository.GetByUrlAsync("https://youtube.com/playlist?list=PLunique");

        // Assert
        result.Should().NotBeNull();
        result!.Url.Should().Be("https://youtube.com/playlist?list=PLunique");
    }

    [Fact]
    public async Task GetByPlaylistIdAsync_WhenPlaylistExists_ShouldReturnPlaylist()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLtest",
            Name = "Test",
            PlaylistId = "PL_UNIQUE_ID",
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(playlist);

        // Act
        var result = await _repository.GetByPlaylistIdAsync("PL_UNIQUE_ID");

        // Assert
        result.Should().NotBeNull();
        result!.PlaylistId.Should().Be("PL_UNIQUE_ID");
    }

    [Fact]
    public async Task GetAllAsync_ShouldReturnAllPlaylists()
    {
        // Arrange
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL1",
            Name = "Playlist 1",
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL2",
            Name = "Playlist 2",
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _repository.GetAllAsync();

        // Assert
        results.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetSubscribedAsync_ShouldReturnOnlySubscribedPlaylists()
    {
        // Arrange
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLsub",
            Name = "Subscribed Playlist",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLnot",
            Name = "Not Subscribed",
            IsSubscribed = false,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _repository.GetSubscribedAsync();

        // Assert
        results.Should().HaveCount(1);
        results.First().IsSubscribed.Should().BeTrue();
    }

    [Fact]
    public async Task GetDueForCheckAsync_ShouldReturnPlaylistsDueForCheck()
    {
        // Arrange
        var oldCheck = DateTime.UtcNow.AddHours(-2);
        var recentCheck = DateTime.UtcNow.AddMinutes(-5);

        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLold",
            Name = "Old Check",
            IsSubscribed = true,
            LastChecked = oldCheck,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLrecent",
            Name = "Recent Check",
            IsSubscribed = true,
            LastChecked = recentCheck,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLnever",
            Name = "Never Checked",
            IsSubscribed = true,
            LastChecked = null,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _repository.GetDueForCheckAsync(60); // 60 minutes

        // Assert
        results.Should().HaveCount(2); // Old check and never checked
        results.Should().Contain(p => p.Name == "Old Check");
        results.Should().Contain(p => p.Name == "Never Checked");
    }

    [Fact]
    public async Task GetByChannelIdAsync_ShouldReturnPlaylistsForChannel()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@test",
            Name = "Test Channel",
            CreatedAt = DateTime.UtcNow
        };
        _context.Channels.Add(channel);
        await _context.SaveChangesAsync();

        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL1",
            Name = "Playlist 1",
            ChannelId = channel.Id,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL2",
            Name = "Playlist 2",
            ChannelId = channel.Id,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL3",
            Name = "Playlist 3",
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _repository.GetByChannelIdAsync(channel.Id);

        // Assert
        results.Should().HaveCount(2);
        results.Should().AllSatisfy(p => p.ChannelId.Should().Be(channel.Id));
    }

    [Fact]
    public async Task UpdateAsync_ShouldUpdatePlaylistProperties()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLtest",
            Name = "Original Name",
            IsSubscribed = false,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(playlist);

        // Act
        playlist.Name = "Updated Name";
        playlist.IsSubscribed = true;
        playlist.Description = "New Description";
        await _repository.UpdateAsync(playlist);

        // Assert
        var updated = await _repository.GetByIdAsync(playlist.Id);
        updated!.Name.Should().Be("Updated Name");
        updated.IsSubscribed.Should().BeTrue();
        updated.Description.Should().Be("New Description");
    }

    [Fact]
    public async Task DeleteAsync_ShouldRemovePlaylist()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLdelete",
            Name = "To Delete",
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(playlist);

        // Act
        await _repository.DeleteAsync(playlist.Id);

        // Assert
        var result = await _repository.GetByIdAsync(playlist.Id);
        result.Should().BeNull();
    }

    [Fact]
    public async Task ExistsAsync_WhenPlaylistExists_ShouldReturnTrue()
    {
        // Arrange
        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLexists",
            Name = "Exists",
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(playlist);

        // Act
        var exists = await _repository.ExistsAsync("https://youtube.com/playlist?list=PLexists");

        // Assert
        exists.Should().BeTrue();
    }

    [Fact]
    public async Task ExistsAsync_WhenPlaylistDoesNotExist_ShouldReturnFalse()
    {
        // Act
        var exists = await _repository.ExistsAsync("https://youtube.com/playlist?list=PLnotexists");

        // Assert
        exists.Should().BeFalse();
    }

    [Fact]
    public async Task GetTotalCountAsync_ShouldReturnCorrectCount()
    {
        // Arrange
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL1",
            Name = "P1",
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PL2",
            Name = "P2",
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var count = await _repository.GetTotalCountAsync();

        // Assert
        count.Should().Be(2);
    }

    [Fact]
    public async Task GetSubscribedCountAsync_ShouldReturnCorrectCount()
    {
        // Arrange
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLS1",
            Name = "S1",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLS2",
            Name = "S2",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLNS",
            Name = "NS",
            IsSubscribed = false,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var count = await _repository.GetSubscribedCountAsync();

        // Assert
        count.Should().Be(2);
    }

    [Fact]
    public async Task GetByIdAsync_ShouldIncludeChannel()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@withchannel",
            Name = "With Channel",
            CreatedAt = DateTime.UtcNow
        };
        _context.Channels.Add(channel);
        await _context.SaveChangesAsync();

        var playlist = new Playlist
        {
            Url = "https://youtube.com/playlist?list=PLwithchannel",
            Name = "Playlist with Channel",
            ChannelId = channel.Id,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(playlist);

        // Act
        var result = await _repository.GetByIdAsync(playlist.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Channel.Should().NotBeNull();
        result.Channel!.Name.Should().Be("With Channel");
    }

    [Fact]
    public async Task GetPlaylistIdsOfVideosAsync_ShouldGiveEveryPlaylistOfEachVideo()
    {
        var first = new Playlist { Url = "https://youtube.com/playlist?list=PL1", Name = "One" };
        var second = new Playlist { Url = "https://youtube.com/playlist?list=PL2", Name = "Two" };
        var both = new Video { Url = "https://youtu.be/both", Title = "Both" };
        var none = new Video { Url = "https://youtu.be/none", Title = "None" };
        _context.AddRange(first, second, both, none);
        await _context.SaveChangesAsync();
        _context.AddRange(new PlaylistVideo { Playlist = first, Video = both }, new PlaylistVideo { Playlist = second, Video = both });
        await _context.SaveChangesAsync();

        var playlists = await _repository.GetPlaylistIdsOfVideosAsync([both.Id, none.Id]);

        playlists.Keys.Should().Equal(both.Id);
        playlists[both.Id].Should().BeEquivalentTo([first.Id, second.Id]);
    }
}
