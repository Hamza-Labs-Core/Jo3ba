using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// Gives channels and playlists without a download folder the folder their existing videos live in.
/// Libraries imported from Tartube before folders were stored keep every channel's videos in one folder
/// (for example O:\Youtube\ChannelName); new downloads belong there too, not in the app's default folder.
/// Runs at startup and only fills empty values; a folder that is already set is never changed.
/// </summary>
public sealed class LibraryFolderRepair
{
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;

    public LibraryFolderRepair(IDbContextFactory<MakeItOfflineDbContext> contextFactory, ILoggerService logger)
    {
        _contextFactory = contextFactory;
        _logger = logger;
    }

    /// <param name="appDownloadFolder">
    /// The app's own download folder. Files the app put there itself (into the wrong place) are ignored,
    /// so they never become a channel's folder.
    /// </param>
    /// <param name="fallbackLibraryFolder">
    /// The library folder to look in when no channel has a folder to tell where the library is (Tartube's data folder).
    /// </param>
    /// <returns>How many channels and playlists received a folder.</returns>
    public async Task<(int Channels, int Playlists)> FillMissingFoldersAsync(
        string? appDownloadFolder,
        string? fallbackLibraryFolder = null,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        // Channels inside a Tartube folder live in downloads/Folder/Channel; older imports stored downloads/Channel
        var (channelCount, playlistCount) = await MoveToNestedFoldersAsync(context, cancellationToken);

        var channels = await context.Channels
            .Where(c => c.DownloadFolder == null || c.DownloadFolder == "")
            .ToListAsync(cancellationToken);
        if (channels.Count > 0)
        {
            var ids = channels.Select(c => c.Id).ToList();
            var paths = await context.Videos
                .Where(v => v.ChannelId != null && ids.Contains(v.ChannelId.Value) && v.FilePath != null)
                .Select(v => new { ChannelId = v.ChannelId!.Value, v.FilePath })
                .ToListAsync(cancellationToken);
            var byChannel = paths.ToLookup(p => p.ChannelId, p => p.FilePath!);
            foreach (var channel in channels)
            {
                var folder = PickFolder(byChannel[channel.Id], appDownloadFolder);
                if (folder == null)
                    continue;
                channel.DownloadFolder = folder;
                channelCount++;
                _logger.LogInformation("Channel {Channel} now downloads to its existing folder {Folder}", channel.Name, folder);
            }
        }

        // Tartube keeps every channel and playlist in a folder named after it, directly inside its downloads
        // folder. That folder is the common parent of the channel folders found above. A playlist's videos sit
        // in their channels' folders, so for playlists (and channels without videos) the name decides.
        // Folders already saved, plus the ones just found (not saved yet, so not visible to a query).
        // Folders inside the app's own download folder say nothing about where the library is.
        var savedFolders = await context.Channels.AsNoTracking()
            .Where(c => c.DownloadFolder != null && c.DownloadFolder != "")
            .Select(c => c.DownloadFolder!)
            .ToListAsync(cancellationToken);
        var libraryRoot = PickLibraryRoot(savedFolders
                .Concat(channels.Where(c => !string.IsNullOrWhiteSpace(c.DownloadFolder)).Select(c => c.DownloadFolder!))
                .Where(folder => !IsInside(folder, appDownloadFolder)))
            ?? fallbackLibraryFolder;
        if (libraryRoot != null)
        {
            foreach (var channel in channels.Where(c => string.IsNullOrWhiteSpace(c.DownloadFolder)))
            {
                var folder = FolderByName(libraryRoot, channel.Name);
                if (folder == null)
                    continue;
                channel.DownloadFolder = folder;
                channelCount++;
                _logger.LogInformation("Channel {Channel} now downloads to its existing folder {Folder}", channel.Name, folder);
            }

            // A channel given a folder inside the app's own download folder (where downloads landed by mistake)
            // goes back to its library folder when it has one
            if (!string.IsNullOrWhiteSpace(appDownloadFolder))
            {
                var misplaced = (await context.Channels
                        .Where(c => c.DownloadFolder != null && c.DownloadFolder != "")
                        .ToListAsync(cancellationToken))
                    .Where(c => IsInside(c.DownloadFolder!, appDownloadFolder));
                foreach (var channel in misplaced)
                {
                    var folder = FolderByName(libraryRoot, channel.Name);
                    if (folder == null)
                        continue;
                    _logger.LogInformation("Channel {Channel} moves from {OldFolder} back to its library folder {Folder}",
                        channel.Name, channel.DownloadFolder!, folder);
                    channel.DownloadFolder = folder;
                    channelCount++;
                }
            }

            var playlists = await context.Playlists
                .Where(p => p.DownloadFolder == null || p.DownloadFolder == "")
                .ToListAsync(cancellationToken);
            foreach (var playlist in playlists)
            {
                var folder = FolderByName(libraryRoot, playlist.Name);
                if (folder == null)
                    continue;
                playlist.DownloadFolder = folder;
                playlistCount++;
                _logger.LogInformation("Playlist {Playlist} now downloads to its existing folder {Folder}", playlist.Name, folder);
            }
        }

        if (channelCount + playlistCount > 0)
        {
            await context.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Library folder repair: {Channels} channels and {Playlists} playlists received a folder",
                channelCount, playlistCount);
        }
        else
        {
            _logger.LogInformation("Library folders checked: no channel or playlist needed one");
        }

