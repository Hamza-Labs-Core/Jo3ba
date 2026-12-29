using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>
/// A synthetic Tartube database: folders "Music" (with "Rock" inside, holding a channel) and "Science" (a channel, a
/// playlist and a loose video), the system folders "All Videos" and "Waiting Videos", and "Unsorted Videos".
/// </summary>
internal static class TartubeFolderExport
{
    public static TartubeMediaObject Video(int id, string name) => new()
    {
        Type = "video",
        DbId = id,
        Name = name,
        Source = $"https://www.youtube.com/watch?v={name.PadRight(11, '0')}",
        Vid = name.PadRight(11, '0')
    };

    public static TartubeMediaObject Container(string type, int id, string name, string source, params TartubeMediaObject[] children) => new()
    {
        Type = type,
        DbId = id,
        Name = name,
        Source = source,
        DbDict = children.ToDictionary(c => c.DbId.ToString(), c => c)
    };

    public static TartubeMediaObject Folder(int id, string name, params TartubeMediaObject[] children) => new()
    {
        Type = "folder",
        DbId = id,
        Name = name,
        DbDict = children.ToDictionary(c => c.DbId.ToString(), c => c)
    };

    public static TartubeExport Build()
    {
        var band = Container("channel", 10, "Band", "https://www.youtube.com/@band", Video(11, "bandvideo1"));
        var talks = Container("channel", 20, "Talks", "https://www.youtube.com/@talks", Video(21, "talkvideo1"));
        var lectures = Container("playlist", 30, "Lectures", "https://www.youtube.com/playlist?list=lectures", Video(31, "lecture001"));
        var top = Container("channel", 40, "TopChannel", "https://www.youtube.com/@top", Video(41, "topvideo01"));
        var root = new Dictionary<string, TartubeMediaObject>
        {
            ["1"] = Folder(1, "All Videos", Video(11, "bandvideo1")),
            ["2"] = Folder(2, "Music", Folder(3, "Rock", band)),
            ["4"] = Folder(4, "Science", talks, lectures, Video(5, "loosevideo")),
            ["6"] = Folder(6, "Waiting Videos", Video(21, "talkvideo1")),
            ["7"] = Folder(7, "Unsorted Videos", Video(8, "unsorted01")),
            ["40"] = top
        };
        return new TartubeExport { DbDict = root };
    }
}

public sealed class TartubeFolderTreeTests
{
    [Fact]
    public void Folders_ShouldKeepNestingAndOrder_AndSkipSystemFolders()
    {
        var tree = TartubeFolderTree.Build(TartubeFolderExport.Build().DbDict);

        tree.Folders.Select(f => (f.Name, f.ParentDbId, f.SortOrder)).Should().Equal(
            ("Music", null, 0),
            ("Rock", (int?)2, 0),
            ("Science", null, 1),
            ("Unsorted Videos", null, 2));
        tree.SkippedFolders.Should().BeEquivalentTo("All Videos", "Waiting Videos");
    }

    [Fact]
    public void ChannelsPlaylistsAndLooseVideos_ShouldBelongToTheirNearestFolder()
    {
        var export = TartubeFolderExport.Build();
        var tree = TartubeFolderTree.Build(export.DbDict);
        var music = export.DbDict!["2"];
        var band = music.DbDict!["3"].DbDict!["10"];
        var science = export.DbDict["4"];

        tree.FolderOf(band).Should().Be(3);
        tree.FolderOf(science.DbDict!["20"]).Should().Be(4);
        tree.FolderOf(science.DbDict["30"]).Should().Be(4);
        tree.FolderOf(export.DbDict["40"]).Should().BeNull("a channel at the top is in no folder");
        tree.FolderOfVideo(science.DbDict["5"]).Should().Be(4);
        tree.FolderOfVideo(band.DbDict!["11"]).Should().BeNull("a channel's video goes with its channel");
        tree.FolderOfVideo(export.DbDict["1"].DbDict!["11"]).Should().BeNull("system folders hold copies");
        tree.DiskParentsOf(band).Should().Equal("Music", "Rock");
        tree.DiskParentsOf(export.DbDict["40"]).Should().BeEmpty();
    }

