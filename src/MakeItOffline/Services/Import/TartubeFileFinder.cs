using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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
    private static readonly Regex FormatPiece = new(@"\.f\d+(-\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Brackets = new(@"\[([\w-]+)\]", RegexOptions.Compiled);

    /// <summary>Lower-case, capitalized or upper-case words, joined by - or _.</summary>
    private static readonly Regex OrdinaryWords = new("^(?:[A-Z]?[a-z]*|[A-Z]+)(?:[-_]+(?:[A-Z]?[a-z]*|[A-Z]+))*$", RegexOptions.Compiled);

    private static readonly StringComparer Names =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly string[] ThumbnailExtensions = [".webp", ".jpg", ".png"];

    private readonly string? _downloadsPath;
    private readonly TartubeFolderTree? _tree;
    private readonly Dictionary<string, Dictionary<string, string>> _folders = new(Names);
    private readonly Dictionary<string, TartubeMediaObject> _stored = new(Names);
    private readonly Dictionary<string, int> _linked = new(Names);
    private readonly HashSet<string> _wanted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, List<string>>> _ids = new(Names);
    private int _longestId;

    public TartubeFileFinder(string? downloadsPath, TartubeFolderTree? tree = null)
    {
        _downloadsPath = string.IsNullOrWhiteSpace(downloadsPath) ? null : downloadsPath;
        _tree = tree;
    }

    /// <summary>
    /// Call first, with every video that will be looked for. Notes which files Tartube's own names already give to a
    /// video, so no other video gets them by its ID; one with an address comes before its copy without one.
    /// </summary>
    public void Reserve(IEnumerable<TartubeVideoEntry> videos)
    {
        foreach (var entry in videos.Where(v => v.Video.DlFlag == true).OrderBy(v => string.IsNullOrWhiteSpace(v.Video.Source)))
        {
            if (IdOf(entry.Video) is { } id && _wanted.Add(id))
                _longestId = Math.Max(_longestId, id.Length);
            if (ByStoredName(entry) is { } file)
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

    /// <summary>
    /// Whether Tartube's stored names give this file to a video that is none of <paramref name="copies"/>, and to none of these.
    /// </summary>
    public bool BelongsToAnother(string path, IReadOnlyList<TartubeVideoEntry> copies) =>
        _stored.TryGetValue(Key(path), out var owner) && copies.All(c => !ReferenceEquals(c.Video, owner)) &&
        !copies.Any(c => c.Video.DlFlag == true && ByStoredName(c) is { } own && Names.Equals(Key(own), Key(path)));

    /// <summary>Whether the video is a copy without an address of one that has an address and the same file.</summary>
    public bool IsCopyWithoutAddress(TartubeVideoEntry entry) =>
        string.IsNullOrWhiteSpace(entry.Video.Source) && entry.Video.DlFlag == true && ByStoredName(entry) is { } file &&
        _stored.TryGetValue(Key(file), out var owner) && !string.IsNullOrWhiteSpace(owner.Source);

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

        if (whole != null && MediaFileTypes.IsMedia(whole) && files.TryGetValue(OneForm(whole), out var exact))
            return exact;
        foreach (var stem in stems)
        {
            foreach (var extension in MediaFileTypes.All)
            {
                if (files.TryGetValue(OneForm(stem) + extension, out var other))
                    return other;
            }
        }

        return null;
    }

    private string? ById(TartubeVideoEntry entry, Func<string, bool> free) =>
        IdOf(entry.Video) is { } id && FolderOf(entry.Parent) is { } folder && IdsIn(folder).TryGetValue(id, out var files)
            ? files.FirstOrDefault(free)
            : null;

    private static string? IdOf(TartubeMediaObject video)
    {
        var id = string.IsNullOrWhiteSpace(video.Vid) ? DuplicateDetectionService.ExtractId(video.Source) : video.Vid.Trim();
        return id == null || id.Length < ShortestId ? null : id;
    }

    /// <summary>The media files of a folder by the ID in their name, by name; the names are read once for all videos.</summary>
    private Dictionary<string, List<string>> IdsIn(string folder)
    {
        if (_ids.TryGetValue(folder, out var known))
            return known;

        var ids = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (name, path) in FilesIn(folder).Where(f => MediaFileTypes.IsMedia(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (IdIn(Path.GetFileNameWithoutExtension(name)) is not { } id)
                continue;
            if (!ids.TryGetValue(id, out var files))
                ids[id] = files = [];
            files.Add(path);
        }

        return _ids[folder] = ids;
    }

    /// <summary>
    /// The ID of one of Tartube's videos that the name of a file holds, in the forms yt-dlp and youtube-dl write:
    /// "Title [ID]", "Title-ID", "Title.ID" or "ID". Without brackets it must be a whole token that can be no ordinary
    /// word or date, and the only one; an ID in brackets always comes first. A piece of an unfinished download has none.
    /// </summary>
    private string? IdIn(string name)
    {
        if (FormatPiece.IsMatch(name))
            return null;
        // yt-dlp puts the ID last: one before it is part of the title
        var inBrackets = Brackets.Matches(name).Select(m => m.Groups[1].Value).LastOrDefault(id => _wanted.Contains(id) || (id.Length == 11 && !IsOrdinary(id)));
        if (inBrackets != null)
            return _wanted.Contains(inBrackets) ? inBrackets : null;

        var wanted = _wanted.GetAlternateLookup<ReadOnlySpan<char>>();
        string? found = null;
        for (var start = 0; start <= name.Length - ShortestId; start++)
        {
            if (start > 0 && (char.IsLetterOrDigit(name[start - 1]) || name[start - 1] == '_'))
                continue;
            for (var end = start + ShortestId; end <= Math.Min(name.Length, start + _longestId); end++)
            {
                if (end < name.Length && (char.IsLetterOrDigit(name[end]) || name[end] is '_' or '-'))
                    continue;
                if (!wanted.TryGetValue(name.AsSpan(start, end - start), out var id) || IsOrdinary(id) || id == found)
                    continue;
                if (found != null)
                    return null;
                found = id;
            }
        }

        return found;
    }

    /// <summary>Whether an ID could as well be words ("self-titled", "Programming") or a date or other short number.</summary>
    private static bool IsOrdinary(string id) => id.All(char.IsAsciiDigit) ? id.Length < 9 : OrdinaryWords.IsMatch(id);

    /// <summary>
    /// The files directly in a folder, by name; empty when it cannot be read. macOS and Windows may write an accent as a
    /// sign of its own: the names are compared in one form, and the paths keep the name the disk has.
    /// </summary>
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
                    files.TryAdd(OneForm(Path.GetFileName(file)), file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LoggerService.ForContext<TartubeFileFinder>().LogWarning("Could not read the Tartube folder {Folder}: {Error}", folder, ex.Message);
        }

        return _folders[folder] = files;
    }

    private static string OneForm(string name)
    {
        try
        {
            return name.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            // Not valid Unicode, which a file name can be
            return name;
        }
    }

    private TartubeFoundFile? Describe(string path)
    {
        try
        {
            var folder = Path.GetDirectoryName(path)!;
            var stem = OneForm(Path.GetFileNameWithoutExtension(path));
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
