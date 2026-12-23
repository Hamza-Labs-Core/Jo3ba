using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>Settings > Storage: the drives of the library's folders and the totals of Analyze (issue plan 02, story 10).</summary>
public sealed class StorageOverviewTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;

    public StorageOverviewTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    public void Dispose() => _connection.Dispose();

    private async Task SeedAsync()
    {
        await using var context = _factory.CreateDbContext();
        var channel = new Channel { Name = "Lectures", Url = "https://www.youtube.com/@lectures", DownloadFolder = "E:\\Lectures", CreatedAt = DateTime.UtcNow };
        context.Channels.Add(channel);
        context.Playlists.Add(new Playlist { Name = "Talks", Url = "https://www.youtube.com/playlist?list=PL1", DownloadFolder = "O:\\Talks", CreatedAt = DateTime.UtcNow });
        Video Make(int i, long size, Channel? owner, DateTime? removed = null) => new()
        {
            Url = $"https://www.youtube.com/watch?v=size{i}",
            Title = $"Video {i}",
            FilePath = removed == null ? $"E:\\Lectures\\Video {i}.mp4" : null,
            FileSizeBytes = size,
            Status = DownloadStatus.Complete,
            Channel = owner,
            FileRemovedAt = removed,
            CreatedAt = DateTime.UtcNow
        };
        context.Videos.AddRange(Make(1, 300, channel), Make(2, 500, channel), Make(3, 100, null), Make(4, 9000, channel, DateTime.UtcNow));
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task GetDrives_ShouldListTheAppFolderAndEveryChannelAndPlaylistFolderByDrive()
    {
        await SeedAsync();
        var overview = new StorageOverview(_factory, new DriveSpaceTests.FakeDrives(("C:\\", 1L << 34), ("E:\\", 1L << 30), ("O:\\", null)));

        var drives = await overview.GetDrivesAsync("C:\\Videos\\Make-It-Offline");

        drives.Select(d => d.Root).Should().Equal("C:\\", "E:\\", "O:\\");
        drives.Single(d => d.Root == "O:\\").SpaceText.Should().Be("Not available");
        drives.Single(d => d.Root == "E:\\").Folders.Should().Equal("E:\\Lectures");
    }

    [Fact]
    public async Task Analyze_ShouldCountDownloadedVideos_TheLargest_AndTheSizePerChannel()
    {
        await SeedAsync();

        var totals = await new StorageOverview(_factory).AnalyzeAsync(largest: 2);

        totals.VideoCount.Should().Be(3, "a video auto-delete removed has no file");
        totals.TotalBytes.Should().Be(900);
        totals.Largest.Select(v => v.Title).Should().Equal("Video 2", "Video 1");
        totals.ByChannel.Select(c => (c.Name, c.Count, c.Bytes)).Should().Equal(("Lectures", 2, 800L), ("No channel", 1, 100L));
        totals.Summary.Should().Be("3 downloaded videos, 900 B");
        totals.Counts.Should().Be(new LibraryCounts(Videos: 4, Downloaded: 4, Channels: 1, Playlists: 1, Folders: 0));
        totals.Contents.Should().Contain("4 videos").And.Contain("1 channel").And.Contain("1 playlist");
    }
}
