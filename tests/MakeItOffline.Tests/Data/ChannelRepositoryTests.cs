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

public class ChannelRepositoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly ChannelRepository _repository;

    public ChannelRepositoryTests()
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

        _repository = new ChannelRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task AddAsync_ShouldAddChannelToDatabase()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@testchannel",
            Name = "Test Channel",
            ChannelId = "UC123456",
            CreatedAt = DateTime.UtcNow
        };

        // Act
        var result = await _repository.AddAsync(channel);

        // Assert
        result.Id.Should().BeGreaterThan(0);
        result.Url.Should().Be("https://youtube.com/@testchannel");
        result.Name.Should().Be("Test Channel");
        result.ChannelId.Should().Be("UC123456");
    }

    [Fact]
    public async Task GetByIdAsync_WhenChannelExists_ShouldReturnChannel()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@test",
            Name = "Test",
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(channel);

        // Act
        var result = await _repository.GetByIdAsync(channel.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Id.Should().Be(channel.Id);
        result.Name.Should().Be("Test");
    }

    [Fact]
    public async Task GetByIdAsync_WhenChannelDoesNotExist_ShouldReturnNull()
    {
        // Act
        var result = await _repository.GetByIdAsync(999);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task GetByUrlAsync_WhenChannelExists_ShouldReturnChannel()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@uniqueurl",
            Name = "Unique Channel",
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(channel);

        // Act
        var result = await _repository.GetByUrlAsync("https://youtube.com/@uniqueurl");

        // Assert
        result.Should().NotBeNull();
        result!.Url.Should().Be("https://youtube.com/@uniqueurl");
    }

    [Fact]
    public async Task GetByChannelIdAsync_WhenChannelExists_ShouldReturnChannel()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@test",
            Name = "Test",
            ChannelId = "UC_UNIQUE_ID",
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(channel);

        // Act
        var result = await _repository.GetByChannelIdAsync("UC_UNIQUE_ID");

        // Assert
        result.Should().NotBeNull();
        result!.ChannelId.Should().Be("UC_UNIQUE_ID");
    }

    [Fact]
    public async Task GetAllAsync_ShouldReturnAllChannels()
    {
        // Arrange
        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@channel1",
            Name = "Channel 1",
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@channel2",
            Name = "Channel 2",
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _repository.GetAllAsync();

        // Assert
        results.Should().HaveCount(2);
    }

    [Fact]
    public async Task GetSubscribedAsync_ShouldReturnOnlySubscribedChannels()
    {
        // Arrange
        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@subscribed",
            Name = "Subscribed Channel",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@notsubscribed",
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
    public async Task GetDueForCheckAsync_ShouldReturnChannelsDueForCheck()
    {
        // Arrange
        var oldCheck = DateTime.UtcNow.AddHours(-2);
        var recentCheck = DateTime.UtcNow.AddMinutes(-5);

        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@old",
            Name = "Old Check",
            IsSubscribed = true,
            LastChecked = oldCheck,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@recent",
            Name = "Recent Check",
            IsSubscribed = true,
            LastChecked = recentCheck,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@neverChecked",
            Name = "Never Checked",
            IsSubscribed = true,
            LastChecked = null,
            CreatedAt = DateTime.UtcNow
        });

        // Act
        var results = await _repository.GetDueForCheckAsync(60); // 60 minutes

        // Assert
        results.Should().HaveCount(2); // Old check and never checked
        results.Should().Contain(c => c.Name == "Old Check");
        results.Should().Contain(c => c.Name == "Never Checked");
    }

    [Fact]
    public async Task UpdateAsync_ShouldUpdateChannelProperties()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@test",
            Name = "Original Name",
            IsSubscribed = false,
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(channel);

        // Act
        channel.Name = "Updated Name";
        channel.IsSubscribed = true;
        channel.Description = "New Description";
        await _repository.UpdateAsync(channel);

        // Assert
        var updated = await _repository.GetByIdAsync(channel.Id);
        updated!.Name.Should().Be("Updated Name");
        updated.IsSubscribed.Should().BeTrue();
        updated.Description.Should().Be("New Description");
    }

    [Fact]
    public async Task DeleteAsync_ShouldRemoveChannel()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@todelete",
            Name = "To Delete",
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(channel);

        // Act
        await _repository.DeleteAsync(channel.Id);

        // Assert
        var result = await _repository.GetByIdAsync(channel.Id);
        result.Should().BeNull();
    }

    [Fact]
    public async Task ExistsAsync_WhenChannelExists_ShouldReturnTrue()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@exists",
            Name = "Exists",
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(channel);

        // Act
        var exists = await _repository.ExistsAsync("https://youtube.com/@exists");

        // Assert
        exists.Should().BeTrue();
    }

    [Fact]
    public async Task ExistsAsync_WhenChannelDoesNotExist_ShouldReturnFalse()
    {
        // Act
        var exists = await _repository.ExistsAsync("https://youtube.com/@notexists");

        // Assert
        exists.Should().BeFalse();
    }

    [Fact]
    public async Task GetTotalCountAsync_ShouldReturnCorrectCount()
    {
        // Arrange
        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@c1",
            Name = "C1",
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@c2",
            Name = "C2",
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
        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@s1",
            Name = "S1",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@s2",
            Name = "S2",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        await _repository.AddAsync(new Channel
        {
            Url = "https://youtube.com/@ns",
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
    public async Task GetByIdAsync_ShouldNotLoadTheVideos()
    {
        // Arrange
        var channel = new Channel
        {
            Url = "https://youtube.com/@withvideos",
            Name = "With Videos",
            CreatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(channel);

        var video = new Video
        {
            Url = "https://youtube.com/watch?v=123",
            Title = "Video 1",
            ChannelId = channel.Id,
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow
        };
        _context.Videos.Add(video);
        await _context.SaveChangesAsync();

        // Act
        var result = await _repository.GetByIdAsync(channel.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Videos.Should().BeEmpty("a check reads the channel often, and it can have thousands of videos");
    }

    [Fact]
    public async Task FindExistingAsync_ShouldMatchByChannelIdFirst()
    {
        var byId = await _repository.AddAsync(new Channel { Url = "https://www.youtube.com/@one", Name = "One", ChannelId = "UCaaaaaaaaaaaaaaaaaaaaaa" });
        await _repository.AddAsync(new Channel { Url = "https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa", Name = "Other" });

        var found = await _repository.FindExistingAsync("UCaaaaaaaaaaaaaaaaaaaaaa", "https://www.youtube.com/channel/UCaaaaaaaaaaaaaaaaaaaaaa");

        found!.Id.Should().Be(byId.Id);
    }

    [Theory]
    [InlineData("https://www.youtube.com/@main")]
    [InlineData("http://youtube.com/@MAIN/")]
    [InlineData("https://www.youtube.com/@extra")]
    [InlineData("https://www.youtube.com/@extra/")]
    public async Task FindExistingAsync_ShouldMatchTheMainOrAnyExtraAddress(string url)
    {
        var channel = await _repository.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@main",
            Name = "Main",
            ExtraUrls = "https://www.youtube.com/@shorts\nhttps://www.youtube.com/@extra"
        });

        (await _repository.FindExistingAsync(null, url))!.Id.Should().Be(channel.Id);
    }

    [Fact]
    public async Task FindExistingAsync_WithoutAMatch_ShouldGiveNull()
    {
        await _repository.AddAsync(new Channel { Url = "https://www.youtube.com/@main", Name = "Main", ChannelId = "UCbbbbbbbbbbbbbbbbbbbbbb" });

        (await _repository.FindExistingAsync("UCaaaaaaaaaaaaaaaaaaaaaa", "https://www.youtube.com/@mainly")).Should().BeNull();
    }

    [Fact]
    public async Task GetByUrlAsync_ShouldStillMatchOnlyTheMainAddress()
    {
        await _repository.AddAsync(new Channel { Url = "https://www.youtube.com/@main", Name = "Main", ExtraUrls = "https://www.youtube.com/@extra" });

        (await _repository.GetByUrlAsync("https://www.youtube.com/@extra")).Should().BeNull();
    }

    [Fact]
    public async Task SaveManyAsync_ShouldAddAndChangeInOneSave()
    {
        var existing = await _repository.AddAsync(new Channel { Url = "https://www.youtube.com/@main", Name = "Main" });
        existing.ExtraUrls = "https://www.youtube.com/@extra";
        var added = new Channel { Url = "https://www.youtube.com/@new", Name = "New" };

        await _repository.SaveManyAsync([added], [existing]);

        added.Id.Should().BeGreaterThan(0);
        (await _repository.GetByIdAsync(existing.Id))!.ExtraUrls.Should().Be("https://www.youtube.com/@extra");
        (await _repository.GetTotalCountAsync()).Should().Be(2);
    }
}
