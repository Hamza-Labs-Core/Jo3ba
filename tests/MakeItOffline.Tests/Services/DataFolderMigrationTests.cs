using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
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
        Func<bool>? legacyRunning = null) => new(Local, Roaming, Videos)
        {
            MoveDirectory = move ?? Directory.Move,
            CopyFile = copy ?? ((source, target) => File.Copy(source, target)),
            IsLegacyAppRunning = legacyRunning ?? (() => false),
            RenameAttempts = 2,
            RetryDelay = TimeSpan.Zero,
            LegacyAppWait = TimeSpan.Zero
        };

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

    private static void CreateDatabase(string path, string avatar)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "CREATE TABLE Channels (Id INTEGER PRIMARY KEY, Name TEXT, AvatarFilePath TEXT, Subscribers INTEGER);" +
            "INSERT INTO Channels (Name, AvatarFilePath, Subscribers) VALUES ('A', $avatar, 5);" +
            "INSERT INTO Channels (Name, AvatarFilePath, Subscribers) VALUES ('B', 'D:/Videos/elsewhere.jpg', 7);" +
            "CREATE VIRTUAL TABLE Search USING fts5(Title);" +
            "INSERT INTO Search (Title) VALUES ($avatar);";
        command.Parameters.AddWithValue("$avatar", avatar);
        command.ExecuteNonQuery();
    }

    private static string[] Avatars(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT AvatarFilePath FROM Channels ORDER BY Id";
        using var reader = command.ExecuteReader();
        var avatars = new System.Collections.Generic.List<string>();
        while (reader.Read())
            avatars.Add(reader.GetString(0));
        return avatars.ToArray();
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

        var report = Migration(move: (_, _) => throw new IOException("A file is open")).Run();

        report.HasWarnings.Should().BeFalse(string.Join("\n", report.Steps.Select(s => s.Text)));
        File.ReadAllText(Path.Combine(NewLocal, "logs", "makeitoffline-20261201.log")).Should().Be("log line");
        File.Exists(Path.Combine(OldLocal, "logs", "makeitoffline-20261201.log")).Should().BeTrue();
        File.ReadAllText(Path.Combine(OldLocal, DataFolderMigration.MovedNoteFileName)).Should().Contain(NewLocal);
        Directory.Exists(NewLocal + ".partial").Should().BeFalse();
        AppPaths.ResolveDataFolder(Local).Should().Be(NewLocal);

        // The old folder keeps its paths; the copy has the new ones
        Avatars(Path.Combine(OldLocal, "makeitoffline.db"))[0].Should().StartWith(OldLocal);
        Avatars(Path.Combine(NewLocal, "makeitoffline.db"))[0].Should().StartWith(NewLocal);

        // The next start leaves the copied folder alone
        Migration(move: (_, _) => throw new IOException("A file is open")).Run().Steps.Should().BeEmpty();
    }

    [Fact]
    public void Run_WhenTheFolderCanNeitherBeRenamedNorCopied_KeepsUsingTheOldFolder()
    {
        CreateOldInstall();
        var settingsBefore = File.ReadAllText(Path.Combine(OldRoaming, "settings.json"));

        var report = Migration(
            move: (_, _) => throw new IOException("A file is open"),
            copy: (source, target) =>
            {
                if (source.EndsWith(".db", StringComparison.Ordinal))
                    throw new IOException("The database is locked");
                File.Copy(source, target);
            }).Run();

        report.HasWarnings.Should().BeTrue();
        report.Steps.Should().Contain(s => s.Warning && s.Text.Contains("Keeping the data in"));
        Directory.Exists(NewLocal).Should().BeFalse();
        Directory.Exists(NewLocal + ".partial").Should().BeFalse();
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
            move: (_, _) => throw new IOException("A file is open"),
            copy: (source, target) => File.WriteAllText(target, source.EndsWith(".db", StringComparison.Ordinal) ? "changed" : File.ReadAllText(source))).Run();

        report.Steps.Should().Contain(s => s.Warning && s.Text.Contains("not the same"));
        Directory.Exists(NewLocal).Should().BeFalse();
        Directory.Exists(NewLocal + ".partial").Should().BeFalse();
        AppPaths.ResolveDataFolder(Local).Should().Be(OldLocal);
    }

    [Fact]
    public void Run_WhenTheAppFromBeforeTheRenameStillRuns_MovesNothing()
    {
        CreateOldInstall();

        var report = Migration(legacyRunning: () => true).Run();

        report.Steps.Should().Contain(s => s.Warning && s.Text.Contains("still running"));
        Directory.Exists(OldLocal).Should().BeTrue();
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
    public void Run_WhenTheNewFolderExists_MovesWhatIsMissing_AndLeavesTheRest()
    {
        CreateOldInstall();
        Directory.CreateDirectory(Path.Combine(NewLocal, "logs"));
        File.WriteAllText(Path.Combine(NewLocal, "logs", "jo3ba-20261216.log"), "new log");

        var report = Migration().Run();

        report.Steps.Should().Contain(s => s.Warning && s.Text.Contains("exists already"));
        File.Exists(Path.Combine(NewLocal, "makeitoffline.db")).Should().BeTrue();
        File.Exists(Path.Combine(NewLocal, "thumbnails", "channels", "channel-a-avatar.jpg")).Should().BeTrue();
        File.ReadAllText(Path.Combine(NewLocal, "logs", "jo3ba-20261216.log")).Should().Be("new log");
        File.Exists(Path.Combine(OldLocal, "logs", "makeitoffline-20261201.log")).Should().BeTrue();
        File.ReadAllText(Path.Combine(OldLocal, DataFolderMigration.MovedNoteFileName)).Should().Contain("logs");
        ReadJson(Path.Combine(NewRoaming, "databases.json"))["Profiles"]![0]!["DatabasePath"]!.GetValue<string>()
            .Should().Be(Path.Combine(NewLocal, "makeitoffline.db"));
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
