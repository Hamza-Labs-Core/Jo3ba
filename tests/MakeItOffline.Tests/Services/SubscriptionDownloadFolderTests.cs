using System;
using System.IO;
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
using Xunit;

namespace MakeItOffline.Tests.Services;

public sealed class SubscriptionDownloadFolderTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly ChannelRepository _channelRepo;
    private readonly PlaylistRepository _playlistRepo;
    private readonly VideoRepository _videoRepo;
    private readonly SubscriptionService _service;

    public SubscriptionDownloadFolderTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString)
            .Options;
        using (var init = new MakeItOfflineDbContext(options))
            init.Database.EnsureCreated();

        _factory = new TestDbContextFactory(options);
        _channelRepo = new ChannelRepository(_factory);
        _playlistRepo = new PlaylistRepository(_factory);
        _videoRepo = new VideoRepository(_factory);
        _service = new SubscriptionService(
            _channelRepo,
            _playlistRepo,
            _videoRepo,
            new AppSettings());
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task SetChannelDownloadFolderAsync_SavesSharedFolderAndClearsToDefault_WithoutTouchingOtherFields()
    {
        var ch1 = await _channelRepo.AddAsync(new Channel
        {
            Name = "Channel One",
            Url = "https://www.youtube.com/@one",
            ExtraUrls = "https://www.youtube.com/@one/streams",
            VpnRoute = "direct",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });
        var ch2 = await _channelRepo.AddAsync(new Channel
        {
            Name = "Channel Two",
            Url = "https://www.youtube.com/@two",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        var sharedFolder = Path.Combine(Path.GetTempPath(), "SharedArchive");

        await _service.SetChannelDownloadFolderAsync(ch1.Id, $"  {sharedFolder}  ");
        await _service.SetChannelDownloadFolderAsync(ch2.Id, sharedFolder);

        var reloaded1 = await _channelRepo.GetByIdAsync(ch1.Id);
        var reloaded2 = await _channelRepo.GetByIdAsync(ch2.Id);

        reloaded1!.DownloadFolder.Should().Be(sharedFolder);
        reloaded1.ExtraUrls.Should().Be("https://www.youtube.com/@one/streams");
        reloaded1.VpnRoute.Should().Be("direct");
        reloaded2!.DownloadFolder.Should().Be(sharedFolder);

        // Clearing resets to null (follows Settings default library folder)
        await _service.SetChannelDownloadFolderAsync(ch1.Id, "   ");
        (await _channelRepo.GetByIdAsync(ch1.Id))!.DownloadFolder.Should().BeNull();
    }

    [Fact]
    public async Task SetPlaylistDownloadFolderAsync_SavesAndClearsAndRejectsInvalidPath()
    {
        var playlist = await _playlistRepo.AddAsync(new Playlist
        {
            Name = "Course",
            Url = "https://www.youtube.com/playlist?list=course1",
            IsSubscribed = true,
            CreatedAt = DateTime.UtcNow
        });

        var custom = Path.Combine(Path.GetTempPath(), "Courses", "Math");
        await _service.SetPlaylistDownloadFolderAsync(playlist.Id, custom);
        (await _playlistRepo.GetByIdAsync(playlist.Id))!.DownloadFolder.Should().Be(custom);

        await _service.SetPlaylistDownloadFolderAsync(playlist.Id, null);
        (await _playlistRepo.GetByIdAsync(playlist.Id))!.DownloadFolder.Should().BeNull();

        var act = () => _service.SetPlaylistDownloadFolderAsync(playlist.Id, "bad\0path");
        await act.Should().ThrowAsync<ArgumentException>();
    }

    private sealed class TestDbContextFactory(DbContextOptions<MakeItOfflineDbContext> options) : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext() => new(options);
    }
}
