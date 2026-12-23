using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>A Tartube video with the channel, playlist or folder it is in; null at the top.</summary>
public sealed record TartubeVideoEntry(TartubeMediaObject Video, TartubeMediaObject? Parent);

/// <summary>The files found for a Tartube video.</summary>
public sealed record TartubeFoundFile(string Path, long SizeBytes, string? Thumbnail, string? InfoJson);

/// <summary>
/// Finds the file of a Tartube video in the folder Tartube keeps it in: by the name Tartube stored, also with another
/// media extension (as Tartube's own player does), else by the video's ID in the file name. Never by a similar title,
/// and never a file that belongs to another video. One finder serves one import; folders are read once.
/// </summary>
public sealed class TartubeFileFinder
{
    private const int ShortestId = 6;

    /// <summary>The owner of a file linked in this import to a video that has no row yet.</summary>
    private const int NewRow = -1;

    /// <summary>A piece yt-dlp downloads before joining video and audio: "title.f137.mp4".</summary>
    private static readonly Regex FormatPiece = new(@"\.f\d+(-\d+)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly StringComparer Names =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly string[] ThumbnailExtensions = [".webp", ".jpg", ".png"];

    private readonly string? _downloadsPath;
    private readonly TartubeFolderTree? _tree;
    private readonly Dictionary<string, Dictionary<string, string>> _folders = new(Names);
    private readonly Dictionary<string, TartubeMediaObject> _stored = new(Names);
    private readonly Dictionary<string, int> _linked = new(Names);

    public TartubeFileFinder(string? downloadsPath, TartubeFolderTree? tree = null)
    {
        _downloadsPath = string.IsNullOrWhiteSpace(downloadsPath) ? null : downloadsPath;
        _tree = tree;
    }

    /// <summary>Notes which files Tartube's own names already give to a video, so no other video gets them by its ID.</summary>
    public void Reserve(IEnumerable<TartubeVideoEntry> videos)
    {
        foreach (var entry in videos)
        {
            if (entry.Video.DlFlag == true && ByStoredName(entry) is { } file)
                _stored.TryAdd(Key(file), entry.Video);
        }
    }

    /// <summary>Notes a file that a video of the library already has.</summary>
    public void AddLinked(string? path, int videoId)
    {
        if (!string.IsNullOrWhiteSpace(path))
            _linked.TryAdd(Key(path), videoId);
    }

    /// <summary>Gives a found file to a video; null for one that has no row yet.</summary>
    public void Link(TartubeFoundFile file, int? videoId) => _linked[Key(file.Path)] = videoId ?? NewRow;

    /// <summary>The library video that has the file; null when none has it.</summary>
    public int? LinkedVideo(string path) => _linked.TryGetValue(Key(path), out var id) && id != NewRow ? id : null;

    /// <summary>Whether the file was already given to a video in this import that has no row yet.</summary>
    public bool IsTakenNow(string path) => _linked.TryGetValue(Key(path), out var id) && id == NewRow;

    /// <summary>Whether Tartube's stored names give this file to a video that is none of <paramref name="copies"/>.</summary>
    public bool BelongsToAnother(string path, IReadOnlyList<TartubeVideoEntry> copies) =>
        _stored.TryGetValue(Key(path), out var owner) && copies.All(c => !ReferenceEquals(c.Video, owner));

    /// <summary>
    /// The file of a video that Tartube says is downloaded. A video can be in Tartube more than once; the first copy
    /// with a file counts.
    /// </summary>
    /// <param name="videoId">Its row in the library, whose own file is not another video's.</param>
    /// <param name="includeLinked">Also a file that a video of the library has (<see cref="LinkedVideo"/> tells which).</param>
    public TartubeFoundFile? Find(IReadOnlyList<TartubeVideoEntry> copies, int? videoId = null, bool includeLinked = false)
    {
        foreach (var entry in copies.Where(c => c.Video.DlFlag == true))
        {
            bool Free(string file) =>
                (!_stored.TryGetValue(Key(file), out var owner) || copies.Any(c => ReferenceEquals(c.Video, owner))) &&
                (includeLinked || !_linked.TryGetValue(Key(file), out var row) || row == videoId);

            var path = ByStoredName(entry) is { } named && Free(named) ? named : ById(entry, Free);
            if (path != null)
                return Describe(path);
        }

        return null;
    }

    /// <summary>The folder Tartube keeps the files of a channel, playlist or folder in; its downloads folder for none.</summary>
    public string? FolderOf(TartubeMediaObject? parent)
    {
        if (parent == null)
            return _downloadsPath;
        var folder = TartubeDataMapper.ResolveContainerFolder(parent, _downloadsPath, _tree).Folder;
        return string.IsNullOrWhiteSpace(folder) ? null : folder;
    }

    /// <summary>A path inside Tartube's downloads folder without that folder, else the whole path.</summary>
    public string ToStore(string path)
    {
        if (_downloadsPath == null)
            return path;
        var relative = Path.GetRelativePath(_downloadsPath, path);
        return Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? path
            : relative;
    }

    private string Key(string path) => Path.GetFullPath(VideoPlayerService.ResolveVideoFilePath(path, _downloadsPath)!);

    private string? ByStoredName(TartubeVideoEntry entry)
    {
        var video = entry.Video;
        var files = FilesIn(FolderOf(entry.Parent));
        if (files.Count == 0)
            return null;

        string? whole = null;
        string[] stems;
        if (!string.IsNullOrWhiteSpace(video.FileName))
        {
            whole = video.FileName + video.FileExt;
            stems = [video.FileName];
        }
        else if (!string.IsNullOrWhiteSpace(video.File))
        {
            whole = video.File;
            stems = [Path.GetFileNameWithoutExtension(video.File)];
        }
        else
        {
            // Tartube names a video after its file, so a file of exactly that name is its file
            stems = new[] { video.Name, video.Nickname }.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToArray();
        }

        if (whole != null && MediaFileTypes.IsMedia(whole) && files.TryGetValue(whole, out var exact))
            return exact;
        foreach (var stem in stems)
        {
            foreach (var extension in MediaFileTypes.All)
            {
                if (files.TryGetValue(stem + extension, out var other))
                    return other;
            }
        }

        return null;
    }

    private string? ById(TartubeVideoEntry entry, Func<string, bool> free)
    {
        var id = string.IsNullOrWhiteSpace(entry.Video.Vid)
            ? DuplicateDetectionService.ExtractId(entry.Video.Source)
            : entry.Video.Vid.Trim();
        if (id == null || id.Length < ShortestId)
            return null;

        return FilesIn(FolderOf(entry.Parent))
            .Where(f => MediaFileTypes.IsMedia(f.Key) && HasId(Path.GetFileNameWithoutExtension(f.Key), id) && free(f.Value))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => f.Value)
            .FirstOrDefault();
    }

