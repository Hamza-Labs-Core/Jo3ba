using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Moves the data of an install from before the rename (the <c>Make-It-Offline</c> folders) to the <c>Jo3ba</c>
/// folders on the first start of a version that uses them. It runs in Program.Main before logging starts, so it
/// collects its steps for the log in <see cref="DataFolderMigrationReport"/>.
/// <para>
/// Data is never lost: a folder is renamed in one step, or copied, checked and only then put in place, with the old
/// folder left as it was and a note in it. When neither works, the app keeps using the old folder
/// (<see cref="AppPaths.ResolveDataFolder"/>) and tries again on the next start.
/// </para>
/// </summary>
public sealed class DataFolderMigration
{
    /// <summary>The note left in an old folder whose contents were copied, so it is not moved again.</summary>
    public const string MovedNoteFileName = "MOVED-TO-JO3BA.txt";

    /// <summary>A settings file is kept with this ending before its paths are changed.</summary>
    public const string SettingsBackupSuffix = ".before-jo3ba";

    /// <summary>The app's process name before the rename.</summary>
    public const string LegacyProcessName = "MakeItOffline.Avalonia";

    private const string PartialSuffix = ".partial";

    private readonly string _localRoot;
    private readonly string _roamingRoot;
    private readonly string _videosRoot;
    private readonly DataFolderMigrationReport _report = new();

    // Each old folder that moved, and where its contents are now
    private readonly List<(string Old, string New)> _moved = [];

    public DataFolderMigration(string localRoot, string roamingRoot, string videosRoot)
    {
        _localRoot = localRoot;
        _roamingRoot = roamingRoot;
        _videosRoot = videosRoot;
    }

    /// <summary>Renames a folder. Tests replace it to act as if a file in the folder were open.</summary>
    internal Action<string, string> MoveDirectory { get; init; } = Directory.Move;

    /// <summary>Copies a file. Tests replace it to act as if a file could not be read.</summary>
    internal Action<string, string> CopyFile { get; init; } = (source, target) => File.Copy(source, target, overwrite: false);

    /// <summary>Whether the app from before the rename still runs (for example its updater, closing).</summary>
    internal Func<bool> IsLegacyAppRunning { get; init; } = DefaultIsLegacyAppRunning;

