using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Makes a scan add the media files that match no video of the library, like Tartube's "Refresh database".
/// </summary>
/// <param name="LibraryFolders">
/// The folders that hold the channels' folders: the app's download folder and the library folder. A channel or playlist
/// without a download folder of its own has the one named after it there.
/// </param>
/// <param name="FileNames">The file names of Settings; its folder for unfinished files is left out.</param>
public sealed record NewVideoFiles(IReadOnlyList<string> LibraryFolders, FileNameRules? FileNames = null)
{
    public static NewVideoFiles From(AppSettings? settings, string? libraryRoot)
    {
        var folders = new List<string> { DownloadService.AppDownloadFolder(settings) };
        if (!string.IsNullOrWhiteSpace(libraryRoot))
            folders.Add(libraryRoot);
        return new NewVideoFiles(folders, settings?.Download.FileNames);
    }
}

public partial class FileScannerService
{
    /// <summary>Videos saved at a time, so that a stopped scan keeps what it added and memory stays low.</summary>
    private const int AddBatchSize = 500;

    private static readonly Regex NameEndsInBrackets = new(@"\s*\[[^\[\]]+\]\s*$", RegexOptions.Compiled);

    /// <summary>A YouTube video ID in brackets at the end of a name; its last character is one of these sixteen.</summary>
    private static readonly Regex YouTubeIdInName =
        new(@"\s*\[([A-Za-z0-9_-]{10}[AEIMQUYcgkosw048])\]\s*$", RegexOptions.Compiled);

    /// <summary>What tells an ID from a word of eleven letters: a digit, a sign, or a capital after a small letter.</summary>
    private static readonly Regex NotAWord = new("[0-9_-]|[a-z][A-Z]", RegexOptions.Compiled);

    private static readonly Regex UnfinishedEnding =
        new(@"(\.temp|\.f\d+(-\d+)?|\.[A-Za-z0-9]{2,5})?(\.part|\.ytdl|\.part-Frag\d+(\.part)?)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>What an .info.json says about its video.</summary>
    internal sealed record FileDetails(
        string? Id, string? Url, string? Title, string? Uploader, DateTime? UploadDate, TimeSpan? Duration, string? Description,
        string? ThumbnailUrl, string? Timestamps);

    private sealed record Source(int Id, bool IsPlaylist, int? ChannelId, string Name, string? Folder, string Url, bool IsFavorite);

    private sealed record KnownVideo(string Url, string? Id, string Title, int? ChannelId, string? FilePath);

    /// <summary>The unmatched files as new videos: those of the scope's channel or playlist, or of every folder.</summary>
    private async Task AddNewVideosAsync(
        DiskFiles disk, FileScanScope scope, NewVideoFiles adding, IReadOnlyList<string> roots, HashSet<string> claimed,
        ChannelFileFolders channelFolders, FileScanResult result, IProgress<FileScanProgress>? progress, CancellationToken cancellationToken)
    {
        var owners = await FolderOwners.LoadAsync(_context, scope, adding, roots, cancellationToken);
        var known = await KnownVideos.LoadAsync(_context, _rule, channelFolders, claimed, roots[0], cancellationToken);
        var leaveOut = await LeftOutFolders.LoadAsync(_context, adding, disk, cancellationToken);

        var candidates = new List<(DiskVideo File, Source? Owner)>();
        int shared = 0, leftOut = 0;
        foreach (var file in disk.Videos)
        {
            if (known.HasFile(file.Path))
                continue;
            if (leaveOut.Contains(file.Path))
            {
                leftOut++;
                continue;
            }

            var (owner, isShared) = owners.Of(file.Path);
            if (isShared)
                shared++;
            else if (scope == FileScanScope.All || (owner != null &&
                     (owner.IsPlaylist ? owner.Id == scope.PlaylistId : owner.Id == scope.ChannelId)))
                candidates.Add((file, owner));
        }

        _logger?.LogInformation("File scan: {Count} files match no video. Not looked at: {Shared} in a folder of several channels or playlists, {LeftOut} temporary files or files made from a video",
            candidates.Count, shared, leftOut);

        var ambiguous = 0;
        foreach (var batch in candidates.Chunk(AddBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var details = new FileDetails?[batch.Length];
            Parallel.For(0, batch.Length,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8), CancellationToken = cancellationToken },
                i => details[i] = disk.InfoJsonFor(batch[i].File.Path) is { } info ? ReadDetails(info) : null);

            var added = new List<(Video Video, Source? Owner)>();
            for (var i = 0; i < batch.Length; i++)
            {
                var (file, owner) = batch[i];
                try
                {
                    var video = NewVideo(file, owner, details[i], disk);
                    var id = details[i]?.Id ?? DuplicateDetectionService.ExtractId(video.Url);
                    if (known.Has(file, id, video.Url))
                    {
                        ambiguous++;
                        continue;
                    }

                    known.Add(video, id);
                    added.Add((video, owner));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Gone or locked since the folders were read
                    _logger?.LogWarning("Not added: {Path}: {Error}", file.Path, ex.Message);
                }
            }

            await owners.MarkFavoritesAsync(_context, added, cancellationToken);
            await SaveNewAsync(added, cancellationToken);
            foreach (var (video, owner) in added)
            {
                claimed.Add(video.FilePath!);
                _logger?.LogDebug("File added as a new video | VideoId={VideoId} | Title=\"{Title}\" | FilePath=\"{Path}\" | Of=\"{Owner}\"",
                    video.Id, video.Title, video.FilePath, owner?.Name ?? "(single video)");
            }

            result.AddedVideos += added.Count;
            _logger?.LogInformation("File scan: {Added} files added as new videos so far", result.AddedVideos);
            progress?.Report(new FileScanProgress
            {
                Stage = ScanStage.SavingChanges,
                Message = Loc.F("FileScanner.AddingFiles", result.AddedVideos),
                ProgressPercent = 95,
                MatchedCount = result.MatchedVideos,
                ThumbnailsFound = result.ThumbnailsMatched
            });
        }

        if (ambiguous > 0)
            _logger?.LogInformation("File scan: {Count} files not added, a video of the library has the same ID, address or title", ambiguous);
    }