    /// <summary>
    /// Whether the name holds the ID as a whole, in the forms yt-dlp and youtube-dl write: "Title [ID]", "Title-ID",
    /// "Title.ID" or "ID". Letters around it make it another word; a piece of an unfinished download does not count.
    /// </summary>
    private static bool HasId(string name, string id)
    {
        if (FormatPiece.IsMatch(name))
            return false;
        for (var at = name.IndexOf(id, StringComparison.Ordinal); at >= 0; at = name.IndexOf(id, at + 1, StringComparison.Ordinal))
        {
            var end = at + id.Length;
            var startsFree = at == 0 || !(char.IsLetterOrDigit(name[at - 1]) || name[at - 1] == '_');
            var endsFree = end == name.Length || !(char.IsLetterOrDigit(name[end]) || name[end] is '_' or '-');
            if (startsFree && endsFree)
                return true;
        }

        return false;
    }

    /// <summary>The files directly in a folder, by name; empty when it cannot be read.</summary>
    private Dictionary<string, string> FilesIn(string? folder)
    {
        if (folder == null)
            return [];
        if (_folders.TryGetValue(folder, out var known))
            return known;

        var files = new Dictionary<string, string>(Names);
        try
        {
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.EnumerateFiles(folder))
                    files.TryAdd(Path.GetFileName(file), file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LoggerService.ForContext<TartubeFileFinder>().LogWarning("Could not read the Tartube folder {Folder}: {Error}", folder, ex.Message);
        }

        return _folders[folder] = files;
    }

    private TartubeFoundFile? Describe(string path)
    {
        try
        {
            var folder = Path.GetDirectoryName(path)!;
            var stem = Path.GetFileNameWithoutExtension(path);
            var beside = FilesIn(folder);
            var thumbnail = ThumbnailExtensions.Select(e => beside.GetValueOrDefault(stem + e)).FirstOrDefault(f => f != null)
                            ?? ThumbnailExtensions.Select(e => FilesIn(Path.Combine(folder, ".thumbs")).GetValueOrDefault(stem + e)).FirstOrDefault(f => f != null);
            var infoJson = beside.GetValueOrDefault(stem + ".info.json")
                           ?? FilesIn(Path.Combine(folder, CompanionFilePlacer.DataFolder)).GetValueOrDefault(stem + ".info.json");
            return new TartubeFoundFile(path, new FileInfo(path).Length, thumbnail, infoJson);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LoggerService.ForContext<TartubeFileFinder>().LogWarning("Could not read the Tartube file {Path}: {Error}", path, ex.Message);
            return null;
        }
    }
}
