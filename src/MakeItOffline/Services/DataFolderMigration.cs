using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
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
/// Data is never lost or mixed:
/// <list type="bullet">
/// <item>Only one process moves the data at a time (a named mutex), and never while the app from before the rename
/// still runs: then the start stops (<see cref="DataFolderMigrationReport.Blocked"/>) and nothing is touched.</item>
/// <item>A whole folder moves as one unit: it is renamed in one step, or copied into a staging folder that carries a
/// marker, checked, and only then put in place, with the old folder left as it was and a note in it.</item>
/// <item>Nothing is merged. When a Jo3ba folder with data exists already, nothing moves and the app keeps using the
/// old folders (<see cref="AppPaths.ResolveDataFolder"/>), with a line in the log.</item>
/// <item>A journal (<see cref="JournalFileName"/>) records each move before it starts. Until the paths in the
/// settings, the library registry and the libraries are changed, it stays, and the next start finishes the work
/// before the library opens.</item>
/// </list>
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

    /// <summary>The journal of an unfinished move, in the local root (next to the data folders).</summary>
    public const string JournalFileName = "Jo3ba-migration.json";

    /// <summary>A staging folder for a copy is named this, then a unique id.</summary>
    internal const string StagingPrefix = "Jo3ba.partial-";

    /// <summary>The file that proves a staging folder was made by the migration, so it may be deleted.</summary>
    internal const string StagingMarkerFileName = ".jo3ba-migration-staging";

    /// <summary>How often the paths are tried again before the journal is given up.</summary>
    internal const int MaxRewriteAttempts = 5;

    /// <summary>
    /// The columns of a library that hold file and folder paths. Only these are changed: titles, descriptions and
    /// other text keep what they say, even when it looks like a path.
    /// </summary>
    internal static readonly IReadOnlyList<(string Table, string[] Columns)> PathColumns =
    [
        ("Videos", ["FilePath", "PartialFilePath", "ThumbnailFilePath", "InfoJsonPath", "ArchivePath"]),
        ("Channels", ["ThumbnailFilePath", "BannerFilePath", "DownloadFolder"]),
        ("Playlists", ["DownloadFolder"]),
        ("DownloadQueue", ["SaveFolder", "OutputFilePath"]),
        ("DownloadProfiles", ["Aria2Path", "StreamlinkPath"]),
        ("SiteCredentials", ["CookiesFilePath"]),
        ("SubtitleFiles", ["FilePath"]),
        ("TranslationHistories", ["ResultFilePath"])
    ];

    // The folder with the plain-text login files of running downloads. It is never copied.
    private static readonly string LoginsFolder = Path.Combine("temp", "logins");

    private static readonly JsonSerializerOptions JournalJson = new() { WriteIndented = true };

    private readonly string _localRoot;
    private readonly string _roamingRoot;
    private readonly string _videosRoot;
    private readonly List<string> _roots;
    private readonly DataFolderMigrationReport _report = new();
    private Journal _journal = new();

    public DataFolderMigration(string localRoot, string roamingRoot, string videosRoot)
    {
        _localRoot = localRoot;
        _roamingRoot = roamingRoot;
        _videosRoot = videosRoot;
        _roots = [localRoot];
        if (!AppPaths.SamePath(roamingRoot, localRoot))
            _roots.Add(roamingRoot);
    }

    /// <summary>Renames a folder. Tests replace it to act as if a file in the folder were open.</summary>
    internal Action<string, string> MoveDirectory { get; init; } = Directory.Move;

    /// <summary>Copies a file. Tests replace it to act as if a file could not be read.</summary>
    internal Action<string, string> CopyFile { get; init; } = (source, target) => File.Copy(source, target, overwrite: false);

    /// <summary>Whether the app from before the rename still runs (for example its updater, closing).</summary>
    internal Func<bool> IsLegacyAppRunning { get; init; } = DefaultIsLegacyAppRunning;

    /// <summary>Called after the journal is written, before the paths are changed. Tests stop there.</summary>
    internal Action? BeforeRewrite { get; init; }

    internal int RenameAttempts { get; init; } = 10;
    internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(300);
    internal TimeSpan LegacyAppWait { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long to wait for another Jo3ba that is moving the data (a copy can take a while).</summary>
    internal TimeSpan LockWait { get; init; } = TimeSpan.FromMinutes(10);

    private string JournalPath => Path.Combine(_localRoot, JournalFileName);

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

    /// <summary>The name of the mutex that lets one process at a time move the data under a local root.</summary>
    internal static string MutexName(string localRoot)
    {
        var key = OperatingSystem.IsWindows() ? AppPaths.NormalizePath(localRoot).ToUpperInvariant() : AppPaths.NormalizePath(localRoot);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
        return "Jo3ba-data-migration-" + hash;
    }

    public DataFolderMigrationReport Run()
    {
        // The usual start: nothing to move and no unfinished move. No lock, no waiting.
        if (!File.Exists(JournalPath) && !_roots.Any(HasWorkToMove))
            return _report;

        using var mutex = new Mutex(initiallyOwned: false, MutexName(_localRoot));
        if (!Acquire(mutex))
        {
            _report.Block("Another Jo3ba is moving the data to the Jo3ba folders. Wait until it has finished, then start Jo3ba again.");
            return _report;
        }

        try
        {
            RunLocked();
        }
        finally
        {
            mutex.ReleaseMutex();
        }

        return _report;
    }

    private bool Acquire(Mutex mutex)
    {
        try
        {
            if (mutex.WaitOne(TimeSpan.Zero))
                return true;
            _report.Info("Waiting for another Jo3ba that is moving the data");
            return mutex.WaitOne(LockWait);
        }
        catch (AbandonedMutexException)
        {
            // A process that held it ended without releasing it: this one holds it now, and the journal says what
            // was left unfinished
            _report.Info("A Jo3ba that was moving the data ended before it finished. Going on from where it stopped.");
            return true;
        }
    }

    private void RunLocked()
    {
        _journal = LoadJournal();
        var moving = _roots.Any(HasWorkToMove);
        if (!moving && _journal.Moves.Count == 0)
        {
            DeleteJournal();
            return;
        }

        if (moving)
        {
            _report.Info($"Found data from before the rename in {string.Join(" and ", _roots.Where(HasWorkToMove))}");
            if (!WaitForLegacyApp())
            {
                _report.Block("The app from before the rename (Make-It-Offline) is still running. Close it, then start Jo3ba again. " +
                              "Its data stays where it is until then.");
                return;
            }

            if (FindConflict() is { } conflict)
            {
                _report.Warn($"Both {conflict.Legacy} and {conflict.Target} hold data. Jo3ba keeps using {conflict.Legacy} and moves nothing. " +
                             $"To let Jo3ba move the data, close Jo3ba and move {conflict.Target} somewhere else.");
            }
            else
            {
                foreach (var root in _roots)
                    MoveRoot(root);
            }
        }

        FinishRewrites();
    }

    /// <summary>
    /// Whether a root holds data to move: the old folder without the note, or an entry of the older folder whose
    /// place in the Jo3ba folder is free.
    /// </summary>
    private static bool HasWorkToMove(string root)
    {
        if (IsPending(Path.Combine(root, AppPaths.LegacyFolderName)))
            return true;

        var older = Path.Combine(root, AppPaths.OlderLegacyFolderName);
        var target = Path.Combine(root, AppPaths.FolderName);
        return Directory.Exists(older) &&
               Directory.EnumerateFileSystemEntries(older).Any(e => !Exists(Path.Combine(target, Path.GetFileName(e))));
    }

    /// <summary>Whether an old folder still holds the data: it exists and has no note saying it was copied.</summary>
    internal static bool IsPending(string folder) =>
        Directory.Exists(folder) && !File.Exists(Path.Combine(folder, MovedNoteFileName));

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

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

    /// <summary>
    /// A Jo3ba folder with data next to an old folder that still holds data, which this migration did not make. An
    /// empty Jo3ba folder is removed; it holds nothing to keep.
    /// </summary>
    private (string Legacy, string Target)? FindConflict()
    {
        foreach (var root in _roots)
        {
            var legacy = Path.Combine(root, AppPaths.LegacyFolderName);
            var target = Path.Combine(root, AppPaths.FolderName);
            if (!IsPending(legacy) || !Directory.Exists(target))
                continue;

            // A checked copy of this migration, put in place just before the start ended: only the note is missing
            if (_journal.Has(legacy, target) && FindDifference(legacy, target) == null)
                continue;

            if (!Directory.EnumerateFileSystemEntries(target).Any())
            {
                Directory.Delete(target);
                _report.Info($"Removed the empty folder {target}");
                continue;
            }

            return (legacy, target);
        }

        return null;
    }

    private void MoveRoot(string root)
    {
        var target = Path.Combine(root, AppPaths.FolderName);
        var legacy = Path.Combine(root, AppPaths.LegacyFolderName);
        var older = Path.Combine(root, AppPaths.OlderLegacyFolderName);

        RemoveOwnStagingFolders(root);

        if (IsPending(legacy))
        {
            if (Directory.Exists(target))
            {
                // Only a copy of this migration that was put in place before the note could be written
                // (FindConflict let it through because the journal names it)
                WriteNote(legacy, CopiedNote(target));
                RemoveLoginFiles(legacy);
            }
            else if (!MoveFolder(legacy, target))
            {
                _report.Warn($"Keeping the data in {legacy}. Jo3ba tries again on the next start.");
                return;
            }
        }

        // FFmpeg and the download archive were kept in this folder. Each entry is renamed into the Jo3ba folder in one
        // step, never copied, and only to a free place. Only once the main folder moved, so a failed move never makes
        // a Jo3ba folder that would hide the old one.
        if (Directory.Exists(older) && !IsPending(legacy))
            MoveOlderEntries(older, target);
    }

    /// <summary>Puts a whole folder in the place of the new one, which does not exist yet.</summary>
    private bool MoveFolder(string source, string target)
    {
        RecordMove(source, target);
        if (TryRename(source, target))
        {
            _report.Info($"Moved {source} to {target}");
            return true;
        }

        _report.Info($"Could not rename {source}. Copying it instead.");
        var staging = Path.Combine(Path.GetDirectoryName(target)!, StagingPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staging);
            File.WriteAllText(Path.Combine(staging, StagingMarkerFileName), $"Jo3ba is copying {source} here.");

            var count = CopyTree(source, staging);
            _report.Info($"Copied {count} files to {staging}");
            var problem = FindDifference(source, staging);
            if (problem != null)
                throw new IOException($"The copy is not the same as the original: {problem}");

            _report.Info("Checked the copy against the original");
            Directory.Move(staging, target);
            TryDeleteFile(Path.Combine(target, StagingMarkerFileName));
            WriteNote(source, CopiedNote(target));
            _report.Info($"Copied {source} to {target} and left the old folder in place");
            RemoveLoginFiles(source);
            return true;
        }
        catch (Exception ex)
        {
            _report.Warn($"Could not copy {source} to {target}: {ex.Message}");
            DeleteStagingFolder(staging);
            return false;
        }
    }

    private static string CopiedNote(string target) =>
        $"Jo3ba copied this folder to {target} and uses that copy now. " +
        "This folder was left as it was. You can delete it once Jo3ba works.";

    /// <summary>Renames each entry of the older folder into the Jo3ba folder, where its place is free.</summary>
    private void MoveOlderEntries(string older, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var entry in Directory.EnumerateFileSystemEntries(older).ToList())
        {
            var destination = Path.Combine(target, Path.GetFileName(entry));
            if (Exists(destination))
            {
                _report.Info($"Left {entry} where it is: {destination} exists already");
                continue;
            }

            RecordMove(entry, destination);
            try
            {
                if (Directory.Exists(entry))
                {
                    if (!TryRename(entry, destination))
                        throw new IOException("it is in use");
                }
                else
                {
                    File.Move(entry, destination);
                }

                _report.Info($"Moved {entry} to {destination}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _report.Warn($"Could not move {entry} to {destination}: {ex.Message}. Jo3ba tries again on the next start.");
            }
        }

        try
        {
            if (!Directory.EnumerateFileSystemEntries(older).Any())
            {
                Directory.Delete(older);
                _report.Info($"Removed the empty folder {older}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _report.Warn($"Could not remove the empty folder {older}: {ex.Message}");
        }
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

    /// <summary>Whether a path is the login folder of a data folder, or inside it.</summary>
    private static bool IsLoginFiles(string relative)
    {
        var normalized = relative.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        return normalized.Equals(LoginsFolder, StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith(LoginsFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private int CopyTree(string source, string target)
    {
        Directory.CreateDirectory(target);
        var count = 0;
        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, directory);
            if (!IsLoginFiles(relative))
                Directory.CreateDirectory(Path.Combine(target, relative));
        }

        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            if (IsLoginFiles(relative))
                continue;
            CopyFile(file, Path.Combine(target, relative));
            count++;
        }

        return count;
    }

    /// <summary>
    /// The first file that differs between a folder and its copy, or null when they are the same. The login files of
    /// running downloads are never copied, so they are not compared.
    /// </summary>
    internal static string? FindDifference(string source, string copy)
    {
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            if (IsLoginFiles(relative))
                continue;
            var copied = Path.Combine(copy, relative);
            if (!File.Exists(copied))
                return $"{relative} is missing";
            if (new FileInfo(file).Length != new FileInfo(copied).Length)
                return $"{relative} has another size";

            // The libraries (with their -wal and -shm files), settings and keys are compared byte for byte; the rest
            // (thumbnails, logs) by size
            if (IsComparedByContent(file) && !SameContent(file, copied))
                return $"{relative} has other contents";
        }

        return null;
    }

    private static bool IsComparedByContent(string file)
    {
        var name = Path.GetFileName(file);
        var extension = Path.GetExtension(file);
        return extension is ".db" or ".json" or ".key" or ".conf" ||
               name.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameContent(string a, string b)
    {
        using var first = File.OpenRead(a);
        using var second = File.OpenRead(b);
        return SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second));
    }

    /// <summary>Removes the staging folders an earlier attempt left. Only those with the marker this migration writes.</summary>
    private void RemoveOwnStagingFolders(string root)
    {
        if (!Directory.Exists(root))
            return;

        foreach (var folder in Directory.EnumerateDirectories(root, StagingPrefix + "*").ToList())
        {
            if (File.Exists(Path.Combine(folder, StagingMarkerFileName)))
            {
                _report.Info($"Removing {folder}, left by an earlier attempt");
                DeleteStagingFolder(folder);
            }
            else
            {
                _report.Info($"Left {folder} alone: Jo3ba did not make it");
            }
        }
    }

    private void DeleteStagingFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder) && File.Exists(Path.Combine(folder, StagingMarkerFileName)))
                Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _report.Warn($"Could not remove the unfinished copy {folder}: {ex.Message}");
        }
    }

    /// <summary>
    /// Deletes the login files of downloads in an old folder that is no longer used. They hold passwords in plain
    /// text and are never copied; with the old app closed, no download uses them.
    /// </summary>
    private void RemoveLoginFiles(string oldFolder)
    {
        var logins = Path.Combine(oldFolder, LoginsFolder);
        try
        {
            if (Directory.Exists(logins))
            {
                Directory.Delete(logins, recursive: true);
                _report.Info($"Removed the login files left in {logins}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _report.Warn($"Could not remove the login files left in {logins}: {ex.Message}");
        }
    }

    private void WriteNote(string folder, string text)
    {
        try
        {
            File.WriteAllText(Path.Combine(folder, MovedNoteFileName), $"Jo3ba{Environment.NewLine}{text}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The journal still names this move: the next start writes the note
            _report.Warn($"Could not leave a note in {folder}: {ex.Message}");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A marker left in the Jo3ba folder does no harm
        }
    }

    // ---- The journal ----

    private sealed class Journal
    {
        public List<JournalMove> Moves { get; set; } = [];
        public int RewriteAttempts { get; set; }

        public bool Has(string old, string @new) =>
            Moves.Any(m => AppPaths.SamePath(m.Old, old) && AppPaths.SamePath(m.New, @new));
    }

    private sealed record JournalMove(string Old, string New);

    private Journal LoadJournal()
    {
        if (!File.Exists(JournalPath))
            return new Journal();

        try
        {
            var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(JournalPath)) ?? new Journal();
            journal.Moves = (journal.Moves ?? []).Where(m => !string.IsNullOrWhiteSpace(m.Old) && !string.IsNullOrWhiteSpace(m.New)).ToList();
            _report.Info($"Going on with an unfinished move ({journal.Moves.Count} folders, {journal.RewriteAttempts} earlier attempts)");
            return journal;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Without the journal, the moves are found again from the folders themselves
            _report.Warn($"Could not read {JournalPath}: {ex.Message}. Looking at the folders instead.");
            return RebuildJournal();
        }
    }

    /// <summary>The moves that the folders show were done: the old folder is gone or has the note, the new one is there.</summary>
    private Journal RebuildJournal()
    {
        var journal = new Journal();
        foreach (var root in _roots)
        {
            var legacy = Path.Combine(root, AppPaths.LegacyFolderName);
            var target = Path.Combine(root, AppPaths.FolderName);
            if (Directory.Exists(target) && !IsPending(legacy))
                journal.Moves.Add(new JournalMove(legacy, target));
        }

        return journal;
    }

    /// <summary>Writes the move into the journal before it starts, so a crash during it is found on the next start.</summary>
    private void RecordMove(string old, string @new)
    {
        if (!_journal.Has(old, @new))
            _journal.Moves.Add(new JournalMove(old, @new));
        SaveJournal();
    }

    private void SaveJournal()
    {
        Directory.CreateDirectory(_localRoot);
        var temp = JournalPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_journal, JournalJson));
        File.Move(temp, JournalPath, overwrite: true);
    }

    private void DeleteJournal()
    {
        try
        {
            if (File.Exists(JournalPath))
                File.Delete(JournalPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _report.Warn($"Could not remove {JournalPath}: {ex.Message}");
        }
    }

    /// <summary>A move is done when the old place is gone (or has the note) and the new one is there.</summary>
    private static bool IsDone(JournalMove move) =>
        Exists(move.New) && (!Exists(move.Old) || (Directory.Exists(move.Old) && File.Exists(Path.Combine(move.Old, MovedNoteFileName))));

    private static bool CanStillMove(JournalMove move) =>
        (Exists(move.Old) && !Exists(move.New)) ||
        (string.Equals(Path.GetFileName(move.Old.TrimEnd('/', '\\')), AppPaths.LegacyFolderName, StringComparison.OrdinalIgnoreCase) &&
         IsPending(move.Old));

    // ---- Changing the paths ----

    /// <summary>
    /// Changes the paths in the settings, the library registry and the libraries for every move that is done. Each
    /// change can run again without harm, so an unfinished one is simply done again on the next start.
    /// </summary>
    private void FinishRewrites()
    {
        var done = _journal.Moves.Where(IsDone).ToList();

        // A move that can no longer happen (something took the new place, or the old place is gone) is dropped, so
        // the journal does not stay for ever. The main folder stays while it still holds the data: the next start
        // moves it, or finds the copy and writes the note.
        var stale = _journal.Moves.Where(m => !IsDone(m) && !CanStillMove(m)).ToList();
        foreach (var move in stale)
        {
            _report.Info($"Not moving {move.Old} any more: {move.New} is taken or {move.Old} is gone");
            _journal.Moves.Remove(move);
        }

        var unfinished = _journal.Moves.Count - done.Count;
        if (done.Count == 0)
        {
            if (unfinished == 0)
                DeleteJournal();
            else if (stale.Count > 0)
                SaveJournal();
            return;
        }

        _journal.RewriteAttempts++;
        SaveJournal();
        BeforeRewrite?.Invoke();

        var ok = true;
        var roamingFolder = AppPaths.ResolveDataFolder(_roamingRoot);
        var localFolder = AppPaths.ResolveDataFolder(_localRoot);
        ok &= RewriteSettings(Path.Combine(roamingFolder, "settings.json"), done, pinDownloadFolder: true, out _);
        ok &= RewriteSettings(Path.Combine(localFolder, "appsettings.json"), done, pinDownloadFolder: false, out _);
        ok &= RewriteSettings(Path.Combine(roamingFolder, "databases.json"), done, pinDownloadFolder: false, out var databases);
        ok &= RewriteDatabases(databases, AppPaths.DefaultDatabaseIn(localFolder), done);

        if (ok && unfinished == 0)
        {
            DeleteJournal();
            _report.Info("Moving the data to the Jo3ba folders finished");
        }
        else if (!ok && _journal.RewriteAttempts >= MaxRewriteAttempts)
        {
            DeleteJournal();
            _report.Warn($"Gave up changing the paths after {_journal.RewriteAttempts} attempts. " +
                         "Jo3ba still finds the libraries in the Jo3ba folders; avatars and banners are fetched again.");
        }
        else if (!ok)
        {
            _report.Warn("Some paths could not be changed yet. Jo3ba tries again on the next start.");
        }
    }

    /// <summary>The path in the new folder for a path in an old one, or null when it was not in a moved folder.</summary>
    private static string? NewPathFor(string path, IReadOnlyList<JournalMove> moves)
    {
        foreach (var move in moves)
        {
            var rest = RestOf(path, move.Old);
            if (rest != null)
                return move.New + rest;
        }

        return null;
    }

    /// <summary>
    /// What follows a folder in a path (empty, or starting with a separator), or null when the path is not in it.
    /// Both separators count on Windows, and the case is ignored there, the way Windows compares paths.
    /// </summary>
    internal static string? RestOf(string path, string folder)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder))
            return null;

        var windows = OperatingSystem.IsWindows();
        var trimmed = folder.TrimEnd('/', windows ? '\\' : '/');
        if (path.Length < trimmed.Length)
            return null;

        for (var i = 0; i < trimmed.Length; i++)
        {
            var a = path[i];
            var b = trimmed[i];
            if (a == b)
                continue;
            if (windows && IsSeparator(a) && IsSeparator(b))
                continue;
            if (windows && char.ToUpperInvariant(a) == char.ToUpperInvariant(b))
                continue;
            return null;
        }

        var rest = path[trimmed.Length..];
        return rest.Length == 0 || rest[0] == '/' || (windows && rest[0] == '\\') ? rest : null;

        static bool IsSeparator(char c) => c is '/' or '\\';
    }

    /// <summary>
    /// The place of a library after the move, for a path in an old folder whose file is gone. Null when the path is
    /// not in an old folder, or the file is not in the Jo3ba folder either.
    /// </summary>
    public static string? MovedPath(string path, IEnumerable<string> roots)
    {
        foreach (var root in roots)
        {
            var target = Path.Combine(root, AppPaths.FolderName);
            foreach (var name in new[] { AppPaths.LegacyFolderName, AppPaths.OlderLegacyFolderName })
            {
                var rest = RestOf(path, Path.Combine(root, name));
                if (rest == null)
                    continue;
                var candidate = target + rest;
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// Changes the paths in a settings file that point into a moved folder, keeping the file as it was next to it
    /// the first time. Gives the database paths in it (for databases.json), after the change.
    /// </summary>
    private bool RewriteSettings(string file, IReadOnlyList<JournalMove> moves, bool pinDownloadFolder, out List<string> databases)
    {
        databases = [];
        if (!File.Exists(file))
            return true;

        try
        {
            var root = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            if (root == null)
                return true;

            var changed = RewriteNode(root, databases, moves);
            if (pinDownloadFolder && root is JsonObject settings)
                changed += PinDownloadFolder(settings);

            if (changed > 0)
            {
                // The first backup holds the file from before the rename; a later attempt never overwrites it
                var backup = file + SettingsBackupSuffix;
                if (!File.Exists(backup))
                    File.Copy(file, backup);
                var temp = file + ".tmp";
                File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, file, overwrite: true);
                _report.Info($"Changed {changed} paths in {file}; the old file is {backup}");
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            _report.Warn($"Could not change the paths in {file}: {ex.Message}");
            return false;
        }
    }

    private static int RewriteNode(JsonNode node, List<string> databases, IReadOnlyList<JournalMove> moves)
    {
        var changed = 0;
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj.ToList())
                {
                    if (child is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        var updated = NewPathFor(text, moves);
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
                        changed += RewriteNode(child, databases, moves);
                    }
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        if (NewPathFor(text, moves) is { } updated)
                        {
                            array[i] = updated;
                            changed++;
                        }
                    }
                    else if (array[i] is { } child)
                    {
                        changed += RewriteNode(child, databases, moves);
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
    private bool RewriteDatabases(List<string> registered, string defaultDatabase, IReadOnlyList<JournalMove> moves)
    {
        var ok = true;
        var paths = registered.Append(defaultDatabase)
            .Where(File.Exists)
            .DistinctBy(p => OperatingSystem.IsWindows() ? Path.GetFullPath(p).ToUpperInvariant() : Path.GetFullPath(p))
            .ToList();

        foreach (var path in paths)
        {
            try
            {
                var count = RewriteDatabase(path, moves);
                _report.Info(count > 0 ? $"Changed {count} paths in {path}" : $"No paths to change in {path}");
            }
            catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                ok = false;
                _report.Warn($"Could not change the paths in {path}: {ex.Message}");
            }
        }

        MoveLibraryBackups(registered, defaultDatabase, moves);
        return ok;
    }

    /// <summary>
    /// Changes the paths in the known path columns (<see cref="PathColumns"/>). The rows are read and compared here,
    /// with the same rules as the settings (<see cref="RestOf"/>), and written back by row id.
    /// </summary>
    private static int RewriteDatabase(string path, IReadOnlyList<JournalMove> moves)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString());
        connection.Open();

        // The folder names are plain ASCII, which LIKE compares without case everywhere. It only narrows the rows;
        // the comparison that counts is RestOf.
        var names = moves.Select(m => Path.GetFileName(m.Old.TrimEnd('/', '\\')))
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count == 0)
            return 0;

        using var transaction = connection.BeginTransaction();
        var changed = 0;
        foreach (var (table, wanted) in PathColumns)
        {
            var columns = ColumnsOf(connection, transaction, table);
            foreach (var column in wanted.Where(c => columns.Contains(c)))
            {
                var updates = new List<(long RowId, string Value)>();
                using (var select = connection.CreateCommand())
                {
                    select.Transaction = transaction;
                    var filter = string.Join(" OR ", names.Select((_, i) => $"\"{column}\" LIKE $p{i} ESCAPE '\\'"));
                    select.CommandText = $"SELECT rowid, \"{column}\" FROM \"{table}\" WHERE typeof(\"{column}\") = 'text' AND ({filter})";
                    for (var i = 0; i < names.Count; i++)
                        select.Parameters.AddWithValue($"$p{i}", "%" + EscapeLike(names[i]) + "%");

                    using var reader = select.ExecuteReader();
                    while (reader.Read())
                    {
                        if (NewPathFor(reader.GetString(1), moves) is { } updated)
                            updates.Add((reader.GetInt64(0), updated));
                    }
                }

                foreach (var (rowId, value) in updates)
                {
                    using var update = connection.CreateCommand();
                    update.Transaction = transaction;
                    update.CommandText = $"UPDATE \"{table}\" SET \"{column}\" = $value WHERE rowid = $id";
                    update.Parameters.AddWithValue("$value", value);
                    update.Parameters.AddWithValue("$id", rowId);
                    changed += update.ExecuteNonQuery();
                }
            }
        }

        transaction.Commit();
        return changed;
    }

    private static HashSet<string> ColumnsOf(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var info = connection.CreateCommand();
        info.Transaction = transaction;
        info.CommandText = $"PRAGMA table_info(\"{table}\")";
        using var reader = info.ExecuteReader();
        while (reader.Read())
            columns.Add(reader.GetString(1));
        return columns;
    }

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private void MoveLibraryBackups(List<string> registered, string defaultDatabase, IReadOnlyList<JournalMove> moves)
    {
        var backups = Path.Combine(Path.GetDirectoryName(defaultDatabase)!, "library-backups");
        if (!Directory.Exists(backups))
            return;

        foreach (var path in registered)
        {
            var old = moves.Select(m => RestOf(path, m.New) is { } rest ? m.Old + rest : null).FirstOrDefault(p => p != null);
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

    /// <summary>
    /// Set when Jo3ba must not start now: the app from before the rename still uses the data, or another Jo3ba is
    /// moving it. <see cref="BlockedMessage"/> says what to do.
    /// </summary>
    public bool Blocked { get; private set; }

    public string? BlockedMessage { get; private set; }

    internal void Info(string text) => _steps.Add((false, text));

    internal void Warn(string text) => _steps.Add((true, text));

    internal void Block(string message)
    {
        Blocked = true;
        BlockedMessage = message;
        Warn(message);
    }
}