    /// <summary>Saves the videos in one go, with those of a playlist at its end.</summary>
    private async Task SaveNewAsync(IReadOnlyList<(Video Video, Source? Owner)> added, CancellationToken cancellationToken)
    {
        if (added.Count == 0)
            return;

        var now = DateTime.UtcNow;
        _context.Videos.AddRange(added.Select(a => a.Video));
        foreach (var playlist in added.Where(a => a.Owner is { IsPlaylist: true }).GroupBy(a => a.Owner!.Id))
        {
            var position = await _context.PlaylistVideos.CountAsync(p => p.PlaylistId == playlist.Key, cancellationToken);
            _context.PlaylistVideos.AddRange(playlist.Select(a => new PlaylistVideo
            {
                PlaylistId = playlist.Key,
                Playlist = null!,
                Video = a.Video,
                Position = position++,
                AddedAt = now
            }));
        }

        await _context.SaveChangesAsync(cancellationToken);

        // Tens of thousands of saved rows would make every next save slower
        var saved = added.Select(a => a.Video).ToHashSet();
        foreach (var entry in _context.ChangeTracker.Entries().ToList())
        {
            if (entry.Entity is PlaylistVideo link && saved.Contains(link.Video) || entry.Entity is Video video && saved.Contains(video))
                entry.State = EntityState.Detached;
        }
    }

