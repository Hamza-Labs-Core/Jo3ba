using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Copies of the app's database in <c>&lt;LocalRoot&gt;/Jo3ba/backups</c>. Copies are made with SQLite's online
/// backup, because the database runs in WAL mode and a plain file copy can miss committed changes. Every copy is
/// checked with <c>PRAGMA integrity_check</c> before it is kept.
/// </summary>
public sealed partial class BackupService : IBackupService
{
    public const string PendingRestoreFileName = "pending-restore.db";

    /// <summary>How long backups made before a change are kept, whatever the backup count.</summary>
    public static readonly TimeSpan BeforeChangeKeepTime = TimeSpan.FromDays(30);

    private const string FilePrefix = "jo3ba-";

    // Backups made before the rename keep their names and are still listed and restored
    private const string LegacyFilePrefix = "makeitoffline-";
    private const string TimeFormat = "yyyyMMdd-HHmmss";

    private readonly AppSettings _settings;
    private readonly ILoggerService _logger;
    private readonly Func<DateTime> _now;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public BackupService(AppSettings settings, ILoggerService logger)
        : this(settings, logger, databasePath: null, backupsFolder: null, now: null)
    {
    }

    public BackupService(
        AppSettings settings,
        ILoggerService logger,
        string? databasePath,
        string? backupsFolder,
        Func<DateTime>? now)
    {
        _settings = settings;
        _logger = logger;
        _databasePath = databasePath;
        _backupsFolder = backupsFolder;
        _now = now ?? (() => DateTime.Now);
    }

    /// <summary>Where the app keeps its backups.</summary>
    public static string DefaultFolder => Path.Combine(AppPaths.LocalDataFolder, "backups");

    private readonly string? _backupsFolder;
    private readonly string? _databasePath;

    public string BackupsFolder => _backupsFolder ?? FolderFor(DatabasePath);

    internal static string FolderFor(string path) => FolderFor(path, AppPaths.DefaultDatabasePath);

    internal static string FolderFor(string path, string defaultPath)
    {
        var normalizedDefault = AppPaths.NormalizePath(defaultPath);
        if (AppPaths.SamePath(path, normalizedDefault))
            return Path.Combine(Path.GetDirectoryName(normalizedDefault)!, "backups");

        var backups = Path.Combine(Path.GetDirectoryName(normalizedDefault)!, "library-backups");
        var folder = Path.Combine(backups, LibraryBackupsKey(path));

        // The backups of a library in the data folder made before the rename are kept under its path from then
        if (!Directory.Exists(folder) && AppPaths.LegacyPathOf(path) is { } before &&
            Path.Combine(backups, LibraryBackupsKey(before)) is var beforeFolder && Directory.Exists(beforeFolder))
        {
            return beforeFolder;
        }

        return folder;
    }

    /// <summary>The name of the folder that holds the backups of a library other than the default one.</summary>
    internal static string LibraryBackupsKey(string path)
    {
        var normalized = AppPaths.NormalizePath(path);
        var key = OperatingSystem.IsWindows() ? normalized.ToUpperInvariant() : normalized;
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
    }

    public string DatabasePath => _databasePath ?? MakeItOfflineDbContext.GetDatabasePath();

    public string? LastProblem { get; private set; }

    private string PendingRestorePath => Path.Combine(BackupsFolder, PendingRestoreFileName);

    /// <summary>The migrations this version of the app knows, oldest first.</summary>
    public static IReadOnlyList<string> KnownMigrations { get; } = typeof(MakeItOfflineDbContext).Assembly.GetTypes()
        .Where(t => typeof(Migration).IsAssignableFrom(t)
                    && t.GetCustomAttribute<DbContextAttribute>()?.ContextType == typeof(MakeItOfflineDbContext))
        .Select(t => t.GetCustomAttribute<MigrationAttribute>()?.Id)
        .OfType<string>()
        .Order(StringComparer.Ordinal)
        .ToList();

