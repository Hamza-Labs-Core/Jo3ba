using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Fixtures;
using Xunit;
using DataDownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Data;

public class ChannelStatisticsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly ChannelRepository _channelRepository;
    private readonly PlaylistRepository _playlistRepository;

    public ChannelStatisticsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);

        _channelRepository = new ChannelRepository(_contextFactory);
        _playlistRepository = new PlaylistRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    [EnglishNumbers]
    public async Task GetChannelStatisticsAsync_WhenChannelHasMixedVideos_ShouldComputeAccurateCountsSizeAndDuration()
    {
        var lastChecked = new DateTime(2026, 12, 10, 15, 30, 0, DateTimeKind.Utc);
        var channel = await _channelRepository.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@statschannel",
            Name = "Stats Channel",
            ChannelId = "UC_STATS_1",
            SubscriberCount = 125_400,
            LastChecked = lastChecked,
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        var otherChannel = await _channelRepository.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@other",
            Name = "Other Channel",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        var downloaded1 = new Video
        {
            Url = "https://www.youtube.com/watch?v=vid1",
            Title = "Downloaded Fav Watched",
            ChannelId = channel.Id,
            Status = DataDownloadStatus.Complete,
            IsFavorite = true,
            FileSizeBytes = 500L * 1024 * 1024, // 500 MB
            Duration = TimeSpan.FromMinutes(30),
            CreatedAt = DateTime.UtcNow
        };
        var downloaded2 = new Video
        {
            Url = "https://www.youtube.com/watch?v=vid2",
            Title = "Downloaded Missing",
            ChannelId = channel.Id,
            Status = DataDownloadStatus.Complete,
            IsMissing = true,
            FileSizeBytes = 1024L * 1024 * 1024, // 1 GB
            Duration = TimeSpan.FromHours(1) + TimeSpan.FromMinutes(15),
            CreatedAt = DateTime.UtcNow
        };
        var pendingQueued = new Video
        {
            Url = "https://www.youtube.com/watch?v=vid3",
            Title = "Pending Queued",
            ChannelId = channel.Id,
            Status = DataDownloadStatus.Queued,
            IsFavorite = true,
            Duration = TimeSpan.FromMinutes(20),
            CreatedAt = DateTime.UtcNow
        };
        var pendingFailed = new Video
        {
            Url = "https://www.youtube.com/watch?v=vid4",
            Title = "Pending Failed",
            ChannelId = channel.Id,
            Status = DataDownloadStatus.Failed,
            Duration = TimeSpan.FromMinutes(10),
            CreatedAt = DateTime.UtcNow
        };
        var otherVideo = new Video
        {
            Url = "https://www.youtube.com/watch?v=other1",
            Title = "Other Channel Video",
            ChannelId = otherChannel.Id,
            Status = DataDownloadStatus.Complete,
            IsFavorite = true,
            IsMissing = true,
            FileSizeBytes = 999_999_999,
            Duration = TimeSpan.FromHours(5),
            CreatedAt = DateTime.UtcNow
        };

        await using (var ctx = _contextFactory.CreateDbContext())
        {
            ctx.Videos.AddRange(downloaded1, downloaded2, pendingQueued, pendingFailed, otherVideo);
            await ctx.SaveChangesAsync();

            ctx.WatchHistories.AddRange(
                new WatchHistory { VideoId = downloaded1.Id, IsWatched = true, PercentComplete = 100, LastWatchedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow },
                new WatchHistory { VideoId = downloaded2.Id, IsWatched = false, PercentComplete = 40, LastWatchedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow },
                new WatchHistory { VideoId = otherVideo.Id, IsWatched = true, PercentComplete = 100, LastWatchedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow }
            );
            await ctx.SaveChangesAsync();
        }

        var stats = await _channelRepository.GetChannelStatisticsAsync(channel.Id);

        stats.Should().NotBeNull();
        stats.ChannelId.Should().Be(channel.Id);
        stats.TotalVideos.Should().Be(4);
        stats.DownloadedCount.Should().Be(2);
        stats.PendingCount.Should().Be(2);
        stats.MissingCount.Should().Be(1);
        stats.FavoritesCount.Should().Be(2);
        stats.WatchedCount.Should().Be(1);
        stats.TotalSizeBytes.Should().Be(500L * 1024 * 1024 + 1024L * 1024 * 1024);
        stats.TotalDurationSeconds.Should().Be((30 + 75 + 20 + 10) * 60);
        stats.SubscriberCount.Should().Be(125_400);
        stats.LastChecked.Should().Be(lastChecked);
        stats.TotalSizeFormatted.Should().Be("1.49 GB");
        stats.TotalDurationFormatted.Should().Be("2h 15m");
        stats.SubscriberCountFormatted.Should().Be("125.4K");
    }

    [Fact]
    public async Task GetChannelStatisticsAsync_WhenChannelHasNoVideos_ShouldReturnZerosAndDefaultLabels()
    {
        var channel = await _channelRepository.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@empty",
            Name = "Empty Channel",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        var stats = await _channelRepository.GetChannelStatisticsAsync(channel.Id);

        stats.TotalVideos.Should().Be(0);
        stats.DownloadedCount.Should().Be(0);
        stats.PendingCount.Should().Be(0);
        stats.MissingCount.Should().Be(0);
        stats.FavoritesCount.Should().Be(0);
        stats.WatchedCount.Should().Be(0);
        stats.TotalSizeBytes.Should().Be(0);
        stats.TotalDurationSeconds.Should().Be(0);
        stats.TotalSizeFormatted.Should().Be("0 B");
        stats.TotalDurationFormatted.Should().Be("0m");
        stats.SubscriberCountFormatted.Should().Be("—");
        stats.LastCheckedFormatted.Should().Be("Never");
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(512, "512 B")]
    [InlineData(2048, "2 KB")]
    [InlineData(10 * 1024 * 1024, "10 MB")]
    [InlineData(2_684_354_560, "2.5 GB")]
    [EnglishNumbers]
    public void ChannelStatistics_FormatSize_ShouldFormatHumanReadable(long bytes, string expected)
    {
        var stats = new ChannelStatistics { TotalSizeBytes = bytes };
        stats.TotalSizeFormatted.Should().Be(expected);
    }

    [Theory]
    [InlineData(0, "0m")]
    [InlineData(45, "45s")]
    [InlineData(300, "5m")]
    [InlineData(3720, "1h 2m")]
    [InlineData(93600, "1d 2h")]
    public void ChannelStatistics_FormatDuration_ShouldFormatHumanReadable(long seconds, string expected)
    {
        var stats = new ChannelStatistics { TotalDurationSeconds = seconds };
        stats.TotalDurationFormatted.Should().Be(expected);
    }

    [Theory]
    [InlineData(null, "—")]
    [InlineData(850L, "850")]
    [InlineData(12_500L, "12.5K")]
    [InlineData(2_340_000L, "2.34M")]
    [EnglishNumbers]
    public void ChannelStatistics_FormatSubscribers_ShouldFormatHumanReadable(long? count, string expected)
    {
        var stats = new ChannelStatistics { SubscriberCount = count };
        stats.SubscriberCountFormatted.Should().Be(expected);
    }

    [Fact]
    public async Task SetVpnRouteAsync_OnChannelAndPlaylist_ShouldPersistAndClear()
    {
        var channel = await _channelRepository.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@vpnchan",
            Name = "VPN Channel",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        var playlist = await _playlistRepository.AddAsync(new Playlist
        {
            Url = "https://www.youtube.com/playlist?list=PL_VPN",
            Name = "VPN Playlist",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        await _channelRepository.SetVpnRouteAsync(channel.Id, "Proton 1");
        await _playlistRepository.SetVpnRouteAsync(playlist.Id, "Direct");

        (await _channelRepository.GetByIdAsync(channel.Id))!.VpnRoute.Should().Be("Proton 1");
        (await _playlistRepository.GetByIdAsync(playlist.Id))!.VpnRoute.Should().Be("Direct");

        await _channelRepository.SetVpnRouteAsync(channel.Id, null);
        await _playlistRepository.SetVpnRouteAsync(playlist.Id, null);

        (await _channelRepository.GetByIdAsync(channel.Id))!.VpnRoute.Should().BeNull();
        (await _playlistRepository.GetByIdAsync(playlist.Id))!.VpnRoute.Should().BeNull();
    }

    [Fact]
    public async Task Channel_BannerColumns_ShouldPersistInSqlite()
    {
        var channel = await _channelRepository.AddAsync(new Channel
        {
            Url = "https://www.youtube.com/@banner",
            Name = "Banner Channel",
            BannerUrl = "https://example.com/banner.jpg",
            BannerFilePath = "/tmp/banner.jpg",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        var loaded = await _channelRepository.GetByIdAsync(channel.Id);
        loaded.Should().NotBeNull();
        loaded!.BannerUrl.Should().Be("https://example.com/banner.jpg");
        loaded.BannerFilePath.Should().Be("/tmp/banner.jpg");
    }
}
