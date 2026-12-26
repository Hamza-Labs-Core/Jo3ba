using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What renaming a video's file to the file-name format would do.</summary>
public enum FileNameRefreshState
{
    /// <summary>The file gets the new name.</summary>
    Rename,

    /// <summary>The file cannot get the new name; <see cref="FileNameRefreshItem.Problem"/> says why.</summary>
    Problem
}

/// <summary>One downloaded video whose file name differs from what the file-name format gives it now.</summary>
/// <param name="VideoId">The video.</param>
/// <param name="Title">Its title in the library.</param>
/// <param name="OldPath">Its media file now.</param>
/// <param name="NewStem">The new name without the extension (the extension stays as it is).</param>
/// <param name="State">Whether it can be renamed.</param>
/// <param name="Problem">Why not, for <see cref="FileNameRefreshState.Problem"/>.</param>
public sealed record FileNameRefreshItem(int VideoId, string Title, string OldPath, string NewStem, FileNameRefreshState State,
    string? Problem = null) : ShownRecord
{
    public string OldName => Path.GetFileName(OldPath);

    public string NewName => NewStem + Path.GetExtension(OldPath);
}

/// <summary>The videos of a refresh: those to rename, and how many already have the right name or have no file.</summary>
public sealed record FileNameRefreshPlan(IReadOnlyList<FileNameRefreshItem> Items, int AlreadyNamed, int WithoutFile);

/// <summary>A file that was renamed, with its name before, so it can be put back.</summary>
public sealed record FileNameRefreshDone(int VideoId, string Title, string OldStem, string NewStem);

/// <summary>What a rename (or its undo) did.</summary>
public sealed record FileNameRefreshResult(IReadOnlyList<FileNameRefreshDone> Done, IReadOnlyList<string> Problems);

/// <summary>
/// Renames downloaded files to the file-name format they would get now (Tartube #632): after the format changes in
/// Settings, a profile, a channel or a playlist, the files already downloaded keep their old names. Each video's new
/// name comes from its saved metadata (the .info.json yt-dlp wrote, else what the library knows) and the file-name
/// rules its download would use; the file keeps its extension and its folder. The files that go with it (thumbnail,
/// info file, description, subtitles) get the same name (<see cref="LibraryRename.RenameVideoFilesAsync"/>), and when
/// one file cannot be renamed, all of that video's files are put back. Renames can be undone while the window is open.
/// </summary>
public sealed class FileNameRefresh
{
    /// <summary>An .info.json bigger than this is not read (they are usually well under 5 MB).</summary>
    internal const long MaxInfoJsonBytes = 32L * 1024 * 1024;

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly ILoggerService _logger;
    private readonly Func<AppSettings?> _settings;
    private readonly LibraryRename _rename;