    [Fact]
    public void SystemFolders_ShouldBeSkippedWhateverTheirLanguage_AndMarksKept()
    {
        var root = new Dictionary<string, TartubeMediaObject>
        {
            ["1"] = new() { Type = "folder", DbId = 1, Name = "Alle Videos", FixedFlag = true, PrivFlag = true },
            ["2"] = new() { Type = "folder", DbId = 2, Name = "Temporäre Videos", FixedFlag = true, TempFlag = true },
            ["3"] = new() { Type = "folder", DbId = 3, Name = "Unsortierte Videos", FixedFlag = true },
            ["4"] = new() { Type = "folder", DbId = 4, Name = "Musik", FavFlag = true, HiddenFlag = true }
        };

        var tree = TartubeFolderTree.Build(root);

        tree.SkippedFolders.Should().Equal("Alle Videos", "Temporäre Videos");
        tree.Folders.Select(f => (f.Name, f.IsFavorite, f.IsHidden)).Should().Equal(
            ("Unsortierte Videos", false, false), ("Musik", true, true));
    }

    [Fact]
    public void FavouriteChannelsAndPlaylists_ShouldStayFavourites()
    {
        var music = TartubeFolderExport.Folder(2, "Music", TartubeFolderExport.Container("channel", 10, "Band", "https://www.youtube.com/@band"),
            TartubeFolderExport.Container("playlist", 30, "Lectures", "https://www.youtube.com/playlist?list=lectures"));
        foreach (var item in music.DbDict!.Values)
            item.FavFlag = true;

        var channel = new TartubeDataMapper().MapChannel(music.DbDict["10"]);
        var playlist = new TartubeDataMapper().MapPlaylist(music.DbDict["30"]);

        channel.IsFavorite.Should().BeTrue();
        playlist.IsFavorite.Should().BeTrue();
        new TartubeDataMapper().MapChannel(TartubeFolderExport.Container("channel", 11, "Other", "https://www.youtube.com/@other")).IsFavorite.Should().BeFalse();
    }

    [Fact]
    public void OtherFixedFolders_ShouldBeImportedAndNamedForTheLog()
    {
        var root = new Dictionary<string, TartubeMediaObject>
        {
            ["1"] = new() { Type = "folder", DbId = 1, Name = "My private stuff", PrivFlag = true },
            ["2"] = new() { Type = "folder", DbId = 2, Name = "Video Clips", FixedFlag = true }
        };

        var tree = TartubeFolderTree.Build(root);

        tree.Folders.Select(f => f.Name).Should().Equal("My private stuff", "Video Clips");
        tree.FlaggedFolders.Should().Equal("My private stuff");
    }
}

public sealed class TartubeContainerFolderTests
{
    [Fact]
    public void ChannelInsideFolders_ShouldGetTheNestedPath_AndAtTheTopTheFlatOne()
    {
        var channel = new TartubeMediaObject { Type = "channel", Name = "Band" };
        var downloads = Path.Combine("D:", "tartube-data", "downloads");

        TartubeDataMapper.GetContainerFolder(channel, downloads, ["Music", "Rock"])
            .Should().Be(Path.Combine(downloads, "Music", "Rock", "Band"));
        TartubeDataMapper.GetContainerFolder(channel, downloads).Should().Be(Path.Combine(downloads, "Band"));
        TartubeDataMapper.GetContainerFolder(channel, null, ["Music"]).Should().BeNull();
    }