    public async Task<StartupBackupReport> PrepareDatabaseAsync(CancellationToken cancellationToken = default)
    {
        var restore = await ApplyPendingRestoreAsync(cancellationToken).ConfigureAwait(false);

        BackupResult? beforeChange = null;
        try
        {
            var change = await Task.Run(FindSchemaChange, cancellationToken).ConfigureAwait(false);
            if (change == null)
            {
                _logger.LogDebug("No database change is due, so no backup is needed before opening it");
            }
            else if (_settings.Backup.Mode == BackupMode.Off)
            {
                _logger.LogWarning("The database is about to change ({Change}), but backups are off", change);
            }
            else
            {
                _logger.LogInformation("The database is about to change ({Change}); backing it up first", change);
                beforeChange = await CreateAsync(BackupKind.BeforeChange, change, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not tell whether the database is about to change");
            beforeChange = BackupResult.Failed($"Could not check the database before opening it: {ex.Message}");
        }

        var problems = new[] { restore, beforeChange }.Where(r => r is { Success: false }).Select(r => r!.Message).ToList();
        LastProblem = problems.Count == 0 ? null : string.Join(Environment.NewLine, problems);
        return new StartupBackupReport(restore, beforeChange);
    }

    public async Task<BackupResult?> RunScheduledBackupAsync(CancellationToken cancellationToken = default)
    {
        var mode = _settings.Backup.Mode;
        if (mode == BackupMode.Off)
        {
            _logger.LogDebug("Automatic backups are off");
            return null;
        }

        if (!File.Exists(DatabasePath))
        {
            _logger.LogDebug("No database to back up yet at {Path}", DatabasePath);
            return null;
        }

        if (mode == BackupMode.Daily && ListBackups().Any(b => b.Kind == BackupKind.Automatic && b.CreatedAt.Date == _now().Date))
        {
            _logger.LogDebug("Today's backup was already made");
            return null;
        }

        var result = await CreateAsync(BackupKind.Automatic, null, cancellationToken).ConfigureAwait(false);
        if (!result.Success)
        {
            LastProblem = result.Message;
        }

        return result;
    }

    public Task<BackupResult> BackUpNowAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Backing up the database on request");
        return CreateAsync(BackupKind.Manual, null, cancellationToken);
    }

    public IReadOnlyList<BackupInfo> ListBackups() => ListBackupsInFolder(BackupsFolder);

    private IReadOnlyList<BackupInfo> ListBackupsInFolder(string backupsFolder)
    {
        try
        {
            if (!Directory.Exists(backupsFolder))
            {
                return [];
            }

            var folder = new DirectoryInfo(backupsFolder);
            return folder.GetFiles(FilePrefix + "*.db").Concat(folder.GetFiles(LegacyFilePrefix + "*.db"))
                .Select(Describe)
                .OfType<BackupInfo>()
                .OrderByDescending(b => b.CreatedAt)
                .ThenByDescending(b => b.FileName, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not list the backups in {Folder}: {Error}", backupsFolder, ex.Message);
            return [];
        }
    }

    public long GetFolderSize()
    {
        try
        {
            return Directory.Exists(BackupsFolder)
                ? new DirectoryInfo(BackupsFolder).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not measure the backups folder {Folder}: {Error}", BackupsFolder, ex.Message);
            return 0;
        }
    }

    public Task<BackupCheck> CheckAsync(string path, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var check = Check(path);
            if (check.IsValid)
                _logger.LogInformation("Checked {Path}: {Result}", path, check.Message);
            else
                _logger.LogWarning("Refused {Path}: {Result}", path, check.Message);
            return check;
        }, cancellationToken);
    }

