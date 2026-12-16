using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Where a deleted file went.</summary>
public enum TrashOutcome
{
    /// <summary>Moved to the Recycle Bin or Trash, so the user can bring it back.</summary>
    Trashed,

    /// <summary>Deleted for good: this system or drive has no Recycle Bin or Trash the app can use.</summary>
    Deleted
}

/// <summary>Deletes a file, to the Recycle Bin or Trash where the system allows.</summary>
public interface IFileTrash
{
    /// <summary>Deletes one file. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot.</summary>
    TrashOutcome Delete(string path);
}

/// <summary>
/// Windows: the Recycle Bin, through the shell. macOS: the user's Trash. Linux: the user's Trash
/// (the freedesktop.org layout that file managers read), when the file is on the same drive as it.
/// A file on another drive, or a failed move, is deleted for good.
/// </summary>
public sealed class FileTrash : IFileTrash
{
    private readonly ILoggerService _logger;
    private readonly string? _home;

    public FileTrash(ILoggerService logger, string? home = null)
    {
        _logger = logger;
        _home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public TrashOutcome Delete(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException("The file is not there.", full);

        try
        {
            if (OperatingSystem.IsWindows() && WindowsRecycleBin(full))
                return TrashOutcome.Trashed;
            if (OperatingSystem.IsMacOS() && MoveIntoFolder(full, Path.Combine(_home ?? "", ".Trash"), writeInfo: false))
                return TrashOutcome.Trashed;
            if (OperatingSystem.IsLinux() && MoveIntoFolder(full, LinuxTrashFolder(), writeInfo: true))
                return TrashOutcome.Trashed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException)
        {
            _logger.LogWarning("Could not move {File} to the trash, deleting it instead: {Error}", full, ex.Message);
        }

        File.Delete(full);
        return TrashOutcome.Deleted;
    }

    private string LinuxTrashFolder()
    {
        var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrWhiteSpace(dataHome))
            dataHome = Path.Combine(_home ?? "", ".local", "share");
        return Path.Combine(dataHome, "Trash");
    }

    /// <summary>
    /// Moves the file into a trash folder on the same drive. Copying a large video to another drive would be slow and
    /// fill that drive, so a file elsewhere is not moved.
    /// </summary>
    private bool MoveIntoFolder(string full, string trash, bool writeInfo)
    {
        if (string.IsNullOrWhiteSpace(_home) || !SameMount(full, trash))
            return false;

        var filesFolder = writeInfo ? Path.Combine(trash, "files") : trash;
        Directory.CreateDirectory(filesFolder);
        var infoFolder = Path.Combine(trash, "info");
        if (writeInfo)
            Directory.CreateDirectory(infoFolder);

        var name = Path.GetFileName(full);
        var target = Path.Combine(filesFolder, name);
        for (var n = 2; File.Exists(target) || Directory.Exists(target) || (writeInfo && File.Exists(Path.Combine(infoFolder, Path.GetFileName(target) + ".trashinfo"))); n++)
            target = Path.Combine(filesFolder, $"{Path.GetFileNameWithoutExtension(name)} {n}{Path.GetExtension(name)}");

        string? infoFile = null;
        if (writeInfo)
        {
            infoFile = Path.Combine(infoFolder, Path.GetFileName(target) + ".trashinfo");
            File.WriteAllText(infoFile,
                "[Trash Info]\n" +
                $"Path={Uri.EscapeDataString(full).Replace("%2F", "/", StringComparison.Ordinal)}\n" +
                $"DeletionDate={DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)}\n");
        }

        try
        {
            File.Move(full, target);
        }
        catch
        {
            if (infoFile != null)
                File.Delete(infoFile);
            throw;
        }

        _logger.LogDebug("Moved {File} to the trash as {Target}", full, target);
        return true;
    }

    /// <summary>Whether two paths are on the same mounted drive, by the longest mount point each starts with.</summary>
    private static bool SameMount(string a, string b)
    {
        try
        {
            var mounts = DriveInfo.GetDrives().Select(d => d.RootDirectory.FullName).ToList();
            return string.Equals(MountOf(a, mounts), MountOf(b, mounts), StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? MountOf(string path, System.Collections.Generic.IEnumerable<string> mounts) =>
        mounts.Where(m => path.StartsWith(m.TrimEnd('/') + "/", StringComparison.Ordinal) || path == m)
            .OrderByDescending(m => m.Length)
            .FirstOrDefault();

    private static bool WindowsRecycleBin(string full)
    {
        var op = new ShFileOpStruct
        {
            wFunc = FoDelete,
            pFrom = full + "\0\0",
            fFlags = FofAllowUndo | FofNoConfirmation | FofNoErrorUi | FofSilent
        };
        var result = SHFileOperation(ref op);
        if (result != 0)
            throw new IOException($"The Recycle Bin did not take the file (code {result}).");
        if (op.fAnyOperationsAborted)
            throw new IOException("Moving the file to the Recycle Bin was stopped.");
        return !File.Exists(full);
    }

    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref ShFileOpStruct fileOp);
}
