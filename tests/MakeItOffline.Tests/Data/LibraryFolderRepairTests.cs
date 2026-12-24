using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Channels and playlists imported from Tartube must keep downloading into their own folders.
/// </summary>
public sealed class LibraryFolderRepairTests : IDisposable
{
    private static readonly string Library = Path.Combine(Path.GetTempPath(), "TartubeLibrary");
    private static readonly string AppFolder = Path.Combine(Path.GetTempPath(), "MakeItOfflineDownloads");
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _factory;

    public LibraryFolderRepairTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    [Fact]
    public async Task Repair_ShouldGiveEachChannelTheFolderMostOfItsVideosLiveIn()
    {
        var channel = AddChannel("AntiShubohat");
        AddVideo(channel, Path.Combine(Library, "AntiShubohat", "a.mp4"));
        AddVideo(channel, Path.Combine(Library, "AntiShubohat", "b.mp4"));
        AddVideo(channel, Path.Combine(Library, "Shared channel", "c.mp4"));
        // Downloaded by the app into the wrong place: must not become the channel's folder
        AddVideo(channel, Path.Combine(AppFolder, "AntiShubohat", "d.webm"));
        AddVideo(channel, Path.Combine(AppFolder, "AntiShubohat", "e.webm"));
        AddVideo(channel, Path.Combine(AppFolder, "AntiShubohat", "f.webm"));
        await _context.SaveChangesAsync();

        var result = await Repair().FillMissingFoldersAsync(AppFolder);

        result.Channels.Should().Be(1);
        (await Reload(channel)).DownloadFolder.Should().Be(Path.Combine(Library, "AntiShubohat"));
    }

    [Fact]
    public async Task ChannelFolder_ShouldBeWhereMostOfItsVideosAreOutsideTheAppFolder_AndBeSaved()
    {
        var channel = AddChannel("Speaker");
        AddVideo(channel, Path.Combine(Library, "Speaker", "a.mp4"));
        AddVideo(channel, Path.Combine(AppFolder, "b.webm"));
        AddVideo(channel, Path.Combine(AppFolder, "c.webm"));
        await _context.SaveChangesAsync();
        var repository = new VideoRepository(_factory);

        (await repository.GetChannelFolderAsync(channel.Id, AppFolder)).Should().Be(Path.Combine(Library, "Speaker"));
        (await Reload(channel)).DownloadFolder.Should().Be(Path.Combine(Library, "Speaker"));
        (await repository.GetChannelFolderAsync(channel.Id + 100, AppFolder)).Should().BeNull();
    }

    [Fact]
    public async Task ChannelFolder_WithoutVideos_ShouldBeNamedAfterItNextToTheOtherChannelFolders()
    {
        AddChannel("Known", Path.Combine(Library, "Known"));
        AddChannel("Also known", Path.Combine(Library, "Also known"));
        var channel = AddChannel("New: channel?");
        await _context.SaveChangesAsync();

        var folder = await new VideoRepository(_factory).GetChannelFolderAsync(channel.Id, AppFolder, fallbackLibraryFolder: AppFolder);

        folder.Should().Be(Path.Combine(Library, "New_ channel_"), "the folder other channels are in wins over the fallback");
    }

