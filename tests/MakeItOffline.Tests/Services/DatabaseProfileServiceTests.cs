using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

[Collection(SqlitePoolCollection.Name)]
public sealed class DatabaseProfileServiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mio-profiles-").FullName;
    private readonly LibraryActivityTracker _activityTracker = new();
    private string DefaultPath => Path.Combine(_root, "makeitoffline.db");
    private DatabaseProfileService Open(Func<bool>? busy = null) =>
        new(Path.Combine(_root, "profiles.json"), DefaultPath, new TestLoggerService(), busy)
        {
            ActivityTracker = _activityTracker
        };

    [Fact]
    public async Task RegistersLegacyLibraryWithoutChangingIt()
    {
        using (var database = new DatabaseService(DefaultPath)) await database.InitializeAsync();
        SqliteConnection.ClearAllPools();
        var before = File.ReadAllBytes(DefaultPath);
        var service = Open();
        var profile = Assert.Single(service.GetProfiles());
        Assert.Equal("Default Library", profile.Name);
        Assert.Equal(DefaultPath, profile.DatabasePath);
        Assert.Equal(profile, service.GetActiveProfile());
        Assert.Equal(before, File.ReadAllBytes(DefaultPath));
    }

    [Fact]
    public async Task SameFactoryFollowsSwitchAndRestartWithoutMixingVideos()
    {
        using (var database = new DatabaseService(DefaultPath)) await database.InitializeAsync();
        SqliteConnection.ClearAllPools();
        var service = Open();
        IDbContextFactory<MakeItOfflineDbContext> factory = service;
        var first = service.GetActiveProfile();
        var second = await service.CreateProfileAsync("Second", Path.Combine(_root, "second;2.db"));
        var switches = 0;
        service.DatabaseSwitched += (_, _) => switches++;
        await service.SwitchProfileAsync(second.Id);
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Videos.Add(new Video { Title = "Second only", Url = "https://example.com/video" });
            await db.SaveChangesAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.True(await db.Database.SqlQueryRaw<int>("SELECT count(*) AS Value FROM sqlite_master WHERE sql LIKE '%USING fts5%'").SingleAsync() > 0);
        }
        Assert.Equal(second.Id, Open().GetActiveProfile().Id);
        await service.SwitchProfileAsync(first.Id);
        using (var db = factory.CreateDbContext()) Assert.Empty(db.Videos);
        await service.SwitchProfileAsync(second.Id);
        using (var db = factory.CreateDbContext()) Assert.Equal("Second only", Assert.Single(db.Videos).Title);
        Assert.Equal(3, switches);
    }

    [Fact]
    public async Task RefusesBusySwitchAndActiveRemoval()
    {
        var service = Open(() => true);
        var active = service.GetActiveProfile();
        var other = await service.CreateProfileAsync("Other");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SwitchProfileAsync(other.Id));
        Assert.Throws<InvalidOperationException>(() => service.RemoveProfile(active.Id, true));
        Assert.Equal(active, Open().GetActiveProfile());
    }

    [Fact]
    public async Task SwitchStopsTheSearchIndexBuildAndGoesOnWithItWhenTheSwitchFails()
    {
        using (var database = new DatabaseService(DefaultPath)) await database.InitializeAsync();
        var service = Open();
        var gone = await service.CreateProfileAsync("Gone");
        var other = await service.CreateProfileAsync("Other");
        SqliteConnection.ClearAllPools();
        File.Delete(gone.DatabasePath);
        var running = true;
        service.StopSearchIndexBuild = () =>
        {
            var stopped = running;
            running = false;
            return Task.FromResult(stopped);
        };
        service.BuildSearchIndex = () => running = true;

        await Assert.ThrowsAsync<FileNotFoundException>(() => service.SwitchProfileAsync(gone.Id));
        Assert.True(running);

        await service.SwitchProfileAsync(other.Id);
        Assert.False(running, "the index of the database that was closed goes on when it is opened again");
        Assert.Equal(other.Id, service.GetActiveProfile().Id);
    }

    [Fact]
    public async Task RenameRemoveAndReattachPreserveFile()
    {
        var service = Open();
        var other = await service.CreateProfileAsync("Other");
        service.RenameProfile(other.Id, "Renamed");
        Assert.Contains(Open().GetProfiles(), p => p.Name == "Renamed");
        service.RemoveProfile(other.Id);
        Assert.True(File.Exists(other.DatabasePath));
        var added = await service.AddExistingDatabaseAsync("Returned", other.DatabasePath);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddExistingDatabaseAsync("Duplicate", other.DatabasePath));
        service.RemoveProfile(added.Id, true);
        Assert.False(File.Exists(other.DatabasePath));
    }

    [Fact]
    public async Task RejectsInvalidOrMissingFileWithoutOverwriting()
    {
        var service = Open();
        var path = Path.Combine(_root, "other.db");
        await Assert.ThrowsAsync<FileNotFoundException>(() => service.AddExistingDatabaseAsync("Missing", path));
        File.WriteAllText(path, "unrelated");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.AddExistingDatabaseAsync("Bad", path));
        await Assert.ThrowsAsync<IOException>(() => service.CreateProfileAsync("Bad", path));
        Assert.Equal("unrelated", File.ReadAllText(path));
        Assert.Single(service.GetProfiles());
    }

    [Fact]
    public async Task MissingSwitchTargetIsNotRecreatedAndDoesNotPublish()
    {
        var service = Open();
        var original = service.GetActiveProfile();
        var next = await service.CreateProfileAsync("External");
        SqliteConnection.ClearAllPools();
        File.Delete(next.DatabasePath);
        var notified = false;
        service.DatabaseSwitched += (_, _) => notified = true;

        await Assert.ThrowsAsync<FileNotFoundException>(() => service.SwitchProfileAsync(next.Id));

        Assert.False(File.Exists(next.DatabasePath));
        Assert.False(notified);
        Assert.Equal(original, Open().GetActiveProfile());
    }

    [Fact]
    public async Task RejectsUnrelatedSqliteDatabaseWithoutChangingIt()
    {
        var service = Open();
        var path = Path.Combine(_root, "unrelated.db");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE SomethingElse (Id INTEGER PRIMARY KEY)";
            command.ExecuteNonQuery();
        }
        var before = File.ReadAllBytes(path);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.AddExistingDatabaseAsync("Other", path));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Single(service.GetProfiles());
    }

    [Fact]
    public async Task RechecksActivityAfterPreparingTarget()
    {
        var checks = 0;
        var service = Open(() => ++checks > 1);
        var active = service.GetActiveProfile();
        var other = await service.CreateProfileAsync("Other");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SwitchProfileAsync(other.Id));
        Assert.Equal(active, service.GetActiveProfile());
        Assert.Equal(active, Open().GetActiveProfile());
    }

    [Fact]
    public async Task LibraryActivityBlocksSwitchingUntilDisposed()
    {
        var service = Open();
        var other = await service.CreateProfileAsync("Other");

        using (_activityTracker.Enter())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SwitchProfileAsync(other.Id));
        }

        await service.SwitchProfileAsync(other.Id);
        Assert.Equal(other.Id, service.GetActiveProfile().Id);
    }

    [Fact]
    public async Task ValidatesCustomPathsAndCreatesMissingParentDirectory()
    {
        var service = Open();

        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProfileAsync("Blank", "   "));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProfileAsync("Relative", "local.db"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProfileAsync("Traversal", Path.Combine(_root, "..", "escape.db")));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateProfileAsync("Folder", _root + Path.DirectorySeparatorChar));

        var nestedPath = Path.Combine(_root, "nested", "dir", "custom.db");
        var created = await service.CreateProfileAsync("Nested", nestedPath);
        Assert.True(File.Exists(created.DatabasePath));
        Assert.Equal(Path.GetFullPath(nestedPath), created.DatabasePath);
    }

    [Fact]
    public async Task FallsBackToDefaultWhenActiveDatabaseIsMissingAtStartup()
    {
        using (var database = new DatabaseService(DefaultPath)) await database.InitializeAsync();
        SqliteConnection.ClearAllPools();

        var service = Open();
        var external = await service.CreateProfileAsync("External", Path.Combine(_root, "external.db"));
        await service.SwitchProfileAsync(external.Id);

        SqliteConnection.ClearAllPools();
        File.Delete(external.DatabasePath);

        var reopened = Open();
        Assert.Equal("default", reopened.GetActiveProfile().Id);
    }

    [Fact]
    public async Task EachDatabaseHasItsOwnDownloadFolderAfterSwitching()
    {
        var settings = new AppSettings { DownloadFolder = Path.Combine(_root, "Shared") };
        var saved = new List<string>();
        DatabaseProfileService Start() => new(Path.Combine(_root, "profiles.json"), DefaultPath, new TestLoggerService(),
            getSettings: () => settings, saveSettings: s => { saved.Add(s.DownloadFolder); return Task.CompletedTask; })
        { ActivityTracker = _activityTracker };
        using (var database = new DatabaseService(DefaultPath)) await database.InitializeAsync();
        var service = Start();
        var first = service.GetActiveProfile();
        var second = await service.CreateProfileAsync("Second");
        Assert.Equal(Path.Combine(_root, "Shared"), service.DownloadFolderOf(second));

        // The folder of the closed database changes nothing until it is opened
        await service.SetDownloadFolderAsync(second.Id, Path.Combine(_root, "Own"));
        Assert.Equal(Path.Combine(_root, "Shared"), settings.DownloadFolder);
        await service.SwitchProfileAsync(second.Id);
        Assert.Equal(Path.Combine(_root, "Own"), settings.DownloadFolder);
        Assert.Equal([Path.Combine(_root, "Own")], saved);

        // Settings is where the open database's folder is; changing it there leaves the other database alone
        settings.DownloadFolder = Path.Combine(_root, "Changed");
        service = Start();
        Assert.Equal(Path.Combine(_root, "Changed"), settings.DownloadFolder);
        await service.SwitchProfileAsync(first.Id);
        Assert.Equal(Path.Combine(_root, "Shared"), settings.DownloadFolder);
        await service.SetDownloadFolderAsync(first.Id, Path.Combine(_root, "New"));
        Assert.Equal(Path.Combine(_root, "New"), settings.DownloadFolder);
        await service.SwitchProfileAsync(second.Id);
        Assert.Equal(Path.Combine(_root, "Changed"), settings.DownloadFolder);
    }

    [Fact]
    public void DatabasesFromBeforeKeepTheSharedFolderAndAnInterruptedSwitchIsFinished()
    {
        var now = DateTime.UtcNow;
        var other = Path.Combine(_root, "other.db");
        File.WriteAllText(other, string.Empty);
        var registry = Path.Combine(_root, "profiles.json");
        var settings = new AppSettings { DownloadFolder = Path.Combine(_root, "Shared") };
        void Write(string? activeFolder) => File.WriteAllText(registry, System.Text.Json.JsonSerializer.Serialize(new
        {
            ActiveId = "default",
            Profiles = new[] { new DatabaseProfile("default", "Default", DefaultPath, now, now, activeFolder), new DatabaseProfile("other", "Other", other, now, now) }
        }));
        DatabaseProfileService Start() => new(registry, DefaultPath, new TestLoggerService(), getSettings: () => settings);

        Write(null);
        Start();
        settings.DownloadFolder = Path.Combine(_root, "Changed");
        Assert.Equal(Path.Combine(_root, "Shared"), Start().GetProfiles().Single(p => p.Id == "other").DownloadFolder);

        Write(Path.Combine(_root, "Cut short"));
        var service = Start();
        Assert.Equal(Path.Combine(_root, "Cut short"), settings.DownloadFolder);
        Assert.Null(service.GetActiveProfile().DownloadFolder);
    }

    [Fact]
    public void RejectsCorruptedRegistryWithInvalidDataException()
    {
        var registryPath = Path.Combine(_root, "corrupt.json");
        File.WriteAllText(registryPath, "{\"ActiveId\":\"missing\",\"Profiles\":[]}");

        Assert.Throws<InvalidDataException>(() =>
            new DatabaseProfileService(registryPath, DefaultPath, new TestLoggerService()));
    }

    [Fact]
    public async Task RemoveProfileWithDeleteRemovesWalAndShmSidecars()
    {
        var service = Open();
        var other = await service.CreateProfileAsync("WithWal");
        SqliteConnection.ClearAllPools();
        File.WriteAllText(other.DatabasePath + "-wal", "wal");
        File.WriteAllText(other.DatabasePath + "-shm", "shm");

        service.RemoveProfile(other.Id, deleteFileOnDisk: true);

        Assert.False(File.Exists(other.DatabasePath));
        Assert.False(File.Exists(other.DatabasePath + "-wal"));
        Assert.False(File.Exists(other.DatabasePath + "-shm"));
    }

    [Fact]
    public void BackupFolderForNormalizesSlashesAndWindowsCase()
    {
        var defaultWithForwardSlashes = DefaultPath.Replace('\\', '/');
        var expectedDefaultFolder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(DefaultPath))!, "backups");
        Assert.Equal(expectedDefaultFolder, BackupService.FolderFor(DefaultPath, defaultWithForwardSlashes));

        var custom = Path.Combine(_root, "sub", "other.db");
        var folderA = BackupService.FolderFor(custom, DefaultPath);
        var folderB = BackupService.FolderFor(custom.Replace('\\', '/'), DefaultPath);
        Assert.Equal(folderA, folderB);

        if (OperatingSystem.IsWindows())
        {
            var folderUpper = BackupService.FolderFor(custom.ToUpperInvariant(), DefaultPath);
            Assert.Equal(folderA, folderUpper);
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, true);
    }
}
