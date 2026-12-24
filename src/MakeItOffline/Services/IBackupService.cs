using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Copies of the app's database: made at startup and on request, checked, pruned, and restored.
/// </summary>
public interface IBackupService
{
    /// <summary>The folder the backups are kept in.</summary>
    string BackupsFolder { get; }

    /// <summary>The database that is backed up and restored.</summary>
    string DatabasePath { get; }

    /// <summary>What went wrong with the last automatic backup or restore at startup, or null.</summary>
    string? LastProblem { get; }

    /// <summary>
    /// Run at startup before anything opens the database: applies a restore staged by
    /// <see cref="StageRestoreAsync"/>, then makes a backup when the database is about to be changed by a migration
    /// or by <see cref="Data.SchemaRepair"/>. Never throws.
    /// </summary>
    Task<StartupBackupReport> PrepareDatabaseAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The backup the backup mode asks for at startup (one, one a day, or one each start). Null when none was due.
    /// Never throws.
    /// </summary>
    Task<BackupResult?> RunScheduledBackupAsync(CancellationToken cancellationToken = default);

    /// <summary>Makes a backup now, whatever the mode. Never throws.</summary>
    Task<BackupResult> BackUpNowAsync(CancellationToken cancellationToken = default);

    /// <summary>The backups, newest first.</summary>
    IReadOnlyList<BackupInfo> ListBackups();

    /// <summary>How much space the backups folder takes, in bytes.</summary>
    long GetFolderSize();

    /// <summary>
    /// Whether a database file can be restored: it is not damaged, it is a Jo3ba database, and it is not
    /// from a newer version of the app. Never throws.
    /// </summary>
    Task<BackupCheck> CheckAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks the file and copies it to be restored at the next start. The current database is untouched until then.
    /// </summary>
    Task<BackupResult> StageRestoreAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the database with the staged restore, after keeping a backup of the current database.
    /// Null when no restore is staged. Never throws.
    /// </summary>
    Task<BackupResult?> ApplyPendingRestoreAsync(CancellationToken cancellationToken = default);
}

/// <summary>Why a backup was made.</summary>
public enum BackupKind
{
    /// <summary>Made at startup by the backup mode.</summary>
    Automatic,

    /// <summary>Made with "Back up now".</summary>
    Manual,

    /// <summary>Made before a migration, a schema repair or a restore changed the database. Kept for 30 days.</summary>
    BeforeChange
}

/// <summary>A backup file.</summary>
public sealed record BackupInfo(string Path, DateTime CreatedAt, long SizeBytes, BackupKind Kind, string? Reason) : ShownRecord
{
    public string FileName => System.IO.Path.GetFileName(Path);

    /// <summary>How the backup is listed.</summary>
    public string DisplayName =>
        $"{CreatedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}  ·  {BackupService.FormatSize(SizeBytes)}  ·  {Describe()}";

    public string Describe() => Kind switch
    {
        BackupKind.Manual => Loc.T("Backup.MadeWithBackUpNow"),
        BackupKind.BeforeChange => Loc.F("Backup.BeforeReason", Reason),
        _ => Loc.T("Backup.Automatic")
    };

    public override string ToString() => DisplayName;
}

/// <summary>What a backup or restore did.</summary>
public sealed record BackupResult(bool Success, string Message, string? Path = null)
{
    public static BackupResult Failed(string message) => new(false, message);
}

/// <summary>Whether a file can be restored, and what is in it.</summary>
public sealed record BackupCheck(bool IsValid, string Message, string? NewestMigration = null, int Channels = 0, int Videos = 0);

/// <summary>What happened to the database at startup before it was opened.</summary>
public sealed record StartupBackupReport(BackupResult? Restore, BackupResult? BeforeChange);