    private static Video NewVideo(DiskVideo file, Source? owner, FileDetails? details, DiskFiles disk)
    {
        var name = Path.GetFileNameWithoutExtension(file.Path);
        var written = File.GetLastWriteTime(file.Path);
        var idInName = details?.Id == null && (string.IsNullOrEmpty(owner?.Url) || DownloadService.IsYouTube(owner.Url)) ? ClearYouTubeId(name) : null;
        var title = details?.Title ?? (idInName != null ? YouTubeIdInName.Replace(name, string.Empty) : name);
        var video = new Video
        {
            // An unknown address is empty, as for an imported video without one
            Url = details?.Url ?? (idInName != null ? $"https://www.youtube.com/watch?v={idInName}" : string.Empty),
            Title = string.IsNullOrWhiteSpace(title) ? name : title,
            Uploader = details?.Uploader,
            Duration = details?.Duration,
            Description = details?.Description ?? ReadDescription(file.Path),
            ThumbnailUrl = details?.ThumbnailUrl,
            Timestamps = details?.Timestamps,
            // yt-dlp can give the file the upload date; Tartube takes the file's date too
            UploadDate = details?.UploadDate ?? written.Date,
            ChannelId = owner is { IsPlaylist: true } ? owner.ChannelId : owner?.Id,
            IsFavorite = owner?.IsFavorite == true,
            CreatedAt = DateTime.UtcNow
        };
        if (video.IsFavorite)
            video.FavoriteChangedAt = DateTime.UtcNow;
        Link(video, file.Path, disk);
        VideoMarks.MarkNew(video, DateTime.UtcNow);
        return video;
    }

    /// <summary>The YouTube video ID in brackets at the end of a name, when it cannot be a word ("[Documentary]").</summary>
    internal static string? ClearYouTubeId(string name) =>
        YouTubeIdInName.Match(name) is { Success: true } match && NotAWord.IsMatch(match.Groups[1].Value) ? match.Groups[1].Value : null;

    private static string? ReadDescription(string videoFile)
    {
        var folder = Path.GetDirectoryName(videoFile) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(videoFile) + ".description";
        var file = new[] { Path.Combine(folder, name), Path.Combine(folder, CompanionFilePlacer.DataFolder, name) }.FirstOrDefault(File.Exists);
        return file == null ? null : File.ReadAllText(file);
    }