    internal int RenameAttempts { get; init; } = 10;
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(300);
    internal TimeSpan LegacyAppWait { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Moves the data of the user's folders. See <see cref="AppPaths"/>.</summary>
    public static DataFolderMigrationReport RunForCurrentUser()
    {
        DataFolderMigrationReport report;
        try
        {
            report = new DataFolderMigration(AppPaths.LocalRoot, AppPaths.RoamingRoot, AppPaths.VideosRoot).Run();
        }
        catch (Exception ex)
        {
            report = new DataFolderMigrationReport();
            report.Warn($"Moving the data to the Jo3ba folders stopped: {ex}");
        }

        AppPaths.ForgetDataFolders();
        return report;
    }

    public DataFolderMigrationReport Run()
    {
        var roots = new List<string> { _localRoot };
        if (!AppPaths.SamePath(_roamingRoot, _localRoot))
            roots.Add(_roamingRoot);

        if (!roots.Any(NeedsMove))
            return _report;

        _report.Info($"Found data from before the rename in {string.Join(" and ", roots.Where(NeedsMove))}");
        if (!WaitForLegacyApp())
        {
            _report.Warn("The app from before the rename is still running. The data stays in the old folders until the next start.");
            return _report;
        }

        foreach (var root in roots)
            MoveRoot(root);

        if (_moved.Count == 0)
            return _report;

        var roamingFolder = AppPaths.ResolveDataFolder(_roamingRoot);
        var localFolder = AppPaths.ResolveDataFolder(_localRoot);
        RewriteSettings(Path.Combine(roamingFolder, "settings.json"), pinDownloadFolder: true);
        RewriteSettings(Path.Combine(localFolder, "appsettings.json"), pinDownloadFolder: false);
        var registry = Path.Combine(roamingFolder, "databases.json");
        var databases = RewriteSettings(registry, pinDownloadFolder: false);
        RewriteDatabases(databases, AppPaths.DefaultDatabaseIn(localFolder));
        _report.Info("Moving the data to the Jo3ba folders finished");
        return _report;
    }

    private static bool NeedsMove(string root) =>
        new[] { AppPaths.LegacyFolderName, AppPaths.OlderLegacyFolderName }
            .Select(name => Path.Combine(root, name))
            .Any(folder => Directory.Exists(folder) && !File.Exists(Path.Combine(folder, MovedNoteFileName)));

    private bool WaitForLegacyApp()
    {
        var watch = Stopwatch.StartNew();
        var waiting = false;
        while (IsLegacyAppRunning())
        {
            if (watch.Elapsed >= LegacyAppWait)
                return false;
            if (!waiting)
                _report.Info("Waiting for the app from before the rename to close");
            waiting = true;
            Thread.Sleep(200);
        }

        return true;
    }

    private static bool DefaultIsLegacyAppRunning()
    {
        var processes = Process.GetProcessesByName(LegacyProcessName);
        try
        {
            return processes.Any(p => p.Id != Environment.ProcessId);
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    private void MoveRoot(string root)
    {
        var target = Path.Combine(root, AppPaths.FolderName);
        var legacy = Path.Combine(root, AppPaths.LegacyFolderName);
        var older = Path.Combine(root, AppPaths.OlderLegacyFolderName);

        if (IsPending(legacy))
        {
            var moved = Directory.Exists(target) ? MergeFolder(legacy, target) : MoveFolder(legacy, target);
            if (!moved)
            {
                _report.Warn($"Keeping the data in {legacy}. The app tries again on the next start.");
                return;
            }
        }

        // FFmpeg and the download archive were kept in this folder. Only once the main folder moved, so a failed
        // move never makes a Jo3ba folder that would hide the old one.
        if (IsPending(older))
        {
            if (Directory.Exists(target))
                MergeFolder(older, target);
            else
                MoveFolder(older, target);
        }
    }

    private static bool IsPending(string folder) =>
        Directory.Exists(folder) && !File.Exists(Path.Combine(folder, MovedNoteFileName));

    /// <summary>Puts a whole folder in the place of the new one, which does not exist yet.</summary>
    private bool MoveFolder(string source, string target)
    {
        if (TryRename(source, target))
        {
            _moved.Add((source, target));
            _report.Info($"Moved {source} to {target}");
            return true;
        }

        _report.Info($"Could not rename {source}. Copying it instead.");
        var partial = target + PartialSuffix;
        try
        {
            if (Directory.Exists(partial))
            {
                _report.Info($"Removing {partial}, left by an earlier attempt");
                Directory.Delete(partial, recursive: true);
            }

            var count = CopyTree(source, partial);
            _report.Info($"Copied {count} files to {partial}");
            var problem = FindDifference(source, partial);
            if (problem != null)
                throw new IOException($"The copy is not the same as the original: {problem}");

            _report.Info("Checked the copy against the original");
            Directory.Move(partial, target);
            _moved.Add((source, target));
            WriteNote(source, $"The app copied this folder to {target} and uses that copy now. " +
                                      "This folder was left as it was. You can delete it once the app works.");
            _report.Info($"Copied {source} to {target} and left the old folder in place");
            return true;
        }
        catch (Exception ex)
        {
            _report.Warn($"Could not copy {source} to {target}: {ex.Message}");
            try
            {
                if (Directory.Exists(partial))
                    Directory.Delete(partial, recursive: true);
            }
            catch (Exception cleanup)
            {
                _report.Warn($"Could not remove the unfinished copy {partial}: {cleanup.Message}");
            }

            return false;
        }
    }

    /// <summary>Moves what is in an old folder into the new one, which exists already. Nothing is overwritten.</summary>
    private bool MergeFolder(string source, string target)
    {
        var left = new List<string>();
        foreach (var entry in Directory.EnumerateFileSystemEntries(source).ToList())
        {
            var name = Path.GetFileName(entry);
            var destination = Path.Combine(target, name);
            if (File.Exists(destination) || Directory.Exists(destination))
            {
                _report.Warn($"Left {entry} where it is: {destination} exists already");
                left.Add(name);
                continue;
            }

            try
            {
                if (Directory.Exists(entry))
                {
                    if (!TryRename(entry, destination))
                    {
                        CopyTree(entry, destination + PartialSuffix);
                        var problem = FindDifference(entry, destination + PartialSuffix);
                        if (problem != null)
                            throw new IOException($"The copy is not the same as the original: {problem}");
                        Directory.Move(destination + PartialSuffix, destination);
                        left.Add(name);
                        _report.Info($"Copied {entry} to {destination} and left the original");
                    }
                    else
                    {
                        _report.Info($"Moved {entry} to {destination}");
                    }
                }
                else
                {
                    File.Move(entry, destination);
                    _report.Info($"Moved {entry} to {destination}");
                }

                _moved.Add((entry, destination));
            }
            catch (Exception ex)
            {
                _report.Warn($"Could not move {entry} to {destination}: {ex.Message}");
                left.Add(name);
                try
                {
                    if (Directory.Exists(destination + PartialSuffix))
                        Directory.Delete(destination + PartialSuffix, recursive: true);
                }
                catch (Exception cleanup)
                {
                    _report.Warn($"Could not remove the unfinished copy {destination + PartialSuffix}: {cleanup.Message}");
                }
            }
        }

        if (left.Count == 0)
        {
            try
            {
                Directory.Delete(source);
                _report.Info($"Removed the empty folder {source}");
            }
            catch (Exception ex)
            {
                _report.Warn($"Could not remove the empty folder {source}: {ex.Message}");
            }
        }
        else
        {
            WriteNote(source, $"The app moved what it could from this folder to {target}. " +
                                      $"These were left here: {string.Join(", ", left)}.");
        }

        return true;
    }

    private bool TryRename(string source, string target)
    {
        for (var attempt = 1; attempt <= Math.Max(1, RenameAttempts); attempt++)
        {
            try
            {
                MoveDirectory(source, target);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _report.Info($"Rename attempt {attempt} of {source} failed: {ex.Message}");
                if (attempt < RenameAttempts)
                    Thread.Sleep(RetryDelay);
            }
        }

        return false;
    }

    private int CopyTree(string source, string target)
    {
        Directory.CreateDirectory(target);
        var count = 0;
        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));

        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            CopyFile(file, Path.Combine(target, Path.GetRelativePath(source, file)));
            count++;
        }

        return count;
    }

