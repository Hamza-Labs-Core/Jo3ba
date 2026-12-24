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
using MakeItOffline.Tests.Fixtures;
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

    private DataFolderStart Run(
        bool holdsLock = true,
        bool oldAppRunning = false,
        Action<string, string>? move = null,
        bool updatePending = false,
        bool otherAppRunning = false) =>
        DataFolderRename.Run(_pairs, holdsLock, () => oldAppRunning, move, updatePending, () => otherAppRunning);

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

    private void MakeJo3baInstall()
    {
        Directory.CreateDirectory(NewLocal);
        File.WriteAllText(Path.Combine(NewLocal, "jo3ba.db"), "library");
        Directory.CreateDirectory(NewRoaming);
        File.WriteAllText(Path.Combine(NewRoaming, "settings.json"), "{}");
    }

    [Fact]
    public void Run_OnAJo3baInstallWithAStrayOldFolder_KeepsUsingJo3baAndLeavesTheOldFolderAlone()
    {
        // A fresh Jo3ba install with its library and settings; later something made Make-It-Offline/settings-backups
        MakeJo3baInstall();
        var stray = Directory.CreateDirectory(Path.Combine(OldRoaming, "settings-backups")).FullName;
        File.WriteAllText(Path.Combine(stray, "settings-1.json"), "{}");
        Directory.CreateDirectory(Path.Combine(OldLocal, "logs"));

        DataFolderRename.Resolve(_pairs).Should().Be(DataFolderLayout.New);
        var result = Run();

        result.Layout.Should().Be(DataFolderLayout.New);
        result.Blocked.Should().BeFalse();
        File.ReadAllText(Path.Combine(NewLocal, "jo3ba.db")).Should().Be("library");
        File.ReadAllText(Path.Combine(stray, "settings-1.json")).Should().Be("{}", "the stray folder is left as it is");
        File.Exists(Path.Combine(OldRoaming, DataFolderRename.MarkerFileName)).Should().BeFalse();
        result.Steps.Should().Contain(s => s.Warning && s.Text.Contains("holds no library or settings"));
    }

    [Fact]
    public void Run_OnAJo3baInstallWithAStrayOldFolder_KeepsUsingJo3baEvenDuringAnUpdate()
    {
        MakeJo3baInstall();
        Directory.CreateDirectory(Path.Combine(OldRoaming, "settings-backups"));

        Run(updatePending: true).Layout.Should().Be(DataFolderLayout.New);
        Run(holdsLock: false).Layout.Should().Be(DataFolderLayout.New);
    }

    [Theory]
    [InlineData("settings.json")]
    [InlineData("databases.json")]
    [InlineData("makeitoffline.db")]
    public void Run_WhenTheOldFolderHoldsRealData_NeverPrefersTheJo3baFolder(string file)
    {
        // Both hold data: which one is the library cannot be told, so nothing moves and the old folders stay in use
        MakeJo3baInstall();
        Directory.CreateDirectory(OldRoaming);
        File.WriteAllText(Path.Combine(OldRoaming, file), "{}");

        DataFolderRename.Resolve(_pairs).Should().Be(DataFolderLayout.Old);
        Run().Layout.Should().Be(DataFolderLayout.Old);
        File.Exists(Path.Combine(OldRoaming, file)).Should().BeTrue();
    }

    [Fact]
    public void HoldsData_CountsOnlyALibrarySettingsOrTheLibraryList()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "holds")).FullName;
        DataFolderRename.HoldsData(Path.Combine(_root, "missing")).Should().BeFalse();
        Directory.CreateDirectory(Path.Combine(folder, "settings-backups"));
        Directory.CreateDirectory(Path.Combine(folder, "thumbnails"));
        File.WriteAllText(Path.Combine(folder, "app-20260101.log"), "log");
        DataFolderRename.HoldsData(folder).Should().BeFalse();

        File.WriteAllText(Path.Combine(folder, "films.db"), "library");
        DataFolderRename.HoldsData(folder).Should().BeTrue();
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
    public void Run_OnAStartByTheUpdater_RenamesNothingAndALaterStartDoes()
    {
        // The update can still be rolled back to a version that only knows the old folders
        MakeOldInstall();
        var moves = 0;

        var result = Run(updatePending: true, move: (from, to) => { moves++; Directory.Move(from, to); });

        result.Layout.Should().Be(DataFolderLayout.Old);
        result.Blocked.Should().BeFalse();
        moves.Should().Be(0);
        Directory.Exists(NewLocal).Should().BeFalse();
        File.Exists(Path.Combine(OldLocal, DataFolderRename.MarkerFileName)).Should().BeFalse("nothing is started that a rollback would have to undo");
        DataFolderRename.Resolve(_pairs).Should().Be(DataFolderLayout.Old);

        // The next ordinary start, once the update is done
        var later = Run();

        later.Layout.Should().Be(DataFolderLayout.New);
        File.ReadAllText(Path.Combine(NewLocal, "makeitoffline.db")).Should().Be("library");
        File.ReadAllText(Path.Combine(NewRoaming, "settings.json")).Should().Be("{}");
    }

    [Fact]
    public void Run_OnAStartByTheUpdater_DoesNotWaitForTheOldApp()
    {
        MakeOldInstall();

        var result = DataFolderRename.Run(_pairs, holdsLock: true, () => throw new InvalidOperationException("not asked"), updatePending: true);

        result.Layout.Should().Be(DataFolderLayout.Old);
    }

    [Fact]
    public void Run_OnAStartByTheUpdaterAfterAnInterruptedMove_StopsAndFinishesNothing()
    {
        MakeOldInstall();
        File.WriteAllText(Path.Combine(OldLocal, DataFolderRename.MarkerFileName), "x");
        File.WriteAllText(Path.Combine(OldRoaming, DataFolderRename.MarkerFileName), "x");
        Directory.Move(OldLocal, NewLocal);

        var result = Run(updatePending: true);

        result.Blocked.Should().BeTrue();
        Directory.Exists(OldRoaming).Should().BeTrue();
        Directory.Exists(NewRoaming).Should().BeFalse();
    }

    [Fact]
    public void Run_WithTheLockWhileAnotherJo3baStillRuns_RenamesNothing()
    {
        // The Jo3ba that held the lock closed, but one started meanwhile (without the lock) still uses the old folders
        MakeOldInstall();

        var result = Run(holdsLock: true, otherAppRunning: true);

        result.Layout.Should().Be(DataFolderLayout.Old);
        result.Blocked.Should().BeFalse();
        Directory.Exists(OldLocal).Should().BeTrue();
        Directory.Exists(NewLocal).Should().BeFalse();
        File.Exists(Path.Combine(OldLocal, DataFolderRename.MarkerFileName)).Should().BeFalse();
    }

    [Fact]
    public void Run_WithoutOldFolders_NeedsNoChecks()
    {
        // A new install, or one already moved: no lock, no update and no other app changes anything
        var result = DataFolderRename.Run(_pairs, holdsLock: false, () => throw new InvalidOperationException("not asked"),
            updatePending: true, otherAppRunning: () => throw new InvalidOperationException("not asked"));

        result.Layout.Should().Be(DataFolderLayout.New);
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

        using var connection = TestDatabase.InMemory();
        connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
            context.Videos.Add(new Video { Url = "https://example.com/v", Title = "v", ThumbnailFilePath = oldThumbnail, ThumbnailUrl = oldThumbnail, FilePath = videoFile });
            context.RedownloadCopies.Add(new RedownloadCopy { VideoId = 1, FilePath = oldResult, UnsavedFiles = oldThumbnail + "\n" + videoFile });
            context.SaveChanges();
        }

        using (var context = new MakeItOfflineDbContext(options))
        {
            var video = context.Videos.AsNoTracking().Single();
            video.ThumbnailFilePath.Should().Be(Path.Combine(AppPaths.LocalRoot, "Jo3ba", "thumbnails", "v.jpg"));
            video.ThumbnailUrl.Should().Be(video.ThumbnailFilePath);
            video.FilePath.Should().Be(videoFile, "download folders are not data folders and never move");
            var copy = context.RedownloadCopies.AsNoTracking().Single();
            copy.FilePath.Should().Be(Path.Combine(AppPaths.LocalRoot, "Jo3ba", "translations", "v.ar.srt"));
            copy.UnsavedFiles.Should().Be(video.ThumbnailFilePath + "\n" + videoFile);
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ThumbnailFilePath FROM Videos";
        command.ExecuteScalar().Should().Be(oldThumbnail, "the file is never rewritten for the rename");

        DataFolderRename.Map(oldResult, DataFolderRename.Pairs(AppPaths.LocalRoot, AppPaths.RoamingRoot), OperatingSystem.IsWindows())
            .Should().Be(Path.Combine(AppPaths.LocalRoot, "Jo3ba", "translations", "v.ar.srt"));
    }

    [Fact]
    public void Library_FromBeforeTheRename_IsFoundByComparingTheMappedPathInMemory()
    {
        // Query parameters are not mapped: SQL narrows the rows down by file name, the paths are compared in memory
        AppPaths.UseLayout(AppPaths.LocalRoot, DataFolderLayout.New);
        var stored = Path.Combine(AppPaths.LocalRoot, "Make-It-Offline", "clips", "v.mp4");
        var current = Path.Combine(AppPaths.LocalRoot, "Jo3ba", "clips", "v.mp4");

        using var connection = TestDatabase.InMemory();
        connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(connection.ConnectionString).Options;
        using var context = new MakeItOfflineDbContext(options);
        context.Database.EnsureCreated();
        context.Videos.Add(new Video { Url = "https://example.com/v", Title = "v", FilePath = stored });
        context.SaveChanges();
        context.ChangeTracker.Clear();

        var path = context.Videos.AsNoTracking().Single().FilePath;
        path.Should().Be(current);

        // The parameter is compared as given: the mapped path alone misses the row in SQL
        context.Videos.Count(v => v.FilePath == path).Should().Be(0);
        var pattern = AppPaths.FileNameLikePattern("v.mp4");
        context.Videos.AsNoTracking().Where(v => EF.Functions.Like(v.FilePath!, pattern, AppPaths.LikeEscape)).AsEnumerable()
            .Count(v => AppPaths.SameStoredPath(v.FilePath, current)).Should().Be(1);
    }

    [Theory]
    [InlineData(@"C:\Users\u\AppData\Local\Jo3ba\clips\v.mp4", @"C:\Users\u\AppData\Local\Jo3ba\clips\v.mp4", true)]
    [InlineData(@"c:/users/U/appdata/local/JO3BA/Clips/V.MP4", @"C:\Users\u\AppData\Local\Jo3ba\clips\v.mp4", true)]
    [InlineData(@"C:\Users\u\Videos\clips\v.mp4\", @"C:\Users\u\Videos\clips\v.mp4", true)]
    [InlineData(@"C:\", "C:/", true)]
    [InlineData(@"C:\Users\u\Videos\clips\v2.mp4", @"C:\Users\u\Videos\clips\v.mp4", false)]
    [InlineData(null, @"C:\v.mp4", false)]
    [InlineData("", "", false)]
    public void SameStoredPath_OnWindows_IgnoresCaseAndSlashes(string? stored, string path, bool same)
    {
        AppPaths.SameStoredPath(stored, path, windows: true).Should().Be(same);
    }

    [Theory]
    [InlineData("/home/u/Videos/v.mp4", "/home/u/Videos/v.mp4", true)]
    [InlineData("/home/u/Videos/V.mp4", "/home/u/Videos/v.mp4", false)]
    [InlineData("/home/u/Videos/v.mp4", @"\home\u\Videos\v.mp4", false)]
    public void SameStoredPath_OnLinuxAndMac_IsExact(string stored, string path, bool same)
    {
        AppPaths.SameStoredPath(stored, path, windows: false).Should().Be(same);
    }

    [Fact]
    public void FileNameLikePattern_EscapesTheWildcards()
    {
        AppPaths.FileNameLikePattern("50%_off [x].mp4").Should().Be(@"%50\%\_off [x].mp4");
        AppPaths.FileNameOf("C:/a\\b/c.mp4", windows: true).Should().Be("c.mp4");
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
            Profiles = new[] { new DatabaseProfile("films", "Films", stored, now, now, Path.Combine(OldLocal, "downloads")) }
        }));

        var service = new DatabaseProfileService(registry, defaultPath, new TestLoggerService(),
            mapLegacyPath: path => DataFolderRename.Map(path, _pairs, OperatingSystem.IsWindows())!);

        service.GetActiveProfile().DatabasePath.Should().Be(moved);
        service.GetActiveProfile().DownloadFolder.Should().Be(Path.Combine(NewLocal, "downloads"));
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
    public void Settings_FromBeforeTheRename_MapEveryProgramPath()
    {
        var settings = new AppSettings
        {
            ExternalPlayerPath = Path.Combine(OldLocal, "tools", "mpv", "mpv.exe"),
            YtDlpPath = Path.Combine(OldLocal, "tools", "yt-dlp"),
        };
        settings.Download.ExternalDownloader = Path.Combine(OldLocal, "tools", "aria2c");
        settings.Download.Aria2Path = Path.Combine(OldLocal, "tools", "aria2c");
        settings.Download.StreamlinkPath = Path.Combine(OldLocal, "tools", "streamlink");
        settings.Livestreams.AlarmSoundFile = Path.Combine(OldLocal, "sounds", "alarm.wav");

        settings.MapLegacyPaths(path => DataFolderRename.Map(path, _pairs, OperatingSystem.IsWindows())).Should().BeTrue();

        settings.ExternalPlayerPath.Should().Be(Path.Combine(NewLocal, "tools", "mpv", "mpv.exe"));
        settings.Livestreams.AlarmSoundFile.Should().Be(Path.Combine(NewLocal, "sounds", "alarm.wav"));
        settings.YtDlpPath.Should().Be(Path.Combine(NewLocal, "tools", "yt-dlp"));
        settings.Download.ExternalDownloader.Should().Be(Path.Combine(NewLocal, "tools", "aria2c"));
        settings.Download.Aria2Path.Should().Be(Path.Combine(NewLocal, "tools", "aria2c"));
        settings.Download.StreamlinkPath.Should().Be(Path.Combine(NewLocal, "tools", "streamlink"));
    }

    [Fact]
    public void Settings_ProgramNamesThatAreNotPaths_StayAsTheyAre()
    {
        var settings = new AppSettings { ExternalPlayerPath = "mpv" };
        settings.Download.ExternalDownloader = "aria2c";

        settings.MapLegacyPaths(path => DataFolderRename.Map(path, _pairs, OperatingSystem.IsWindows())).Should().BeFalse();

        settings.ExternalPlayerPath.Should().Be("mpv");
        settings.Download.ExternalDownloader.Should().Be("aria2c");
    }

    [Fact]
    public void DownloadProfile_FromBeforeTheRename_ReadsItsProgramPathsInTheJo3baFolder()
    {
        AppPaths.UseLayout(AppPaths.LocalRoot, DataFolderLayout.New);
        var oldTools = Path.Combine(AppPaths.LocalRoot, "Make-It-Offline", "tools");
        var newTools = Path.Combine(AppPaths.LocalRoot, "Jo3ba", "tools");

        using var connection = TestDatabase.InMemory();
        connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
            context.DownloadProfiles.Add(new DownloadProfile
            {
                Name = "Old tools",
                ExternalDownloader = Path.Combine(oldTools, "aria2c"),
                Aria2Path = Path.Combine(oldTools, "aria2c"),
                StreamlinkPath = Path.Combine(oldTools, "streamlink"),
            });
            context.SaveChanges();
        }

        using (var context = new MakeItOfflineDbContext(options))
        {
            var profile = context.DownloadProfiles.AsNoTracking().Single(p => p.Name == "Old tools");
            profile.ExternalDownloader.Should().Be(Path.Combine(newTools, "aria2c"));
            profile.Aria2Path.Should().Be(Path.Combine(newTools, "aria2c"));
            profile.StreamlinkPath.Should().Be(Path.Combine(newTools, "streamlink"));
        }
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
