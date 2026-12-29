using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Tells whether the drive a folder belongs on is not connected. On Windows its drive letter is missing then. On Linux
/// and macOS every path starts with "/", so the folder could still be made there, on the system disk, and the videos
/// would go to the wrong disk without a word: there, the place where the drive should be is looked at.
/// </summary>
internal static class DisconnectedDrive
{
    /// <summary>Where Linux desktops and macOS put drives that are plugged in.</summary>
    private static readonly string[] PluggedInParents = ["/run/media/", "/media/", "/Volumes/"];

    /// <summary>Whether <paramref name="folder"/> is on a drive that is not connected now. Never throws.</summary>
    public static bool Holds(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder))
            return false;
        try
        {
            var full = Path.GetFullPath(folder);
            if (OperatingSystem.IsWindows())
                return Path.GetPathRoot(full) is { Length: > 0 } root && !Directory.Exists(root);
            return Holds(full, DriveInfo.GetDrives().Select(d => d.Name).ToList(), FstabMounts(ReadFstab()),
                Directory.Exists, HasContent, Environment.UserName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <param name="folder">A full path that starts with "/".</param>
    /// <param name="mounted">Where drives are mounted now.</param>
    /// <param name="expected">Where the computer is set up to mount drives (/etc/fstab).</param>
    /// <param name="exists">Whether a folder is there.</param>
    /// <param name="hasContent">Whether a folder is there and holds something.</param>
    /// <param name="user">Who is signed in: /media can have a folder for each user, with their drives in it.</param>
    internal static bool Holds(string folder, IReadOnlyCollection<string> mounted, IEnumerable<string> expected,
        Func<string, bool> exists, Func<string, bool> hasContent, string user)
    {
        // A mount point with something in it is not waiting for its drive: it may be written another way in the list
        var missing = expected.Where(e => Contains(e, folder)).MaxBy(e => e.Length);
        if (missing is { Length: > 1 } && !IsMounted(missing, mounted) && !hasContent(missing))
            return true;

        // A plugged-in drive gets its folder when it is connected, and loses it when it is removed
        var parent = PluggedInParents.FirstOrDefault(p => folder.StartsWith(p, StringComparison.Ordinal));
        if (parent == null || mounted.Any(m => m.TrimEnd('/').Length >= parent.Length && Contains(m, folder)))
            return false;
        var parts = folder[parent.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        // /Volumes/Disk and /media/disk, or /media/user/Disk and /run/media/user/Disk
        var depth = parent == "/run/media/" || parent == "/media/" && parts.FirstOrDefault() == user ? 2 : 1;
        return parts.Length >= depth && !exists(parent + string.Join('/', parts.Take(depth)));
    }

    /// <summary>The mount points of an fstab file; swap and the system disk are left out.</summary>
    internal static List<string> FstabMounts(IEnumerable<string> lines) => lines
        .Select(line => line.Trim())
        .Where(line => line.Length > 0 && line[0] != '#')
        .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        .Where(fields => fields.Length > 1 && fields[1].StartsWith('/') && fields[1].Length > 1)
        .Select(fields => fields[1].Replace(@"\040", " ", StringComparison.Ordinal).TrimEnd('/'))
        .ToList();

    private static string[] ReadFstab() => File.Exists("/etc/fstab") ? File.ReadAllLines("/etc/fstab") : [];

    private static bool HasContent(string folder) => Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();

    private static bool IsMounted(string point, IEnumerable<string> mounted) =>
        mounted.Any(m => m.TrimEnd('/') == point.TrimEnd('/'));

    private static bool Contains(string point, string folder)
    {
        var start = point.TrimEnd('/');
        return folder.StartsWith(start, StringComparison.Ordinal) && (folder.Length == start.Length || folder[start.Length] == '/');
    }
}