    [Fact]
    public async Task ChannelFolder_WhenNoChannelHasAFolder_ShouldUseTheTartubeLibraryFolder()
    {
        var tartube = Path.Combine(Path.GetTempPath(), "TartubeData-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tartube, "أصحاب الحديث"));
        try
        {
            var channel = AddChannel("أصحاب الحديث");
            var fresh = AddChannel("Brand new");
            await _context.SaveChangesAsync();
            var repository = new VideoRepository(_factory);

            (await repository.GetChannelFolderAsync(channel.Id, AppFolder, tartube)).Should().Be(Path.Combine(tartube, "أصحاب الحديث"));
            (await repository.GetChannelFolderAsync(fresh.Id, AppFolder, tartube)).Should().Be(Path.Combine(tartube, "Brand new"));
        }
        finally
        {
            Directory.Delete(tartube, true);
        }
    }

    [Fact]
    public async Task ChannelFolder_WithNothingToGoBy_ShouldStayUnset()
    {
        var channel = AddChannel("Alone");
        AddVideo(channel, Path.Combine(AppFolder, "Alone", "a.webm"));
        await _context.SaveChangesAsync();

        (await new VideoRepository(_factory).GetChannelFolderAsync(channel.Id, AppFolder)).Should().BeNull();
        (await Reload(channel)).DownloadFolder.Should().BeNull();
    }

    [Fact]
    public async Task Repair_WhenNoChannelHasAFolder_ShouldUseTheTartubeLibraryFolder()
    {
        var tartube = Path.Combine(Path.GetTempPath(), "TartubeData-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tartube, "Speaker"));
        try
        {
            var channel = AddChannel("Speaker");
            await _context.SaveChangesAsync();

            var result = await Repair().FillMissingFoldersAsync(AppFolder, tartube);

            result.Channels.Should().Be(1);
            (await Reload(channel)).DownloadFolder.Should().Be(Path.Combine(tartube, "Speaker"));
        }
        finally
        {
            Directory.Delete(tartube, true);
        }
    }

    [Fact]
    public async Task Repair_ShouldMoveAChannelWhoseFolderIsInsideTheAppFolderBackToItsLibraryFolder()
    {
        var tartube = Path.Combine(Path.GetTempPath(), "TartubeData-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tartube, "Speaker"));
        try
        {
            // An earlier repair took the folder the app had downloaded into by mistake
            var channel = AddChannel("Speaker", Path.Combine(AppFolder, "Speaker"));
            var chosen = AddChannel("Elsewhere", Path.Combine(AppFolder, "Elsewhere"));
            await _context.SaveChangesAsync();

            var result = await Repair().FillMissingFoldersAsync(AppFolder, tartube);

            result.Channels.Should().Be(1);
            (await Reload(channel)).DownloadFolder.Should().Be(Path.Combine(tartube, "Speaker"));
            (await Reload(chosen)).DownloadFolder.Should().Be(Path.Combine(AppFolder, "Elsewhere"), "it has no library folder to go back to");
        }
        finally
        {
            Directory.Delete(tartube, true);
        }
    }

    [Fact]
    public async Task Repair_ShouldNeverChangeAFolderThatIsAlreadySet()
    {
        var chosen = Path.Combine(Library, "Chosen by user");
        var channel = AddChannel("Channel", chosen);
        AddVideo(channel, Path.Combine(Library, "Elsewhere", "a.mp4"));
        await _context.SaveChangesAsync();

        var result = await Repair().FillMissingFoldersAsync(AppFolder);

        result.Channels.Should().Be(0);
        (await Reload(channel)).DownloadFolder.Should().Be(chosen);
    }

    [Fact]
    public async Task Repair_ShouldLeaveChannelsWithoutImportedVideosOnTheDefault()
    {
        var channel = AddChannel("New subscription");
        AddVideo(channel, Path.Combine(AppFolder, "New subscription", "a.webm"));
        await _context.SaveChangesAsync();

        await Repair().FillMissingFoldersAsync(AppFolder);

        (await Reload(channel)).DownloadFolder.Should().BeNull();
    }

    [Fact]
    public async Task Repair_ShouldGivePlaylistsAndVideolessChannelsTheFolderNamedAfterThem()
    {
        // Tartube: every channel and playlist has a folder named after it inside one downloads folder
        var root = Path.Combine(Path.GetTempPath(), "TartubeRoot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Lectures"));
        Directory.CreateDirectory(Path.Combine(root, "Quiet channel"));
        try
        {
            var channel = AddChannel("Speaker");
            // The playlist's video physically sits in its channel's folder, as Tartube files it
            var video = AddVideo(channel, Path.Combine(root, "Speaker", "a.mp4"));
            var quiet = AddChannel("Quiet channel");
            var playlist = new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Lectures", CreatedAt = DateTime.UtcNow };
            var missing = new Playlist { Url = "https://www.youtube.com/playlist?list=PL2", Name = "Never downloaded", CreatedAt = DateTime.UtcNow };
            _context.Playlists.AddRange(playlist, missing);
            _context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video, AddedAt = DateTime.UtcNow });
            await _context.SaveChangesAsync();

            var result = await Repair().FillMissingFoldersAsync(AppFolder);

            result.Should().Be((2, 1));
            (await Reload(quiet)).DownloadFolder.Should().Be(Path.Combine(root, "Quiet channel"));
            (await new VideoRepository(_factory).GetPlaylistDownloadFolderAsync(video.Id))
                .Should().Be(Path.Combine(root, "Lectures"), "not the channel folder its videos happen to sit in");
            await using var context = _factory.CreateDbContext();
            (await context.Playlists.SingleAsync(p => p.Id == missing.Id)).DownloadFolder.Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Import_ShouldStoreTheFolderTartubeUsedForEachChannelAndPlaylist()
    {
        var mapper = new TartubeDataMapper();
        var source = new TartubeMediaObject { Type = "channel", Name = "AntiShubohat", Nickname = "Anti Shubohat", Source = "https://youtube.com/@a" };

        mapper.MapChannel(source, Library).DownloadFolder.Should().Be(Path.Combine(Library, "AntiShubohat"));
        var playlist = new TartubeMediaObject { Type = "playlist", Name = "Lectures", Source = "https://youtube.com/playlist?list=PL1" };
        mapper.MapPlaylist(playlist, Library).DownloadFolder.Should().Be(Path.Combine(Library, "Lectures"));
        mapper.MapChannel(source, null).DownloadFolder.Should().BeNull("without Tartube's downloads folder the app default applies");
    }

    private LibraryFolderRepair Repair() => new(_factory, new Mock<ILoggerService>().Object);

    private Channel AddChannel(string name, string? folder = null)
    {
        var channel = new Channel { Url = $"https://youtube.com/@{Guid.NewGuid():N}", Name = name, DownloadFolder = folder, CreatedAt = DateTime.UtcNow };
        _context.Channels.Add(channel);
        return channel;
    }

    private Video AddVideo(Channel? channel, string path)
    {
        var video = new Video { Url = $"https://youtu.be/{Guid.NewGuid():N}", Title = Path.GetFileName(path), FilePath = path, Channel = channel, CreatedAt = DateTime.UtcNow };
        _context.Videos.Add(video);
        return video;
    }

    private async Task<Channel> Reload(Channel channel)
    {
        await using var context = _factory.CreateDbContext();
        return await context.Channels.SingleAsync(c => c.Id == channel.Id);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }
}
