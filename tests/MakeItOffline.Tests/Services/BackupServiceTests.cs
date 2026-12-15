using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Backups and restores of the database, on throwaway databases in a temp folder.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public class BackupServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _database;
    private readonly string _folder;
    private readonly AppSettings _settings = new();
    private readonly Mock<ILoggerService> _logger = new();
    private DateTime _now = new(2026, 12, 1, 10, 0, 0);

    public BackupServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "Backups", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _database = Path.Combine(_root, "makeitoffline.db");
        _folder = Path.Combine(_root, "backups");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file still open only leaves a temp folder behind
        }
    }

    private BackupService CreateService(string? folder = null) =>
        new(_settings, _logger.Object, _database, folder ?? _folder, () => _now);

    // ===== Copies =====

    [Fact]
    public async Task BackUpNow_ShouldKeepRowsThatAreOnlyInTheWal()
    {
        using var open = OpenSimpleDatabase(_database);
        Execute(open, "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
        Execute(open, "INSERT INTO Items (Name) VALUES ('one'), ('two'), ('three');");
        File.Exists(_database + "-wal").Should().BeTrue("the rows are still in the WAL");

        var result = await CreateService().BackUpNowAsync();

        result.Success.Should().BeTrue(result.Message);
        File.Exists(result.Path).Should().BeTrue();
        CountRows(result.Path!, "Items").Should().Be(3);
        File.Exists(result.Path + "-wal").Should().BeFalse("a backup is one file");
        ReadScalar(result.Path!, "PRAGMA journal_mode;").Should().Be("delete");
        Path.GetFileName(result.Path).Should().Be("makeitoffline-20261201-100000-manual.db");
    }

    [Fact]
    public async Task BackUpNow_WhenTheFolderCannotBeCreated_ShouldFailWithoutThrowing()
    {
        CreateSimpleDatabase(_database);
        var blocked = Path.Combine(_root, "a file");
        await File.WriteAllTextAsync(blocked, "not a folder");

        var result = await CreateService(Path.Combine(blocked, "backups")).BackUpNowAsync();

        result.Success.Should().BeFalse();
        result.Message.Should().StartWith("The backup failed");
        _logger.Verify(l => l.LogError(It.IsAny<Exception>(), It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public async Task BackUpNow_WithoutADatabase_ShouldFail()
    {
        var result = await CreateService().BackUpNowAsync();

        result.Success.Should().BeFalse();
        result.Message.Should().Contain("no database");
    }

    // ===== Modes =====

    [Fact]
    public async Task Scheduled_WhenOff_ShouldMakeNothing()
    {
        CreateSimpleDatabase(_database);
        _settings.Backup.Mode = BackupMode.Off;

        (await CreateService().RunScheduledBackupAsync()).Should().BeNull();
        Directory.Exists(_folder).Should().BeFalse();
    }

    [Fact]
    public async Task Scheduled_KeepOne_ShouldReplaceTheBackupAtEveryStart()
    {
        CreateSimpleDatabase(_database);
        _settings.Backup.Mode = BackupMode.KeepOne;
        var service = CreateService();

        (await service.RunScheduledBackupAsync())!.Success.Should().BeTrue();
        _now = _now.AddHours(1);
        (await service.RunScheduledBackupAsync())!.Success.Should().BeTrue();

        var backups = service.ListBackups();
        backups.Should().ContainSingle();
        backups[0].CreatedAt.Should().Be(_now);
        backups[0].Kind.Should().Be(BackupKind.Automatic);
    }

    [Fact]
    public async Task Scheduled_Daily_ShouldMakeOneADayAndKeepTheNewest()
    {
        CreateSimpleDatabase(_database);
        _settings.Backup.Mode = BackupMode.Daily;
        _settings.Backup.KeepCount = 2;
        var service = CreateService();

        (await service.RunScheduledBackupAsync()).Should().NotBeNull();
        _now = _now.AddHours(5);
        (await service.RunScheduledBackupAsync()).Should().BeNull("today's backup is made");

        _now = _now.AddDays(1);
        (await service.RunScheduledBackupAsync()).Should().NotBeNull();
        _now = _now.AddDays(1);
        (await service.RunScheduledBackupAsync()).Should().NotBeNull();

        service.ListBackups().Select(b => b.CreatedAt.Date)
            .Should().Equal(new DateTime(2026, 12, 3), new DateTime(2026, 12, 2));
    }

    [Fact]
    public async Task Scheduled_EveryStart_ShouldKeepTheCountNewest()
    {
        CreateSimpleDatabase(_database);
        _settings.Backup.Mode = BackupMode.EveryStart;
        _settings.Backup.KeepCount = 3;
        var service = CreateService();

        for (var start = 0; start < 5; start++)
        {
            (await service.RunScheduledBackupAsync())!.Success.Should().BeTrue();
            _now = _now.AddMinutes(10);
        }

        service.ListBackups().Should().HaveCount(3);
        service.ListBackups()[0].CreatedAt.Should().Be(new DateTime(2026, 12, 1, 10, 40, 0));
    }

    [Fact]
    public async Task Pruning_ShouldKeepBackupsMadeBeforeAChangeFor30Days()
    {
        CreateSimpleDatabase(_database);
        _settings.Backup.Mode = BackupMode.EveryStart;
        _settings.Backup.KeepCount = 1;
        Directory.CreateDirectory(_folder);
        var recent = new[] { "makeitoffline-20261125-100000-before-AddA.db", "makeitoffline-20261120-100000-before-restore.db" };
        var old = "makeitoffline-20261001-100000-before-AddOld.db";
        foreach (var name in recent.Append(old))
            await File.WriteAllTextAsync(Path.Combine(_folder, name), "x");

        await CreateService().RunScheduledBackupAsync();

        foreach (var name in recent)
            File.Exists(Path.Combine(_folder, name)).Should().BeTrue($"{name} is less than 30 days old");
        File.Exists(Path.Combine(_folder, old)).Should().BeFalse("it is older than 30 days and more than the count");
    }

    [Fact]
    public void ListBackups_ShouldReadKindAndReasonFromTheName()
    {
        Directory.CreateDirectory(_folder);
        foreach (var name in new[]
                 {
                     "makeitoffline-20261201-090000.db", "makeitoffline-20261201-090000_2.db", "makeitoffline-20261201-091500-manual.db",
                     "makeitoffline-20261201-093000-before-AddScheduledDownloadsTable.db", BackupService.PendingRestoreFileName,
                     "makeitoffline-20261201-093000.db.tmp", "notes.txt"
                 })
            File.WriteAllText(Path.Combine(_folder, name), "x");

        var backups = CreateService().ListBackups();

        backups.Select(b => (b.Kind, b.Reason)).Should().Equal(
            (BackupKind.BeforeChange, "AddScheduledDownloadsTable"),
            (BackupKind.Manual, null),
            (BackupKind.Automatic, null),
            (BackupKind.Automatic, null));
        backups[0].DisplayName.Should().Be("2026-12-01 09:30:00  ·  1 bytes  ·  before AddScheduledDownloadsTable");
    }

    // ===== Before a schema change =====

    [Fact]
    public async Task Prepare_WhenAMigrationIsPending_ShouldBackUpFirst()
    {
        await CreateAppDatabaseAsync(_database);
        var last = BackupService.KnownMigrations[^1];
        ExecuteOn(_database, $"DELETE FROM __EFMigrationsHistory WHERE MigrationId = '{last}'");

        var report = await CreateService().PrepareDatabaseAsync();

        report.BeforeChange!.Success.Should().BeTrue(report.BeforeChange.Message);
        Path.GetFileName(report.BeforeChange.Path).Should().Be($"makeitoffline-20261201-100000-before-{last[(last.IndexOf('_') + 1)..]}.db");
    }

    [Fact]
    public async Task Prepare_WhenSchemaRepairWouldAddAColumn_ShouldBackUpFirst()
    {
        await CreateAppDatabaseAsync(_database);
        ExecuteOn(_database, "ALTER TABLE Channels DROP COLUMN DownloadFolder");

        var report = await CreateService().PrepareDatabaseAsync();

        report.BeforeChange!.Success.Should().BeTrue(report.BeforeChange.Message);
        report.BeforeChange.Path.Should().EndWith("-before-schema-change.db");
        ColumnNames(report.BeforeChange.Path!, "Channels").Should().NotContain("DownloadFolder", "the backup is of the database before the change");
    }

    [Fact]
    public async Task Prepare_WhenNothingWouldChange_ShouldNotBackUp()
    {
        await CreateAppDatabaseAsync(_database);

        var report = await CreateService().PrepareDatabaseAsync();

        report.Should().Be(new StartupBackupReport(null, null));
        Directory.Exists(_folder).Should().BeFalse();
    }

    [Fact]
    public async Task Prepare_WhenBackupsAreOff_ShouldNotBackUpBeforeAChange()
    {
        await CreateAppDatabaseAsync(_database);
        ExecuteOn(_database, "ALTER TABLE Channels DROP COLUMN DownloadFolder");
        _settings.Backup.Mode = BackupMode.Off;

        var report = await CreateService().PrepareDatabaseAsync();

        report.BeforeChange.Should().BeNull();
    }

    [Fact]
    public async Task Prepare_ForANewDatabase_ShouldDoNothing()
    {
        var report = await CreateService().PrepareDatabaseAsync();

        report.Should().Be(new StartupBackupReport(null, null));
    }

    // ===== Checks =====

    [Fact]
    public async Task Check_ShouldAcceptAnAppDatabaseAndCountIt()
    {
        await CreateAppDatabaseAsync(_database);
        AddChannel(_database, "A");

        var check = await CreateService().CheckAsync(_database);

        check.IsValid.Should().BeTrue(check.Message);
        check.Channels.Should().Be(1);
        check.NewestMigration.Should().Be(BackupService.KnownMigrations[^1]);
    }

    [Fact]
    public async Task Check_ShouldRefuseATruncatedFile()
    {
        await CreateAppDatabaseAsync(_database);
        var truncated = Path.Combine(_root, "truncated.db");
        var bytes = await File.ReadAllBytesAsync(_database);
        await File.WriteAllBytesAsync(truncated, bytes[..(bytes.Length / 3)]);

        var check = await CreateService().CheckAsync(truncated);

        check.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Check_ShouldRefuseAFileThatIsNotADatabase()
    {
        var file = Path.Combine(_root, "text.db");
        await File.WriteAllTextAsync(file, new string('x', 5000));

        (await CreateService().CheckAsync(file)).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Check_ShouldRefuseADatabaseOfAnotherApp()
    {
        CreateSimpleDatabase(_database);

        var check = await CreateService().CheckAsync(_database);

        check.IsValid.Should().BeFalse();
        check.Message.Should().Contain("not a Jo3ba database");
    }

    [Fact]
    public async Task Check_ShouldRefuseADatabaseFromANewerVersion()
    {
        await CreateAppDatabaseAsync(_database);
        ExecuteOn(_database, "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('29991231000000_FromTheFuture', '9.0.9')");

        var check = await CreateService().CheckAsync(_database);

        check.IsValid.Should().BeFalse();
        check.Message.Should().Contain("newer version").And.Contain("FromTheFuture");
    }

    // ===== Restore =====

    [Fact]
    public async Task Stage_ShouldRefuseTheDatabaseInUse()
    {
        await CreateAppDatabaseAsync(_database);

        var result = await CreateService().StageRestoreAsync(_database);

        result.Success.Should().BeFalse();
        File.Exists(Path.Combine(_folder, BackupService.PendingRestoreFileName)).Should().BeFalse();
    }

    [Fact]
    public async Task Stage_ShouldRefuseABrokenFileAndStageNothing()
    {
        var file = Path.Combine(_root, "broken.db");
        await File.WriteAllTextAsync(file, "broken");

        var result = await CreateService().StageRestoreAsync(file);

        result.Success.Should().BeFalse();
        File.Exists(Path.Combine(_folder, BackupService.PendingRestoreFileName)).Should().BeFalse();
    }

    [Fact]
    public async Task ApplyPendingRestore_ShouldSwapTheDatabaseAndKeepTheOldOne()
    {
        var backup = Path.Combine(_root, "backup.db");
        await CreateAppDatabaseAsync(backup);
        AddChannel(backup, "From the backup");
        await CreateAppDatabaseAsync(_database);
        AddChannel(_database, "Added after the backup");
        await LeaveWalFilesBehindAsync(_database);

        var service = CreateService();
        (await service.StageRestoreAsync(backup)).Success.Should().BeTrue();
        _now = _now.AddMinutes(1);
        var result = await service.ApplyPendingRestoreAsync();

        result!.Success.Should().BeTrue(result.Message);
        ChannelNames(_database).Should().Equal("From the backup");
        File.Exists(_database + "-wal").Should().BeFalse();
        File.Exists(_database + "-shm").Should().BeFalse();
        File.Exists(Path.Combine(_folder, BackupService.PendingRestoreFileName)).Should().BeFalse();
        Directory.GetFiles(_root, "makeitoffline.db.replaced*").Should().BeEmpty();

        var kept = service.ListBackups().Single(b => b.Reason == "restore");
        kept.Path.Should().Be(result.Path);
        ChannelNames(kept.Path).Should().Equal("Added after the backup");
        result.Message.Should().Contain(kept.FileName);
    }

    [Fact]
    public async Task ApplyPendingRestore_WithoutAStagedRestore_ShouldDoNothing()
    {
        await CreateAppDatabaseAsync(_database);

        (await CreateService().ApplyPendingRestoreAsync()).Should().BeNull();
    }

    [Fact]
    public async Task ApplyPendingRestore_WhenTheDatabaseCannotBeMoved_ShouldLeaveItIntact()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Only Windows refuses to move a file another program has open
            return;
        }

        var backup = Path.Combine(_root, "backup.db");
        await CreateAppDatabaseAsync(backup);
        AddChannel(backup, "From the backup");
        await CreateAppDatabaseAsync(_database);
        AddChannel(_database, "Current");
        var service = CreateService();
        (await service.StageRestoreAsync(backup)).Success.Should().BeTrue();

        BackupResult? result;
        using (new FileStream(_database, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            result = await service.ApplyPendingRestoreAsync();
        }

        result!.Success.Should().BeFalse();
        result.Message.Should().Contain("your library was not changed");
        ChannelNames(_database).Should().Equal("Current");
        service.ListBackups().Should().Contain(b => b.Reason == "restore", "the backup of the current library was still made");
        File.Exists(Path.Combine(_folder, BackupService.PendingRestoreFileName)).Should().BeFalse("it is not tried at every start");
    }

    [Fact]
    public async Task ApplyPendingRestore_WhenTheStagedFileIsDamaged_ShouldNotTouchTheDatabase()
    {
        await CreateAppDatabaseAsync(_database);
        AddChannel(_database, "Current");
        Directory.CreateDirectory(_folder);
        await File.WriteAllTextAsync(Path.Combine(_folder, BackupService.PendingRestoreFileName), "damaged");

        var result = await CreateService().ApplyPendingRestoreAsync();

        result!.Success.Should().BeFalse();
        ChannelNames(_database).Should().Equal("Current");
    }

    [Fact]
    public async Task Prepare_ShouldApplyAStagedRestoreAndReportIt()
    {
        var backup = Path.Combine(_root, "backup.db");
        await CreateAppDatabaseAsync(backup);
        AddChannel(backup, "From the backup");
        await CreateAppDatabaseAsync(_database);
        var service = CreateService();
        await service.StageRestoreAsync(backup);

        var report = await service.PrepareDatabaseAsync();

        report.Restore!.Success.Should().BeTrue();
        service.LastProblem.Should().BeNull();
        ChannelNames(_database).Should().Equal("From the backup");
    }

    [Fact]
    public void KnownMigrations_ShouldBeTheAppsMigrationsInOrder()
    {
        BackupService.KnownMigrations.Should().NotBeEmpty().And.BeInAscendingOrder(StringComparer.Ordinal);
        BackupService.KnownMigrations.Should().Contain(m => m.EndsWith("_AddScheduledDownloadsTable", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(5 * 1024 * 1024, "5 MB")]
    public void FormatSize_ShouldReadWell(long bytes, string expected)
    {
        BackupService.FormatSize(bytes).Should().Be(expected);
    }

    // ===== Helpers =====

    private static SqliteConnection OpenSimpleDatabase(string path)
    {
        var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        Execute(connection, "CREATE TABLE IF NOT EXISTS Items (Id INTEGER PRIMARY KEY, Name TEXT)");
        return connection;
    }

    private static void CreateSimpleDatabase(string path)
    {
        using var connection = OpenSimpleDatabase(path);
        Execute(connection, "INSERT INTO Items (Name) VALUES ('item')");
    }

    /// <summary>A database with the app's schema, as the app makes it.</summary>
    internal static async Task CreateAppDatabaseAsync(string path)
    {
        await new DatabaseService(path).InitializeAsync();
        SqliteConnection.ClearAllPools();
    }

    private static void AddChannel(string path, string name)
    {
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Channels.Add(new Channel { Name = name, Url = $"https://www.youtube.com/@{Guid.NewGuid():N}", CreatedAt = DateTime.UtcNow });
            context.SaveChanges();
        }

        SqliteConnection.ClearAllPools();
    }

    private static List<string> ChannelNames(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False;Mode=ReadOnly");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name FROM Channels ORDER BY Id";
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
            names.Add(reader.GetString(0));
        return names;
    }

    private static List<string> ColumnNames(string path, string table)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False;Mode=ReadOnly");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT name FROM pragma_table_info('{table}')";
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read())
            names.Add(reader.GetString(0));
        return names;
    }

    /// <summary>What a crash leaves next to the database: its -wal and -shm files.</summary>
    private static async Task LeaveWalFilesBehindAsync(string path)
    {
        byte[] wal;
        byte[] shm;
        using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            connection.Open();
            Execute(connection, "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
            Execute(connection, "UPDATE Channels SET Name = Name");
            wal = ReadShared(path + "-wal");
            shm = ReadShared(path + "-shm");
        }

        await File.WriteAllBytesAsync(path + "-wal", wal);
        await File.WriteAllBytesAsync(path + "-shm", shm);
    }

    private static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static void ExecuteOn(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        Execute(connection, sql);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static int CountRows(string path, string table) =>
        Convert.ToInt32(ReadScalar(path, $"SELECT COUNT(*) FROM {table}"));

    private static string ReadScalar(string path, string sql)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False;Mode=ReadOnly");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar())!;
    }
}
