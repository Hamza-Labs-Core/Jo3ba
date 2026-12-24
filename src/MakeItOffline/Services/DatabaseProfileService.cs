using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

public interface IDatabaseProfileService
{
    IReadOnlyList<DatabaseProfile> GetProfiles();
    DatabaseProfile GetActiveProfile();
    Task<DatabaseProfile> CreateProfileAsync(string name, string? customFilePath = null);
    Task<DatabaseProfile> AddExistingDatabaseAsync(string name, string existingDbPath);
    void RenameProfile(string id, string newName);
    void RemoveProfile(string id, bool deleteFileOnDisk = false);
    Task SwitchProfileAsync(string id);

    /// <summary>The download folder this database uses when it is open.</summary>
    string DownloadFolderOf(DatabaseProfile profile);

    /// <summary>Gives a database its own download folder. No files are moved.</summary>
    Task SetDownloadFolderAsync(string id, string folder);
    event EventHandler? DatabaseSwitched;
}

// Manual downloads, polling and scheduled checks run on different service instances.
// Synchronize the short path change with the start of work, never hold a lock over an await.
internal sealed class LibraryActivityTracker
{
    public static LibraryActivityTracker Global { get; } = new();

    private readonly object _sync = new();
    private int _running;

    public bool IsBusy { get { lock (_sync) return _running != 0; } }

    public LibraryActivity Enter() => new(this);

    internal void Increment() { lock (_sync) _running++; }
    internal void Decrement() { lock (_sync) _running--; }

    public void WhileIdle(Action action)
    {
        if (!TryWhileIdle(action)) throw new InvalidOperationException(DatabaseProfileService.BusyMessage);
    }

    /// <summary>Runs the action while no check, download or other library work runs or can start; false when some runs now.</summary>
    public bool TryWhileIdle(Action action)
    {
        lock (_sync)
        {
            if (_running != 0) return false;
            action();
            return true;
        }
    }
}

internal sealed class LibraryActivity : IDisposable
{
    private readonly LibraryActivityTracker _tracker;
    private bool _disposed;

    public LibraryActivity() : this(LibraryActivityTracker.Global) { }

    internal LibraryActivity(LibraryActivityTracker tracker)
    {
        _tracker = tracker;
        _tracker.Increment();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _tracker.Decrement();
    }

    public static bool IsBusy => LibraryActivityTracker.Global.IsBusy;
    public static void WhileIdle(Action action) => LibraryActivityTracker.Global.WhileIdle(action);
}

public sealed class DatabaseProfileService : IDatabaseProfileService, IDbContextFactory<MakeItOfflineDbContext>
{
    private sealed record Registry(string ActiveId, DatabaseProfile[] Profiles);
    private readonly string _registryPath;
    private readonly string _defaultPath;
    private readonly ILoggerService _logger;
    private readonly Func<AppSettings>? _getSettings;
    private readonly Func<AppSettings, Task>? _saveSettings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Registry _registry;
    internal Func<bool>? IsBusy { get; set; }
    internal DownloadQueueManager? Queue { get; set; }
    internal LibraryActivityTracker ActivityTracker { get; set; } = LibraryActivityTracker.Global;

    /// <summary>Finishes the search index of the open database in the background, after a switch to one without it.</summary>
    internal Action? BuildSearchIndex { get; set; }

    /// <summary>Stops that work before another database is opened. Returns whether it was running.</summary>
    internal Func<Task<bool>>? StopSearchIndexBuild { get; set; }
    public event EventHandler? DatabaseSwitched;

