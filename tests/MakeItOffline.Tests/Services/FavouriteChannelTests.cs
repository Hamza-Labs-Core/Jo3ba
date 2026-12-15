using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

public class FavouriteChannelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly VideoRepository _videoRepository;

    public FavouriteChannelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mio_fav_channel_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "test.db");
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        _contextFactory = new SimpleFactory(options);
        using var db = _contextFactory.CreateDbContext();
        db.Database.EnsureCreated();
        _videoRepository = new VideoRepository(_contextFactory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }
        catch
        {
            // Best-effort cleanup of temp SQLite files.
        }
    }

    private sealed class SimpleFactory(DbContextOptions<MakeItOfflineDbContext> options)
        : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext() => new(options);
    }

    [Fact]
    public void ApplyChannelFavoriteDefaults_WhenChannelIsFavorite_MarksVideoAsFavorite()
    {
        var channel = new Channel
        {
            Name = "Top Creator",
            Url = "https://youtube.com/@top",
            IsFavorite = true
        };
        var video = new Video
        {
            Title = "New Upload",
            Url = "https://youtube.com/watch?v=fav1"
        };

        var result = SubscriptionService.ApplyChannelFavoriteDefaults(video, channel);

        result.IsFavorite.Should().BeTrue();
        result.FavoriteChangedAt.Should().NotBeNull();
    }

    [Fact]
    public void ApplyChannelFavoriteDefaults_WhenChannelNotFavorite_LeavesVideoUnfavorited()
    {
        var channel = new Channel
        {
            Name = "Regular Creator",
            Url = "https://youtube.com/@reg",
            IsFavorite = false
        };
        var video = new Video
        {
            Title = "Normal Upload",
            Url = "https://youtube.com/watch?v=reg1"
        };

        var result = SubscriptionService.ApplyChannelFavoriteDefaults(video, channel);

        result.IsFavorite.Should().BeFalse();
        result.FavoriteChangedAt.Should().BeNull();
    }

    [Fact]
    public async Task ToggleChannelFavoriteCommand_PersistsIsFavoriteAndUpdatesMenuHeader()
    {
        var channel = new Channel
        {
            Name = "Favourite Candidate",
            Url = "https://youtube.com/@cand",
            IsFavorite = false
        };
        await using (var db = await _contextFactory.CreateDbContextAsync())
        {
            db.Channels.Add(channel);
            await db.SaveChangesAsync();
        }

        channel.FavoriteMenuHeader.Should().Be("Mark as favourite");

        var vm = new LibraryViewModel(_videoRepository, _contextFactory);
        await vm.RefreshCurrentPageAsync();
        await TestWait.ForIdleAsync(vm);

        await vm.ToggleChannelFavoriteCommand.ExecuteAsync(channel);

        channel.IsFavorite.Should().BeTrue();
        channel.FavoriteMenuHeader.Should().Be("Remove from favourites");

        await using (var verifyDb = await _contextFactory.CreateDbContextAsync())
        {
            var reloaded = await verifyDb.Channels.FindAsync(channel.Id);
            reloaded.Should().NotBeNull();
            reloaded!.IsFavorite.Should().BeTrue();
        }

        await vm.ToggleChannelFavoriteCommand.ExecuteAsync(channel);

        channel.IsFavorite.Should().BeFalse();
        channel.FavoriteMenuHeader.Should().Be("Mark as favourite");

        await using (var verifyDb2 = await _contextFactory.CreateDbContextAsync())
        {
            var reloaded = await verifyDb2.Channels.FindAsync(channel.Id);
            reloaded!.IsFavorite.Should().BeFalse();
        }
    }
}
