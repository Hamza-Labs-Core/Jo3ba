using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// Tartube keeps a channel that sits in one of its folders in downloads/Folder/Channel. Older imports stored
/// downloads/Channel; at start such a channel gets its nested folder, but only when its old folder is missing.
/// Only temporary folders are used.
/// </summary>
public sealed class NestedTartubeFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "NestedTartube-" + Guid.NewGuid().ToString("N"));
    private readonly string _downloads;
    private readonly string _appFolder;
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _factory;

    public NestedTartubeFolderTests()
    {
        _downloads = Path.Combine(_root, "tartube-data", "downloads");
        _appFolder = Path.Combine(_root, "Videos", "Make-It-Offline");
        Directory.CreateDirectory(_downloads);
        Directory.CreateDirectory(_appFolder);
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // A file still open on a slow machine; the temp folder is cleaned up later
        }
    }

    private static string File(params string[] parts)
    {
        var path = Path.Combine(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, "video");
        return path;
    }

    private Channel AddChannel(string name, string folder)
    {
        var channel = new Channel { Url = $"https://youtube.com/@{Guid.NewGuid():N}", Name = name, DownloadFolder = folder, CreatedAt = DateTime.UtcNow };
        _context.Channels.Add(channel);
        return channel;
    }

    private void AddVideo(Channel channel, string path) =>
        _context.Videos.Add(new Video { Url = $"https://youtu.be/{Guid.NewGuid():N}", Title = Path.GetFileName(path), FilePath = path, Channel = channel, CreatedAt = DateTime.UtcNow });

    private LibraryFolderRepair Repair() => new(_factory, new Mock<ILoggerService>().Object);

    private async Task<string?> FolderOfAsync(Channel channel)
    {
        await using var context = _factory.CreateDbContext();
        return (await context.Channels.SingleAsync(c => c.Id == channel.Id)).DownloadFolder;
    }

    [Fact]
    public async Task FlatFolderThatIsMissing_ShouldBecomeTheNestedOneHoldingItsVideos()
    {
        var channel = AddChannel("Band", Path.Combine(_downloads, "Band"));
        AddVideo(channel, File(_downloads, "Music", "Band", "a.mp4"));
        await _context.SaveChangesAsync();

        var result = await Repair().FillMissingFoldersAsync(_appFolder);

        result.Channels.Should().Be(1);
        (await FolderOfAsync(channel)).Should().Be(Path.Combine(_downloads, "Music", "Band"));
    }

    [Fact]
    public async Task ChannelWithoutFiles_ShouldGetTheOnlyNestedFolderThatHasFiles()
    {
        var channel = AddChannel("Talks", Path.Combine(_downloads, "Talks"));
        File(_downloads, "Science", "Physics", "Talks", "old.webm");
        Directory.CreateDirectory(Path.Combine(_downloads, "Empty", "Talks"));
        await _context.SaveChangesAsync();

        await Repair().FillMissingFoldersAsync(_appFolder);

        (await FolderOfAsync(channel)).Should().Be(Path.Combine(_downloads, "Science", "Physics", "Talks"));
    }

    [Fact]
    public async Task FlatFolderThatExists_ShouldNotChange()
    {
        var flat = Path.Combine(_downloads, "Band");
        Directory.CreateDirectory(flat);
        var channel = AddChannel("Band", flat);
        AddVideo(channel, File(_downloads, "Music", "Band", "a.mp4"));
        await _context.SaveChangesAsync();

        await Repair().FillMissingFoldersAsync(_appFolder);

        (await FolderOfAsync(channel)).Should().Be(flat);
    }

    [Fact]
    public async Task BothMissing_ShouldChangeNothing()
    {
        var channel = AddChannel("Nowhere", Path.Combine(_downloads, "Nowhere"));
        await _context.SaveChangesAsync();

        await Repair().FillMissingFoldersAsync(_appFolder);

        (await FolderOfAsync(channel)).Should().Be(Path.Combine(_downloads, "Nowhere"));
    }

    [Fact]
    public async Task DriveThatIsNotThere_ShouldChangeNothing()
    {
        var unplugged = Path.Combine(_root, "unplugged-drive", "downloads", "Band");
        var channel = AddChannel("Band", unplugged);
        await _context.SaveChangesAsync();

        await Repair().FillMissingFoldersAsync(_appFolder);

        (await FolderOfAsync(channel)).Should().Be(unplugged);
    }

    [Fact]
    public async Task ManyMissingChannels_ShouldReadTheirParentFolderOnce()
    {
        // A large Tartube library: every channel was saved as downloads/Channel but lives in downloads/Folder/Channel
        var channels = new List<Channel>();
        for (var i = 0; i < 40; i++)
        {
            var channel = AddChannel($"Channel {i}", Path.Combine(_downloads, $"Channel {i}"));
            AddVideo(channel, File(_downloads, $"Folder {i % 5}", $"Channel {i}", "a.mp4"));
            channels.Add(channel);
        }

        await _context.SaveChangesAsync();

        var result = await Repair().FillMissingFoldersAsync(_appFolder);

        result.Channels.Should().Be(40);
        (await FolderOfAsync(channels[7])).Should().Be(Path.Combine(_downloads, "Folder 2", "Channel 7"));
    }

    [Fact]
    public void KnownPaths_ShouldOnlyProbeRankedNestedCandidates()
    {
        var missing = Path.Combine(_downloads, "Band");
        var index = new LibraryFolderRepair.NestedFolderIndex();
        var paths = new[]
        {
            File(_downloads, "Older", "Band", "one.mp4"),
            File(_downloads, "Music", "Band", "one.mp4"),
            File(_downloads, "Music", "Band", "Concerts", "two.mp4"),
            Path.Combine(_downloads, "Gone", "Band", "one.mp4"),
            Path.Combine(_downloads, "Gone", "Band", "two.mp4"),
            Path.Combine(_downloads, "Gone", "Band", "three.mp4")
        };

        LibraryFolderRepair.FindNestedFolder(missing, paths, index)
            .Should().Be(Path.Combine(_downloads, "Music", "Band"));
        LibraryFolderRepair.FindNestedFolder(missing, [Path.Combine(_root, "Other", "Band", "clip.mp4")], index)
            .Should().BeNull();
        index.ListedParents.Should().Be(0);
    }

    [Fact]
    public void Index_ShouldListEachParentFolderOnlyOnce()
    {
        File(_downloads, "Music", "Band", "a.mp4");
        File(_downloads, "Talks", "Speaker", "b.mp4");
        var index = new LibraryFolderRepair.NestedFolderIndex();

        LibraryFolderRepair.FindNestedFolder(Path.Combine(_downloads, "Band"), [Path.Combine(_downloads, "Music", "Band", "a.mp4")], index)
            .Should().Be(Path.Combine(_downloads, "Music", "Band"));
        LibraryFolderRepair.FindNestedFolder(Path.Combine(_downloads, "Speaker"), [], index)
            .Should().Be(Path.Combine(_downloads, "Talks", "Speaker"));
        LibraryFolderRepair.FindNestedFolder(Path.Combine(_downloads, "band"), [], index)
            .Should().Be(Path.Combine(_downloads, "Music", "Band"), "folder names are matched without case");

        index.ListedParents.Should().Be(1);
    }

    [Fact]
    public void NestedChannelFolders_ShouldNotChangeWhereTheLibraryIs()
    {
        var root = LibraryFolderRepair.PickLibraryRoot(
        [
            Path.Combine(_downloads, "One"),
            Path.Combine(_downloads, "Two"),
            Path.Combine(_downloads, "Music", "Band")
        ]);

        root.Should().Be(_downloads);
    }

    [Fact]
    public async Task VideoInANestedChannelFolder_ShouldNotBeTakenAsMisplaced()
    {
        var nested = Path.Combine(_downloads, "Music", "Band");
        var channel = AddChannel("Band", nested);
        AddVideo(channel, File(nested, "a.mp4"));
        await _context.SaveChangesAsync();

        var found = await new MisplacedVideoMover(_factory, new Mock<ILoggerService>().Object).FindAsync(_appFolder, _downloads);

        found.Should().BeEmpty();
    }
}