    /// <summary>Reads an .info.json; null when it is broken or not a video's.</summary>
    private FileDetails? ReadDetails(string infoJsonPath)
    {
        try
        {
            return ParseDetails(File.ReadAllBytes(infoJsonPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogWarning("Could not read {Path}: {Error}", infoJsonPath, ex.Message);
            return null;
        }
    }

    internal static FileDetails? ParseDetails(byte[] json)
    {
        var bytes = json.AsMemory();
        if (bytes.Span.StartsWith("\uFEFF"u8))
            bytes = bytes[3..];
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        string? Text(string name) =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : null;

        TimeSpan? duration = root.TryGetProperty("duration", out var length) && length.ValueKind == JsonValueKind.Number &&
                             length.GetDouble() is > 0 and < 1e8 and var seconds
            ? TimeSpan.FromSeconds(seconds)
            : null;
        var description = Text("description");
        var stamps = root.TryGetProperty("chapters", out var chapters) && chapters.ValueKind == JsonValueKind.Array
            ? VideoTimestamps.FromInfoJson($"{{\"chapters\":{chapters.GetRawText()}}}")
            : [];
        var url = Text("webpage_url") ?? Text("original_url");
        // Tartube takes this ending off, which YouTube puts on some addresses
        if (url?.IndexOf("&has_verified=", StringComparison.Ordinal) is > 0 and var ending)
            url = url[..ending];
        return new FileDetails(
            Text("id"), SubscriptionUrls.IsWebAddress(url) ? url : null, Text("title"), Text("uploader") ?? Text("channel"),
            VideoComments.ReadUploadDate(bytes.Span), duration, description, SubscriptionUrls.IsWebAddress(Text("thumbnail")) ? Text("thumbnail") : null,
            stamps.Count > 0 ? VideoTimestamps.Serialize(stamps) : null);
    }

    /// <summary>The name of the finished file an unfinished one will become, without its extension.</summary>
    internal static string UnfinishedStem(string path)
    {
        var stem = path;
        // "Talk.f137.mp4.part": the extension with .part first, then the format or .temp
        for (var i = 0; i < 2; i++)
        {
            var ending = UnfinishedEnding.Match(stem);
            if (ending.Length == 0 || (i == 1 && !FormatPiece.IsMatch(stem) && !stem.EndsWith(".temp", StringComparison.OrdinalIgnoreCase)))
                break;
            stem = stem[..ending.Index];
        }

        return stem;
    }

    /// <summary>The videos and running downloads the library has, to tell a new file from one of theirs.</summary>
    private sealed class KnownVideos
    {
        private readonly FileMatchRule _rule;
        private readonly ChannelFileFolders _channelFolders;
        private readonly HashSet<string> _files;
        private readonly HashSet<string> _stems = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
        private readonly HashSet<string> _urls = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<KnownVideo>> _titles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<KnownVideo>> _partialTitles = new(StringComparer.OrdinalIgnoreCase);

        private KnownVideos(FileMatchRule rule, ChannelFileFolders channelFolders, HashSet<string> files) =>
            (_rule, _channelFolders, _files) = (rule, channelFolders, files);

        public static async Task<KnownVideos> LoadAsync(
            MakeItOfflineDbContext context, FileMatchRule rule, ChannelFileFolders channelFolders, HashSet<string> claimed, string firstRoot,
            CancellationToken cancellationToken)
        {
            var known = new KnownVideos(rule, channelFolders, claimed);
            var videos = await context.Videos.AsNoTracking()
                .Select(v => new { v.Url, v.Title, v.ChannelId, v.FilePath, v.ArchivePath, v.ClipOfVideoId })
                .ToListAsync(cancellationToken);
            foreach (var video in videos)
            {
                var path = FullPath(video.FilePath, firstRoot);
                known.AddFile(path);
                known.AddFile(FullPath(video.ArchivePath, firstRoot));
                // A clip has its video's address, but is not that video
                if (video.ClipOfVideoId == null && !video.Url.Contains("#clip=", StringComparison.Ordinal))
                    known.Add(new KnownVideo(video.Url, DuplicateDetectionService.ExtractId(video.Url), video.Title, video.ChannelId, path));
            }

            // A download that just finished its file is in the queue until the library has it
            var queued = await context.DownloadQueue.AsNoTracking()
                .Where(q => q.Status != DownloadStatus.Complete && q.Status != DownloadStatus.Failed && q.Status != DownloadStatus.Cancelled)
                .Select(q => new { q.Url, q.Title })
                .ToListAsync(cancellationToken);
            foreach (var item in queued)
                known.Add(new KnownVideo(item.Url, DuplicateDetectionService.ExtractId(item.Url), item.Title ?? string.Empty, null, null));
            return known;
        }

        private static string? FullPath(string? path, string firstRoot)
        {
            try
            {
                return VideoPlayerService.ResolveVideoFilePath(path, firstRoot) is { } resolved ? Path.GetFullPath(resolved) : null;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static string Stem(string path) => Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path));

        private void AddFile(string? path)
        {
            if (path == null)
                return;
            _files.Add(path);
            _stems.Add(Stem(path));
        }

        private void Add(KnownVideo video)
        {
            if (video.Id != null)
                _ids.Add(video.Id);
            if (!string.IsNullOrWhiteSpace(video.Url))
                _urls.Add(video.Url);
            var title = NormalizeForMatching(video.Title);
            if (title.Length == 0)
                return;
            Listed(_titles, title).Add(video);
            if (_rule.IsPartial && _rule.KeyOf(title) is { } key)
                Listed(_partialTitles, key).Add(video);
        }

        private static List<KnownVideo> Listed(Dictionary<string, List<KnownVideo>> lists, string key)
        {
            if (!lists.TryGetValue(key, out var list))
                lists[key] = list = [];
            return list;
        }

        /// <summary>A video this scan adds: only its file, ID and address count, so files of the same name are all added.</summary>
        public void Add(Video video, string? id)
        {
            AddFile(video.FilePath);
            if (id != null)
                _ids.Add(id);
            if (!string.IsNullOrEmpty(video.Url))
                _urls.Add(video.Url);
        }

        /// <summary>Whether a video has this file, or the same video in another format ("Talk.mp3" beside "Talk.mp4").</summary>
        public bool HasFile(string file) => _files.Contains(file) || _stems.Contains(Stem(file));

        /// <summary>
        /// Whether the library has the video of this file: by its ID or address, or by its title when a video of that
        /// title still waits for its file (the scan could not tell which one it is) or has a copy in the same folder.
        /// </summary>
        public bool Has(DiskVideo file, string? id, string url)
        {
            if (HasFile(file.Path) || (id != null && _ids.Contains(id)) || (file.Id != null && _ids.Contains(file.Id)) || (url.Length > 0 && _urls.Contains(url)))
                return true;

            var sameTitle = _titles.GetValueOrDefault(file.Name) ?? [];
            var withoutId = NormalizeForMatching(NameEndsInBrackets.Replace(Path.GetFileNameWithoutExtension(file.Path), string.Empty));
            if (!withoutId.Equals(file.Name, StringComparison.OrdinalIgnoreCase))
                sameTitle = [.. sameTitle, .. _titles.GetValueOrDefault(withoutId) ?? []];
            if (sameTitle.Any(v => Fits(v) && (!HasItsFile(v) || SameFolder(v))))
                return true;
            return _rule.IsPartial && _rule.KeyOf(file.Name) is { } key && _partialTitles.TryGetValue(key, out var similar) &&
                   similar.Any(v => Fits(v) && !HasItsFile(v));

            bool Fits(KnownVideo video) =>
                (id != null && video.Id != null ? id == video.Id : url.Length == 0 || string.IsNullOrWhiteSpace(video.Url) || url == video.Url) &&
                (video.ChannelId == null || !_channelFolders.BelongsToAnotherChannel(file.Path, video.ChannelId.Value));
            bool SameFolder(KnownVideo video) =>
                string.Equals(Path.GetDirectoryName(video.FilePath), Path.GetDirectoryName(file.Path), StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasItsFile(KnownVideo video) => video.FilePath != null && File.Exists(video.FilePath);
    }

    /// <summary>Files that are not videos of their own: temporary videos, unfinished downloads, and files the app made from a video.</summary>
    private sealed class LeftOutFolders
    {
        private readonly List<string> _folders = [];
        private readonly List<string> _subFolders = [];
        private readonly HashSet<string> _unfinished;
        private readonly HashSet<string> _videoStems;

        private LeftOutFolders(DiskFiles disk)
        {
            _unfinished = disk.UnfinishedStems;
            _videoStems = disk.Videos.Select(v => Path.Combine(Path.GetDirectoryName(v.Path) ?? "", Path.GetFileNameWithoutExtension(v.Path)))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        public static async Task<LeftOutFolders> LoadAsync(
            MakeItOfflineDbContext context, NewVideoFiles adding, DiskFiles disk, CancellationToken cancellationToken)
        {
            var left = new LeftOutFolders(disk);
            foreach (var folder in adding.LibraryFolders)
            {
                left._folders.Add(Path.GetFullPath(TemporaryVideos.FolderIn(folder)));
                left._folders.Add(Path.GetFullPath(Path.Combine(folder, VideoCutPlan.SharedFolderName)));
            }

            // yt-dlp's folder for unfinished files (Settings → Downloads → File names, a profile's or a channel's)
            var profiles = await context.DownloadProfiles.AsNoTracking().ToListAsync(cancellationToken);
            var channels = await context.Channels.AsNoTracking().Where(c => c.FileNames != null).Select(c => c.FileNames).ToListAsync(cancellationToken);
            var rules = profiles.Select(p => p.GetFileNameRules()).Concat(channels.Select(FileNameRules.FromJson)).Append(adding.FileNames);
            foreach (var folder in rules.Select(r => r?.NormalizedFolders()?.GetValueOrDefault(FileTypeNames.Temporary)).OfType<string>().Distinct())
            {
                if (Path.IsPathFullyQualified(folder))
                    left._folders.Add(Path.GetFullPath(folder));
                else
                    left._subFolders.Add(Path.DirectorySeparatorChar + folder.Replace('/', Path.DirectorySeparatorChar).Trim(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar);
            }

            return left;
        }

        public bool Contains(string file)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var folder = Path.GetDirectoryName(file) ?? string.Empty;
            if (_unfinished.Contains(Path.Combine(folder, name)) || name.Contains(VideoCutService.BackupMarker, StringComparison.OrdinalIgnoreCase) ||
                folder.Contains(VideoCutService.WorkFolderMarker, StringComparison.OrdinalIgnoreCase) ||
                CompanionFilePlacer.IsSubFolderName(Path.GetFileName(folder)) || _folders.Any(f => LibraryFolderRepair.IsInside(folder, f)))
                return true;
            if (_subFolders.Any(f => (folder + Path.DirectorySeparatorChar).Contains(f, StringComparison.OrdinalIgnoreCase)))
                return true;
            // "Talk (live recording).mp4" goes with "Talk.mp4", and "Talk_converted.mp4" was made from it
            var owner = LiveRecordingFiles.OwnerName(name) ?? (name.EndsWith("_converted", StringComparison.Ordinal) ? name[..^"_converted".Length] : null);
            if (!string.IsNullOrEmpty(owner) && _videoStems.Contains(Path.Combine(folder, owner)))
                return true;
            // "Talk - clips" beside "Talk.mp4"
            const string clips = " - clips";
            return folder.EndsWith(clips, StringComparison.OrdinalIgnoreCase) && _videoStems.Contains(folder[..^clips.Length]);
        }
    }

    /// <summary>Which channel or playlist a folder belongs to.</summary>
    private sealed class FolderOwners
    {
        private readonly Dictionary<string, List<Source>> _own = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<Source>> _named = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (Source? Owner, bool Shared)> _answers = new(StringComparer.OrdinalIgnoreCase);

        public static async Task<FolderOwners> LoadAsync(
            MakeItOfflineDbContext context, FileScanScope scope, NewVideoFiles adding, IReadOnlyList<string> roots, CancellationToken cancellationToken)
        {
            var owners = new FolderOwners();
            var channels = await context.Channels.AsNoTracking()
                .Select(c => new { c.Id, c.Name, c.DownloadFolder, c.Url, c.IsFavorite }).ToListAsync(cancellationToken);
            var playlists = await context.Playlists.AsNoTracking()
                .Select(p => new { p.Id, p.ChannelId, p.Name, p.DownloadFolder, p.Url, p.IsFavorite }).ToListAsync(cancellationToken);
            var sources = channels.Select(c => new Source(c.Id, false, null, c.Name, c.DownloadFolder, c.Url, c.IsFavorite))
                .Concat(playlists.Select(p => new Source(p.Id, true, p.ChannelId, p.Name, p.DownloadFolder, p.Url, p.IsFavorite)))
                .ToList();

            // A scan of any folder finds channels' folders in it by their names, as an old download folder has them
            var libraries = (scope == FileScanScope.All ? adding.LibraryFolders.Concat(roots) : adding.LibraryFolders)
                .Select(Clean).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var source in sources)
            {
                var hasFolder = !string.IsNullOrWhiteSpace(source.Folder);
                if (hasFolder)
                    Put(owners._own, Clean(source.Folder!), source);
                foreach (var folder in libraries.SelectMany(library => FolderNames(source).Select(name => Path.Combine(library, name))))
                    Put(hasFolder ? owners._named : owners._own, folder, source);
            }

            return owners;
        }

        /// <summary>The name its folder gets, and its name as Tartube wrote it.</summary>
        private static IEnumerable<string> FolderNames(Source source)
        {
            var safe = DownloadService.SanitizeFolderName(source.Name);
            return string.IsNullOrWhiteSpace(source.Name) || source.Name == safe || source.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                ? [safe]
                : [safe, source.Name];
        }

        private static string Clean(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim()));

        private static void Put(Dictionary<string, List<Source>> folders, string folder, Source source)
        {
            if (!folders.TryGetValue(folder, out var sources))
                folders[folder] = sources = [];
            if (!sources.Contains(source))
                sources.Add(source);
        }

        /// <summary>
        /// The channel or playlist of the closest folder around the file, or none. Shared is true for a folder that
        /// several of them save to and none of them has as its own: Tartube adds no files from such a folder either.
        /// </summary>
        public (Source? Owner, bool Shared) Of(string file)
        {
            var folder = Path.GetDirectoryName(file) ?? string.Empty;
            if (_answers.TryGetValue(folder, out var answer))
                return answer;
            for (var at = folder; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
            {
                if (!_own.TryGetValue(at, out var sources) && !_named.TryGetValue(at, out sources))
                    continue;
                var owner = Choose(at, sources);
                return _answers[folder] = (owner, owner == null);
            }

            return _answers[folder] = (null, false);
        }

        /// <summary>The only one, else the one the folder is named after, else the channel whose playlists share it.</summary>
        private static Source? Choose(string folder, List<Source> sources)
        {
            if (sources.Count == 1)
                return sources[0];
            var name = Path.GetFileName(folder);
            var named = sources.Where(s => FolderNames(s).Contains(name, StringComparer.OrdinalIgnoreCase)).ToList();
            foreach (var group in new[] { named, sources })
            {
                var channels = group.Where(s => !s.IsPlaylist).ToList();
                if (channels.Count == 1 && (group == named || sources.All(s => !s.IsPlaylist || s.ChannelId == channels[0].Id)))
                    return channels[0];
            }

            return named.Count == 1 ? named[0] : null;
        }

        /// <summary>A video of a channel or playlist in a favourite library folder is a favourite, as when a check finds it.</summary>
        public async Task MarkFavoritesAsync(MakeItOfflineDbContext context, IReadOnlyList<(Video Video, Source? Owner)> added, CancellationToken cancellationToken)
        {
            if (added.All(a => a.Owner == null || a.Video.IsFavorite))
                return;
            _favorites ??= await FavoritesAsync(context, cancellationToken);
            foreach (var (video, owner) in added)
            {
                if (owner == null || video.IsFavorite || !_favorites.Contains((owner.IsPlaylist, owner.Id)))
                    continue;
                video.IsFavorite = true;
                video.FavoriteChangedAt = DateTime.UtcNow;
            }
        }

        private HashSet<(bool IsPlaylist, int Id)>? _favorites;

        private static async Task<HashSet<(bool IsPlaylist, int Id)>> FavoritesAsync(MakeItOfflineDbContext context, CancellationToken cancellationToken)
        {
            var folders = await context.Folders.AsNoTracking().Select(f => new { f.Id, f.ParentFolderId, f.IsFavorite })
                .ToDictionaryAsync(f => f.Id, cancellationToken);
            bool InFavorite(int? id)
            {
                var seen = new HashSet<int>();
                while (id is int current && seen.Add(current) && folders.TryGetValue(current, out var folder))
                {
                    if (folder.IsFavorite)
                        return true;
                    id = folder.ParentFolderId;
                }

                return false;
            }

            var channels = await context.Channels.AsNoTracking().Where(c => c.LibraryFolderId != null)
                .Select(c => new { c.Id, c.LibraryFolderId }).ToListAsync(cancellationToken);
            var playlists = await context.Playlists.AsNoTracking().Where(p => p.LibraryFolderId != null)
                .Select(p => new { p.Id, p.LibraryFolderId }).ToListAsync(cancellationToken);
            return channels.Where(c => InFavorite(c.LibraryFolderId)).Select(c => (false, c.Id))
                .Concat(playlists.Where(p => InFavorite(p.LibraryFolderId)).Select(p => (true, p.Id))).ToHashSet();
        }
    }
}