    /// <summary>The first file that differs between a folder and its copy, or null when they are the same.</summary>
    internal static string? FindDifference(string source, string copy)
    {
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var copied = Path.Combine(copy, relative);
            if (!File.Exists(copied))
                return $"{relative} is missing";
            if (new FileInfo(file).Length != new FileInfo(copied).Length)
                return $"{relative} has another size";

            // The library and settings are compared byte for byte; the rest (thumbnails, logs) by size
            var extension = Path.GetExtension(file);
            if (extension is ".db" or ".json" && !SameContent(file, copied))
                return $"{relative} has other contents";
        }

        return null;
    }

    private static bool SameContent(string a, string b)
    {
        using var first = File.OpenRead(a);
        using var second = File.OpenRead(b);
        return SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second));
    }

    private void WriteNote(string folder, string text)
    {
        try
        {
            File.WriteAllText(Path.Combine(folder, MovedNoteFileName), $"Jo3ba{Environment.NewLine}{text}{Environment.NewLine}");
        }
        catch (Exception ex)
        {
            _report.Warn($"Could not leave a note in {folder}: {ex.Message}");
        }
    }

    /// <summary>The path in the new folder for a path in an old one, or null when it was not in a moved folder.</summary>
    internal string? NewPathFor(string path)
    {
        foreach (var (oldPath, newPath) in _moved)
        {
            var rest = RestOf(path, oldPath);
            if (rest != null)
                return newPath + rest;
        }

        return null;
    }

    private static string? RestOf(string path, string folder)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!path.StartsWith(folder, comparison))
            return null;
        var rest = path[folder.Length..];
        return rest.Length == 0 || rest[0] == '/' || rest[0] == '\\' ? rest : null;
    }

    /// <summary>
    /// Changes the paths in a settings file that point into a moved folder. Returns the database paths in it
    /// (for databases.json), after the change.
    /// </summary>
    private List<string> RewriteSettings(string file, bool pinDownloadFolder)
    {
        var databases = new List<string>();
        if (!File.Exists(file))
            return databases;

        try
        {
            var root = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            if (root == null)
                return databases;

            var changed = RewriteNode(root, databases);
            if (pinDownloadFolder && root is JsonObject settings)
                changed |= PinDownloadFolder(settings);

            if (changed > 0)
            {
                File.Copy(file, file + SettingsBackupSuffix, overwrite: true);
                var temp = file + ".tmp";
                File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, file, overwrite: true);
                _report.Info($"Changed {changed} paths in {file}; the old file is {file + SettingsBackupSuffix}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            _report.Warn($"Could not change the paths in {file}: {ex.Message}");
        }

        return databases;
    }

    private int RewriteNode(JsonNode node, List<string> databases)
    {
        var changed = 0;
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj.ToList())
                {
                    if (child is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        var updated = NewPathFor(text);
                        if (updated != null)
                        {
                            obj[key] = updated;
                            changed++;
                        }

                        if (key == "DatabasePath")
                            databases.Add(updated ?? text);
                    }
                    else if (child != null)
                    {
                        changed += RewriteNode(child, databases);
                    }
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        if (NewPathFor(text) is { } updated)
                        {
                            array[i] = updated;
                            changed++;
                        }
                    }
                    else if (array[i] is { } child)
                    {
                        changed += RewriteNode(child, databases);
                    }
                }

                break;
        }

        return changed;
    }

    /// <summary>
    /// The default download folder is now Videos/Jo3ba. An install whose settings name no folder keeps downloading to
    /// the old Videos/Make-It-Offline, where its files are. A folder named in the settings is never changed.
    /// </summary>
    private int PinDownloadFolder(JsonObject settings)
    {
        var name = settings.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, "DownloadFolder", StringComparison.OrdinalIgnoreCase));
        if (name != null && settings[name] is JsonValue value && value.TryGetValue<string>(out var folder) && !string.IsNullOrWhiteSpace(folder))
            return 0;

        var old = Path.Combine(_videosRoot, AppPaths.LegacyFolderName);
        if (!Directory.Exists(old))
            return 0;

        settings[name ?? "DownloadFolder"] = old;
        _report.Info($"Downloads keep going to {old}, where the downloaded files are");
        return 1;
    }

    /// <summary>
    /// Changes the paths in the libraries that point into a moved folder (cached avatars, banners, thumbnails), and
    /// moves the backups of other libraries, which are kept in folders named after the library's path.
    /// </summary>
    private void RewriteDatabases(List<string> registered, string defaultDatabase)
    {
        var paths = registered.Append(defaultDatabase)
            .Where(File.Exists)
            .DistinctBy(p => OperatingSystem.IsWindows() ? Path.GetFullPath(p).ToUpperInvariant() : Path.GetFullPath(p))
            .ToList();

        foreach (var path in paths)
        {
            try
            {
                var count = RewriteDatabase(path);
                _report.Info(count > 0 ? $"Changed {count} paths in {path}" : $"No paths to change in {path}");
            }
            catch (Exception ex)
            {
                _report.Warn($"Could not change the paths in {path}: {ex.Message}. Avatars and banners are fetched again.");
            }
        }

        MoveLibraryBackups(registered, defaultDatabase);
    }

    private int RewriteDatabase(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        connection.Open();

        var tables = new List<(string Name, bool Virtual)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name, sql FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var sql = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                tables.Add((reader.GetString(0), sql.StartsWith("CREATE VIRTUAL", StringComparison.OrdinalIgnoreCase)));
            }
        }

        // The search index and its own tables follow the library through its triggers
        var virtualTables = tables.Where(t => t.Virtual).Select(t => t.Name).ToList();
        var plain = tables.Where(t => !t.Virtual && !virtualTables.Any(v => t.Name.StartsWith(v + "_", StringComparison.Ordinal)))
            .Select(t => t.Name).ToList();

        using var transaction = connection.BeginTransaction();
        var changed = 0;
        foreach (var table in plain)
        {
            var columns = new List<string>();
            using (var info = connection.CreateCommand())
            {
                info.Transaction = transaction;
                info.CommandText = $"PRAGMA table_info(\"{table.Replace("\"", "\"\"")}\")";
                using var reader = info.ExecuteReader();
                while (reader.Read())
                {
                    var type = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                    if (type.Length == 0 || type.Contains("TEXT", StringComparison.OrdinalIgnoreCase) ||
                        type.Contains("CHAR", StringComparison.OrdinalIgnoreCase))
                        columns.Add(reader.GetString(1));
                }
            }

            foreach (var column in columns)
            {
                foreach (var (oldPath, newPath) in _moved)
                {
                    using var update = connection.CreateCommand();
                    update.Transaction = transaction;
                    var t = table.Replace("\"", "\"\"");
                    var c = column.Replace("\"", "\"\"");
                    var match = OperatingSystem.IsWindows()
                        ? $"lower(substr(\"{c}\", 1, $length)) = lower($old)"
                        : $"substr(\"{c}\", 1, $length) = $old";
                    update.CommandText =
                        $"UPDATE \"{t}\" SET \"{c}\" = $new || substr(\"{c}\", $length + 1) " +
                        $"WHERE typeof(\"{c}\") = 'text' AND {match} " +
                        $"AND (length(\"{c}\") = $length OR substr(\"{c}\", $length + 1, 1) IN ('/', '\\'))";
                    update.Parameters.AddWithValue("$old", oldPath);
                    update.Parameters.AddWithValue("$new", newPath);
                    update.Parameters.AddWithValue("$length", oldPath.Length);
                    changed += update.ExecuteNonQuery();
                }
            }
        }

        transaction.Commit();
        return changed;
    }

    private void MoveLibraryBackups(List<string> registered, string defaultDatabase)
    {
        var backups = Path.Combine(Path.GetDirectoryName(defaultDatabase)!, "library-backups");
        if (!Directory.Exists(backups))
            return;

        foreach (var path in registered)
        {
            var old = _moved.Select(m => RestOf(path, m.New) is { } rest ? m.Old + rest : null).FirstOrDefault(p => p != null);
            if (old == null || AppPaths.SamePath(path, defaultDatabase))
                continue;

            var from = Path.Combine(backups, BackupService.LibraryBackupsKey(old));
            var to = Path.Combine(backups, BackupService.LibraryBackupsKey(path));
            if (!Directory.Exists(from) || Directory.Exists(to))
                continue;

            try
            {
                Directory.Move(from, to);
                _report.Info($"Moved the backups of {path} to {to}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _report.Warn($"Could not move the backups of {path} from {from}: {ex.Message}");
            }
        }
    }
}

/// <summary>What <see cref="DataFolderMigration"/> did, for the log once it is set up.</summary>
public sealed class DataFolderMigrationReport
{
    private readonly List<(bool Warning, string Text)> _steps = [];

    public IReadOnlyList<(bool Warning, string Text)> Steps => _steps;

    public bool HasWarnings => _steps.Any(s => s.Warning);

    internal void Info(string text) => _steps.Add((false, text));

    internal void Warn(string text) => _steps.Add((true, text));
}
