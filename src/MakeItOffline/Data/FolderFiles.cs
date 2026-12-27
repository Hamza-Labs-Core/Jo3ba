using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// Finds the files of a folder by the start of their name. A channel's folder can hold more than 100,000 files, and
/// .NET reads all of them even when given a pattern. Windows can look for the pattern itself, on a network drive on the
/// other computer, so only the matching files are read.
/// </summary>
internal static class FolderFiles
{
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorNoMoreFiles = 18;
    private const int FindExInfoBasic = 1;
    private const int FindFirstExLargeFetch = 2;
    private static readonly IntPtr InvalidHandle = new(-1);

    /// <summary>
    /// The full paths of the files directly in <paramref name="folder"/> whose name starts with <paramref name="start"/>
    /// (any casing). Empty when the folder is not there.
    /// </summary>
    /// <exception cref="IOException">The folder could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder may not be read.</exception>
    internal static IReadOnlyList<string> StartingWith(string folder, string start)
    {
        // Characters with a meaning in a pattern are never in a Windows file name
        if (OperatingSystem.IsWindows() && start.IndexOfAny(['*', '?', '<', '>', '"', '\\', '/']) < 0)
            return Find(folder, start);
        return Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder).Where(file => Path.GetFileName(file).StartsWith(start, StringComparison.OrdinalIgnoreCase)).ToList()
            : [];
    }

    private static List<string> Find(string folder, string start)
    {
        var files = new List<string>();
        var handle = FindFirstFileExW(Path.Combine(LongPath(Path.GetFullPath(folder)), start + "*"), FindExInfoBasic, out var found, 0, IntPtr.Zero, FindFirstExLargeFetch);
        if (handle == InvalidHandle)
        {
            var error = Marshal.GetLastWin32Error();
            return error is ErrorFileNotFound or ErrorPathNotFound or ErrorNoMoreFiles ? files : throw Failure(folder, error);
        }

        try
        {
            do
            {
                // Windows also compares the short "TALK~1" names
                if ((found.Attributes & (uint)FileAttributes.Directory) == 0 && found.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase))
                    files.Add(Path.Combine(folder, found.Name));
            }
            while (FindNextFileW(handle, out found));

            var error = Marshal.GetLastWin32Error();
            return error == ErrorNoMoreFiles ? files : throw Failure(folder, error);
        }
        finally
        {
            FindClose(handle);
        }
    }

    private static Exception Failure(string folder, int error)
    {
        var message = $"{new Win32Exception(error).Message} ({folder})";
        return error == 5 ? new UnauthorizedAccessException(message) : new IOException(message, unchecked((int)0x80070000) | error);
    }

    /// <summary>Folders with long names, common with Arabic titles, are only found with the \\?\ prefix.</summary>
    private static string LongPath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal) ? path
        : path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..]
        : @"\\?\" + path;

    // Pack: the times are pairs of 32-bit numbers, so there is no gap before them
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public long Created;
        public long Accessed;
        public long Written;
        public uint SizeHigh;
        public uint SizeLow;
        public uint Reserved0;
        public uint Reserved1;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string ShortName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstFileExW(string pattern, int infoLevel, out FindData data, int searchOp, IntPtr filter, int flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextFileW(IntPtr handle, out FindData data);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);
}