    public async Task<BackupResult> StageRestoreAsync(string path, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Staging a restore from {Path}", path);
        if (SamePath(path, DatabasePath))
        {
            return BackupResult.Failed("That is the database the app is using now. Pick a backup instead.");
        }

        var check = await CheckAsync(path, cancellationToken).ConfigureAwait(false);
        if (!check.IsValid)
        {
            return BackupResult.Failed(check.Message);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                Directory.CreateDirectory(BackupsFolder);
                var copied = CopyChecked(path, PendingRestorePath);
                if (copied != null)
                {
                    return BackupResult.Failed($"Could not prepare the restore: {copied}");
                }

                _logger.LogInformation("Restore staged from {Path} to {Pending}; it is applied at the next start", path, PendingRestorePath);
                return new BackupResult(true, $"Ready to restore {Path.GetFileName(path)} ({check.Message}). The app restarts to finish.", PendingRestorePath);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not stage the restore from {Path}", path);
            return BackupResult.Failed($"Could not prepare the restore: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<BackupResult?> ApplyPendingRestoreAsync(CancellationToken cancellationToken = default)
    {
        var pending = PendingRestorePath;
        if (!File.Exists(pending))
        {
            return null;
        }

        _logger.LogInformation("Applying the restore staged in {Pending} to {Database}", pending, DatabasePath);
        var check = await CheckAsync(pending, cancellationToken).ConfigureAwait(false);
        if (!check.IsValid)
        {
            TryDelete(pending);
            return Report(BackupResult.Failed($"The backup to restore could not be used, so your library was not changed: {check.Message}"));
        }

        string? keptAs = null;
        if (File.Exists(DatabasePath))
        {
            // The current library is kept before anything replaces it
            var before = await CreateAsync(BackupKind.BeforeChange, "restore", cancellationToken).ConfigureAwait(false);
            if (!before.Success)
            {
                TryDelete(pending);
                return Report(BackupResult.Failed(
                    $"The current library could not be backed up, so it was not replaced: {before.Message}"));
            }

            keptAs = before.Path;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var error = await Task.Run(() => Swap(pending), cancellationToken).ConfigureAwait(false);
            if (error != null)
            {
                // Not tried again at every start; the user can stage it again
                TryDelete(pending);
                return Report(BackupResult.Failed($"The backup could not replace the library, so your library was not changed: {error}"));
            }
        }
        finally
        {
            _gate.Release();
        }

        var message = keptAs == null
            ? $"Restored the library from the backup ({check.Message})."
            : $"Restored the library from the backup ({check.Message}). The library before the restore was kept as {Path.GetFileName(keptAs)}.";
        _logger.LogInformation("Restore applied: {Message}", message);
        return new BackupResult(true, message, keptAs);

        BackupResult Report(BackupResult result)
        {
            _logger.LogError("Restore failed: {Message}", result.Message);
            return result;
        }
    }

    /// <summary>Bytes as the user reads them, e.g. "1.4 MB".</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes} bytes"
            : string.Create(CultureInfo.InvariantCulture, $"{size:0.#} {units[unit]}");
    }

    private async Task<BackupResult> CreateAsync(BackupKind kind, string? reason, CancellationToken cancellationToken, bool prune = true)
    {
        using var activity = new LibraryActivity();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Create(kind, reason, prune), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private BackupResult Create(BackupKind kind, string? reason, bool prune = true)
    {
        var dbPath = DatabasePath;
        var backupsFolder = _backupsFolder ?? FolderFor(dbPath);
        try
        {
            if (!File.Exists(dbPath))
            {
                return BackupResult.Failed($"There is no database to back up at {dbPath}.");
            }

            Directory.CreateDirectory(backupsFolder);
            var target = NewFileName(backupsFolder, kind, reason);
            var started = DateTime.UtcNow;
            var error = CopyChecked(dbPath, target);
            if (error != null)
            {
                _logger.LogError("Backup of {Database} failed: {Error}", dbPath, error);
                return BackupResult.Failed($"The backup failed: {error}");
            }

            var size = new FileInfo(target).Length;
            _logger.LogInformation("Backed up the database to {Path} ({Size}, {Kind}) in {Ms} ms",
                target, FormatSize(size), kind, (int)(DateTime.UtcNow - started).TotalMilliseconds);
            if (prune)
            {
                Prune(backupsFolder);
            }
            return new BackupResult(true, $"Backed up the library to {Path.GetFileName(target)} ({FormatSize(size)}).", target);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Backup of {Database} to {Folder} failed", dbPath, backupsFolder);
            return BackupResult.Failed($"The backup failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Copies a database with the online backup and keeps the copy only when it passes the integrity check.
    /// Returns what went wrong, or null.
    /// </summary>
    private string? CopyChecked(string source, string target)
    {
        var temporary = target + ".tmp";
        TryDelete(temporary);
        try
        {
            using (var from = Open(source, SqliteOpenMode.ReadWrite))
            using (var to = Open(temporary, SqliteOpenMode.ReadWriteCreate))
            {
                from.BackupDatabase(to);

                // A backup is a single file: no -wal or -shm next to it
                Execute(to, "PRAGMA journal_mode=DELETE;");
            }

            var integrity = ReadIntegrity(temporary);
            if (integrity != null)
            {
                TryDelete(temporary);
                return $"the copy failed its integrity check ({integrity}) and was deleted";
            }

            File.Move(temporary, target, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            return ex.Message;
        }
    }

    private BackupCheck Check(string path)
    {
        if (!File.Exists(path))
        {
            return new BackupCheck(false, $"The file {path} does not exist.");
        }

        try
        {
            var integrity = ReadIntegrity(path);
            if (integrity != null)
            {
                return new BackupCheck(false, $"The file is damaged: {integrity}");
            }

            using var connection = Open(path, SqliteOpenMode.ReadOnly);
            var tables = ReadStrings(connection, "SELECT name FROM sqlite_master WHERE type = 'table'")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!tables.Contains("__EFMigrationsHistory"))
            {
                return new BackupCheck(false, "The file is not a Jo3ba database.");
            }

            var newest = ReadStrings(connection, "SELECT MigrationId FROM __EFMigrationsHistory").Max(StringComparer.Ordinal);
            var known = KnownMigrations.Count == 0 ? null : KnownMigrations[^1];
            if (newest != null && known != null && string.CompareOrdinal(newest, known) > 0)
            {
                return new BackupCheck(false,
                    $"The file is from a newer version of Jo3ba ({MigrationName(newest)}). Update the app before restoring it.",
                    newest);
            }

            var channels = tables.Contains("Channels") ? ReadCount(connection, "Channels") : 0;
            var videos = tables.Contains("Videos") ? ReadCount(connection, "Videos") : 0;
            return new BackupCheck(true, $"{channels} channels, {videos} videos", newest, channels, videos);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return new BackupCheck(false, $"The file cannot be read as a database: {ex.Message}");
        }
    }

    // Attaching a library must not apply a staged restore, prune existing backups, or proceed after a failed backup.
    internal async Task BackUpBeforeMigrationAsync()
    {
        var change = FindSchemaChange();
        if (change == null) return;
        var result = await CreateAsync(BackupKind.BeforeChange, change, CancellationToken.None, prune: false).ConfigureAwait(false);
        if (!result.Success) throw new IOException(result.Message);
    }

    /// <summary>First pending migration or schema repair, or null for an up-to-date database.</summary>
    private string? FindSchemaChange()
    {
        if (!File.Exists(DatabasePath))
        {
            return null;
        }

        using var connection = Open(DatabasePath, SqliteOpenMode.ReadWrite);
        var tables = ReadStrings(connection, "SELECT name FROM sqlite_master WHERE type = 'table'")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var applied = tables.Contains("__EFMigrationsHistory")
            ? ReadStrings(connection, "SELECT MigrationId FROM __EFMigrationsHistory").ToHashSet(StringComparer.Ordinal)
            : [];

        var pending = KnownMigrations.Where(m => !applied.Contains(m)).ToList();
        if (pending.Count > 0)
        {
            _logger.LogInformation("Migrations to run: {Migrations}", string.Join(", ", pending));
            return MigrationName(pending[^1]);
        }

        using var model = MakeItOfflineDbContext.CreateModelOnly();
        var missing = SchemaRepair.FindMissingPartsAsync(model, connection).GetAwaiter().GetResult();
        if (missing.Count > 0)
        {
            _logger.LogInformation("Schema parts to add: {Parts}", string.Join(", ", missing.Select(p => p.Description)));
            return "schema-change";
        }

        return null;
    }

    /// <summary>Puts the staged file in place of the database. Returns what went wrong, or null.</summary>
    private string? Swap(string pending)
    {
        var moved = new List<(string From, string To)>();
        var stamp = _now().ToString(TimeFormat, CultureInfo.InvariantCulture);
        try
        {
            // The -wal and -shm belong to the old database; its committed changes are in the backup made before
            foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                var file = DatabasePath + suffix;
                if (File.Exists(file))
                {
                    var aside = $"{DatabasePath}.replaced-{stamp}{suffix}";
                    File.Move(file, aside, overwrite: true);
                    moved.Add((file, aside));
                }
            }

            File.Copy(pending, DatabasePath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not put the restored database in place; putting the old one back");
            TryDelete(moved.Count > 0 ? DatabasePath : string.Empty);
            foreach (var (from, to) in Enumerable.Reverse(moved))
            {
                try
                {
                    File.Move(to, from, overwrite: true);
                }
                catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
                {
                    _logger.LogError(undo, "Could not put {File} back; it is at {Aside}", from, to);
                }
            }

            return ex.Message;
        }

        foreach (var (_, aside) in moved)
        {
            TryDelete(aside);
        }

        TryDelete(pending);
        return null;
    }

    private void Prune(string backupsFolder)
    {
        var backups = ListBackupsInFolder(backupsFolder);
        var mode = _settings.Backup.Mode;
        var keep = Math.Max(1, _settings.Backup.KeepCount);
        var keepAutomatic = mode == BackupMode.KeepOne ? 1 : keep;
        var cutoff = _now() - BeforeChangeKeepTime;

        var extra = backups.Where(b => b.Kind == BackupKind.Automatic).Skip(keepAutomatic)
            .Concat(backups.Where(b => b.Kind == BackupKind.Manual).Skip(keep))
            .Concat(backups.Where(b => b.Kind == BackupKind.BeforeChange).Skip(keep).Where(b => b.CreatedAt < cutoff));

        foreach (var backup in extra)
        {
            if (TryDelete(backup.Path))
            {
                _logger.LogInformation("Removed old backup {Path}", backup.Path);
            }
        }
    }

    private string NewFileName(string backupsFolder, BackupKind kind, string? reason)
    {
        var suffix = kind switch
        {
            BackupKind.Manual => "-manual",
            BackupKind.BeforeChange => "-before-" + Sanitize(reason ?? "change"),
            _ => string.Empty
        };
        var name = FilePrefix + _now().ToString(TimeFormat, CultureInfo.InvariantCulture) + suffix;
        var path = Path.Combine(backupsFolder, name + ".db");
        for (var n = 2; File.Exists(path); n++)
        {
            path = Path.Combine(backupsFolder, $"{name}_{n}.db");
        }

        return path;
    }

    private static BackupInfo? Describe(FileInfo file)
    {
        var match = BackupNamePattern().Match(file.Name);
        if (!match.Success
            || !DateTime.TryParseExact(match.Groups["time"].Value, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var created))
        {
            return null;
        }

        var kind = match.Groups["kind"].Value switch
        {
            "manual" => BackupKind.Manual,
            "" => BackupKind.Automatic,
            _ => BackupKind.BeforeChange
        };
        var reason = match.Groups["reason"].Success ? match.Groups["reason"].Value : null;
        return new BackupInfo(file.FullName, created, file.Length, kind, reason);
    }

    [GeneratedRegex(@"^(?:jo3ba|makeitoffline)-(?<time>\d{8}-\d{6})(?:-(?<kind>manual|before-(?<reason>.+?)))?(?:_\d+)?\.db$")]
    private static partial Regex BackupNamePattern();

    private static string Sanitize(string text) => Regex.Replace(text, "[^A-Za-z0-9-]+", "-").Trim('-');

    private static string MigrationName(string id)
    {
        var split = id.IndexOf('_');
        return split < 0 ? id : id[(split + 1)..];
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        // Without pooling the file is closed when the connection is, so it can be moved or deleted right after
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false
        }.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>Null when the database is sound, or else what the integrity check found.</summary>
    private static string? ReadIntegrity(string path)
    {
        try
        {
            using var connection = Open(path, SqliteOpenMode.ReadOnly);
            var lines = ReadStrings(connection, "PRAGMA integrity_check;");
            return lines.Count == 1 && lines[0] == "ok" ? null : string.Join("; ", lines.Take(5));
        }
        catch (SqliteException ex)
        {
            return ex.Message;
        }
    }

    private static List<string> ReadStrings(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0))
                values.Add(reader.GetString(0));
        }

        return values;
    }

    private static int ReadCount(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private bool TryDelete(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not delete {Path}: {Error}", path, ex.Message);
            return false;
        }
    }
}
