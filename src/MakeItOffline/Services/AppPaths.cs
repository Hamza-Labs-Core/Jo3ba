using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Single source of truth for the per-user folders the application stores data in.
/// </summary>
public static class AppPaths
{
    /// <summary>
    /// When set, all application data is stored beneath this folder instead of the user's profile.
    /// The test projects set it so that tests can never read, overwrite or delete real user data.
    /// </summary>
    public const string DataRootVariable = "MAKEITOFFLINE_DATA_ROOT";

    /// <summary>The name of the app's data folders, and of its default download folder.</summary>
    public const string FolderName = "Jo3ba";

    /// <summary>
    /// The name the data folders had before the app was called Jo3ba. They are renamed at start-up when that is
    /// safe (see <see cref="DataFolderRename"/>).
    /// </summary>
    public const string LegacyFolderName = "Make-It-Offline";

    /// <summary>
    /// An even older folder (no dashes) that holds the FFmpeg the app installed and the download archive. It is not
    /// renamed: the app keeps using what is in it, so the paths in the settings stay right.
    /// </summary>
    public const string OlderLegacyFolderName = "MakeItOffline";

    /// <summary>The database file of a new install.</summary>
    public const string DatabaseFileName = "jo3ba.db";

    /// <summary>The database file of an install from before the rename. It keeps its name.</summary>
    public const string LegacyDatabaseFileName = "makeitoffline.db";

    // The layout of each local root: decided once (by the start-up, or read from disk the first time it is asked
    // for), so every folder of the install follows the same decision and nothing is looked up on disk again
    private static readonly ConcurrentDictionary<string, DataFolderLayout> LayoutByRoot = new(StringComparer.Ordinal);

    /// <summary>
    /// Root for roaming data (settings)
    /// </summary>
    public static string RoamingRoot => Resolve("Roaming", Environment.SpecialFolder.ApplicationData);

    /// <summary>
    /// Root for machine-local data (database, logs, imports)
    /// </summary>
    public static string LocalRoot => Resolve("Local", Environment.SpecialFolder.LocalApplicationData);

    /// <summary>
    /// The user's home folder (where Tartube may keep "tartube-data"). Under a test data root, a "Home"
    /// folder inside it, so tests never look for or write into the real one.
    /// </summary>
    public static string HomeRoot => Resolve("Home", Environment.SpecialFolder.UserProfile);

    /// <summary>The user's Documents folder, or a "Documents" folder inside a test data root.</summary>
    public static string DocumentsRoot => Resolve("Documents", Environment.SpecialFolder.MyDocuments);

    /// <summary>The user's Videos folder, or a "Videos" folder inside a test data root.</summary>
    public static string VideosRoot => Resolve("Videos", Environment.SpecialFolder.MyVideos);

    /// <summary>
    /// Where downloads go until the user chooses another folder: <c>Videos/Jo3ba</c>, or <c>Videos/Make-It-Offline</c>
    /// when only that one is there (an install from before the rename; download folders are never moved).
    /// </summary>
    public static string DefaultDownloadFolder
    {
        get
        {
            var current = Path.Combine(VideosRoot, FolderName);
            var legacy = Path.Combine(VideosRoot, LegacyFolderName);
            return !Directory.Exists(current) && Directory.Exists(legacy) ? legacy : current;
        }
    }

    /// <summary>
    /// Whether this install uses the Jo3ba folders or, while they could not be renamed, the Make-It-Offline ones.
    /// The same for every folder: the install never mixes the two.
    /// </summary>
    public static DataFolderLayout Layout =>
        LayoutByRoot.GetOrAdd(LocalRoot, _ => DataFolderRename.Resolve(DataFolderRename.Pairs(LocalRoot, RoamingRoot)));

    /// <summary>
    /// The machine-local data folder: database, logs, thumbnails, backups, updates. It is
    /// <c>&lt;LocalRoot&gt;/Jo3ba</c>, or the old <c>Make-It-Offline</c> folder while it could not be renamed.
    /// </summary>
    public static string LocalDataFolder => Path.Combine(LocalRoot, DataFolderName);

    /// <summary>The roaming data folder: settings.json and databases.json. See <see cref="LocalDataFolder"/>.</summary>
    public static string RoamingDataFolder => Path.Combine(RoamingRoot, DataFolderName);

    private static string DataFolderName => Layout == DataFolderLayout.New ? FolderName : LegacyFolderName;