    [Fact]
    public void ExternalDir_ShouldTakePrecedenceOverFolderTree_AndWorkWithoutDownloadsPath()
    {
        var extPath = Path.Combine(OperatingSystem.IsWindows() ? @"E:\" : "/", "Archive", "CustomChannel");
        var channel = new TartubeMediaObject { Type = "channel", DbId = 10, Name = "Band", ExternalDir = extPath };
        var downloads = Path.Combine("D:", "tartube-data", "downloads");

        var resolved = TartubeDataMapper.ResolveContainerFolder(channel, downloads, parentFolders: ["Music"]);
        resolved.Folder.Should().Be(extPath);
        resolved.Kind.Should().Be(TartubeDestinationKind.ExternalDirectory);

        TartubeDataMapper.GetContainerFolder(channel, null).Should().Be(extPath);
    }

    [Fact]
    public void MasterDbId_ShouldResolveToTheOwnFolderOfTheOther_AsTartubeDoes_AndFallBackWhenItIsMissing()
    {
        var downloads = Path.Combine("D:", "tartube-data", "downloads");
        var extDir = Path.Combine("E:", "SharedMedia", "Lectures");

        var targetChannel = new TartubeMediaObject { Type = "channel", DbId = 10, Name = "MainChannel", Source = "https://www.youtube.com/@main" };
        var altChannel = new TartubeMediaObject { Type = "channel", DbId = 20, Name = "AltChannel", Source = "https://www.youtube.com/@alt", MasterDbId = 10 };
        var chainChannel = new TartubeMediaObject { Type = "channel", DbId = 30, Name = "ChainChannel", Source = "https://www.youtube.com/@chain", MasterDbId = 20 };
        var extTarget = new TartubeMediaObject { Type = "folder", DbId = 40, Name = "ExternalFolder", ExternalDir = extDir };
        var altToExt = new TartubeMediaObject { Type = "playlist", DbId = 50, Name = "ExtPlaylist", Source = "https://www.youtube.com/playlist?list=ext", MasterDbId = 40 };
        var loopA = new TartubeMediaObject { Type = "channel", DbId = 60, Name = "LoopA", Source = "https://www.youtube.com/@loopa", MasterDbId = 61 };
        var loopB = new TartubeMediaObject { Type = "channel", DbId = 61, Name = "LoopB", Source = "https://www.youtube.com/@loopb", MasterDbId = 60 };
        var selfRef = new TartubeMediaObject { Type = "channel", DbId = 70, Name = "SelfRef", Source = "https://www.youtube.com/@self", MasterDbId = 70 };
        var missingTarget = new TartubeMediaObject { Type = "channel", DbId = 80, Name = "MissingTarget", Source = "https://www.youtube.com/@missing", MasterDbId = 9999 };

        var root = new Dictionary<string, TartubeMediaObject>
        {
            ["1"] = TartubeFolderExport.Folder(1, "Music", targetChannel),
            ["20"] = altChannel,
            ["30"] = chainChannel,
            ["40"] = extTarget,
            ["50"] = altToExt,
            ["60"] = loopA,
            ["61"] = loopB,
            ["70"] = selfRef,
            ["80"] = missingTarget
        };
        var tree = TartubeFolderTree.Build(root);

        // Alternative destination (direct)
        var altResolved = TartubeDataMapper.ResolveContainerFolder(altChannel, downloads, tree);
        altResolved.Kind.Should().Be(TartubeDestinationKind.AlternativeContainer);
        altResolved.ResolvedMasterDbId.Should().Be(10);
        altResolved.Folder.Should().Be(Path.Combine(downloads, "Music", "MainChannel"));

        // One step only: 30 -> 20, whatever 20 uses itself (Tartube's get_actual_dir)
        var chainResolved = TartubeDataMapper.ResolveContainerFolder(chainChannel, downloads, tree);
        chainResolved.Kind.Should().Be(TartubeDestinationKind.AlternativeContainer);
        chainResolved.ResolvedMasterDbId.Should().Be(20);
        chainResolved.Folder.Should().Be(Path.Combine(downloads, "AltChannel"));

        // Alternative destination pointing to a folder with external_dir: its place in the tree, too
        var altExtResolved = TartubeDataMapper.ResolveContainerFolder(altToExt, downloads, tree);
        altExtResolved.Kind.Should().Be(TartubeDestinationKind.AlternativeContainer);
        altExtResolved.ResolvedMasterDbId.Should().Be(40);
        altExtResolved.Folder.Should().Be(Path.Combine(downloads, "ExternalFolder"));

        // Two that point to each other: each uses the other's folder
        var loopResolved = TartubeDataMapper.ResolveContainerFolder(loopA, downloads, tree);
        loopResolved.Kind.Should().Be(TartubeDestinationKind.AlternativeContainer);
        loopResolved.Folder.Should().Be(Path.Combine(downloads, "LoopB"));

        // Self-reference (master_dbid == own dbid) means no alternative destination
        var selfResolved = TartubeDataMapper.ResolveContainerFolder(selfRef, downloads, tree);
        selfResolved.Kind.Should().Be(TartubeDestinationKind.FolderTree);
        selfResolved.FallbackReason.Should().BeNull();
        selfResolved.Folder.Should().Be(Path.Combine(downloads, "SelfRef"));

        // Missing target dbid falls back safely with reason
        var missingResolved = TartubeDataMapper.ResolveContainerFolder(missingTarget, downloads, tree);
        missingResolved.Kind.Should().Be(TartubeDestinationKind.FolderTree);
        missingResolved.FallbackReason.Should().Contain("9999");
        missingResolved.Folder.Should().Be(Path.Combine(downloads, "MissingTarget"));
    }

    [Fact]
    public void TartubeMediaObject_ShouldDeserializeMasterDbIdAndExternalDir()
    {
        var json = """{"type":"channel","dbid":12,"name":"Chan","master_dbid":5,"external_dir":"/mnt/archive/chan"}""";
        var obj = System.Text.Json.JsonSerializer.Deserialize<TartubeMediaObject>(json);

        obj.Should().NotBeNull();
        obj!.MasterDbId.Should().Be(5);
        obj.ExternalDir.Should().Be("/mnt/archive/chan");
    }
}

/// <summary>
/// Importing Tartube folders as library folders, into a temporary database.
/// </summary>
public sealed class TartubeFolderImportTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly MakeItOfflineDbContext _context;
    private readonly string _downloads = Path.Combine(Path.GetTempPath(), "tartube-folders-" + Guid.NewGuid().ToString("N"));

