using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Moving the data of an install from before the rename to the Jo3ba folders. Every test has its own folders in the
/// temp folder; none touches the shared test data root or the user's folders.
/// </summary>
public sealed class DataFolderMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"jo3ba-migration-{Guid.NewGuid():N}");

    private string Local => Path.Combine(_root, "Local");
    private string Roaming => Path.Combine(_root, "Roaming");
    private string Videos => Path.Combine(_root, "Videos");
    private string OldLocal => Path.Combine(Local, "Make-It-Offline");
    private string OldRoaming => Path.Combine(Roaming, "Make-It-Offline");
    private string NewLocal => Path.Combine(Local, "Jo3ba");
    private string NewRoaming => Path.Combine(Roaming, "Jo3ba");

    public DataFolderMigrationTests()
    {
        Directory.CreateDirectory(Local);
        Directory.CreateDirectory(Roaming);
        Directory.CreateDirectory(Videos);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // A temp folder left behind does no harm
        }
    }

    private DataFolderMigration Migration(Action<string, string>? move = null, Action<string, string>? copy = null,
        Func<bool>? legacyRunning = null, Action? beforeRewrite = null, TimeSpan? lockWait = null) => new(Local, Roaming, Videos)
        {
            MoveDirectory = move ?? Directory.Move,
            CopyFile = copy ?? ((source, target) => File.Copy(source, target)),
            IsLegacyAppRunning = legacyRunning ?? (() => false),
            BeforeRewrite = beforeRewrite,
            RenameAttempts = 2,
            RetryDelay = TimeSpan.Zero,
            LegacyAppWait = TimeSpan.Zero,
            LockWait = lockWait ?? TimeSpan.FromSeconds(30)
        };

    private static readonly Action<string, string> RenameFails = (_, _) => throw new IOException("A file is open");

    private string Journal => Path.Combine(Local, DataFolderMigration.JournalFileName);

    private static string Steps(DataFolderMigrationReport report) => string.Join("\n", report.Steps.Select(s => s.Text));

    private string RegisteredDatabase() =>
        ReadJson(Path.Combine(AppPaths.ResolveDataFolder(Roaming), "databases.json"))["Profiles"]![0]!["DatabasePath"]!.GetValue<string>();

    /// <summary>An install from before the rename: settings, registry, database, logs and a cached avatar.</summary>
    private void CreateOldInstall(string? downloadFolder = "D:/Videos/Library")
    {
        Directory.CreateDirectory(Path.Combine(OldLocal, "logs"));
        Directory.CreateDirectory(Path.Combine(OldLocal, "thumbnails", "channels"));
        Directory.CreateDirectory(Path.Combine(OldLocal, "backups"));
        File.WriteAllText(Path.Combine(OldLocal, "logs", "makeitoffline-20261201.log"), "log line");
        File.WriteAllText(Path.Combine(OldLocal, "thumbnails", "channels", "channel-a-avatar.jpg"), "jpg");
        File.WriteAllText(Path.Combine(OldLocal, "backups", "makeitoffline-20261201-100000-manual.db"), "backup");
        CreateDatabase(Path.Combine(OldLocal, "makeitoffline.db"),
            Path.Combine(OldLocal, "thumbnails", "channels", "channel-a-avatar.jpg"));

        Directory.CreateDirectory(OldRoaming);
        var settings = new JsonObject
        {
            ["Download"] = new JsonObject
            {
                ["FfmpegPath"] = Path.Combine(OldLocal, "tools", "ffmpeg", "ffmpeg.exe"),
                ["DownloadArchivePath"] = Path.Combine(OldLocal + "-not-the-same", "archive.txt")
            },
            ["Theme"] = "Dark"
        };
        if (downloadFolder != null)
            settings["DownloadFolder"] = downloadFolder;
        File.WriteAllText(Path.Combine(OldRoaming, "settings.json"), settings.ToJsonString());
        File.WriteAllText(Path.Combine(OldRoaming, "databases.json"), new JsonObject
        {
            ["ActiveId"] = "default",
            ["Profiles"] = new JsonArray(new JsonObject
            {
                ["Id"] = "default",
                ["Name"] = "Default Library",
                ["DatabasePath"] = Path.Combine(OldLocal, "makeitoffline.db")
            })
        }.ToJsonString());
    }

    /// <summary>A small library with the real path columns, and text columns that only look like paths.</summary>
    private static void CreateDatabase(string path, string avatar)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "CREATE TABLE Channels (Id INTEGER PRIMARY KEY, Name TEXT, Description TEXT, ThumbnailFilePath TEXT, Subscribers INTEGER);" +
            "INSERT INTO Channels (Name, Description, ThumbnailFilePath, Subscribers) VALUES ('A', $avatar, $avatar, 5);" +
            "INSERT INTO Channels (Name, Description, ThumbnailFilePath, Subscribers) VALUES ('B', NULL, 'D:/Videos/elsewhere.jpg', 7);" +
            "CREATE TABLE Videos (Id INTEGER PRIMARY KEY, Title TEXT, Description TEXT, FilePath TEXT);" +
            "INSERT INTO Videos (Title, Description, FilePath) VALUES ($avatar, $avatar, $avatar);" +
            "CREATE VIRTUAL TABLE Search USING fts5(Title);" +
            "INSERT INTO Search (Title) VALUES ($avatar);";
        command.Parameters.AddWithValue("$avatar", avatar);
        command.ExecuteNonQuery();
    }

    private static string[] Avatars(string path) => Column(path, "SELECT ThumbnailFilePath FROM Channels ORDER BY Id");

    private static string[] Column(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var values = new System.Collections.Generic.List<string>();
        while (reader.Read())
            values.Add(reader.GetString(0));
        return values.ToArray();
    }

    private static JsonNode ReadJson(string path) => JsonNode.Parse(File.ReadAllText(path))!;

    [Fact]
    public void Run_OnANewInstall_DoesNothing()
    {
        var report = Migration().Run();

        report.Steps.Should().BeEmpty();
        Directory.Exists(NewLocal).Should().BeFalse();
        Directory.Exists(NewRoaming).Should().BeFalse();
        AppPaths.ResolveDataFolder(Local).Should().Be(NewLocal);
    }

    [Fact]
    public void Run_MovesBothFolders_AndChangesThePathsThatPointIntoThem()
    {
        CreateOldInstall();

        var report = Migration().Run();

        report.HasWarnings.Should().BeFalse(string.Join("\n", report.Steps.Select(s => s.Text)));
        Directory.Exists(OldLocal).Should().BeFalse();
        Directory.Exists(OldRoaming).Should().BeFalse();
        File.ReadAllText(Path.Combine(NewLocal, "logs", "makeitoffline-20261201.log")).Should().Be("log line");
        File.Exists(Path.Combine(NewLocal, "backups", "makeitoffline-20261201-100000-manual.db")).Should().BeTrue();
        AppPaths.ResolveDataFolder(Local).Should().Be(NewLocal);
        AppPaths.ResolveDataFolder(Roaming).Should().Be(NewRoaming);

        // The database keeps its name, and the default library is found under it
        AppPaths.DefaultDatabaseIn(NewLocal).Should().Be(Path.Combine(NewLocal, "makeitoffline.db"));
        ReadJson(Path.Combine(NewRoaming, "databases.json"))["Profiles"]![0]!["DatabasePath"]!.GetValue<string>()
            .Should().Be(Path.Combine(NewLocal, "makeitoffline.db"));

        var settings = ReadJson(Path.Combine(NewRoaming, "settings.json"));
        settings["Download"]!["FfmpegPath"]!.GetValue<string>().Should().Be(Path.Combine(NewLocal, "tools", "ffmpeg", "ffmpeg.exe"));
        settings["Download"]!["DownloadArchivePath"]!.GetValue<string>().Should().Be(Path.Combine(OldLocal + "-not-the-same", "archive.txt"));
        settings["DownloadFolder"]!.GetValue<string>().Should().Be("D:/Videos/Library");
        settings["Theme"]!.GetValue<string>().Should().Be("Dark");
        File.Exists(Path.Combine(NewRoaming, "settings.json" + DataFolderMigration.SettingsBackupSuffix)).Should().BeTrue();

        Avatars(Path.Combine(NewLocal, "makeitoffline.db")).Should().Equal(
            Path.Combine(NewLocal, "thumbnails", "channels", "channel-a-avatar.jpg"), "D:/Videos/elsewhere.jpg");
    }

    [Fact]
    public void Run_WhenTheFolderCannotBeRenamed_CopiesIt_AndLeavesTheOldOneWithANote()
    {
        CreateOldInstall();

        var report = Migration(move: RenameFails).Run();

        report.HasWarnings.Should().BeFalse(Steps(report));
        File.ReadAllText(Path.Combine(NewLocal, "logs", "makeitoffline-20261201.log")).Should().Be("log line");
        File.Exists(Path.Combine(OldLocal, "logs", "makeitoffline-20261201.log")).Should().BeTrue();
        File.ReadAllText(Path.Combine(OldLocal, DataFolderMigration.MovedNoteFileName)).Should().Contain(NewLocal);
        Directory.EnumerateDirectories(Local, "Jo3ba.partial-*").Should().BeEmpty();
        File.Exists(Path.Combine(NewLocal, ".jo3ba-migration-staging")).Should().BeFalse();
        File.Exists(Journal).Should().BeFalse();
        AppPaths.ResolveDataFolder(Local).Should().Be(NewLocal);

        // The old folder keeps its paths; the copy has the new ones
        Avatars(Path.Combine(OldLocal, "makeitoffline.db"))[0].Should().StartWith(OldLocal);
        Avatars(Path.Combine(NewLocal, "makeitoffline.db"))[0].Should().StartWith(NewLocal);

        // The next start leaves the copied folder alone
        Migration(move: RenameFails).Run().Steps.Should().BeEmpty();
    }

    [Fact]
    public void Run_WhenTheFolderCanNeitherBeRenamedNorCopied_KeepsUsingTheOldFolder()
    {
        CreateOldInstall();
        var settingsBefore = File.ReadAllText(Path.Combine(OldRoaming, "settings.json"));

        var report = Migration(
            move: RenameFails,
            copy: (source, target) =>
            {
                if (source.EndsWith(".db", StringComparison.Ordinal))
                    throw new IOException("The database is locked");
                File.Copy(source, target);
            }).Run();

        report.HasWarnings.Should().BeTrue();
        report.Steps.Should().Contain(s => s.Warning && s.Text.Contains("Keeping the data in"));
        Directory.Exists(NewLocal).Should().BeFalse();
        Directory.EnumerateDirectories(Local, "Jo3ba.partial-*").Should().BeEmpty();
        File.Exists(Path.Combine(OldLocal, DataFolderMigration.MovedNoteFileName)).Should().BeFalse();
        AppPaths.ResolveDataFolder(Local).Should().Be(OldLocal);
        AppPaths.DefaultDatabaseIn(AppPaths.ResolveDataFolder(Local)).Should().Be(Path.Combine(OldLocal, "makeitoffline.db"));

        // Roaming moved on its own (its settings point into the old local folder, which did not move)
        AppPaths.ResolveDataFolder(Roaming).Should().Be(NewRoaming);
        File.ReadAllText(Path.Combine(NewRoaming, "settings.json")).Should().Be(settingsBefore);
    }

    [Fact]
    public void Run_WhenACopiedFileDiffers_ThrowsAwayTheCopy()
    {
        CreateOldInstall();

        var report = Migration(
            move: RenameFails,
            copy: (source, target) => File.WriteAllText(target, source.EndsWith(".db", StringComparison.Ordinal) ? "changed" : File.ReadAllText(source))).Run();

        report.Steps.Should().Contain(s => s.Warning && s.Text.Contains("not the same"));
        Directory.Exists(NewLocal).Should().BeFalse();
        Directory.EnumerateDirectories(Local, "Jo3ba.partial-*").Should().BeEmpty();
        AppPaths.ResolveDataFolder(Local).Should().Be(OldLocal);
    }

    [Fact]
    public void Run_WhenTheAppFromBeforeTheRenameStillRuns_StopsTheStartAndMovesNothing()
    {
        CreateOldInstall();

        var report = Migration(legacyRunning: () => true).Run();

        report.Blocked.Should().BeTrue();
        report.BlockedMessage.Should().Contain("Close it");
        Directory.Exists(OldLocal).Should().BeTrue();
        File.Exists(Journal).Should().BeFalse();
        Directory.Exists(NewLocal).Should().BeFalse();
        Directory.Exists(NewRoaming).Should().BeFalse();
    }

    [Fact]
    public void Run_MovesTheFFmpegAndArchiveFolder_IntoTheNewFolder()
    {
        CreateOldInstall();
        var older = Path.Combine(Local, "MakeItOffline");
        Directory.CreateDirectory(Path.Combine(older, "tools", "ffmpeg"));
        File.WriteAllText(Path.Combine(older, "tools", "ffmpeg", "ffmpeg.exe"), "ffmpeg");
        File.WriteAllText(Path.Combine(older, "download-archive.txt"), "youtube abc");
        var settingsFile = Path.Combine(OldRoaming, "settings.json");
        var settings = ReadJson(settingsFile);
        settings["Download"]!["FfmpegPath"] = Path.Combine(older, "tools", "ffmpeg", "ffmpeg.exe");
        File.WriteAllText(settingsFile, settings.ToJsonString());

        var report = Migration().Run();

        report.HasWarnings.Should().BeFalse(string.Join("\n", report.Steps.Select(s => s.Text)));
        Directory.Exists(older).Should().BeFalse();
        File.ReadAllText(Path.Combine(NewLocal, "download-archive.txt")).Should().Be("youtube abc");
        File.ReadAllText(Path.Combine(NewLocal, "tools", "ffmpeg", "ffmpeg.exe")).Should().Be("ffmpeg");
        ReadJson(Path.Combine(NewRoaming, "settings.json"))["Download"]!["FfmpegPath"]!.GetValue<string>()
            .Should().Be(Path.Combine(NewLocal, "tools", "ffmpeg", "ffmpeg.exe"));
    }

    [Fact]
    public void Run_WhenAJo3baFolderWithDataExists_MovesNothing_AndKeepsUsingTheOldFolders()
    {
        CreateOldInstall();
        Directory.CreateDirectory(Path.Combine(OldLocal, "keys"));
        File.WriteAllText(Path.Combine(OldLocal, "keys", "credentials.key"), "old key");
        Directory.CreateDirectory(Path.Combine(NewLocal, "keys"));
        Directory.CreateDirectory(Path.Combine(NewLocal, "vpn"));
        File.WriteAllText(Path.Combine(NewLocal, "keys", "credentials.key"), "other key");
        File.WriteAllText(Path.Combine(NewLocal, "vpn", "wg0.conf"), "other vpn");
        var settingsBefore = File.ReadAllText(Path.Combine(OldRoaming, "settings.json"));

        var report = Migration().Run();

        report.Blocked.Should().BeFalse();
        report.Steps.Should().Contain(s => s.Warning && s.Text.Contains("keeps using"));
        File.ReadAllText(Path.Combine(OldLocal, "keys", "credentials.key")).Should().Be("old key");
        File.ReadAllText(Path.Combine(NewLocal, "keys", "credentials.key")).Should().Be("other key");
        File.ReadAllText(Path.Combine(NewLocal, "vpn", "wg0.conf")).Should().Be("other vpn");
        File.Exists(Path.Combine(OldLocal, "makeitoffline.db")).Should().BeTrue();
        File.Exists(Path.Combine(NewLocal, "makeitoffline.db")).Should().BeFalse();
        File.Exists(Path.Combine(OldLocal, DataFolderMigration.MovedNoteFileName)).Should().BeFalse();
        Directory.Exists(NewRoaming).Should().BeFalse("nothing moves when one folder cannot");
        File.ReadAllText(Path.Combine(OldRoaming, "settings.json")).Should().Be(settingsBefore);

        // Both roots keep the old folders, so the app never mixes the two
        AppPaths.ResolveDataFolder(Local).Should().Be(OldLocal);
        AppPaths.ResolveDataFolder(Roaming).Should().Be(OldRoaming);
    }

    [Fact]
    public void Run_WhenAnEmptyJo3baFolderExists_RemovesItAndMoves()
    {
        CreateOldInstall();
        Directory.CreateDirectory(NewLocal);

        var report = Migration().Run();

        report.HasWarnings.Should().BeFalse(Steps(report));
        Directory.Exists(OldLocal).Should().BeFalse();
        File.Exists(Path.Combine(NewLocal, "makeitoffline.db")).Should().BeTrue();
    }

    [Fact]
    public void Run_AfterACrashBetweenTheMovesAndTheRegistry_FinishesOnTheNextStart()
    {
        CreateOldInstall();

        var crashed = () => Migration(beforeRewrite: () => throw new IOException("The disk is full")).Run();

        crashed.Should().Throw<IOException>();
        Directory.Exists(OldLocal).Should().BeFalse();
        Directory.Exists(OldRoaming).Should().BeFalse();
        File.Exists(Journal).Should().BeTrue();
        RegisteredDatabase().Should().Be(Path.Combine(OldLocal, "makeitoffline.db"), "the crash came before the registry");

        // Nothing is left to move, but the journal says the paths are not changed yet
        var report = Migration().Run();

        report.HasWarnings.Should().BeFalse(Steps(report));
        RegisteredDatabase().Should().Be(Path.Combine(NewLocal, "makeitoffline.db"));
        Avatars(Path.Combine(NewLocal, "makeitoffline.db"))[0].Should().StartWith(NewLocal);
        File.Exists(Journal).Should().BeFalse();
        File.ReadAllText(Path.Combine(NewRoaming, "settings.json" + DataFolderMigration.SettingsBackupSuffix))
            .Should().Contain("Make-It-Offline", "the backup keeps the file from before the rename");
    }

    [Fact]
    public void Run_AfterACrashBetweenTheTwoFolders_MovesTheOtherOneOnTheNextStart()
    {
        CreateOldInstall();
        var moves = 0;

        var crashed = () => Migration(move: (source, target) =>
        {
            if (++moves == 2)
                throw new InvalidOperationException("The power went off");
            Directory.Move(source, target);
        }).Run();

        crashed.Should().Throw<InvalidOperationException>();
        Directory.Exists(NewLocal).Should().BeTrue();
        Directory.Exists(OldRoaming).Should().BeTrue();

        var report = Migration().Run();

        report.HasWarnings.Should().BeFalse(Steps(report));
        Directory.Exists(OldRoaming).Should().BeFalse();
        RegisteredDatabase().Should().Be(Path.Combine(NewLocal, "makeitoffline.db"));
        File.Exists(Journal).Should().BeFalse();
    }

    [Fact]
    public void DatabaseProfileService_WhenTheRegistryStillNamesTheOldFolder_OpensTheLibraryInTheNewOne()
    {
        var oldDatabase = Path.Combine(OldLocal, "makeitoffline.db");
        var newDatabase = Path.Combine(NewLocal, "makeitoffline.db");
        Directory.CreateDirectory(NewLocal);
        Directory.CreateDirectory(NewRoaming);
        File.WriteAllText(newDatabase, "library");
        var registry = Path.Combine(NewRoaming, "databases.json");
        File.WriteAllText(registry, new JsonObject
        {
            ["ActiveId"] = "default",
            ["Profiles"] = new JsonArray(new JsonObject
            {
                ["Id"] = "default",
                ["Name"] = "Default Library",
                ["DatabasePath"] = oldDatabase,
                ["CreatedAtUtc"] = "2026-01-01T00:00:00Z",
                ["LastUsedAtUtc"] = "2026-01-01T00:00:00Z"
            })
        }.ToJsonString());

        var service = new DatabaseProfileService(registry, newDatabase, new TestLoggerService(), dataRoots: [Local, Roaming]);

        service.GetActiveProfile().DatabasePath.Should().Be(newDatabase);
        ReadJson(registry)["Profiles"]![0]!["DatabasePath"]!.GetValue<string>().Should().Be(newDatabase);
        DataFolderMigration.MovedPath(Path.Combine(OldLocal, "missing.db"), [Local]).Should().BeNull();
    }

    [Fact]
    public void Run_WhenTheWalFileIsLocked_MovesNothingOfThatFolder()
    {
        CreateOldInstall();
        File.WriteAllText(Path.Combine(OldLocal, "makeitoffline.db-wal"), "wal");
        File.WriteAllText(Path.Combine(OldLocal, "makeitoffline.db-shm"), "shm");

        var report = Migration(move: RenameFails, copy: (source, target) =>
        {
            if (source.EndsWith("-wal", StringComparison.Ordinal))
                throw new IOException("The file is locked");
            File.Copy(source, target);
        }).Run();

        report.Steps.Should().Contain(s => s.Warning && s.Text.Contains("Keeping the data in"));
        Directory.Exists(NewLocal).Should().BeFalse();
        Directory.EnumerateDirectories(Local, "Jo3ba.partial-*").Should().BeEmpty();
        File.Exists(Path.Combine(OldLocal, "makeitoffline.db")).Should().BeTrue();
        File.ReadAllText(Path.Combine(OldLocal, "makeitoffline.db-wal")).Should().Be("wal");
        File.Exists(Path.Combine(OldLocal, DataFolderMigration.MovedNoteFileName)).Should().BeFalse();
        AppPaths.ResolveDataFolder(Local).Should().Be(OldLocal);
        File.Exists(Journal).Should().BeTrue("the next start tries again");
    }

    [Fact]
    public void Run_LeavesStagingFoldersItDidNotMake()
    {
        CreateOldInstall();
        var foreign = Path.Combine(Local, "Jo3ba.partial-someone-else");
        Directory.CreateDirectory(foreign);
        File.WriteAllText(Path.Combine(foreign, "important.txt"), "keep");
        var own = Path.Combine(Local, "Jo3ba.partial-0123456789abcdef");
        Directory.CreateDirectory(own);
        File.WriteAllText(Path.Combine(own, ".jo3ba-migration-staging"), "marker");
        var plain = NewLocal + ".partial";
        Directory.CreateDirectory(plain);
        File.WriteAllText(Path.Combine(plain, "important.txt"), "keep");

        // The copy fails, so the migration cleans up after itself
        Migration(move: RenameFails, copy: (_, _) => throw new IOException("The disk is full")).Run();

        File.ReadAllText(Path.Combine(foreign, "important.txt")).Should().Be("keep");
        File.ReadAllText(Path.Combine(plain, "important.txt")).Should().Be("keep");
        Directory.Exists(own).Should().BeFalse();
        Directory.EnumerateDirectories(Local, "Jo3ba.partial-*").Should().Equal(foreign);
    }

    [Fact]
    public void Run_WhenCopying_LeavesTheLoginFilesOut_AndRemovesThemFromTheOldFolder()
    {
        CreateOldInstall();
        var logins = Path.Combine(OldLocal, "temp", "logins", "download-1");
        Directory.CreateDirectory(logins);
        File.WriteAllText(Path.Combine(logins, "yt-dlp.conf"), "--password 'secret'");
        Directory.CreateDirectory(Path.Combine(OldLocal, "temp", "other"));
        File.WriteAllText(Path.Combine(OldLocal, "temp", "other", "keep.txt"), "keep");

        var report = Migration(move: RenameFails).Run();

        report.HasWarnings.Should().BeFalse(Steps(report));
        Directory.Exists(Path.Combine(NewLocal, "temp", "logins")).Should().BeFalse();
        File.ReadAllText(Path.Combine(NewLocal, "temp", "other", "keep.txt")).Should().Be("keep");
        Directory.Exists(Path.Combine(OldLocal, "temp", "logins")).Should().BeFalse();
        File.Exists(Path.Combine(OldLocal, DataFolderMigration.MovedNoteFileName)).Should().BeTrue();
    }

    [Fact]
    public void RemoveAbandonedLegacyFiles_OnlyRemovesTheLoginFilesOfACopiedOldFolder()
    {
        var logins = Path.Combine(OldLocal, "temp", "logins", "download-1");
        Directory.CreateDirectory(logins);
        File.WriteAllText(Path.Combine(logins, "yt-dlp.conf"), "--password 'secret'");

        // Still in use: the old folder holds the data
        LoginConfigFiles.RemoveAbandonedLegacyFiles(Local).Should().Be(0);
        Directory.Exists(logins).Should().BeTrue();

        File.WriteAllText(Path.Combine(OldLocal, DataFolderMigration.MovedNoteFileName), "copied");
        LoginConfigFiles.RemoveAbandonedLegacyFiles(Local).Should().Be(1);
        Directory.Exists(Path.Combine(OldLocal, "temp", "logins")).Should().BeFalse();
    }

    [Fact]
    public void Run_ChangesOnlyThePathColumns_NotTitlesOrDescriptions()
    {
        CreateOldInstall();
        var avatar = Path.Combine(OldLocal, "thumbnails", "channels", "channel-a-avatar.jpg");

        Migration().Run();

        var database = Path.Combine(NewLocal, "makeitoffline.db");
        var moved = Path.Combine(NewLocal, "thumbnails", "channels", "channel-a-avatar.jpg");
        Column(database, "SELECT FilePath FROM Videos").Should().Equal(moved);
        Column(database, "SELECT Title FROM Videos").Should().Equal(avatar);
        Column(database, "SELECT Description FROM Videos").Should().Equal(avatar);
        Column(database, "SELECT Description FROM Channels WHERE Description IS NOT NULL").Should().Equal(avatar);
        Column(database, "SELECT Title FROM Search").Should().Equal(avatar);
    }

    [Fact]
    public void RestOf_FollowsTheWayTheSystemComparesPaths()
    {
        DataFolderMigration.RestOf("/data/Make-It-Offline/a.db", "/data/Make-It-Offline").Should().Be("/a.db");
        DataFolderMigration.RestOf("/data/Make-It-Offline", "/data/Make-It-Offline/").Should().Be(string.Empty);
        DataFolderMigration.RestOf("/data/Make-It-Offline-2/a.db", "/data/Make-It-Offline").Should().BeNull();

        if (OperatingSystem.IsWindows())
        {
            DataFolderMigration.RestOf(@"c:/users/me/make-it-offline/a.db", @"C:\Users\Me\Make-It-Offline").Should().Be("/a.db");
            DataFolderMigration.RestOf(@"C:\Users\Me\Make-It-Offline\a.db", @"C:/Users/Me/Make-It-Offline").Should().Be(@"\a.db");
        }
        else
        {
            DataFolderMigration.RestOf("/data/make-it-offline/a.db", "/data/Make-It-Offline").Should().BeNull();
            DataFolderMigration.RestOf("/data/Make-It-Offline\\a.db", "/data/Make-It-Offline").Should().BeNull();
        }
    }

    [Fact]
    public async Task Run_WhileAnotherJo3baMovesTheData_StopsAndTouchesNothing()
    {
        CreateOldInstall();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var first = Task.Run(() => Migration(move: (source, target) =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(30));
            Directory.Move(source, target);
        }).Run());

        started.Wait(TimeSpan.FromSeconds(30)).Should().BeTrue();
        var second = Migration(lockWait: TimeSpan.Zero).Run();
        release.Set();
        var firstReport = await first;

        second.Blocked.Should().BeTrue();
        second.BlockedMessage.Should().Contain("Another Jo3ba");
        firstReport.HasWarnings.Should().BeFalse(Steps(firstReport));
        Directory.Exists(OldLocal).Should().BeFalse();
        RegisteredDatabase().Should().Be(Path.Combine(NewLocal, "makeitoffline.db"));

        // Started again, it finds nothing left to do
        Migration().Run().Steps.Should().BeEmpty();
    }

    [Fact]
    public void Run_WhenTheSettingsNameNoDownloadFolder_KeepsDownloadingToTheOldOne()
    {
        CreateOldInstall(downloadFolder: null);
        var oldDownloads = Path.Combine(Videos, "Make-It-Offline");
        Directory.CreateDirectory(oldDownloads);

        Migration().Run();

        ReadJson(Path.Combine(NewRoaming, "settings.json"))["DownloadFolder"]!.GetValue<string>().Should().Be(oldDownloads);
        Directory.Exists(oldDownloads).Should().BeTrue();
        Directory.Exists(Path.Combine(Videos, "Jo3ba")).Should().BeFalse();
    }

    [Fact]
    public void Run_KeepsTheBackupsOfOtherLibraries_UnderTheirNewPath()
    {
        CreateOldInstall();
        var other = Path.Combine(OldLocal, "work.db");
        CreateDatabase(other, Path.Combine(OldLocal, "thumbnails", "x.jpg"));
        var oldBackups = Path.Combine(OldLocal, "library-backups", BackupService.LibraryBackupsKey(other));
        Directory.CreateDirectory(oldBackups);
        File.WriteAllText(Path.Combine(oldBackups, "makeitoffline-20261201-100000.db"), "backup");
        var registry = Path.Combine(OldRoaming, "databases.json");
        var json = ReadJson(registry);
        json["Profiles"]!.AsArray().Add(new JsonObject { ["Id"] = "work", ["Name"] = "Work", ["DatabasePath"] = other });
        File.WriteAllText(registry, json.ToJsonString());

        var report = Migration().Run();

        report.HasWarnings.Should().BeFalse(string.Join("\n", report.Steps.Select(s => s.Text)));
        var moved = Path.Combine(NewLocal, "work.db");
        File.Exists(Path.Combine(NewLocal, "library-backups", BackupService.LibraryBackupsKey(moved), "makeitoffline-20261201-100000.db"))
            .Should().BeTrue();
        Avatars(moved)[0].Should().Be(Path.Combine(NewLocal, "thumbnails", "x.jpg"));
    }

    [Fact]
    public void FindDifference_ComparesSizes_AndTheContentsOfDatabases()
    {
        var a = Directory.CreateDirectory(Path.Combine(_root, "a")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(_root, "b")).FullName;
        File.WriteAllText(Path.Combine(a, "x.db"), "abc");
        File.WriteAllText(Path.Combine(b, "x.db"), "abc");

        DataFolderMigration.FindDifference(a, b).Should().BeNull();

        File.WriteAllText(Path.Combine(b, "x.db"), "abd");
        DataFolderMigration.FindDifference(a, b).Should().Contain("other contents");

        File.Delete(Path.Combine(b, "x.db"));
        DataFolderMigration.FindDifference(a, b).Should().Contain("missing");
    }

    [Fact]
    public void DefaultDatabaseIn_NamesANewDatabaseJo3ba()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "fresh")).FullName;

        AppPaths.DefaultDatabaseIn(folder).Should().Be(Path.Combine(folder, "jo3ba.db"));

        File.WriteAllText(Path.Combine(folder, "makeitoffline.db"), "old");
        AppPaths.DefaultDatabaseIn(folder).Should().Be(Path.Combine(folder, "makeitoffline.db"));

        File.WriteAllText(Path.Combine(folder, "jo3ba.db"), "new");
        AppPaths.DefaultDatabaseIn(folder).Should().Be(Path.Combine(folder, "jo3ba.db"));
    }
}
