using System;
using System.Collections.Concurrent;
using System.IO;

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

    /// <summary>The name the data folders had before the app was called Jo3ba. Their contents move on first start.</summary>
    public const string LegacyFolderName = "Make-It-Offline";

    /// <summary>
    /// An even older folder (no dashes) that held the FFmpeg the app installs and the download archive.
    /// Its contents move into the data folder on first start too.
    /// </summary>
    public const string OlderLegacyFolderName = "MakeItOffline";

    /// <summary>The database file of a new install.</summary>
    public const string DatabaseFileName = "jo3ba.db";

    /// <summary>The database file of an install from before the rename. It keeps its name.</summary>
    public const string LegacyDatabaseFileName = "makeitoffline.db";

    // Which folder each root uses, so a path is not looked up on disk each time it is asked for
    private static readonly ConcurrentDictionary<string, string> FolderByRoot = new(StringComparer.Ordinal);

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

    /// <summary>Where downloads go until the user chooses another folder.</summary>
    public static string DefaultDownloadFolder => Path.Combine(VideosRoot, FolderName);

    /// <summary>
    /// The machine-local data folder: database, logs, thumbnails, backups, updates. It is
    /// <c>&lt;LocalRoot&gt;/Jo3ba</c>, or the old <c>Make-It-Offline</c> folder while its contents could not be moved.
    /// </summary>
    public static string LocalDataFolder => DataFolder(LocalRoot);

    /// <summary>The roaming data folder: settings.json and databases.json. See <see cref="LocalDataFolder"/>.</summary>
    public static string RoamingDataFolder => DataFolder(RoamingRoot);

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
    /// The data folder under a root: Jo3ba, unless the old Make-It-Offline folder still holds the data (it is there
    /// without the note that it was copied, see <see cref="DataFolderMigration"/>). Then the old folder is used, even
    /// when a Jo3ba folder exists too, so the app never mixes the two.
    /// </summary>
    internal static string DataFolder(string root) => FolderByRoot.GetOrAdd(root, ResolveDataFolder);

    internal static string ResolveDataFolder(string root)
    {
        var legacy = Path.Combine(root, LegacyFolderName);
        return DataFolderMigration.IsPending(legacy) ? legacy : Path.Combine(root, FolderName);
    }

    /// <summary>Forget which data folders were found, after the migration moved them.</summary>
    internal static void ForgetDataFolders() => FolderByRoot.Clear();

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
                    // A registry the data move could not change yet still names the old folder
                    return File.Exists(dbPath) ? dbPath : DataFolderMigration.MovedPath(dbPath, new[] { LocalRoot, RoamingRoot }) ?? dbPath;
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