    public DatabaseProfileService(
        string registryPath,
        string defaultPath,
        ILoggerService logger,
        Func<bool>? isBusy = null,
        Func<AppSettings>? getSettings = null,
        Func<string, string>? mapLegacyPath = null,
        Func<AppSettings, Task>? saveSettings = null)
    {
        _registryPath = AppPaths.NormalizePath(registryPath);
        _defaultPath = AppPaths.NormalizePath(defaultPath);
        _logger = logger;
        _getSettings = getSettings;
        _saveSettings = saveSettings;
        IsBusy = isBusy;
        Directory.CreateDirectory(Path.GetDirectoryName(_defaultPath)!);
        if (File.Exists(_registryPath))
        {
            Registry? loaded;
            try
            {
                loaded = JsonSerializer.Deserialize<Registry>(File.ReadAllText(_registryPath));
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("Cannot read the database registry.", ex);
            }

            if (loaded == null ||
                loaded.Profiles is not { Length: > 0 } ||
                string.IsNullOrWhiteSpace(loaded.ActiveId) ||
                loaded.Profiles.Count(p => p != null && p.Id == loaded.ActiveId) != 1 ||
                loaded.Profiles.Any(p => p == null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.DatabasePath)))
            {
                throw new InvalidDataException("The database registry is invalid or corrupted.");
            }

            _registry = MapLegacyPaths(loaded, mapLegacyPath ?? (path => AppPaths.MapLegacy(path)));
            var active = GetActiveProfile();
            if (!AppPaths.SamePath(active.DatabasePath, _defaultPath) && !File.Exists(active.DatabasePath))
            {
                var fallback = _registry.Profiles.FirstOrDefault(p => AppPaths.SamePath(p.DatabasePath, _defaultPath) && File.Exists(_defaultPath))
                    ?? _registry.Profiles.FirstOrDefault(p => File.Exists(p.DatabasePath))
                    ?? throw new FileNotFoundException("Reconnect the drive containing your library.", active.DatabasePath);
                _logger.LogWarning("Library {Path} unavailable, opening {Fallback}", active.DatabasePath, fallback.DatabasePath);
                Save(WithActive(fallback));
            }

            // Databases from before each had its own folder keep the one they all used
            if (CurrentDownloadFolder != null && _registry.Profiles.Any(p => p.Id != _registry.ActiveId && p.DownloadFolder == null))
                Save(WithActive(GetActiveProfile()));

            // Also after a switch that was cut short between the list and the settings
            Task.Run(ApplyDownloadFolderAsync).GetAwaiter().GetResult();
        }
        else
        {
            var now = DateTime.UtcNow;
            _registry = new("default", [new("default", "Default Library", _defaultPath, now, now)]);
            Save(_registry);
        }
    }

    /// <summary>
    /// A library list from before the rename names libraries in the Make-It-Offline folder; once the data folders are
    /// the Jo3ba folders, those are opened there (<see cref="AppPaths.MapLegacy"/>). Only in memory: the file is
    /// written with the new paths the next time the list changes.
    /// </summary>
    private Registry MapLegacyPaths(Registry registry, Func<string, string> map)
    {
        var changed = false;
        var profiles = registry.Profiles.Select(profile =>
        {
            var folder = profile.DownloadFolder is { } own ? map(own) : null;
            if (!string.Equals(folder, profile.DownloadFolder, StringComparison.Ordinal))
            {
                changed = true;
                profile = profile with { DownloadFolder = folder };
            }

            var mapped = map(profile.DatabasePath);
            if (string.Equals(mapped, profile.DatabasePath, StringComparison.Ordinal))
                return profile;

            _logger.LogInformation("Library {Path} is in the renamed data folder; opening it at {NewPath}", profile.DatabasePath, mapped);
            changed = true;
            return profile with { DatabasePath = mapped };
        }).ToArray();

        return changed ? registry with { Profiles = profiles } : registry;
    }

    public IReadOnlyList<DatabaseProfile> GetProfiles() => Array.AsReadOnly(_registry.Profiles);
    public DatabaseProfile GetActiveProfile()
    {
        var snapshot = _registry;
        return snapshot.Profiles.Single(p => p.Id == snapshot.ActiveId);
    }

    public MakeItOfflineDbContext CreateDbContext()
    {
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = GetActiveProfile().DatabasePath,
            Mode = SqliteOpenMode.ReadWrite
        };
        return new MakeItOfflineDbContext(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(connection.ToString()).Options);
    }

    public Task<DatabaseProfile> CreateProfileAsync(string name, string? customFilePath = null) =>
        RegisterAsync(name, customFilePath, false);

    public Task<DatabaseProfile> AddExistingDatabaseAsync(string name, string existingDbPath) =>
        RegisterAsync(name, existingDbPath, true);

    private async Task<DatabaseProfile> RegisterAsync(string name, string? path, bool existing)
    {
        Enter();
        try
        {
            name = ValidateName(name);
            var id = Guid.NewGuid().ToString("N");
            if (existing || path != null)
            {
                path = ValidateCustomPath(path);
            }
            else
            {
                path = AppPaths.NormalizePath(Path.Combine(Path.GetDirectoryName(_defaultPath)!, id + ".db"));
            }

            if (_registry.Profiles.Any(p => AppPaths.SamePath(p.DatabasePath, path)))
            {
                _logger.LogWarning("Rejected duplicate database path {Path}", path);
                throw new InvalidOperationException("This database is already in the list.");
            }

            await Task.Run(() => InitializeAsync(path, existing));
            var now = DateTime.UtcNow;
            var profile = new DatabaseProfile(id, name, path, now, now, CurrentDownloadFolder);
            Save(_registry with { Profiles = [.. _registry.Profiles, profile] });
            _logger.LogInformation("Registered database {ProfileId} at {Path}", id, path);
            return profile;
        }
        finally { _gate.Release(); }
    }

    /// <summary>Returns whether the search index still has to be finished in the background.</summary>
    private async Task<bool> InitializeAsync(string path, bool existing)
    {
        var reservedNewFile = false;
        try
        {
            if (existing)
            {
                if (!File.Exists(path)) throw new FileNotFoundException("Database file not found.", path);
                var folder = BackupService.FolderFor(path, _defaultPath);
                var settings = _getSettings?.Invoke() ?? new AppSettings();
                var backups = new BackupService(settings, _logger, path, folder, null);
                var check = await backups.CheckAsync(path);
                if (!check.IsValid) throw new InvalidDataException(check.Message);
                await backups.BackUpBeforeMigrationAsync();
            }
            else
            {
                var parentDir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parentDir))
                    Directory.CreateDirectory(parentDir);

                // Reserve the filename exclusively. Never truncate a file selected in the save picker.
                using var reservation = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                reservedNewFile = true;
            }

            using var database = new DatabaseService(path);
            await database.InitializeAsync();
            if (database.SearchIndexPending)
            {
                await using var context = new MakeItOfflineDbContext(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
                    .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path }.ToString()).Options);
                await new LibraryIndexSetup(context).BuildWordIndexAsync();
            }

            return database.SearchIndexPending;
        }
        catch when (reservedNewFile)
        {
            DeleteDatabaseAndSidecars(path, bestEffort: true);
            throw;
        }
    }

    public void RenameProfile(string id, string newName)
    {
        Enter();
        try
        {
            var profile = Find(id) with { Name = ValidateName(newName, id) };
            Save(_registry with { Profiles = Replace(profile) });
            _logger.LogInformation("Renamed library {ProfileId} to {Name}", id, profile.Name);
        }
        finally { _gate.Release(); }
    }

    public void RemoveProfile(string id, bool deleteFileOnDisk = false)
    {
        Enter();
        try
        {
            var profile = Find(id);
            if (_registry.ActiveId == id)
            {
                _logger.LogWarning("Rejected removing active library {ProfileId}", id);
                throw new InvalidOperationException("Switch libraries before removing the active database.");
            }

            if (deleteFileOnDisk)
            {
                DeleteDatabaseAndSidecars(profile.DatabasePath, bestEffort: false);
            }

            Save(_registry with { Profiles = _registry.Profiles.Where(p => p.Id != id).ToArray() });
            _logger.LogInformation("Removed library {ProfileId}, delete file: {Delete}", id, deleteFileOnDisk);
        }
        finally { _gate.Release(); }
    }

    public async Task SwitchProfileAsync(string id)
    {
        Enter();
        var goOnWithSearchIndex = false;
        try
        {
            if (id == _registry.ActiveId) return;
            var profile = Find(id);
            EnsureIdle();
            // The index of a large library takes a minute or more; it is no reason to refuse, and goes on the next time
            goOnWithSearchIndex = StopSearchIndexBuild != null && await StopSearchIndexBuild();
            var searchIndexPending = await Task.Run(() => InitializeAsync(profile.DatabasePath, true));
            EnsureIdle();
            profile = profile with { LastUsedAtUtc = DateTime.UtcNow };
            void Activate()
            {
                Save(WithActive(profile));
                SqliteConnection.ClearAllPools();
            }

            // The new folder is used from the moment the new database is open
            void UseFolder()
            {
                if (_getSettings?.Invoke() is { } settings && GetActiveProfile().DownloadFolder is { } folder)
                    settings.DownloadFolder = folder;
            }

            var hasSubscribers = DatabaseSwitched != null;
            ActivityTracker.WhileIdle(() =>
            {
                if (Queue == null) Activate();
                else Queue.SwitchDatabase(Activate, deferReload: hasSubscribers);
                UseFolder();
            });
            goOnWithSearchIndex = false;
            await ApplyDownloadFolderAsync();

            if (Queue != null && hasSubscribers)
            {
                await Queue.ClearQueueItemsOnUiAsync();
            }

            _logger.LogInformation("Switched to library {ProfileId} at {Path}", id, profile.DatabasePath);
            DatabaseSwitched?.Invoke(this, EventArgs.Empty);
            if (searchIndexPending) BuildSearchIndex?.Invoke();
        }
        finally
        {
            // The switch failed, so the database that was open stays open
            if (goOnWithSearchIndex) BuildSearchIndex?.Invoke();
            _gate.Release();
        }
    }

    public string DownloadFolderOf(DatabaseProfile profile) =>
        profile.DownloadFolder ?? CurrentDownloadFolder ?? AppPaths.DefaultDownloadFolder;

    public async Task SetDownloadFolderAsync(string id, string folder)
    {
        Enter();
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(folder);
            Save(_registry with { Profiles = Replace(Find(id) with { DownloadFolder = folder.Trim() }) });
            await ApplyDownloadFolderAsync();
            _logger.LogInformation("Database {ProfileId} downloads to {Folder}", id, folder);
        }
        finally { _gate.Release(); }
    }

    private string? CurrentDownloadFolder =>
        _getSettings?.Invoke().DownloadFolder is { } folder && !string.IsNullOrWhiteSpace(folder) ? folder : null;

    /// <summary>
    /// The list with another database open. Databases without a folder of their own keep the one that was used until
    /// now, so that a folder chosen for one database never changes the others.
    /// </summary>
    private Registry WithActive(DatabaseProfile next)
    {
        var current = CurrentDownloadFolder;
        return new(next.Id, Replace(next).Select(p => p.DownloadFolder == null && (p.Id != next.Id || next.Id != _registry.ActiveId) ? p with { DownloadFolder = current } : p).ToArray());
    }

    /// <summary>
    /// Puts the open database's folder in the settings, where every download reads it. The list forgets it only once
    /// the settings are saved.
    /// </summary>
    private async Task ApplyDownloadFolderAsync()
    {
        var active = GetActiveProfile();
        if (active.DownloadFolder is not { } folder || _getSettings?.Invoke() is not { } settings)
            return;

        settings.DownloadFolder = folder;
        try
        {
            if (_saveSettings != null)
                await _saveSettings(settings).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The list still has the folder, so the next start puts it in the settings
            _logger.LogWarning("Could not save the download folder of database {ProfileId}: {Error}", active.Id, ex.Message);
            return;
        }

        Save(_registry with { Profiles = Replace(active with { DownloadFolder = null }) });
    }

    internal const string BusyMessage = "Pause downloads and wait for running checks to finish before switching databases.";

    private void EnsureIdle()
    {
        if (ActivityTracker.IsBusy || IsBusy?.Invoke() == true)
        {
            _logger.LogWarning("Rejected database switch while library is busy");
            throw new InvalidOperationException(BusyMessage);
        }
    }

    private string ValidateCustomPath(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            _logger.LogWarning("Rejected empty database path");
            throw new ArgumentException("Choose a valid database file path.", nameof(rawPath));
        }

        var trimmed = rawPath.Trim();
        if (trimmed.EndsWith(Path.DirectorySeparatorChar) || trimmed.EndsWith(Path.AltDirectorySeparatorChar))
        {
            _logger.LogWarning("Rejected directory path for database: {Path}", trimmed);
            throw new ArgumentException("Choose a database file path, not a folder.", nameof(rawPath));
        }

        var segments = trimmed.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment == ".."))
        {
            _logger.LogWarning("Rejected database path with parent traversal: {Path}", trimmed);
            throw new ArgumentException("Database path cannot contain '..' segments.", nameof(rawPath));
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            _logger.LogWarning("Rejected non-rooted database path: {Path}", trimmed);
            throw new ArgumentException("Database path must be a full path.", nameof(rawPath));
        }

        var fullPath = AppPaths.NormalizePath(trimmed);
        var fileName = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(fileName) || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            _logger.LogWarning("Rejected database path with invalid file name: {Path}", trimmed);
            throw new ArgumentException("Choose a valid database file name.", nameof(rawPath));
        }

        if (Directory.Exists(fullPath))
        {
            _logger.LogWarning("Rejected existing directory as database path: {Path}", fullPath);
            throw new ArgumentException("Choose a database file path, not an existing folder.", nameof(rawPath));
        }

        return fullPath;
    }

    private void DeleteDatabaseAndSidecars(string databasePath, bool bestEffort)
    {
        SqliteConnection.ClearAllPools();
        foreach (var candidate in new[] { databasePath, databasePath + "-wal", databasePath + "-shm" })
        {
            try
            {
                if (File.Exists(candidate))
                    File.Delete(candidate);
            }
            catch (Exception ex) when (bestEffort)
            {
                _logger.LogWarning("Could not clean up {Path}: {Error}", candidate, ex.Message);
            }
        }
    }

    private void Enter()
    {
        if (!_gate.Wait(0)) throw new InvalidOperationException("Wait for the current database operation to finish.");
    }

    private DatabaseProfile Find(string id) => _registry.Profiles.FirstOrDefault(p => p.Id == id)
        ?? throw new KeyNotFoundException("Library not found.");

    private DatabaseProfile[] Replace(DatabaseProfile profile) =>
        _registry.Profiles.Select(p => p.Id == profile.Id ? profile : p).ToArray();

    private string ValidateName(string name, string? except = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = name.Trim();
        if (_registry.Profiles.Any(p => p.Id != except && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Choose a different library name.");
        return name;
    }

    private void Save(Registry registry)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_registryPath)!);
        var temp = _registryPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(registry));
        File.Move(temp, _registryPath, overwrite: true);
        _registry = registry;
    }
}
