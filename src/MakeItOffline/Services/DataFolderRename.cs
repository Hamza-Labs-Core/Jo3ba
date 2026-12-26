using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Which data folders the whole install uses: all Jo3ba, or all Make-It-Offline. Never a mix.</summary>
public enum DataFolderLayout
{
    /// <summary>The Jo3ba folders.</summary>
    New,

    /// <summary>The Make-It-Offline folders from before the rename, while they could not be renamed.</summary>
    Old
}

/// <summary>What the start-up did with the data folders, and what the log should say about it.</summary>
public sealed record DataFolderStart(DataFolderLayout Layout, string? BlockedMessage, IReadOnlyList<(bool Warning, string Text)> Steps)
{
    /// <summary>Jo3ba must not start: <see cref="BlockedMessage"/> says why and what to do.</summary>
    public bool Blocked => BlockedMessage != null;
}

/// <summary>
/// Renames the data folders from before the rename (<c>Make-It-Offline</c> under the local and the roaming root) to
/// <c>Jo3ba</c>, at start-up, before anything opens a file in them. Each folder is renamed in place (same parent, so
/// the same drive, so one atomic step); nothing is ever copied or merged, and no path inside a file is changed.
/// Stored paths that still name the old folders are mapped when they are read (<see cref="AppPaths.MapLegacy"/>).
/// <para>
/// All or nothing: when one folder cannot be renamed, the ones already renamed are renamed back and the app uses the
/// old folders this time; the next start tries again. A note (<see cref="MarkerFileName"/>) is put in each old folder
/// before the renames, so it travels with the folder: a Jo3ba folder that holds it came from the move. That lets a
/// start after a crash between two renames finish the move, and keeps a Make-It-Offline folder that an old copy of
/// the app makes again later from being taken for the data.
/// </para>
/// <para>
/// Only on an ordinary start: never while an update can still be rolled back (<see cref="UpdateHealth.UpdatePending"/>),
/// because the previous version only knows the old folders, and only by the Jo3ba that holds the instance lock while
/// no other Jo3ba runs, so no running app ever has its folders renamed under it.
/// </para>
/// </summary>
public static class DataFolderRename
{
    /// <summary>The note that marks a folder as moved (or being moved) to Jo3ba.</summary>
    public const string MarkerFileName = ".moved-to-jo3ba";

    /// <summary>The program from before the rename.</summary>
    public const string LegacyProcessName = "MakeItOffline.Avalonia";

    private const string MarkerText =
        "Jo3ba renamed this folder from Make-It-Offline. Jo3ba keeps this file to know that the move is done.\n";

    // How long a start waits for the old app to close, and for another Jo3ba that is renaming the folders
    private static readonly TimeSpan OldAppWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MoveLockWait = TimeSpan.FromSeconds(30);

    // Held for the whole life of the process: the Jo3ba that holds it is the one that may rename the folders
    private static Mutex? _instanceLock;

    /// <summary>An old data folder and the name it gets.</summary>
    public sealed record Pair(string Old, string New);

    /// <summary>The data folders to rename, local first. One pair when both roots are the same folder.</summary>
    public static IReadOnlyList<Pair> Pairs(string localRoot, string roamingRoot)
    {
        var pairs = new List<Pair> { new(Path.Combine(localRoot, AppPaths.LegacyFolderName), Path.Combine(localRoot, AppPaths.FolderName)) };
        if (!AppPaths.SamePath(localRoot, roamingRoot))
            pairs.Add(new(Path.Combine(roamingRoot, AppPaths.LegacyFolderName), Path.Combine(roamingRoot, AppPaths.FolderName)));
        return pairs;
    }

    /// <summary>
    /// The layout as the folders are now, without changing anything: Jo3ba when no old folder is there or when a
    /// Jo3ba folder came from the move; otherwise the old folders.
    /// </summary>
    public static DataFolderLayout Resolve(IReadOnlyList<Pair> pairs)
    {
        if (!pairs.Any(p => Directory.Exists(p.Old)))
            return DataFolderLayout.New;
        if (pairs.Any(p => HasMarker(p.New)))
            return DataFolderLayout.New;
        return OnlyNewHoldsData(pairs) ? DataFolderLayout.New : DataFolderLayout.Old;
    }

