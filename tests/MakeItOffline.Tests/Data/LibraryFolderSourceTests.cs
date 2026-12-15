using System;
using System.IO;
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
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Channels and playlists in library folders: the folder shows all their videos, and nothing on disk changes.
/// </summary>
public sealed class LibraryFolderSourceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoRepository _videos;
    private readonly FolderRepository _folders;

    public LibraryFolderSourceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _factory = new TestDbContextFactory(options);
        _videos = new VideoRepository(_factory);
        _folders = new FolderRepository(_factory);
    }

    public void Dispose() => _connection.Dispose();

    private async Task<(int Music, int Rock, int Channel, int Playlist)> SeedAsync()
    {
        await using var context = _factory.CreateDbContext();
        var music = new Folder { Name = "Music" };
        context.Folders.Add(music);
        await context.SaveChangesAsync();
        var rock = new Folder { Name = "Rock", ParentFolderId = music.Id };
        context.Folders.Add(rock);
        var channel = new Channel { Url = "https://example.com/c", Name = "Band", CreatedAt = DateTime.UtcNow, DownloadFolder = "D:\\Band" };
        var other = new Channel { Url = "https://example.com/o", Name = "Other", CreatedAt = DateTime.UtcNow };
        var playlist = new Playlist { Url = "https://example.com/p", Name = "Live sets", CreatedAt = DateTime.UtcNow };
        context.AddRange(channel, other, playlist);
        await context.SaveChangesAsync();

        Video Add(string title, Channel? of, int? folderId = null)
        {
            var video = new Video
            {
                Url = $"https://example.com/{title}",
                Title = title,
                ChannelId = of?.Id,
                FolderId = folderId,
                CreatedAt = DateTime.UtcNow,
                FilePath = $"D:\\Band\\{title}.mp4"
            };
            context.Videos.Add(video);
            return video;
        }

        Add("band-1", channel);
        Add("band-2", channel);
        Add("other-1", other);
        var inSet = Add("other-live", other);
        Add("filed", null, rock.Id);
        context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = inSet, Position = 1 });
        await context.SaveChangesAsync();
        return (music.Id, rock.Id, channel.Id, playlist.Id);
    }

    private async Task<string[]> TitlesAsync(LibraryFilter filter) =>
        (await _videos.GetPageAsync(filter, VideoSortBy.Title, false, 0, 100)).Select(v => v.Title).ToArray();

    [Fact]
    public async Task FolderWithAChannel_ShouldShowAllItsVideos_IncludingOnesAddedLater()
    {
        var (music, _, channel, _) = await SeedAsync();
        await _folders.SetChannelLibraryFolderAsync(channel, music);

        (await TitlesAsync(new LibraryFilter { LibraryFolderId = music, IncludeSubfolders = false }))
            .Should().Equal("band-1", "band-2");

        await using (var context = _factory.CreateDbContext())
        {
            context.Videos.Add(new Video { Url = "https://example.com/band-3", Title = "band-3", ChannelId = channel, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        var filter = new LibraryFilter { LibraryFolderId = music, IncludeSubfolders = false };
        (await TitlesAsync(filter)).Should().Equal("band-1", "band-2", "band-3");
        (await _videos.CountAsync(filter)).Should().Be(3);
    }

    [Fact]
    public async Task FolderWithAPlaylist_ShouldShowItsVideos_AndSubfoldersAddTheirs()
    {
        var (music, rock, _, playlist) = await SeedAsync();
        await _folders.SetPlaylistLibraryFolderAsync(playlist, rock);

        (await TitlesAsync(new LibraryFilter { LibraryFolderId = rock, IncludeSubfolders = false }))
            .Should().Equal("filed", "other-live");
        (await TitlesAsync(new LibraryFilter { LibraryFolderId = music })).Should().Equal("filed", "other-live");
        (await TitlesAsync(new LibraryFilter { LibraryFolderId = music, IncludeSubfolders = false })).Should().BeEmpty();
    }

    [Fact]
    public async Task VideoInTheFolderAndOfAChannelInIt_ShouldBeShownAndCountedOnce()
    {
        var (music, _, channel, _) = await SeedAsync();
        await _folders.SetChannelLibraryFolderAsync(channel, music);
        await using (var context = _factory.CreateDbContext())
        {
            var video = context.Videos.Single(v => v.Title == "band-1");
            video.FolderId = music;
            await context.SaveChangesAsync();
        }

        var filter = new LibraryFilter { LibraryFolderId = music, IncludeSubfolders = false };
        (await TitlesAsync(filter)).Should().Equal("band-1", "band-2");
        (await _videos.CountAsync(filter)).Should().Be(2);
        (await _folders.GetDirectVideoIdsAsync())[music].Should().HaveCount(2);
    }

    [Fact]
    public async Task FolderSource_ShouldCombineWithShowAndSearch()
    {
        var (music, _, channel, _) = await SeedAsync();
        await _folders.SetChannelLibraryFolderAsync(channel, music);

        (await TitlesAsync(new LibraryFilter { LibraryFolderId = music, SearchText = "2" })).Should().Equal("band-2");
    }

    [Fact]
    public async Task Sources_ShouldListChannelsAndPlaylistsOfFolders()
    {
        var (music, rock, channel, playlist) = await SeedAsync();
        await _folders.SetChannelLibraryFolderAsync(channel, music);
        await _folders.SetPlaylistLibraryFolderAsync(playlist, rock);

        (await _folders.GetSourcesAsync()).Should().Equal(
            new LibraryFolderSource(LibraryFolderSourceKind.Channel, channel, "Band", music),
            new LibraryFolderSource(LibraryFolderSourceKind.Playlist, playlist, "Live sets", rock));

        await _folders.SetChannelLibraryFolderAsync(channel, null);
        (await _folders.GetSourcesAsync()).Should().ContainSingle(s => s.Kind == LibraryFolderSourceKind.Playlist);
    }

    [Fact]
    public async Task UnknownFolder_ShouldBeRefused()
    {
        var (_, _, channel, _) = await SeedAsync();

        var set = () => _folders.SetChannelLibraryFolderAsync(channel, 999);

        await set.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task DeletingAFolder_ShouldClearItsChannelsAndKeepThem()
    {
        var (music, _, channel, playlist) = await SeedAsync();
        await _folders.SetChannelLibraryFolderAsync(channel, music);
        await _folders.SetPlaylistLibraryFolderAsync(playlist, music);

        await _folders.DeleteAsync(music);

        await using var context = _factory.CreateDbContext();
        var kept = await context.Channels.SingleAsync(c => c.Id == channel);
        kept.LibraryFolderId.Should().BeNull();
        kept.DownloadFolder.Should().Be("D:\\Band", "library folders never change where files go");
        (await context.Playlists.SingleAsync(p => p.Id == playlist)).LibraryFolderId.Should().BeNull();
        (await context.Videos.CountAsync()).Should().Be(5);
    }

    [Fact]
    public async Task DeletingASubfolder_ShouldMoveItsChannelsToTheParentWhenAsked()
    {
        var (music, rock, channel, _) = await SeedAsync();
        await _folders.SetChannelLibraryFolderAsync(channel, rock);

        await _folders.DeleteAsync(rock, moveVideosToFolderId: music);

        await using var context = _factory.CreateDbContext();
        (await context.Channels.SingleAsync(c => c.Id == channel)).LibraryFolderId.Should().Be(music);
    }

    [Fact]
    public async Task PuttingAChannelInAFolder_ShouldNotChangeAnyPath()
    {
        var (music, _, channel, _) = await SeedAsync();
        await using var before = _factory.CreateDbContext();
        var paths = await before.Videos.OrderBy(v => v.Id).Select(v => v.FilePath).ToListAsync();

        await _folders.SetChannelLibraryFolderAsync(channel, music);

        await using var after = _factory.CreateDbContext();
        (await after.Videos.OrderBy(v => v.Id).Select(v => v.FilePath).ToListAsync()).Should().Equal(paths);
        (await after.Channels.SingleAsync(c => c.Id == channel)).DownloadFolder.Should().Be("D:\\Band");
    }
}

/// <summary>
/// An install from before channels could be put in library folders gets the columns and indexes on start.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class LibraryFolderSourceUpgradeTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"sources-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private MakeItOfflineDbContext Open() => new(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
        .UseSqlite($"Data Source={_path}")
        .Options);

    [Fact]
    public async Task ExistingDatabase_ShouldGetTheColumnsAndIndexesAndKeepItsData()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var context = Open())
        {
            context.Channels.Add(new Channel { Url = "https://example.com/c", Name = "Kept channel", CreatedAt = DateTime.UtcNow });
            context.Playlists.Add(new Playlist { Url = "https://example.com/p", Name = "Kept playlist", CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();

            // As an install from before these columns has it
            await context.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"IX_Channels_LibraryFolderId\"");
            await context.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS \"IX_Playlists_LibraryFolderId\"");
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Channels DROP COLUMN LibraryFolderId");
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Playlists DROP COLUMN LibraryFolderId");
        }

        await new DatabaseService(_path).InitializeAsync();
        await new DatabaseService(_path).InitializeAsync();

        await using var other = Open();
        var indexes = await other.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'index' AND name IS NOT NULL")
            .ToArrayAsync();
        indexes.Should().Contain(["IX_Channels_LibraryFolderId", "IX_Playlists_LibraryFolderId"]);
        var channel = await other.Channels.SingleAsync();
        channel.Name.Should().Be("Kept channel");
        channel.LibraryFolderId.Should().BeNull();
        (await other.Playlists.SingleAsync()).LibraryFolderId.Should().BeNull();
    }
}