    public TartubeFolderImportTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
        if (Directory.Exists(_downloads))
            Directory.Delete(_downloads, recursive: true);
    }

    private TartubeImportService Service() => new(
        _context,
        new ChannelRepository(_factory),
        new PlaylistRepository(_factory),
        new VideoRepository(_factory),
        new TartubeDataMapper());

    private async Task<ImportStatistics> ImportAsync(ImportOptions? options = null)
    {
        var result = await Service().ImportAsync(
            new TartubeExportData { Export = TartubeFolderExport.Build() },
            options ?? new ImportOptions { TartubeDownloadsPath = _downloads });
        result.Success.Should().BeTrue(result.ErrorMessage);
        return result.Data!;
    }

    private MakeItOfflineDbContext Read() => _factory.CreateDbContext();

    [Fact]
    public async Task Import_ShouldMakeLibraryFoldersAndPutChannelsPlaylistsAndVideosInThem()
    {
        var stats = await ImportAsync();

        stats.TotalFolders.Should().Be(4);
        stats.ImportedFolders.Should().Be(4);
        await using var read = Read();
        var folders = await read.Folders.AsNoTracking().ToListAsync();
        var music = folders.Single(f => f.Name == "Music");
        var rock = folders.Single(f => f.Name == "Rock");
        var science = folders.Single(f => f.Name == "Science");
        rock.ParentFolderId.Should().Be(music.Id);
        music.SortOrder.Should().BeLessThan(science.SortOrder);
        folders.Should().Contain(f => f.Name == "Unsorted Videos", "it holds real files");
        folders.Should().NotContain(f => f.Name == "All Videos" || f.Name == "Waiting Videos");

        (await read.Channels.SingleAsync(c => c.Name == "Band")).LibraryFolderId.Should().Be(rock.Id);
        (await read.Channels.SingleAsync(c => c.Name == "Talks")).LibraryFolderId.Should().Be(science.Id);
        (await read.Channels.SingleAsync(c => c.Name == "TopChannel")).LibraryFolderId.Should().BeNull();
        (await read.Playlists.SingleAsync()).LibraryFolderId.Should().Be(science.Id);
        (await read.Videos.SingleAsync(v => v.Title == "loosevideo")).FolderId.Should().Be(science.Id);
        (await read.Videos.SingleAsync(v => v.Title == "unsorted01")).FolderId.Should().Be(folders.Single(f => f.Name == "Unsorted Videos").Id);
        (await read.Videos.SingleAsync(v => v.Title == "bandvideo1")).FolderId.Should().BeNull("it shows through its channel");
        stats.ItemsPutInFolders.Should().Be(5);
    }

    [Fact]
    public async Task Import_ShouldNeverTurnOnAutoDelete()
    {
        await ImportAsync();

        await using var read = Read();
        (await read.Channels.CountAsync(c => c.AutoDelete || c.AutoDeleteOlderThanDays != null)).Should().Be(0);
        (await read.Playlists.CountAsync(p => p.AutoDelete || p.AutoDeleteOlderThanDays != null)).Should().Be(0);
        (await read.Folders.CountAsync(f => f.AutoDelete || f.AutoDeleteOlderThanDays != null)).Should().Be(0);
        (await read.Channels.CountAsync()).Should().BeGreaterThan(0);
        (await read.Folders.CountAsync()).Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task Import_ShouldStoreTheNestedDiskFolderOfAChannelInsideAFolder()
    {
        await ImportAsync();

        await using var read = Read();
        (await read.Channels.SingleAsync(c => c.Name == "Band")).DownloadFolder.Should().Be(Path.Combine(_downloads, "Music", "Rock", "Band"));
        (await read.Channels.SingleAsync(c => c.Name == "TopChannel")).DownloadFolder.Should().Be(Path.Combine(_downloads, "TopChannel"));
        (await read.Playlists.SingleAsync()).DownloadFolder.Should().Be(Path.Combine(_downloads, "Science", "Lectures"));
    }

    [Fact]
    public async Task ImportingAgain_ShouldMakeNoNewFolder_AndKeepAFolderTheUserChose()
    {
        await ImportAsync();
        await using (var change = Read())
        {
            var mine = new MakeItOffline.Avalonia.Models.Data.Folder { Name = "Mine" };
            change.Folders.Add(mine);
            await change.SaveChangesAsync();
            var band = await change.Channels.SingleAsync(c => c.Name == "Band");
            band.LibraryFolderId = mine.Id;
            await change.SaveChangesAsync();
        }

        var again = await ImportAsync();

        again.ImportedFolders.Should().Be(0);
        again.SkippedFolders.Should().Be(4);
        await using var read = Read();
        (await read.Folders.CountAsync()).Should().Be(5);
        (await read.Channels.SingleAsync(c => c.Name == "Band")).LibraryFolderId
            .Should().Be((await read.Folders.SingleAsync(f => f.Name == "Mine")).Id);
    }

    [Fact]
    public async Task FoldersOptionOff_ShouldMakeNoFolders()
    {
        var stats = await ImportAsync(new ImportOptions { TartubeDownloadsPath = _downloads, ImportFolders = false });

        stats.ImportedFolders.Should().Be(0);
        await using var read = Read();
        (await read.Folders.CountAsync()).Should().Be(0);
        (await read.Channels.CountAsync(c => c.LibraryFolderId != null)).Should().Be(0);
        (await read.Channels.SingleAsync(c => c.Name == "Band")).DownloadFolder
            .Should().Be(Path.Combine(_downloads, "Music", "Rock", "Band"), "where the files are does not depend on the option");
    }

    [Fact]
    public async Task Preview_ShouldCountTheFolders()
    {
        var stats = await Service().GetStatisticsAsync(
            new TartubeExportData { Export = TartubeFolderExport.Build() },
            new ImportOptions { TartubeDownloadsPath = _downloads });

        stats.TotalFolders.Should().Be(4);
    }

    [Fact]
    public async Task Import_ShouldApplyExternalDirAndMasterDbId_CountThem_AndNeverOverwriteUserFolder()
    {
        var extChannelDir = Path.Combine(_downloads, "external-drive", "ExtChannel");
        var extPlaylistDir = Path.Combine(_downloads, "external-drive", "ExtPlaylist");
        var target = TartubeFolderExport.Container("channel", 10, "PrimaryChannel", "https://www.youtube.com/@primary");
        var altChan = TartubeFolderExport.Container("channel", 20, "SecondaryChannel", "https://www.youtube.com/@secondary");
        altChan.MasterDbId = 10;
        var extChan = TartubeFolderExport.Container("channel", 30, "ExternalChannel", "https://www.youtube.com/@external");
        extChan.ExternalDir = extChannelDir;
        var altPlaylist = TartubeFolderExport.Container("playlist", 40, "SharedPlaylist", "https://www.youtube.com/playlist?list=shared");
        altPlaylist.MasterDbId = 20; // Which saves in 10 itself: 40 uses the own folder of 20
        var extPlaylist = TartubeFolderExport.Container("playlist", 50, "ExternalPlaylist", "https://www.youtube.com/playlist?list=extpl");
        extPlaylist.ExternalDir = extPlaylistDir;

        var export = new TartubeExport
        {
            DbDict = new Dictionary<string, TartubeMediaObject>
            {
                ["1"] = TartubeFolderExport.Folder(1, "Topic", target),
                ["20"] = altChan,
                ["30"] = extChan,
                ["40"] = altPlaylist,
                ["50"] = extPlaylist
            }
        };

        var result = await Service().ImportAsync(
            new TartubeExportData { Export = export },
            new ImportOptions { TartubeDownloadsPath = _downloads });

        result.Success.Should().BeTrue(result.ErrorMessage);
        result.Data!.ExternalDownloadFolders.Should().Be(2);
        result.Data.AlternativeDownloadFolders.Should().Be(2);
        result.Data.TotalCustomDownloadFolders.Should().Be(4);

        var primaryPath = Path.Combine(_downloads, "Topic", "PrimaryChannel");
        await using (var read = Read())
        {
            (await read.Channels.SingleAsync(c => c.Name == "PrimaryChannel")).DownloadFolder.Should().Be(primaryPath);
            (await read.Channels.SingleAsync(c => c.Name == "SecondaryChannel")).DownloadFolder.Should().Be(primaryPath);
            (await read.Channels.SingleAsync(c => c.Name == "ExternalChannel")).DownloadFolder.Should().Be(extChannelDir);
            (await read.Playlists.SingleAsync(p => p.Name == "SharedPlaylist")).DownloadFolder.Should().Be(Path.Combine(_downloads, "SecondaryChannel"));
            (await read.Playlists.SingleAsync(p => p.Name == "ExternalPlaylist")).DownloadFolder.Should().Be(extPlaylistDir);
        }

        // User changes ExternalChannel's folder; re-importing (even with SkipDuplicates = false) must keep it
        var userFolder = Path.Combine(_downloads, "MyCustomFolder");
        await using (var update = Read())
        {
            var ch = await update.Channels.SingleAsync(c => c.Name == "ExternalChannel");
            ch.DownloadFolder = userFolder;
            await update.SaveChangesAsync();
        }

        var reimport = await Service().ImportAsync(
            new TartubeExportData { Export = export },
            new ImportOptions { TartubeDownloadsPath = _downloads, SkipDuplicates = false });
        reimport.Success.Should().BeTrue(reimport.ErrorMessage);

        await using (var verify = Read())
        {
            (await verify.Channels.SingleAsync(c => c.Name == "ExternalChannel")).DownloadFolder
                .Should().Be(userFolder, "an import must never overwrite a download folder the user already set");
        }
    }
}