    public FileNameRefresh(IDbContextFactory<MakeItOfflineDbContext> contextFactory, ILoggerService logger, Func<AppSettings?> settings)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _settings = settings ?? (() => null);
        _rename = new LibraryRename(contextFactory, logger);
    }

    /// <summary>
    /// The downloaded videos of <paramref name="scope"/> (a channel, a playlist, or the whole library) whose file name
    /// is not the one the file-name format gives them now. Nothing is changed.
    /// </summary>
    public Task<FileNameRefreshPlan> PlanAsync(FileScanScope scope, CancellationToken cancellationToken = default) =>
        PlanAsync(scope, null, cancellationToken);

    /// <summary>
    /// Gives the files of one video, named after its ID, the name the file-name format gives them now. The library
    /// follows them in the same step, or everything stays as it was. Null when they no longer need another name.
    /// </summary>
    internal async Task<NamedAfterIdResult?> RenameNamedAfterIdAsync(Video video, SubscriptionFileCheck files, CancellationToken cancellationToken = default)
    {
        var videoId = video.Id;
        // A title can end with "...", which no file name may
        var plan = await PlanAsync(FileScanScope.All, videoId, cancellationToken, stem => stem.Trim(' ').TrimEnd('.', ' '));
        // Another file may have taken its place since the check read the video
        if (plan.Items.FirstOrDefault() is not { } item || !AppPaths.SameStoredPath(item.OldPath, video.FilePath))
            return null;
        var problem = item.Problem;
        if (item.State == FileNameRefreshState.Rename)
        {
            try
            {
                return await _rename.RenameFilesNamedAfterIdAsync(videoId, item.OldPath, item.NewStem, files.NameIsProof, files.Listings, cancellationToken);
            }
            catch (RenameRefusedException ex)
            {
                problem = ex.Message;
            }
        }

        _logger.LogInformation("The files of VideoId={VideoId} keep their name: {Problem}", videoId, problem ?? string.Empty);
        return new NamedAfterIdResult(false, item.OldName, item.NewName, Problem: problem);
    }

    /// <summary>
    /// Whether a title is only what yt-dlp makes of the ID of a video it got no title for ("youtube video #abc").
    /// </summary>
    internal static bool IsTitleOfId(string? title, string? id) =>
        !string.IsNullOrEmpty(id) && title?.Trim() is { } text && (text == id || text.EndsWith($" video #{id}", StringComparison.Ordinal));

    private async Task<FileNameRefreshPlan> PlanAsync(FileScanScope scope, int? onlyVideo, CancellationToken cancellationToken,
        Func<string, string>? tidy = null)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var query = context.Videos.AsNoTracking().Include(v => v.Channel)
            .Where(v => v.Status == DownloadStatus.Complete && v.FileRemovedAt == null && v.FilePath != null && v.FilePath != "");
        if (onlyVideo is { } videoId)
            query = query.Where(v => v.Id == videoId);
        if (scope.ChannelId is { } channelId)
            query = query.Where(v => v.ChannelId == channelId);
        if (scope.PlaylistId is { } playlistId)
            query = query.Where(v => v.PlaylistVideos.Any(pv => pv.PlaylistId == playlistId));
        var videos = await query.OrderBy(v => v.Id).ToListAsync(cancellationToken);

        var profiles = await context.DownloadProfiles.AsNoTracking().ToListAsync(cancellationToken);
        var defaultProfile = profiles.FirstOrDefault(p => p.IsDefault);
        var playlists = await PlaylistsOfAsync(context, videos.Select(v => v.Id).ToList(), cancellationToken);
        var settings = _settings()?.Download?.FileNames;

        (FileNameRules Rules, PlaylistPlace? Place) RulesOf(Video video)
        {
            PlaylistPlace? place = playlists.TryGetValue(video.Id, out var found) ? found : null;
            var profileId = video.DownloadProfileId ?? video.Channel?.DownloadProfileId;
            var profile = profileId is { } id ? profiles.FirstOrDefault(p => p.Id == id) : defaultProfile;
            var rules = FileNameTemplate.Resolve(video.Channel?.FileNameRules ?? place?.Rules, profile?.GetFileNameRules(), settings).Rules;
            return (rules, place);
        }

        IReadOnlyDictionary<string, string>? InfoOf(Video video) => ReadInfoJson(video);
        bool Exists(string path) => File.Exists(path);
        var plan = await Task.Run(() => Plan(videos, RulesOf, InfoOf, Exists, cancellationToken, tidy), cancellationToken);

        _logger.LogInformation(
            "File names checked: Scope={Scope}, Videos={Videos}, ToRename={ToRename}, Problems={Problems}, AlreadyNamed={Named}, WithoutFile={NoFile}",
            scope, videos.Count, plan.Items.Count(i => i.State == FileNameRefreshState.Rename),
            plan.Items.Count(i => i.State == FileNameRefreshState.Problem), plan.AlreadyNamed, plan.WithoutFile);
        return plan;
    }

    /// <summary>
    /// The plan for <paramref name="videos"/>: <paramref name="rulesOf"/> gives each video's file-name rules and its
    /// place in a playlist, <paramref name="readInfo"/> the fields of its .info.json (null when there is none), and
    /// <paramref name="tidy"/> can change the name the format gives, without its extension.
    /// </summary>
    internal static FileNameRefreshPlan Plan(
        IReadOnlyList<Video> videos,
        Func<Video, (FileNameRules Rules, PlaylistPlace? Place)> rulesOf,
        Func<Video, IReadOnlyDictionary<string, string>?> readInfo,
        Func<string, bool> fileExists,
        CancellationToken cancellationToken = default,
        Func<string, string>? tidy = null)
    {
        var items = new List<FileNameRefreshItem>();
        var named = 0;
        var withoutFile = 0;
        // New paths already taken by an earlier video of this plan
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var video in videos)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = video.FilePath;
            if (string.IsNullOrWhiteSpace(path) || !fileExists(path))
            {
                withoutFile++;
                continue;
            }

            var (rules, place) = rulesOf(video);
            var oldStem = Path.GetFileNameWithoutExtension(path);
            var extension = Path.GetExtension(path).TrimStart('.');
            var info = readInfo(video);
            var rendered = FileNameTemplate.Render(rules, field => Field(field, video, info, place), extension);
            var title = video.Title;

            string? problem = null;
            var newStem = rendered;
            if (extension.Length > 0 && rendered.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase))
                newStem = rendered[..^(extension.Length + 1)];
            else if (extension.Length > 0)
                problem = Loc.T("FileNameRefresh.ProblemNoExtension");
            if (tidy != null)
                newStem = tidy(newStem);

            if (string.Equals(newStem, oldStem, StringComparison.Ordinal))
            {
                named++;
                continue;
            }

            problem ??= LibraryRename.FileNameProblem(newStem);
            var folder = Path.GetDirectoryName(path) ?? string.Empty;
            var newPath = Path.Combine(folder, newStem + Path.GetExtension(path));
            // Another file of that name is there already (only a change of case is the same file)
            if (problem == null && fileExists(newPath) && !string.Equals(newPath, path, StringComparison.OrdinalIgnoreCase))
                problem = Loc.T("FileNameRefresh.ProblemFileThere");
            if (problem == null && !taken.Add(newPath))
                problem = Loc.T("FileNameRefresh.ProblemSameName");

            items.Add(new FileNameRefreshItem(video.Id, title, path, newStem,
                problem == null ? FileNameRefreshState.Rename : FileNameRefreshState.Problem, problem));
        }

        return new FileNameRefreshPlan(items, named, withoutFile);
    }

    /// <summary>
    /// A field of the file-name format for <paramref name="video"/>: from its .info.json first, as yt-dlp would fill
    /// it, else from what the library knows. Null when neither has it (the format then writes its default, or NA).
    /// </summary>
    internal static string? Field(string field, Video video, IReadOnlyDictionary<string, string>? info, PlaylistPlace? place)
    {
        // The playlist fields describe the library's playlist the video is downloaded for, as a download gives them
        switch (field)
        {
            case "playlist_index" when place != null:
                return place.Index.ToString(CultureInfo.InvariantCulture);
            case "playlist" or "playlist_title" when place != null:
                return place.PlaylistName;
        }

        // An info file without a title has one made of the ID: the library may know the real one
        if (info != null && info.TryGetValue(field, out var value) &&
            !(field is "title" or "fulltitle" && IsTitleOfId(value, DuplicateDetectionService.ExtractId(video.Url))))
            return value;

        return field switch
        {
            "id" or "display_id" => DuplicateDetectionService.ExtractId(video.Url),
            // The title on the site: a video renamed in the library keeps the site's title in OriginalTitle
            "title" or "fulltitle" => video.OriginalTitle ?? video.Title,
            "uploader" => video.Uploader,
            "channel" => video.Channel?.Name ?? video.Uploader,
            "upload_date" => video.KnownUploadDate?.ToString("yyyyMMdd", CultureInfo.InvariantCulture),
            "duration" => video.Duration is { } duration
                ? ((long)duration.TotalSeconds).ToString(CultureInfo.InvariantCulture)
                : null,
            "webpage_url" or "original_url" => video.Url,
            _ => null
        };
    }

    /// <summary>The top-level text, number and true/false values of the video's .info.json, or null.</summary>
    private IReadOnlyDictionary<string, string>? ReadInfoJson(Video video)
    {
        var path = InfoJsonOf(video, File.Exists);
        if (path == null)
            return null;
        try
        {
            if (new FileInfo(path).Length > MaxInfoJsonBytes)
            {
                _logger.LogInformation("Not reading {Path} for the file name: it is too big", path);
                return null;
            }

            return ParseInfo(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning("Could not read {Path} for the file name of VideoId={VideoId}: {Error}", path, video.Id, ex.Message);
            return null;
        }
    }

    /// <summary>The .info.json the library recorded, else one named after the video next to it or in its .data folder.</summary>
    internal static string? InfoJsonOf(Video video, Func<string, bool> fileExists)
    {
        if (!string.IsNullOrWhiteSpace(video.InfoJsonPath) && fileExists(video.InfoJsonPath))
            return video.InfoJsonPath;
        if (string.IsNullOrWhiteSpace(video.FilePath))
            return null;
        var folder = Path.GetDirectoryName(video.FilePath) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(video.FilePath) + ".info.json";
        return new[] { Path.Combine(folder, name) }
            .Concat(CompanionFilePlacer.SubFolders.Select(sub => Path.Combine(folder, sub, name)))
            .FirstOrDefault(fileExists);
    }

    /// <summary>The top-level text, number and true/false values of an .info.json, as yt-dlp writes them in a name.</summary>
    internal static IReadOnlyDictionary<string, string> ParseInfo(string json)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return values;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            var value = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString(),
                JsonValueKind.Number => property.Value.GetRawText(),
                // Python writes True and False
                JsonValueKind.True => "True",
                JsonValueKind.False => "False",
                _ => null
            };
            if (value != null)
                values.TryAdd(property.Name, value);
        }

        return values;
    }

    /// <summary>Renames the files of <paramref name="items"/> that can be renamed, one video at a time.</summary>
    public async Task<FileNameRefreshResult> ApplyAsync(IReadOnlyCollection<FileNameRefreshItem> items,
        IProgress<(int Done, int Total)>? progress = null, CancellationToken cancellationToken = default)
    {
        var chosen = items.Where(i => i.State == FileNameRefreshState.Rename).ToList();
        _logger.LogInformation("Renaming the files of {Count} videos to the file-name format", chosen.Count);
        var done = new List<FileNameRefreshDone>();
        var problems = new List<string>();
        for (var i = 0; i < chosen.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report((i, chosen.Count));
            var item = chosen[i];
            try
            {
                await _rename.RenameVideoFilesAsync(item.VideoId, item.NewStem, cancellationToken, item.OldPath);
                done.Add(new FileNameRefreshDone(item.VideoId, item.Title, Path.GetFileNameWithoutExtension(item.OldPath), item.NewStem));
            }
            catch (RenameRefusedException ex)
            {
                problems.Add($"{item.Title}: {ex.Message}");
                _logger.LogWarning("Did not rename the files of VideoId={VideoId}: {Reason}", item.VideoId, ex.Message);
            }
        }

        progress?.Report((chosen.Count, chosen.Count));
        _logger.LogInformation("Renamed the files of {Done} of {Count} videos; {Problems} kept their names", done.Count, chosen.Count, problems.Count);
        return new FileNameRefreshResult(done, problems);
    }

    /// <summary>Gives the files renamed by <see cref="ApplyAsync"/> their old names back, the last renamed first.</summary>
    public async Task<FileNameRefreshResult> UndoAsync(IReadOnlyList<FileNameRefreshDone> done, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Undoing the renames of {Count} videos", done.Count);
        var undone = new List<FileNameRefreshDone>();
        var problems = new List<string>();
        foreach (var item in done.Reverse())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _rename.RenameVideoFilesAsync(item.VideoId, item.OldStem, cancellationToken);
                undone.Add(item with { OldStem = item.NewStem, NewStem = item.OldStem });
            }
            catch (RenameRefusedException ex)
            {
                problems.Add($"{item.Title}: {ex.Message}");
                _logger.LogWarning("Could not give VideoId={VideoId} its old file name back: {Reason}", item.VideoId, ex.Message);
            }
        }

        _logger.LogInformation("Gave {Undone} of {Count} videos their old file names back", undone.Count, done.Count);
        return new FileNameRefreshResult(undone, problems);
    }

    /// <summary>For each video, its place in one library playlist (the one with its own file-name rules first).</summary>
    private static async Task<Dictionary<int, PlaylistPlace>> PlaylistsOfAsync(MakeItOfflineDbContext context, List<int> videoIds,
        CancellationToken cancellationToken)
    {
        var places = new Dictionary<int, PlaylistPlace>();
        if (videoIds.Count == 0)
            return places;
        var ids = videoIds.ToHashSet();
        var links = await context.PlaylistVideos.AsNoTracking()
            .Where(pv => context.PlaylistVideos.Any(own => own.PlaylistId == pv.PlaylistId && ids.Contains(own.VideoId)))
            .Select(pv => new { pv.PlaylistId, pv.VideoId, pv.Position, pv.AddedAt, pv.Playlist.Name, pv.Playlist.FileNames })
            .ToListAsync(cancellationToken);
        foreach (var playlist in links.GroupBy(l => l.PlaylistId))
        {
            var order = playlist.OrderBy(l => l.Position).ThenBy(l => l.AddedAt).ThenBy(l => l.VideoId).Select(l => l.VideoId).ToList();
            var first = playlist.First();
            var rules = FileNameRules.FromJson(first.FileNames);
            foreach (var videoId in order.Where(ids.Contains))
            {
                var place = new PlaylistPlace(playlist.Key, first.Name, order.IndexOf(videoId) + 1, rules);
                // As a download picks it: a playlist with its own rules, else the first by name
                if (!places.TryGetValue(videoId, out var earlier) ||
                    (earlier.Rules == null && rules != null) ||
                    ((earlier.Rules == null) == (rules == null) && StringComparer.CurrentCulture.Compare(first.Name, earlier.PlaylistName) < 0))
                    places[videoId] = place;
            }
        }

        return places;
    }
}