    /// <summary>
    /// A path stored before the data folders were renamed (in a library, the settings, the library list or a backup)
    /// that names a Make-It-Offline data folder, mapped to the same place in the Jo3ba folder. Only when this install
    /// uses the Jo3ba folders; any other path comes back as it is. Nothing is written: paths saved later are new.
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(path))]
    public static string? MapLegacy(string? path)
    {
        // Almost every path does not name the old folder: answer those without looking up the roots
        if (string.IsNullOrEmpty(path) || path.IndexOf(LegacyFolderName, StringComparison.OrdinalIgnoreCase) < 0)
            return path;
        if (Layout != DataFolderLayout.New)
            return path;
        return DataFolderRename.Map(path, DataFolderRename.Pairs(LocalRoot, RoamingRoot), OperatingSystem.IsWindows())!;
    }

    /// <summary>Machine-local directory for thumbnail caches (including hover preview frames).</summary>
    public static string ThumbnailsDir => Path.Combine(LocalDataFolder, "thumbnails");

    /// <summary>Cached local avatars and banners for channels.</summary>
    public static string ChannelThumbnailsFolder => Path.Combine(ThumbnailsDir, "channels");

    public static string DatabaseRegistryPath => Path.Combine(RoamingDataFolder, "databases.json");

    /// <summary>
    /// The database of the default library: jo3ba.db, or makeitoffline.db in an install from before the rename.
    /// </summary>
    public static string DefaultDatabasePath => DefaultDatabaseIn(LocalDataFolder);
    public static string DatabasePath => (App.ServiceProvider?.GetService(typeof(IDatabaseProfileService))
        as IDatabaseProfileService)?.GetActiveProfile().DatabasePath ?? ResolveActiveDatabasePathFromDisk();

    /// <summary>The default database in a data folder: the old file name while only that file is there.</summary>
    internal static string DefaultDatabaseIn(string folder)
    {
        var current = Path.Combine(folder, DatabaseFileName);
        var legacy = Path.Combine(folder, LegacyDatabaseFileName);
        return !File.Exists(current) && File.Exists(legacy) ? legacy : current;
    }

    /// <summary>
    /// The other way round from <see cref="MapLegacy"/>: where a path in a Jo3ba data folder was before the rename.
    /// For names made from a path (the folder of a library's backups). Null when the path is not in a Jo3ba data
    /// folder, or this install does not use the Jo3ba folders.
    /// </summary>
    internal static string? LegacyPathOf(string path)
    {
        if (Layout != DataFolderLayout.New)
            return null;
        var reversed = DataFolderRename.Pairs(LocalRoot, RoamingRoot).Select(p => new DataFolderRename.Pair(p.New, p.Old)).ToList();
        var mapped = DataFolderRename.Map(path, reversed, OperatingSystem.IsWindows());
        return string.Equals(mapped, path, StringComparison.Ordinal) ? null : mapped;
    }

    /// <summary>
    /// Does a path read from a library (<paramref name="stored"/>, already mapped by <see cref="MapLegacy"/>) name the
    /// same file as <paramref name="path"/>? On Windows the case and the kind of slash do not matter, as for the file
    /// system; elsewhere the paths must be equal. Queries on a path column use this in memory, after a cheap filter
    /// in SQL (<see cref="FileNameLikePattern"/>): SQL compares the stored text as it is, so a path stored before
    /// the rename, in other casing or with other slashes would be missed.
    /// </summary>
    public static bool SameStoredPath(string? stored, string? path) => SameStoredPath(stored, path, OperatingSystem.IsWindows());

    internal static bool SameStoredPath(string? stored, string? path, bool windows)
    {
        if (string.IsNullOrEmpty(stored) || string.IsNullOrEmpty(path))
            return false;
        if (!windows)
            return string.Equals(stored, path, StringComparison.Ordinal);
        return string.Equals(WindowsForm(stored), WindowsForm(path), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A text that is equal for the paths <see cref="SameStoredPath(string?, string?)"/> calls the same, to look up a
    /// file among many.
    /// </summary>
    internal static string StoredPathKey(string path) =>
        OperatingSystem.IsWindows() ? WindowsForm(path).ToUpperInvariant() : path;

    private static string WindowsForm(string path)
    {
        var p = path.Replace('/', '\\');
        // C:\ keeps its slash; any other folder does not need one at the end
        return p.Length > 3 ? p.TrimEnd('\\') : p;
    }

    /// <summary>The file name at the end of a path, by the rules of <paramref name="windows"/> (both slashes) or not.</summary>
    internal static string FileNameOf(string path, bool windows) =>
        windows ? path[(path.LastIndexOfAny(['/', '\\']) + 1)..] : Path.GetFileName(path);

    /// <summary>
    /// A SQL LIKE pattern (escape character <c>\</c>) for a stored path that ends with <paramref name="fileName"/>:
    /// any folder, any slash, and in SQLite any case of ASCII letters. Use it to find the candidates, then
    /// <see cref="SameStoredPath(string?, string?)"/>.
    /// </summary>
    internal static string FileNameLikePattern(string fileName)
    {
        var escaped = new System.Text.StringBuilder("%");
        foreach (var c in fileName)
        {
            if (c is '\\' or '%' or '_')
                escaped.Append('\\');
            escaped.Append(c);
        }

        return escaped.ToString();
    }

    /// <summary>The escape character of <see cref="FileNameLikePattern"/>.</summary>
    internal const string LikeEscape = "\\";

    /// <summary>Sets the layout the start-up decided on (<see cref="DataFolderRename.RunForCurrentUser"/>).</summary>
    internal static void UseLayout(string localRoot, DataFolderLayout layout) => LayoutByRoot[localRoot] = layout;

    /// <summary>Forget the layouts, so the next question reads the folders again (tests).</summary>
    internal static void ForgetLayouts() => LayoutByRoot.Clear();

    internal static string NormalizePath(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    internal static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(NormalizePath(a), NormalizePath(b),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string ResolveActiveDatabasePathFromDisk()
    {
        try
        {
            var registryPath = DatabaseRegistryPath;
            if (!File.Exists(registryPath))
                return DefaultDatabasePath;

            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(registryPath));
            if (!doc.RootElement.TryGetProperty("ActiveId", out var activeIdEl) ||
                !doc.RootElement.TryGetProperty("Profiles", out var profilesEl) ||
                profilesEl.ValueKind != System.Text.Json.JsonValueKind.Array)
            {
                return DefaultDatabasePath;
            }

            var activeId = activeIdEl.GetString();
            foreach (var profile in profilesEl.EnumerateArray())
            {
                if (profile.TryGetProperty("Id", out var idEl) &&
                    string.Equals(idEl.GetString(), activeId, StringComparison.Ordinal) &&
                    profile.TryGetProperty("DatabasePath", out var pathEl) &&
                    pathEl.GetString() is { Length: > 0 } dbPath)
                {
                    // A library list from before the rename names the old folder
                    return MapLegacy(dbPath);
                }
            }
        }
        catch
        {
            // Fall back to default when running CLI diagnostics on a broken or absent registry.
        }

        return DefaultDatabasePath;
    }

    private static string Resolve(string overrideFolder, Environment.SpecialFolder defaultFolder)
    {
        var dataRoot = Environment.GetEnvironmentVariable(DataRootVariable);
        return string.IsNullOrWhiteSpace(dataRoot)
            ? SystemFolder(defaultFolder, Environment.GetFolderPath(defaultFolder, Environment.SpecialFolderOption.DoNotVerify),
                Environment.GetEnvironmentVariable, OperatingSystem.IsWindows(), OperatingSystem.IsMacOS())
            : Path.Combine(dataRoot, overrideFolder);
    }

    /// <summary>
    /// A system folder, also when it does not exist yet. <paramref name="reported"/> is what .NET says (asked with
    /// <see cref="Environment.SpecialFolderOption.DoNotVerify"/>, so a folder that is not there yet still has a
    /// path). When that is empty, the folder follows the XDG rules on Linux: <c>$XDG_DATA_HOME</c> or
    /// <c>$HOME/.local/share</c> for local data, <c>$XDG_CONFIG_HOME</c> or <c>$HOME/.config</c> for settings
    /// (on macOS local data is <c>$HOME/Library/Application Support</c>). XDG paths that are not absolute are
    /// ignored, as the XDG rules say. Empty only when even the home folder is unknown.
    /// </summary>
    internal static string SystemFolder(
        Environment.SpecialFolder folder,
        string? reported,
        Func<string, string?> environment,
        bool windows,
        bool mac)
    {
        if (!string.IsNullOrWhiteSpace(reported) || windows)
            return reported ?? string.Empty;

        string? Absolute(string variable) =>
            environment(variable) is { Length: > 0 } value && Path.IsPathRooted(value) ? value : null;

        var home = Absolute("HOME");
        switch (folder)
        {
            case Environment.SpecialFolder.LocalApplicationData:
                if (mac)
                    return home == null ? string.Empty : Path.Combine(home, "Library", "Application Support");
                return Absolute("XDG_DATA_HOME") ?? (home == null ? string.Empty : Path.Combine(home, ".local", "share"));
            case Environment.SpecialFolder.ApplicationData:
                return Absolute("XDG_CONFIG_HOME") ?? (home == null ? string.Empty : Path.Combine(home, ".config"));
            case Environment.SpecialFolder.UserProfile:
                return home ?? string.Empty;
            default:
                return reported ?? string.Empty;
        }
    }

    /// <summary>
    /// Creates the local and roaming roots when they are not there yet (a new Linux account may have no
    /// <c>~/.local/share</c> or <c>~/.config</c>), so the data folders can be made in them. Returns what went wrong, or null.
    /// </summary>
    internal static string? EnsureRoots()
    {
        foreach (var root in new[] { LocalRoot, RoamingRoot })
        {
            if (string.IsNullOrWhiteSpace(root))
                return "The folder for the app's data is unknown (no home folder is set)";
            try
            {
                Directory.CreateDirectory(root);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return $"Could not create {root}: {ex.Message}";
            }
        }

        return null;
    }
}
