using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Free and total space of one drive.</summary>
public sealed record DriveSpace(string Root, long FreeBytes, long TotalBytes);

/// <summary>Reads the free space of a drive. Null means the drive is not available (or did not answer in time).</summary>
public interface IDriveInfoProvider
{
    DriveSpace? Get(string root);

    /// <summary>The drive a path is on (a drive letter, a network share, or a mount point such as "/media/disk"); null for a relative path.</summary>
    string? RootOf(string path) => DiskSpace.RootOf(path);
}

/// <summary>
/// The real drives. A drive that does not answer within <see cref="Timeout"/> (a network share that went away) is
/// reported as not available, never as full or empty.
/// </summary>
public sealed class SystemDriveInfoProvider : IDriveInfoProvider
{
    /// <summary>
    /// Test only: when set to a number of GB, every available drive reports that much free space, so tests do not
    /// depend on how full the test machine's disk is.
    /// </summary>
    public const string FakeFreeSpaceVariable = "MAKEITOFFLINE_TEST_FREE_SPACE_GB";

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    private readonly Func<string, DriveSpace?> _read;
    private readonly TimeSpan _timeout;

    public static SystemDriveInfoProvider Instance { get; } = new();

    public SystemDriveInfoProvider() : this(ReadDrive, DefaultTimeout)
    {
    }

    /// <summary>Test seam: <paramref name="read"/> stands in for the drive, so a test never reads the machine's disks.</summary>
    internal SystemDriveInfoProvider(Func<string, DriveSpace?> read, TimeSpan timeout)
    {
        _read = read;
        _timeout = timeout;
    }

    /// <summary>
    /// On Windows the path's drive or share. Elsewhere every path starts with "/", so the mount point it is under
    /// (the longest one that contains it) tells the external disk apart from the system disk.
    /// </summary>
    public string? RootOf(string path)
    {
        var root = DiskSpace.RootOf(path);
        if (root == null || OperatingSystem.IsWindows())
            return root;
        try
        {
            var full = Path.GetFullPath(path);
            return DriveInfo.GetDrives()
                .Select(d => d.Name)
                .Where(name => full.StartsWith(name, StringComparison.Ordinal) &&
                               (full.Length == name.Length || name.EndsWith('/') || full[name.Length] == '/'))
                .OrderByDescending(name => name.Length)
                .FirstOrDefault() ?? root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return root;
        }
    }

    public DriveSpace? Get(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            return null;

        // Its own thread, not the thread pool: when the pool is busy, a read still waiting for a thread would run out
        // the timeout and report a drive that is fine as not available.
        var read = Task.Factory.StartNew(() => _read(root), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        if (!read.Wait(_timeout) || read.Result is not { } space)
            return null;

        var fake = Environment.GetEnvironmentVariable(FakeFreeSpaceVariable);
        if (double.TryParse(fake, NumberStyles.Float, CultureInfo.InvariantCulture, out var fakeGb))
        {
            var fakeFree = DiskSpace.GbToBytes(fakeGb);
            return space with { FreeBytes = fakeFree, TotalBytes = Math.Max(space.TotalBytes, fakeFree) };
        }

        return space;
    }

    private static DriveSpace? ReadDrive(string root)
    {
        try
        {
            var drive = new DriveInfo(root);
            return drive.IsReady ? new DriveSpace(root, drive.AvailableFreeSpace, drive.TotalSize) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>One drive the library uses: the folders on it and its space (null when the drive is not available).</summary>
public sealed record DriveUsage(string Root, IReadOnlyList<string> Folders, DriveSpace? Space)
{
    public bool IsAvailable => Space != null;

    /// <summary>"120.5 GB free of 931.5 GB", or "Not available".</summary>
    public string SpaceText => Space is { } s
        ? $"{DiskSpace.Format(s.FreeBytes)} free of {DiskSpace.Format(s.TotalBytes)}"
        : "Not available";

    public string FoldersText => string.Join(Environment.NewLine, Folders);
}

/// <summary>Drive grouping and the "pause before the drive fills up" rule.</summary>
public static class DiskSpace
{
    private const double BytesPerGb = 1024d * 1024 * 1024;

    public static long GbToBytes(double gb) => gb <= 0 ? 0 : (long)(gb * BytesPerGb);

    /// <summary>The drive (or share) a path is on, e.g. "D:\" or "\\server\share"; null for a relative or bad path.</summary>
    public static string? RootOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            var root = Path.GetPathRoot(path);
            return string.IsNullOrEmpty(root) || !Path.IsPathRooted(path) ? null : root;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static readonly string[] MountFolders = ["/media/", "/mnt/", "/run/media/", "/Volumes/"];

    /// <summary>
    /// Whether the path is where drives are put elsewhere than on Windows: there a drive is a folder, which can stay,
    /// empty, when the drive is taken off.
    /// </summary>
    public static bool IsInMountFolder(string path) =>
        !OperatingSystem.IsWindows() && MountFolders.Any(f => path.StartsWith(f, StringComparison.Ordinal));

    /// <summary>The folders grouped by drive, each drive read once.</summary>
    public static IReadOnlyList<DriveUsage> Drives(IEnumerable<string?> folders, IDriveInfoProvider provider)
    {
        return folders
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => (Folder: f!, Root: provider.RootOf(f!)))
            .Where(f => f.Root != null)
            .GroupBy(f => f.Root!.ToUpperInvariant())
            .Select(g =>
            {
                var root = g.First().Root!;
                var list = g.Select(f => f.Folder).Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                return new DriveUsage(root, list, provider.Get(root));
            })
            .OrderBy(d => d.Root, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Whether a download into this folder must wait: its drive has less free space than the limit (0 = off).</summary>
    /// <returns>The drive's space when below the limit; null when there is room, the limit is off or the drive is not known.</returns>
    public static DriveSpace? BelowLimit(string? folder, double limitGb, IDriveInfoProvider provider)
    {
        if (limitGb <= 0 || string.IsNullOrWhiteSpace(folder) || provider.RootOf(folder) is not { } root)
            return null;
        var space = provider.Get(root);
        return space != null && space.FreeBytes < GbToBytes(limitGb) ? space : null;
    }

    /// <summary>"Low disk space on D:\: 1.2 GB free, downloads pause below 2 GB."</summary>
    public static string LowSpaceMessage(DriveSpace space, double limitGb) =>
        $"Not enough free space on {space.Root}: {Format(space.FreeBytes)} free, downloads pause below " +
        $"{limitGb.ToString("0.##", CultureInfo.InvariantCulture)} GB. Free up space or lower the limit in Settings > Storage, then Resume all.";

    public static string Format(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value.ToString(unit == 0 ? "0" : "0.0", CultureInfo.InvariantCulture)} {units[unit]}";
    }
}
