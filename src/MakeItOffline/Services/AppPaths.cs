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
    /// How a path may still be stored in a library from before the rename: the Make-It-Offline form of a path in a
    /// Jo3ba data folder, or the path itself. The value converters map stored paths only when they are read, not in
    /// the parameters of a query, so a query that compares a path column with a path must compare it with both
    /// (<c>v.FilePath == path || v.FilePath == AppPaths.StoredLegacyForm(path)</c>, the second worked out first).
    /// </summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(path))]
    public static string? StoredLegacyForm(string? path) =>
        string.IsNullOrEmpty(path) ? path : LegacyPathOf(path) ?? path;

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
            ? Environment.GetFolderPath(defaultFolder)
            : Path.Combine(dataRoot, overrideFolder);
    }
}