    /// <summary>
    /// The files that make a data folder an install's data, not just something left in it: a library (<c>*.db</c>),
    /// the settings or the library list. A folder with only other things (a settings backup, logs, thumbnails) holds
    /// no data of its own.
    /// </summary>
    internal static bool HoldsData(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
                return false;
            return File.Exists(Path.Combine(folder, "settings.json")) ||
                   File.Exists(Path.Combine(folder, "databases.json")) ||
                   Directory.EnumerateFiles(folder, "*.db").Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be read is not taken for empty
            return true;
        }
    }

    /// <summary>
    /// The Jo3ba folders hold an install's data (a library, settings) and the old folders hold none: a fresh Jo3ba
    /// install, where something made a Make-It-Offline folder later (an old copy of the app, a backup). Those Jo3ba
    /// folders are the data; the old ones are left alone.
    /// </summary>
    internal static bool OnlyNewHoldsData(IReadOnlyList<Pair> pairs) =>
        pairs.Any(p => HoldsData(p.New)) && !pairs.Any(p => HoldsData(p.Old));

    /// <summary>
    /// Decides the layout of this start and renames the folders when that is safe. <paramref name="holdsLock"/> is
    /// false while another Jo3ba runs: it already uses the folders, so nothing is renamed then; the same when
    /// <paramref name="otherAppRunning"/> finds another Jo3ba (one that started while an earlier one held the lock).
    /// <paramref name="updatePending"/>: an update can still be rolled back, so the folders keep their names.
    /// <paramref name="move"/> is <see cref="Directory.Move"/>; tests make it fail.
    /// </summary>
    public static DataFolderStart Run(
        IReadOnlyList<Pair> pairs,
        bool holdsLock,
        Func<bool> oldAppRunning,
        Action<string, string>? move = null,
        bool updatePending = false,
        Func<bool>? otherAppRunning = null)
    {
        move ??= Directory.Move;
        otherAppRunning ??= () => false;
        var steps = new List<(bool, string)>();
        var olds = pairs.Where(p => Directory.Exists(p.Old)).ToList();
        if (olds.Count == 0)
            return new DataFolderStart(DataFolderLayout.New, null, steps);

        var movedBefore = pairs.Where(p => HasMarker(p.New)).ToList();
        var unfinished = olds.Where(p => HasMarker(p.Old)).ToList();

        if (movedBefore.Count > 0 && unfinished.Count == 0)
        {
            // The move is done; an old copy of the app made the folder again. Its contents are not the library.
            foreach (var pair in olds)
                steps.Add((true, $"{pair.Old} is there again, but the data moved to {pair.New} before. Jo3ba uses {pair.New} and leaves {pair.Old} alone."));
            return new DataFolderStart(DataFolderLayout.New, null, steps);
        }

        if (unfinished.Count == 0 && OnlyNewHoldsData(pairs))
        {
            // A Jo3ba install that has its data: an old folder with only stray contents must not hide it
            foreach (var pair in olds)
                steps.Add((true, $"{pair.Old} is there but holds no library or settings, and {pair.New} does. Jo3ba uses {pair.New} and leaves {pair.Old} alone."));
            return new DataFolderStart(DataFolderLayout.New, null, steps);
        }

        if (updatePending)
        {
            // A rollback starts the previous version, which only finds the old folders: rename at a later start
            if (movedBefore.Count > 0)
                return Blocked(steps, "Moving your data to the Jo3ba folder was interrupted. Start Jo3ba again once the update has finished.");

            steps.Add((false, "An update is being finished, so the data stays in the Make-It-Offline folders this time; a later start renames them"));
            return new DataFolderStart(DataFolderLayout.Old, null, steps);
        }

        if (oldAppRunning())
        {
            return Blocked(steps,
                "The app from before the rename (MakeItOffline.Avalonia) is still running and uses your library. " +
                "Close it (also from the tray), then start Jo3ba again.");
        }

        if (!holdsLock || otherAppRunning())
        {
            if (movedBefore.Count > 0)
                return Blocked(steps, "Moving your data to the Jo3ba folder was interrupted, and another Jo3ba window is open. Close all Jo3ba windows, then start Jo3ba again.");

            steps.Add((false, "Another Jo3ba is running; the data stays in the Make-It-Offline folders this time"));
            return new DataFolderStart(DataFolderLayout.Old, null, steps);
        }

        List<Pair> toMove;
        if (movedBefore.Count > 0)
        {
            steps.Add((true, $"A move of the data folders was interrupted ({string.Join(", ", movedBefore.Select(p => p.New))} moved); finishing it"));
            toMove = unfinished;
        }
        else
        {
            var taken = olds.Where(p => HasEntries(p.New)).ToList();
            if (taken.Count > 0)
            {
                foreach (var pair in taken)
                    steps.Add((true, $"Both {pair.Old} and {pair.New} hold files. Jo3ba keeps using {pair.Old} and moves nothing. To move it, close Jo3ba and delete or rename {pair.New}."));
                return new DataFolderStart(DataFolderLayout.Old, null, steps);
            }

            foreach (var pair in olds.Where(p => Directory.Exists(p.New)))
            {
                try
                {
                    Directory.Delete(pair.New);
                    steps.Add((false, $"Removed the empty folder {pair.New}"));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    steps.Add((true, $"Could not remove the empty folder {pair.New} ({ex.Message}); the data stays in {pair.Old} this time"));
                    return new DataFolderStart(DataFolderLayout.Old, null, steps);
                }
            }

            foreach (var pair in olds)
            {
                try
                {
                    File.WriteAllText(Path.Combine(pair.Old, MarkerFileName), MarkerText);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    RemoveMarkers(olds);
                    steps.Add((true, $"Could not write in {pair.Old} ({ex.Message}); the data stays in the Make-It-Offline folders this time"));
                    return new DataFolderStart(DataFolderLayout.Old, null, steps);
                }
            }

            toMove = olds;
        }

        var moved = new List<Pair>();
        foreach (var pair in toMove)
        {
            try
            {
                move(pair.Old, pair.New);
                moved.Add(pair);
                steps.Add((false, $"Renamed {pair.Old} to {pair.New}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                steps.Add((true, $"Could not rename {pair.Old} to {pair.New}: {ex.Message}. A file in it may be open in another program."));
                return PutBack(movedBefore.Concat(moved).ToList(), olds, move, steps);
            }
        }

        steps.Add((false, "The data folders are the Jo3ba folders now"));
        return new DataFolderStart(DataFolderLayout.New, null, steps);
    }

    /// <summary>Renames the moved folders back, so the old folders are used whole. When that fails, the start stops.</summary>
    private static DataFolderStart PutBack(List<Pair> moved, List<Pair> olds, Action<string, string> move, List<(bool, string)> steps)
    {
        for (var i = moved.Count - 1; i >= 0; i--)
        {
            var pair = moved[i];
            try
            {
                move(pair.New, pair.Old);
                steps.Add((false, $"Renamed {pair.New} back to {pair.Old}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                steps.Add((true, $"Could not rename {pair.New} back to {pair.Old}: {ex.Message}"));
                return Blocked(steps,
                    $"Jo3ba could not finish moving your data from the Make-It-Offline folder to the Jo3ba folder, and could not put it back. " +
                    $"Nothing was deleted: the data is in {pair.New} and the other Make-It-Offline folder. Restart the computer and start Jo3ba again.");
            }
        }

        RemoveMarkers(olds.Concat(moved));
        steps.Add((true, "The data stays in the Make-It-Offline folders this time; the next start tries again"));
        return new DataFolderStart(DataFolderLayout.Old, null, steps);
    }

    /// <summary>
    /// Takes the lock for this process, renames the folders when it may, and tells <see cref="AppPaths"/> the layout.
    /// Run in <c>Program.Main</c> before Serilog or anything else touches the data folders.
    /// <paramref name="updaterPid"/> is the updater that started this Jo3ba: then nothing is renamed (the update can
    /// still be rolled back), and that process is not taken for the old app (it may carry the old program's name).
    /// </summary>
    public static DataFolderStart RunForCurrentUser(int? updaterPid)
    {
        // A new Linux account may not have ~/.local/share or ~/.config yet
        var rootProblem = AppPaths.EnsureRoots();
        var localRoot = AppPaths.LocalRoot;
        var pairs = Pairs(localRoot, AppPaths.RoamingRoot);
        var key = LockKey(localRoot);

        var holdsLock = TryTake(ref _instanceLock, $"Jo3ba-data-{key}", TimeSpan.Zero);
        Mutex? moveLock = null;
        var holdsMoveLock = TryTake(ref moveLock, $"Jo3ba-data-move-{key}", MoveLockWait);
        try
        {
            if (moveLock != null && !holdsMoveLock)
            {
                var blocked = Blocked(new List<(bool, string)>(), "Another Jo3ba is moving your data to the Jo3ba folder. Wait a moment, then start Jo3ba again.");
                AppPaths.UseLayout(localRoot, Resolve(pairs));
                return blocked;
            }

            // Before the rename: they keep files in the old folder open. No wait for the old app here: Run waits for it
            var gateways = holdsLock && !AnyOldApp(updaterPid) && !AnyOtherProcess(ProgramRename.BaseName, updaterPid)
                ? LeftoverGateways.Stop([LeftoverGateways.ToolsFolder(pairs[0].Old), LeftoverGateways.ToolsFolder(pairs[0].New)])
                : [];

            var updatePending = updaterPid != null || UpdateHealth.IsUpdaterRunning(localRoot);
            var result = Run(pairs, holdsLock, () => OldAppRunning(updaterPid), move: null, updatePending,
                () => AnyOtherProcess(ProgramRename.BaseName, updaterPid));
            AppPaths.UseLayout(localRoot, result.Layout);
            if (gateways.Count > 0)
                result = result with { Steps = gateways.Concat(result.Steps).ToList() };
            if (rootProblem != null)
                result = result with { Steps = result.Steps.Prepend((true, rootProblem)).ToList() };
            return result;
        }
        finally
        {
            if (holdsMoveLock)
                moveLock!.ReleaseMutex();
            moveLock?.Dispose();
        }
    }

    /// <summary>
    /// Maps a stored path that starts with an old data folder to the same place in the Jo3ba folder. The folder must
    /// be the whole first part of the path (<c>Make-It-Offline2</c> is another folder). On Windows the case and the
    /// kind of slash do not matter; elsewhere they do. Any other path comes back as it is.
    /// </summary>
    public static string? Map(string? path, IReadOnlyList<Pair> pairs, bool windows)
    {
        if (string.IsNullOrEmpty(path))
            return path;

        foreach (var pair in pairs)
        {
            if (RestOf(path, pair.Old, windows) is { } rest)
                return pair.New + rest;
        }

        return path;
    }

    /// <summary>The part of <paramref name="path"/> after <paramref name="folder"/> (empty or starting with a separator), or null.</summary>
    internal static string? RestOf(string path, string folder, bool windows)
    {
        var separator = windows ? '\\' : '/';
        var p = windows ? path.Replace('/', '\\') : path;
        var f = (windows ? folder.Replace('/', '\\') : folder).TrimEnd(separator);
        if (f.Length == 0 || !p.StartsWith(f, windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return null;
        if (p.Length == f.Length)
            return string.Empty;
        return p[f.Length] == separator ? p[f.Length..] : null;
    }

    internal static bool HasMarker(string folder) => File.Exists(Path.Combine(folder, MarkerFileName));

    private static bool HasEntries(string folder)
    {
        try
        {
            return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be read is not taken for empty
            return true;
        }
    }

    private static void RemoveMarkers(IEnumerable<Pair> pairs)
    {
        foreach (var pair in pairs)
        {
            try
            {
                File.Delete(Path.Combine(pair.Old, MarkerFileName));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The note in an old folder without a Jo3ba folder that came from the move means nothing
            }
        }
    }

    private static DataFolderStart Blocked(List<(bool, string)> steps, string message) =>
        new(DataFolderLayout.Old, message, steps);

    /// <summary>Is the program from before the rename running for this user (waiting a few seconds for it to close)?</summary>
    private static bool OldAppRunning(int? updaterPid)
    {
        var deadline = DateTime.UtcNow + OldAppWait;
        while (true)
        {
            if (!AnyOldApp(updaterPid))
                return false;
            if (DateTime.UtcNow >= deadline)
                return true;
            Thread.Sleep(250);
        }
    }

    private static bool AnyOldApp(int? updaterPid) => AnyOtherProcess(LegacyProcessName, updaterPid);

    /// <summary>Is a process of <paramref name="name"/> other than this one (and the updater) running in this session?</summary>
    private static bool AnyOtherProcess(string name, int? updaterPid)
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(name);
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            return false;
        }

        var session = OperatingSystem.IsWindows() ? Process.GetCurrentProcess().SessionId : -1;
        var found = false;
        foreach (var process in processes)
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || process.Id == updaterPid || process.HasExited)
                        continue;
                    // Another user's app uses that user's folders
                    if (session >= 0 && process.SessionId != session)
                        continue;
                    found = true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // It closed meanwhile, or belongs to someone else
                }
            }
        }

        return found;
    }

    private static bool TryTake(ref Mutex? mutex, string name, TimeSpan wait)
    {
        try
        {
            mutex = new Mutex(false, name);
            return mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            // A Jo3ba that held it crashed; the lock is ours now
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException or PlatformNotSupportedException)
        {
            // Without a lock, nothing is renamed: the folders are only read
            mutex?.Dispose();
            mutex = null;
            return false;
        }
    }

    /// <summary>A short name for a local root, for the locks of the install that keeps its data there.</summary>
    internal static string LockKey(string localRoot)
    {
        string normalized;
        try
        {
            normalized = AppPaths.NormalizePath(localRoot);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // An empty or odd root still gets a key (the same one each time), never an exception before the log
            normalized = localRoot;
        }

        if (OperatingSystem.IsWindows())
            normalized = normalized.ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
    }
}
