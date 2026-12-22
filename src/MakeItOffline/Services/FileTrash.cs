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
    /// <summary>
    /// Deletes one file. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>, and leaves the
    /// file where it is, when it cannot.
    /// </summary>
    TrashOutcome Delete(string path);
}

/// <summary>
/// Windows: the Recycle Bin, through the shell. macOS: the user's Trash. Linux: the user's Trash
/// (the freedesktop.org layout that file managers read), when the file is on the same drive as it.
/// On macOS and Linux a file on another drive is deleted for good. A file that the Recycle Bin or Trash refuses is
/// not deleted at all: the user was told that it can be brought back.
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
            throw new FileNotFoundException(Loc.T("FileTrash.FileNotThere"), full);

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
            _logger.LogWarning("Could not move {File} to the trash, so it is not deleted: {Error}", full, ex.Message);
            if (ex is ExternalException)
                throw new IOException(ex.Message, ex);
            throw;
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

    // The shell's file operations stop at 259 characters. Most drives keep a short name for each file and folder.
    private const int MaxShellPath = 259;

    private static string ShellPath(string full)
    {
        if (full.Length <= MaxShellPath)
            return full;
        var buffer = new char[full.Length + 8];
        var length = GetShortPathName(@"\\?\" + full, buffer, (uint)buffer.Length);
        var shorter = length == 0 || length > buffer.Length ? full : new string(buffer, 0, (int)length);
        if (shorter.StartsWith(@"\\?\", StringComparison.Ordinal))
            shorter = shorter[4..];
        return shorter.Length <= MaxShellPath
            ? shorter
            : throw new IOException(Loc.T("FileTrash.PathTooLong"));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetShortPathNameW")]
    private static extern uint GetShortPathName(string longPath, [Out] char[] shortPath, uint length);

    private static bool WindowsRecycleBin(string full)
    {
        var op = new ShFileOpStruct
        {
            wFunc = FoDelete,
            pFrom = ShellPath(full) + "\0\0",
            fFlags = FofAllowUndo | FofNoConfirmation | FofNoErrorUi | FofSilent
        };
        var result = SHFileOperation(ref op);
        if (result != 0)
            throw new IOException(Loc.F("FileTrash.RecycleBinRefused", result));
        if (op.fAnyOperationsAborted)
            throw new IOException(Loc.T("FileTrash.RecycleBinStopped"));
        // It says nothing when the file stayed: a refusal like any other
        if (File.Exists(full))
            throw new IOException(Loc.T("FileTrash.RecycleBinStopped"));
        return true;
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
