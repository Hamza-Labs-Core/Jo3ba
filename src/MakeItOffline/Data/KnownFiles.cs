using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// Tells during one check whether the files of its videos are there. Asking a slow drive about each file of a channel
/// with tens of thousands of them takes many minutes, so a folder that is asked about often is read once, names only.
/// </summary>
/// <param name="exists">Asks the drive about one file.</param>
/// <param name="names">The names in a folder; null when the folder is not there.</param>
internal sealed class KnownFiles(Func<string, bool>? exists = null, Func<string, IEnumerable<string>?>? names = null)
{
    /// <summary>Files asked about one by one before their folder is read: a check often reads only the newest videos.</summary>
    internal const int AsksBeforeReading = 20;

    private readonly Func<string, bool> _exists = exists ?? File.Exists;
    private readonly Func<string, IEnumerable<string>?> _names = names ?? NamesIn;
    private readonly Dictionary<string, Folder> _folders = new(StringComparer.Ordinal);

    private sealed class Folder
    {
        public int Asks;
        public HashSet<string>? Names;
        public bool IsGone;
    }

    public bool Exists(string path)
    {
        var place = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(place))
            return _exists(path);
        if (!_folders.TryGetValue(place, out var folder))
            _folders[place] = folder = new Folder();
        if (folder.Names == null && ++folder.Asks > AsksBeforeReading)
            Read(place, folder);

        // A name that is not in the list can be new, or written another way: the drive decides
        return !folder.IsGone && (folder.Names?.Contains(Path.GetFileName(path)) == true || _exists(path));
    }

    private void Read(string place, Folder folder)
    {
        folder.Names = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (_names(place) is { } found)
                folder.Names.UnionWith(found);
            else
                folder.IsGone = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Its files are asked about one by one
            LoggerService.ForContext<KnownFiles>().LogWarning("Could not list {Folder}: {Error}", place, ex.Message);
        }
    }

    private static IEnumerable<string>? NamesIn(string folder) => Directory.Exists(folder)
        ? Directory.EnumerateFiles(folder, "*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).Select(file => Path.GetFileName(file))
        : null;
}
