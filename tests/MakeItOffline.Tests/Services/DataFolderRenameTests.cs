using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// The rename of the data folders from Make-It-Offline to Jo3ba, all in temporary folders: nothing here touches the
/// user's folders.
/// </summary>
public sealed class DataFolderRenameTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"jo3ba-rename-tests-{Guid.NewGuid():N}");
    private readonly string _local;
    private readonly string _roaming;
    private readonly IReadOnlyList<DataFolderRename.Pair> _pairs;

    public DataFolderRenameTests()
    {
        _local = Directory.CreateDirectory(Path.Combine(_root, "Local")).FullName;
        _roaming = Directory.CreateDirectory(Path.Combine(_root, "Roaming")).FullName;
        _pairs = DataFolderRename.Pairs(_local, _roaming);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string OldLocal => Path.Combine(_local, "Make-It-Offline");
    private string NewLocal => Path.Combine(_local, "Jo3ba");
    private string OldRoaming => Path.Combine(_roaming, "Make-It-Offline");
    private string NewRoaming => Path.Combine(_roaming, "Jo3ba");

    private void MakeOldInstall()
    {
        Directory.CreateDirectory(Path.Combine(OldLocal, "thumbnails"));
        File.WriteAllText(Path.Combine(OldLocal, "makeitoffline.db"), "library");
        File.WriteAllText(Path.Combine(OldLocal, "thumbnails", "a.jpg"), "picture");
        Directory.CreateDirectory(OldRoaming);
        File.WriteAllText(Path.Combine(OldRoaming, "settings.json"), "{}");
    }

    private DataFolderStart Run(bool holdsLock = true, bool oldAppRunning = false, Action<string, string>? move = null) =>
        DataFolderRename.Run(_pairs, holdsLock, () => oldAppRunning, move);

    [Fact]
    public void Run_WithoutOldFolders_UsesJo3baAndChangesNothing()
    {
        var result = Run();

        result.Layout.Should().Be(DataFolderLayout.New);
        result.Blocked.Should().BeFalse();
        Directory.Exists(NewLocal).Should().BeFalse();
        Directory.Exists(NewRoaming).Should().BeFalse();
    }

    [Fact]
    public void Run_RenamesBothFoldersWhole()
    {
        MakeOldInstall();

        var result = Run();

        result.Layout.Should().Be(DataFolderLayout.New);
        Directory.Exists(OldLocal).Should().BeFalse();
        Directory.Exists(OldRoaming).Should().BeFalse();
        File.ReadAllText(Path.Combine(NewLocal, "makeitoffline.db")).Should().Be("library");
        File.ReadAllText(Path.Combine(NewLocal, "thumbnails", "a.jpg")).Should().Be("picture");
        File.ReadAllText(Path.Combine(NewRoaming, "settings.json")).Should().Be("{}");
        File.Exists(Path.Combine(NewLocal, DataFolderRename.MarkerFileName)).Should().BeTrue();
        DataFolderRename.Resolve(_pairs).Should().Be(DataFolderLayout.New);
    }

    [Fact]
    public void Run_WhenOneRenameFails_RenamesTheOthersBackAndUsesTheOldFolders()
    {
        MakeOldInstall();
        void Move(string from, string to)
        {
            if (from == OldRoaming)
                throw new IOException("settings.json is open in another program");
            Directory.Move(from, to);
        }

        var result = Run(move: Move);

        result.Layout.Should().Be(DataFolderLayout.Old);
        result.Blocked.Should().BeFalse();
        File.ReadAllText(Path.Combine(OldLocal, "makeitoffline.db")).Should().Be("library");
        File.ReadAllText(Path.Combine(OldRoaming, "settings.json")).Should().Be("{}");
        Directory.Exists(NewLocal).Should().BeFalse();
        Directory.Exists(NewRoaming).Should().BeFalse();
        File.Exists(Path.Combine(OldLocal, DataFolderRename.MarkerFileName)).Should().BeFalse();
        File.Exists(Path.Combine(OldRoaming, DataFolderRename.MarkerFileName)).Should().BeFalse();
        DataFolderRename.Resolve(_pairs).Should().Be(DataFolderLayout.Old);
        result.Steps.Should().Contain(s => s.Warning && s.Text.Contains("next start tries again"));

        // The next start, with the file closed, renames both
        Run().Layout.Should().Be(DataFolderLayout.New);
        File.ReadAllText(Path.Combine(NewRoaming, "settings.json")).Should().Be("{}");
    }

    [Fact]
    public void Run_WhenARenameCannotBeUndone_StopsTheStart()
    {
        MakeOldInstall();
        void Move(string from, string to)
        {
            if (from == OldRoaming || from == NewLocal)
                throw new IOException("denied");
            Directory.Move(from, to);
        }

        var result = Run(move: Move);

        result.Blocked.Should().BeTrue();
        result.BlockedMessage.Should().Contain("Nothing was deleted");
        File.ReadAllText(Path.Combine(NewLocal, "makeitoffline.db")).Should().Be("library");
        File.ReadAllText(Path.Combine(OldRoaming, "settings.json")).Should().Be("{}");
    }

    [Fact]
    public void Run_WhenAJo3baFolderAlreadyHoldsFiles_MovesNothingAndUsesTheOldFolders()
    {
        MakeOldInstall();
        Directory.CreateDirectory(NewLocal);
        File.WriteAllText(Path.Combine(NewLocal, "jo3ba.db"), "other library");

        var result = Run();

        result.Layout.Should().Be(DataFolderLayout.Old);
        File.ReadAllText(Path.Combine(OldLocal, "makeitoffline.db")).Should().Be("library");
        File.ReadAllText(Path.Combine(NewLocal, "jo3ba.db")).Should().Be("other library");
        Directory.Exists(OldRoaming).Should().BeTrue();
        Directory.Exists(NewRoaming).Should().BeFalse("nothing moves when one folder cannot");
        result.Steps.Should().Contain(s => s.Warning && s.Text.Contains("hold files"));
    }

    [Fact]
    public void Run_RemovesAnEmptyJo3baFolderAndRenames()
    {
        MakeOldInstall();
        Directory.CreateDirectory(NewLocal);

        var result = Run();

        result.Layout.Should().Be(DataFolderLayout.New);
        File.ReadAllText(Path.Combine(NewLocal, "makeitoffline.db")).Should().Be("library");
    }

    [Fact]
    public void Run_WhileTheOldAppRuns_StopsAndChangesNothing()
    {
        MakeOldInstall();

        var result = Run(oldAppRunning: true);

        result.Blocked.Should().BeTrue();
        result.Layout.Should().Be(DataFolderLayout.Old);
        result.BlockedMessage.Should().Contain("MakeItOffline.Avalonia");
        Directory.Exists(OldLocal).Should().BeTrue();
        Directory.Exists(NewLocal).Should().BeFalse();
        File.Exists(Path.Combine(OldLocal, DataFolderRename.MarkerFileName)).Should().BeFalse();
    }

    [Fact]
    public void Run_WhileAnotherJo3baRuns_UsesTheOldFoldersAndRenamesNothing()
    {
        MakeOldInstall();

        var result = Run(holdsLock: false);

        result.Layout.Should().Be(DataFolderLayout.Old);
        result.Blocked.Should().BeFalse();
        Directory.Exists(OldLocal).Should().BeTrue();
        Directory.Exists(NewLocal).Should().BeFalse();
    }

    [Fact]
    public void Run_AfterACrashBetweenTheRenames_FinishesTheMove()
    {
        MakeOldInstall();
        File.WriteAllText(Path.Combine(OldLocal, DataFolderRename.MarkerFileName), "x");
        File.WriteAllText(Path.Combine(OldRoaming, DataFolderRename.MarkerFileName), "x");
        Directory.Move(OldLocal, NewLocal);

        var result = Run();

        result.Layout.Should().Be(DataFolderLayout.New);
        File.ReadAllText(Path.Combine(NewRoaming, "settings.json")).Should().Be("{}");
        Directory.Exists(OldRoaming).Should().BeFalse();
    }

    [Fact]
    public void Run_WhenTheOldAppMadeItsFolderAgainAfterTheMove_KeepsUsingJo3ba()
    {
        MakeOldInstall();
        Run().Layout.Should().Be(DataFolderLayout.New);
        Directory.CreateDirectory(OldLocal);
        File.WriteAllText(Path.Combine(OldLocal, "makeitoffline.db"), "empty library");

        var result = Run(oldAppRunning: true);

        result.Layout.Should().Be(DataFolderLayout.New);
        result.Blocked.Should().BeFalse();
        File.ReadAllText(Path.Combine(OldLocal, "makeitoffline.db")).Should().Be("empty library");
        DataFolderRename.Resolve(_pairs).Should().Be(DataFolderLayout.New);
    }

    [Fact]
    public void Undo_PutsTheOldNamesBackForARollback()
    {
        MakeOldInstall();
        Run();

        var lines = DataFolderRename.Undo(_pairs);

        lines.Should().HaveCount(2);
        File.ReadAllText(Path.Combine(OldLocal, "makeitoffline.db")).Should().Be("library");
        File.Exists(Path.Combine(OldLocal, DataFolderRename.MarkerFileName)).Should().BeFalse();
        DataFolderRename.Resolve(_pairs).Should().Be(DataFolderLayout.Old);
    }

    [Theory]
    [InlineData(@"C:\Users\a\AppData\Local\Make-It-Offline\thumbnails\x.jpg", @"C:\Users\a\AppData\Local\Jo3ba\thumbnails\x.jpg")]
    [InlineData(@"c:/users/A/appdata/local/make-it-offline/thumbnails/x.jpg", @"C:\Users\a\AppData\Local\Jo3ba\thumbnails\x.jpg")]
    [InlineData(@"C:\Users\a\AppData\Local\Make-It-Offline", @"C:\Users\a\AppData\Local\Jo3ba")]
    [InlineData(@"C:\Users\a\AppData\Local\Make-It-Offline\", @"C:\Users\a\AppData\Local\Jo3ba\")]
    [InlineData(@"C:\Users\a\AppData\Roaming\Make-It-Offline\databases.json", @"C:\Users\a\AppData\Roaming\Jo3ba\databases.json")]
    [InlineData(@"C:\Users\a\AppData\Local\Make-It-Offline2\x.db", @"C:\Users\a\AppData\Local\Make-It-Offline2\x.db")]
    [InlineData(@"C:\Users\a\Videos\Make-It-Offline\v.mp4", @"C:\Users\a\Videos\Make-It-Offline\v.mp4")]
    [InlineData("https://example.com/Make-It-Offline/x.jpg", "https://example.com/Make-It-Offline/x.jpg")]
    public void Map_OnWindows_IgnoresCaseAndSlashesAndNeedsTheWholeFolder(string stored, string expected)
    {
        var pairs = DataFolderRename.Pairs(@"C:\Users\a\AppData\Local", @"C:\Users\a\AppData\Roaming")
            .Select(p => new DataFolderRename.Pair(p.Old.Replace('/', '\\'), p.New.Replace('/', '\\')))
            .ToList();

        DataFolderRename.Map(stored, pairs, windows: true).Should().Be(expected);
    }

    [Theory]
    [InlineData("/home/a/.local/share/Make-It-Offline/thumbnails/x.jpg", "/home/a/.local/share/Jo3ba/thumbnails/x.jpg")]
    [InlineData("/home/a/.config/Make-It-Offline/settings.json", "/home/a/.config/Jo3ba/settings.json")]
    [InlineData("/home/a/.local/share/make-it-offline/x.jpg", "/home/a/.local/share/make-it-offline/x.jpg")]
    [InlineData("/home/a/.local/share/Make-It-Offline2/x.jpg", "/home/a/.local/share/Make-It-Offline2/x.jpg")]
    [InlineData(@"/home/a/.local/share/Make-It-Offline\x.jpg", @"/home/a/.local/share/Make-It-Offline\x.jpg")]
    public void Map_OnLinuxAndMac_IsExact(string stored, string expected)
    {
        var pairs = new List<DataFolderRename.Pair>
        {
            new("/home/a/.local/share/Make-It-Offline", "/home/a/.local/share/Jo3ba"),
            new("/home/a/.config/Make-It-Offline", "/home/a/.config/Jo3ba")
        };

        DataFolderRename.Map(stored, pairs, windows: false).Should().Be(expected);
    }

    [Fact]
    public void Map_LeavesEmptyValuesAlone()
    {
        DataFolderRename.Map(null, _pairs, windows: true).Should().BeNull();
        DataFolderRename.Map(string.Empty, _pairs, windows: false).Should().BeEmpty();
    }

    [Fact]
    public void Library_FromBeforeTheRename_ReadsPathsInTheJo3baFolderAndKeepsTheFileAsItIs()
    {
        // A library (or a backup of one, restored) from before the rename names the old folder
        AppPaths.UseLayout(AppPaths.LocalRoot, DataFolderLayout.New);
        var oldThumbnail = Path.Combine(AppPaths.LocalRoot, "Make-It-Offline", "thumbnails", "v.jpg");
        var oldResult = Path.Combine(AppPaths.LocalRoot, "Make-It-Offline", "translations", "v.ar.srt");
        var videoFile = Path.Combine(_root, "Videos", "Make-It-Offline", "v.mp4");

        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
            context.Videos.Add(new Video { Url = "https://example.com/v", Title = "v", ThumbnailFilePath = oldThumbnail, ThumbnailUrl = oldThumbnail, FilePath = videoFile });
            context.SaveChanges();
        }

        using (var context = new MakeItOfflineDbContext(options))
        {
            var video = context.Videos.AsNoTracking().Single();
            video.ThumbnailFilePath.Should().Be(Path.Combine(AppPaths.LocalRoot, "Jo3ba", "thumbnails", "v.jpg"));
            video.ThumbnailUrl.Should().Be(video.ThumbnailFilePath);
            video.FilePath.Should().Be(videoFile, "download folders are not data folders and never move");
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ThumbnailFilePath FROM Videos";
        command.ExecuteScalar().Should().Be(oldThumbnail, "the file is never rewritten for the rename");

        DataFolderRename.Map(oldResult, DataFolderRename.Pairs(AppPaths.LocalRoot, AppPaths.RoamingRoot), OperatingSystem.IsWindows())
            .Should().Be(Path.Combine(AppPaths.LocalRoot, "Jo3ba", "translations", "v.ar.srt"));
    }

    [Fact]
    public void LibraryBackups_MadeBeforeTheRename_AreStillFound()
    {
        AppPaths.UseLayout(AppPaths.LocalRoot, DataFolderLayout.New);
        var defaultPath = Path.Combine(_root, "data", "jo3ba.db");
        var library = Path.Combine(AppPaths.LocalRoot, "Jo3ba", "libraries", "films.db");
        var before = Path.Combine(AppPaths.LocalRoot, "Make-It-Offline", "libraries", "films.db");
        var oldBackups = Directory.CreateDirectory(Path.Combine(_root, "data", "library-backups", BackupService.LibraryBackupsKey(before))).FullName;

        BackupService.FolderFor(library, defaultPath).Should().Be(oldBackups);
    }

    [Fact]
    public void LibraryList_FromBeforeTheRename_OpensTheLibraryInTheJo3baFolder()
    {
        var registry = Path.Combine(_root, "databases.json");
        var defaultPath = Path.Combine(_root, "default", "jo3ba.db");
        var stored = Path.Combine(OldLocal, "libraries", "films.db");
        var moved = Path.Combine(NewLocal, "libraries", "films.db");
        Directory.CreateDirectory(Path.GetDirectoryName(moved)!);
        File.WriteAllText(moved, string.Empty);
        var now = DateTime.UtcNow;
        File.WriteAllText(registry, JsonSerializer.Serialize(new
        {
            ActiveId = "films",
            Profiles = new[] { new DatabaseProfile("films", "Films", stored, now, now) }
        }));

        var service = new DatabaseProfileService(registry, defaultPath, new TestLoggerService(),
            mapLegacyPath: path => DataFolderRename.Map(path, _pairs, OperatingSystem.IsWindows())!);

        service.GetActiveProfile().DatabasePath.Should().Be(moved);
        File.ReadAllText(registry).Should().Contain("Make-It-Offline", "the list is only read, not rewritten");
    }

    [Fact]
    public void Settings_FromBeforeTheRename_UseTheJo3baFolder()
    {
        var settings = new AppSettings
        {
            FFmpegPath = Path.Combine(OldLocal, "tools", "ffmpeg", "ffmpeg.exe"),
            DownloadFolder = Path.Combine(_root, "Videos", "Make-It-Offline")
        };
        settings.Download.DownloadArchivePath = Path.Combine(OldLocal, "archive.txt");

        settings.MapLegacyPaths(path => DataFolderRename.Map(path, _pairs, OperatingSystem.IsWindows())).Should().BeTrue();

        settings.FFmpegPath.Should().Be(Path.Combine(NewLocal, "tools", "ffmpeg", "ffmpeg.exe"));
        settings.Download.DownloadArchivePath.Should().Be(Path.Combine(NewLocal, "archive.txt"));
        settings.DownloadFolder.Should().Be(Path.Combine(_root, "Videos", "Make-It-Offline"));
    }

    [Fact]
    public void DownloadArchive_WithoutASetFile_UsesTheOneThatIsThere()
    {
        var data = Directory.CreateDirectory(NewLocal).FullName;
        var older = Directory.CreateDirectory(Path.Combine(_local, "MakeItOffline")).FullName;

        DownloadSettings.DefaultDownloadArchivePath(data, _local).Should().Be(Path.Combine(data, "download-archive.txt"));

        File.WriteAllText(Path.Combine(older, "download-archive.txt"), "youtube abc");
        DownloadSettings.DefaultDownloadArchivePath(data, _local).Should().Be(Path.Combine(older, "download-archive.txt"));

        File.WriteAllText(Path.Combine(data, "download-archive.txt"), "youtube def");
        DownloadSettings.DefaultDownloadArchivePath(data, _local).Should().Be(Path.Combine(data, "download-archive.txt"));
    }
}