        return (channelCount, playlistCount);
    }

    /// <summary>How deep below a missing folder's parent a folder of the same name is looked for.</summary>
    private const int NestedSearchDepth = 4;

    /// <summary>
    /// A channel or playlist whose saved folder does not exist, while a folder of the same name inside a Tartube folder
    /// next to it does and holds its videos, gets that folder. Tartube keeps a channel that is inside one of its
    /// folders in downloads/Folder/Channel, which imports before v0.3.18 saved as downloads/Channel. A folder that
    /// exists is never changed, and nothing changes when the drive is not there.
    /// </summary>
    private async Task<(int Channels, int Playlists)> MoveToNestedFoldersAsync(MakeItOfflineDbContext context, CancellationToken cancellationToken)
    {
        var allChannels = await context.Channels
            .Where(c => c.DownloadFolder != null && c.DownloadFolder != "")
            .ToListAsync(cancellationToken);
        var allPlaylists = await context.Playlists
            .Where(p => p.DownloadFolder != null && p.DownloadFolder != "")
            .ToListAsync(cancellationToken);
        var missing = MissingFolders(allChannels.Select(c => c.DownloadFolder!).Concat(allPlaylists.Select(p => p.DownloadFolder!)));
        var channels = allChannels.Where(c => missing.Contains(c.DownloadFolder!)).ToList();
        var playlists = allPlaylists.Where(p => missing.Contains(p.DownloadFolder!)).ToList();
        if (channels.Count == 0 && playlists.Count == 0)
            return (0, 0);

        var channelIds = channels.Select(c => c.Id).ToList();
        var channelFiles = (await context.Videos.AsNoTracking()
                .Where(v => v.ChannelId != null && channelIds.Contains(v.ChannelId.Value) && v.FilePath != null)
                .Select(v => new { ChannelId = v.ChannelId!.Value, v.FilePath })
                .ToListAsync(cancellationToken))
            .ToLookup(v => v.ChannelId, v => v.FilePath!);
        var playlistIds = playlists.Select(p => p.Id).ToList();
        var playlistFiles = (await context.PlaylistVideos.AsNoTracking()
                .Where(pv => playlistIds.Contains(pv.PlaylistId) && pv.Video.FilePath != null)
                .Select(pv => new { pv.PlaylistId, pv.Video.FilePath })
                .ToListAsync(cancellationToken))
            .ToLookup(v => v.PlaylistId, v => v.FilePath!);

        // Each parent folder is listed once, however many of its channels and playlists are missing
        var index = new NestedFolderIndex();
        var channelCount = 0;
        foreach (var channel in channels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FindNestedFolder(channel.DownloadFolder!, channelFiles[channel.Id], index) is not { } nested)
                continue;
            _logger.LogInformation("Channel {Channel}: its folder {OldFolder} does not exist, its videos are in {Folder}; it now downloads there",
                channel.Name, channel.DownloadFolder!, nested);
            channel.DownloadFolder = nested;
            channelCount++;
        }

        var playlistCount = 0;
        foreach (var playlist in playlists)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FindNestedFolder(playlist.DownloadFolder!, playlistFiles[playlist.Id], index) is not { } nested)
                continue;
            _logger.LogInformation("Playlist {Playlist}: its folder {OldFolder} does not exist, its videos are in {Folder}; it now downloads there",
                playlist.Name, playlist.DownloadFolder!, nested);
            playlist.DownloadFolder = nested;
            playlistCount++;
        }

        return (channelCount, playlistCount);
    }

    /// <summary>
    /// The folders that do not exist although the folder they should be in does. Each parent folder is listed once,
    /// so this stays quick for many channels; folders on a drive that is not there are not counted as missing.
    /// </summary>
    internal static HashSet<string> MissingFolders(IEnumerable<string> folders)
    {
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in folders.Distinct(StringComparer.OrdinalIgnoreCase)
                     .GroupBy(f => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(f)) ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Key.Length == 0 || !Directory.Exists(group.Key))
                continue;

            HashSet<string> present;
            try
            {
                present = Directory.EnumerateDirectories(group.Key)
                    .Select(Path.GetFileName)
                    .OfType<string>()
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var folder in group.Where(f => !present.Contains(Path.GetFileName(Path.TrimEndingDirectorySeparator(f)))))
            {
                missing.Add(folder);
            }
        }

        return missing;
    }

    /// <summary>
    /// The existing folder with the same name as <paramref name="missingFolder"/> inside a folder next to it, that
    /// holds the most of <paramref name="filePaths"/>; with no files known, the only such folder that has files.
    /// Null when there is none, or when the parent folder itself is missing (a drive that is not plugged in).
    /// </summary>
    internal static string? FindNestedFolder(string missingFolder, IEnumerable<string> filePaths, NestedFolderIndex? index = null)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(missingFolder);
        var parent = Path.GetDirectoryName(trimmed);
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(parent) || string.IsNullOrWhiteSpace(name))
            return null;

        // Only folders containing a known path could win the vote. Derive them from those paths
        // instead of recursively listing every unrelated directory on a potentially remote drive.
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var hasPaths = false;
        foreach (var file in filePaths)
        {
            hasPaths = true;
            if (!IsInside(file, parent))
                continue;

            var folder = parent;
            var parts = Path.GetRelativePath(parent, file).Split(Path.DirectorySeparatorChar);
            for (var depth = 0; depth < parts.Length - 1 && depth <= NestedSearchDepth; depth++)
            {
                if (parts[depth] == "..")
                    break;
                folder = Path.Combine(folder, parts[depth]);
                if (depth > 0 && string.Equals(parts[depth], name, StringComparison.OrdinalIgnoreCase))
                    counts[folder] = counts.GetValueOrDefault(folder) + 1;
            }
        }

        if (hasPaths)
            return counts.OrderByDescending(pair => pair.Value).Select(pair => pair.Key).FirstOrDefault(Directory.Exists);

        var candidates = (index ?? new NestedFolderIndex()).FoldersNamed(parent, name)
            .Where(c => !string.Equals(Path.TrimEndingDirectorySeparator(c), trimmed, StringComparison.OrdinalIgnoreCase));
        var withFiles = candidates.Where(HasFiles).ToList();
        return withFiles.Count == 1 ? withFiles[0] : null;
    }

    private static bool HasFiles(string folder)
    {
        try
        {
            return Directory.EnumerateFiles(folder).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The folders below a parent folder by name, <see cref="NestedSearchDepth"/> levels deep. A parent is listed
    /// the first time it is asked for, so a library with many missing channel folders is read from disk only once.
    /// </summary>
    internal sealed class NestedFolderIndex
    {
        private readonly Dictionary<string, ILookup<string, string>> _byParent = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>How many parent folders were listed from disk.</summary>
        public int ListedParents => _byParent.Count;

        public IEnumerable<string> FoldersNamed(string parent, string name)
        {
            var key = Path.TrimEndingDirectorySeparator(parent);
            if (!_byParent.TryGetValue(key, out var folders))
            {
                folders = List(key);
                _byParent[key] = folders;
            }

            return folders[name];
        }

        private static ILookup<string, string> List(string parent)
        {
            if (!Directory.Exists(parent))
                return Array.Empty<string>().ToLookup(f => f, StringComparer.OrdinalIgnoreCase);
            try
            {
                return Directory.EnumerateDirectories(parent, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = NestedSearchDepth,
                    IgnoreInaccessible = true
                })
                    .ToLookup(f => Path.GetFileName(Path.TrimEndingDirectorySeparator(f)), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Array.Empty<string>().ToLookup(f => f, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>Whether a folder is the app's own download folder or inside it.</summary>
    internal static bool IsInside(string folder, string? appDownloadFolder)
    {
        if (string.IsNullOrWhiteSpace(appDownloadFolder))
            return false;
        var appRoot = Path.TrimEndingDirectorySeparator(appDownloadFolder) + Path.DirectorySeparatorChar;
        return (Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar)
            .StartsWith(appRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The folder most channel folders sit in (Tartube's downloads folder), or null when there are none.
    /// </summary>
    internal static string? PickLibraryRoot(IEnumerable<string> channelFolders) =>
        channelFolders
            .Select(folder => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)))
            .Where(parent => !string.IsNullOrWhiteSpace(parent))
            .GroupBy(parent => parent!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .Select(group => group.Key)
            .FirstOrDefault();

    /// <summary>
    /// The existing folder named after a channel or playlist inside the library folder, or null.
    /// </summary>
    internal static string? FolderByName(string libraryRoot, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;
        var folder = Path.Combine(libraryRoot, name);
        return Directory.Exists(folder) ? folder : null;
    }

    /// <summary>
    /// The folder a channel without one gets inside the library folder: an existing folder named after it,
    /// or a new one with its name made safe for the file system.
    /// </summary>
    internal static string ChannelFolderInLibrary(string libraryRoot, string name) =>
        FolderByName(libraryRoot, name) ?? Path.Combine(libraryRoot, DownloadService.SanitizeFolderName(name));

    /// <summary>
    /// The folder holding most of the given files, ignoring files inside the app's own download folder.
    /// </summary>
    internal static string? PickFolder(IEnumerable<string> filePaths, string? appDownloadFolder)
    {
        var appRoot = string.IsNullOrWhiteSpace(appDownloadFolder)
            ? null
            : Path.TrimEndingDirectorySeparator(appDownloadFolder) + Path.DirectorySeparatorChar;
        return filePaths
            .Select(path =>
            {
                try
                {
                    return Path.GetDirectoryName(path);
                }
                catch (ArgumentException)
                {
                    return null;
                }
            })
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Where(folder => appRoot == null ||
                             !(folder + Path.DirectorySeparatorChar).StartsWith(appRoot, StringComparison.OrdinalIgnoreCase))
            .GroupBy(folder => folder!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Key)
            .FirstOrDefault();
    }
}
