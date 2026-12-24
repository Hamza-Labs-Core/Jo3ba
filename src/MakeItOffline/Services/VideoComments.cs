using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>One comment on a video, as yt-dlp's <c>--write-comments</c> saves it in the .info.json file.</summary>
/// <param name="Id">yt-dlp's id of the comment.</param>
/// <param name="ParentId">The comment this one answers, or null for a comment on the video (yt-dlp's "root").</param>
/// <param name="PostedAt">When it was posted (UTC), when the site tells.</param>
/// <param name="IsFavorited">Hearted by the creator.</param>
/// <param name="ByUploader">Written by the video's uploader.</param>
public sealed record VideoComment(
    string Id,
    string? ParentId,
    string Author,
    string Text,
    long? LikeCount,
    DateTime? PostedAt,
    bool IsPinned,
    bool IsFavorited,
    bool ByUploader);

/// <summary>A comment in the list, indented by <see cref="Depth"/> (0 for a comment on the video, 1 for a reply).</summary>
public sealed record CommentLine(VideoComment Comment, int Depth);

/// <summary>The order of the comments on the video; replies always follow their comment, oldest first.</summary>
public enum CommentSort
{
    /// <summary>Pinned first, then the most liked, like the site's "Top comments".</summary>
    Top,

    /// <summary>The latest first.</summary>
    Newest
}

/// <summary>
/// Reads comments and the upload date from a video's .info.json file, threads and sorts the comments, and builds the
/// yt-dlp options that save them. Comments live in the .info.json next to the video, where yt-dlp and Tartube put
/// them, and when Settings say so in the database too (<see cref="CommentThreads"/>).
/// </summary>
public static class VideoComments
{
    /// <summary>A larger info file is not read (a video with very many comments).</summary>
    internal const long MaxInfoFileBytes = 256L * 1024 * 1024;

    /// <summary>
    /// Adds <c>--write-comments</c> (which needs the .info.json) and, unless <paramref name="maxComments"/> is 0,
    /// the most comments to fetch, <c>--extractor-args youtube:max_comments=N</c>.
    /// </summary>
    public static void AddCommentOptions(OptionSet options, int maxComments)
    {
        options.WriteInfoJson = true;
        AddFetchOptions(options, maxComments);
    }

    /// <summary>As <see cref="AddCommentOptions"/>, for a fetch of the video's details (<c>-J</c>), which writes no file.</summary>
    internal static void AddFetchOptions(OptionSet options, int maxComments)
    {
        options.AddCustomOption("--write-comments", true);
        if (maxComments > 0)
            ExtractorArguments.AddDefault(options, $"youtube:max_comments={maxComments.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>
    /// yt-dlp options for "Get comments": only the .info.json with comments, next to <paramref name="videoFile"/> and
    /// under its name, replacing the old one. The video itself is not downloaded again.
    /// </summary>
    public static OptionSet BuildFetchOptions(string videoFile, int maxComments)
    {
        var folder = Path.GetDirectoryName(videoFile) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(videoFile);
        var options = new OptionSet
        {
            SkipDownload = true,
            Output = Path.Combine(folder, MetadataRefreshService.EscapeTemplate(name) + ".%(ext)s")
        };
        AddCommentOptions(options, maxComments);
        options.AddCustomOption("--force-overwrites", true);
        options.AddCustomOption("--encoding", "utf-8");
        options.AddCustomOption("--no-quiet", true);
        return options;
    }

    /// <summary>The .info.json written by <see cref="BuildFetchOptions"/> for <paramref name="videoFile"/>.</summary>
    public static string InfoFileNextTo(string videoFile) =>
        Path.Combine(Path.GetDirectoryName(videoFile) ?? string.Empty, Path.GetFileNameWithoutExtension(videoFile) + ".info.json");

    /// <summary>
    /// The video's .info.json: the recorded one, or else the one next to its file. Null when there is none on disk.
    /// </summary>
    public static string? FindInfoFile(Video video) => FindInfoFile(video.InfoJsonPath, video.FilePath);

    internal static string? FindInfoFile(string? infoJsonPath, string? filePath)
    {
        if (!string.IsNullOrEmpty(infoJsonPath) && File.Exists(infoJsonPath))
            return infoJsonPath;
        if (!string.IsNullOrEmpty(filePath))
        {
            var nextTo = InfoFileNextTo(filePath);
            if (File.Exists(nextTo))
                return nextTo;
        }

        return null;
    }

    /// <summary>Reads an info file whole, or null when it is missing, too large or cannot be read.</summary>
    internal static async Task<byte[]?> ReadInfoFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxInfoFileBytes)
                return null;
            return await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The comments in an info file: null when it holds none (they were never fetched) or is not JSON, empty when
    /// the video has no comments.
    /// </summary>
    public static IReadOnlyList<VideoComment>? Read(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return null;

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (!reader.ValueTextEquals("comments"u8))
                {
                    reader.Read();
                    reader.Skip();
                    continue;
                }

                reader.Read();
                if (reader.TokenType != JsonTokenType.StartArray)
                    return null;

                var comments = new List<VideoComment>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    if (reader.TokenType != JsonTokenType.StartObject)
                    {
                        reader.Skip();
                        continue;
                    }

                    using var document = JsonDocument.ParseValue(ref reader);
                    if (ToComment(document.RootElement, comments.Count) is { } comment)
                        comments.Add(comment);
                }

                return comments;
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The comments that came with a video's fetched details (<see cref="AddFetchOptions"/>).</summary>
    internal static IReadOnlyList<VideoComment> FromFetched(IEnumerable<CommentData>? comments) =>
        (comments ?? []).Where(c => c.Text != null).Select((c, index) => new VideoComment(
            c.ID ?? $"#{index}",
            string.IsNullOrEmpty(c.Parent) || c.Parent == "root" ? null : c.Parent,
            c.Author ?? string.Empty,
            c.Text,
            c.LikeCount,
            c.Timestamp == default ? null : c.Timestamp,
            IsPinned: false, // YoutubeDLSharp does not read it
            c.IsFavorited == true,
            c.AuthorIsUploader == true)).ToList();

    private static VideoComment? ToComment(JsonElement element, int index)
    {
        var text = String(element, "text");
        if (text == null)
            return null;

        var parent = String(element, "parent");
        return new VideoComment(
            String(element, "id") ?? $"#{index}",
            string.IsNullOrEmpty(parent) || parent == "root" ? null : parent,
            String(element, "author") ?? string.Empty,
            text,
            Number(element, "like_count"),
            Number(element, "timestamp") is { } seconds ? FromUnix(seconds) : null,
            Flag(element, "is_pinned"),
            Flag(element, "is_favorited"),
            Flag(element, "author_is_uploader"));
    }

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? Text(value) : null;

    /// <summary>The text; yt-dlp can write half an emoji (a lone \ud83d), which GetString refuses; it becomes the replacement character.</summary>
    internal static string? Text(JsonElement value)
    {
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            var text = Newtonsoft.Json.JsonConvert.DeserializeObject<string>(value.GetRawText())!;
            return System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(text));
        }
    }

    private static long? Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
            return null;
        if (value.TryGetInt64(out var number))
            return number;
        return value.TryGetDouble(out var real) ? (long)real : null;
    }

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static DateTime? FromUnix(long seconds)
    {
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// The video's upload date in an info file: <c>upload_date</c> (YYYYMMDD), else the date of <c>timestamp</c> (UTC),
    /// else <c>release_date</c> or <c>release_timestamp</c>. Only the video's own fields count, not a comment's.
    /// </summary>
    public static DateTime? ReadUploadDate(ReadOnlySpan<byte> json)
    {
        string? uploadDate = null, releaseDate = null;
        long? timestamp = null, releaseTimestamp = null;
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return null;

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                reader.Read();
                switch (name)
                {
                    case "upload_date" when reader.TokenType == JsonTokenType.String:
                        uploadDate = reader.GetString();
                        break;
                    case "release_date" when reader.TokenType == JsonTokenType.String:
                        releaseDate = reader.GetString();
                        break;
                    case "timestamp" when reader.TokenType == JsonTokenType.Number:
                        timestamp = reader.TryGetInt64(out var t) ? t : (long)reader.GetDouble();
                        break;
                    case "release_timestamp" when reader.TokenType == JsonTokenType.Number:
                        releaseTimestamp = reader.TryGetInt64(out var r) ? r : (long)reader.GetDouble();
                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
        }
        catch (JsonException)
        {
            // What was read before the broken part still counts
        }

        return ParseDate(uploadDate)
               ?? FromUnix(timestamp)?.Date
               ?? ParseDate(releaseDate)
               ?? FromUnix(releaseTimestamp)?.Date;
    }

    private static DateTime? FromUnix(long? seconds) => seconds is { } s ? FromUnix(s) : null;

    private static DateTime? ParseDate(string? text) =>
        DateTime.TryParseExact(text, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// <summary>
    /// The comments as a list: each comment on the video in <paramref name="sort"/> order, its replies under it, oldest
    /// first and one level in. With <paramref name="search"/>, only comments whose text or author holds it (ignoring
    /// case), each with the comment it answers. A reply to a comment that is not in the file is shown as a comment.
    /// </summary>
    public static IReadOnlyList<CommentLine> Arrange(IReadOnlyList<VideoComment> comments, CommentSort sort, string? search) =>
        ArrangeWhere(comments, sort, new CommentFilter(search).ToPredicate());

    /// <summary>
    /// The comments as a list, like <see cref="Arrange"/>, but only those <paramref name="matches"/> accepts (null: all),
    /// each with the comment it answers.
    /// </summary>
    public static IReadOnlyList<CommentLine> ArrangeWhere(IReadOnlyList<VideoComment> comments, CommentSort sort, Func<VideoComment, bool>? matches)
    {
        var index = new Dictionary<VideoComment, int>();
        for (var i = 0; i < comments.Count; i++)
            index[comments[i]] = i;

        var ids = comments.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var replies = comments
            .Where(c => c.ParentId != null && ids.Contains(c.ParentId) && c.ParentId != c.Id)
            .GroupBy(c => c.ParentId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.PostedAt ?? DateTime.MaxValue).ThenBy(c => index[c]).ToList(), StringComparer.Ordinal);
        var roots = comments.Where(c => c.ParentId == null || !ids.Contains(c.ParentId) || c.ParentId == c.Id);

        roots = sort == CommentSort.Newest
            ? roots.OrderByDescending(c => c.PostedAt.HasValue).ThenByDescending(c => c.PostedAt).ThenBy(c => index[c])
            : roots.OrderByDescending(c => c.IsPinned).ThenByDescending(c => c.LikeCount ?? 0).ThenBy(c => index[c]);

        var lines = new List<CommentLine>();
        var visited = new HashSet<string>(StringComparer.Ordinal);

        // Whether the comment or one of its replies matches; adds the lines that do (with the comments they answer)
        bool Add(VideoComment comment, int depth, List<CommentLine> into)
        {
            if (!visited.Add(comment.Id))
                return false;

            var own = matches?.Invoke(comment) ?? true;
            var below = new List<CommentLine>();
            var anyBelow = false;
            if (replies.TryGetValue(comment.Id, out var children))
            {
                foreach (var child in children)
                    anyBelow |= Add(child, depth + 1, below);
            }

            if (!own && !anyBelow)
                return false;

            into.Add(new CommentLine(comment, depth));
            into.AddRange(below);
            return true;
        }

        foreach (var root in roots)
            Add(root, 0, lines);
        return lines;
    }
}

/// <summary>
/// Which comments the comments window shows: a text or, with <paramref name="IsRegex"/>, a regular expression, looked
/// for in the author and the text of each; <paramref name="Creator"/> also shows every comment of the video's creator.
/// </summary>
public sealed record CommentFilter(string? Text, bool IsRegex = false, bool Author = true, bool Comment = true, bool Creator = false)
{
    /// <summary>How long a regular expression may look at one comment; then the search stops.</summary>
    internal static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(500);

    /// <summary>What decides on each comment; null when nothing is left out.</summary>
    /// <exception cref="System.Text.RegularExpressions.RegexParseException">The text is not a regular expression.</exception>
    public Func<VideoComment, bool>? ToPredicate()
    {
        var text = Text?.Trim() ?? string.Empty;
        if (text.Length == 0)
            return Creator && !Author && !Comment ? c => c.ByUploader : null;
        if (!Author && !Comment && !Creator)
            return null;

        var regex = IsRegex
            ? new System.Text.RegularExpressions.Regex(text, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, RegexTimeout)
            : null;
        var bare = ArabicMarks.Without(text);
        bool Holds(string value) => regex?.IsMatch(value) ?? ArabicMarks.Without(value).Contains(bare, StringComparison.InvariantCultureIgnoreCase);
        return c => (Creator && c.ByUploader) || (Author && Holds(c.Author)) || (Comment && Holds(c.Text));
    }
}

/// <summary>What "Get comments" did.</summary>
public sealed record CommentFetchResult(bool Success, IReadOnlyList<VideoComment> Comments, string? Error);

/// <summary>
/// Shows and fetches the comments of a downloaded video. They are kept in the video's .info.json (next to the video;
/// its recorded path goes through the library's path mapping like every other side file) and, when Settings say so, in
/// the database, which is read when no file has them.
/// </summary>
public interface IVideoCommentsService
{
    /// <summary>The saved comments, or null when none were saved for the video.</summary>
    Task<IReadOnlyList<VideoComment>?> LoadAsync(Video video, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fetches the comments again with yt-dlp (up to Settings → Downloads → most comments) into the .info.json next to
    /// the video, records that file and fills a missing upload date from it. Only for a video whose file is on disk.
    /// </summary>
    Task<CommentFetchResult> FetchAsync(Video video, CancellationToken cancellationToken = default);

    /// <summary>Removes the video's comments from the database, for reading and for searching; its files stay as they are.</summary>
    Task ClearAsync(Video video, CancellationToken cancellationToken = default);
}

public sealed class VideoCommentsService : IVideoCommentsService
{
    private readonly Data.Repositories.IVideoRepository _videos;
    private readonly Models.AppSettings _settings;
    private readonly IYtDlpRunner _runner;
    private readonly Action<OptionSet> _siteAccess;
    private readonly Func<string?, CancellationToken, Task<string?>> _useRoute;
    private readonly ProxyRotator _proxies;
    private readonly ILoggerService _logger = LoggerService.ForContext<VideoCommentsService>();

    /// <summary>Keeps the text of comments read here for "Search in comments" (SE4); none in tests.</summary>
    public CommentSearchIndex? SearchIndex { get; set; }

    public VideoCommentsService(Data.Repositories.IVideoRepository videos, DownloadService downloads, Models.AppSettings settings)
        : this(videos, settings, null, downloads.ApplySiteAccessOptions, downloads.UseRouteAsync, downloads.ProxyRotator)
    {
    }

    internal VideoCommentsService(Data.Repositories.IVideoRepository videos, Models.AppSettings settings, IYtDlpRunner? runner, Action<OptionSet>? siteAccess,
        Func<string?, CancellationToken, Task<string?>>? useRoute = null, ProxyRotator? proxies = null)
    {
        _proxies = proxies ?? new ProxyRotator();
        _videos = videos;
        _settings = settings;
        _runner = runner ?? new YoutubeDlRunner(settings);
        _siteAccess = siteAccess ?? (_ => { });
        _useRoute = useRoute ?? ((choice, _) => Task.FromResult(SubscriptionService.CheckRoutes(choice, _settings.VpnGateways)[0]));
    }

    public async Task<IReadOnlyList<VideoComment>?> LoadAsync(Video video, CancellationToken cancellationToken = default)
    {
        var path = await Task.Run(() => VideoComments.FindInfoFile(video), cancellationToken).ConfigureAwait(false);
        var bytes = path == null ? null : await VideoComments.ReadInfoFileAsync(path, cancellationToken).ConfigureAwait(false);
        var comments = bytes == null ? null : await Task.Run(() => VideoComments.Read(bytes), cancellationToken).ConfigureAwait(false);
        var fromDatabase = false;
        if (comments is not { Count: > 0 } && await _videos.GetCommentsAsync(video.Id, cancellationToken).ConfigureAwait(false) is { } kept)
        {
            comments = kept;
            fromDatabase = true;
        }

        _logger.LogInformation("Comments loaded: VideoId={VideoId}, Count={Count}, From={Source}",
            video.Id, comments?.Count.ToString(CultureInfo.InvariantCulture) ?? "(none saved)", fromDatabase ? "(database)" : path ?? "(no info file)");
        if (SearchIndex != null && path != null && bytes != null)
            await SearchIndex.UpdateIfChangedAsync(video, path, comments, cancellationToken).ConfigureAwait(false);
        return comments;
    }

    public Task ClearAsync(Video video, CancellationToken cancellationToken = default) =>
        SearchIndex?.ClearVideoAsync(video, cancellationToken) ?? Task.CompletedTask;

    public async Task<CommentFetchResult> FetchAsync(Video video, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(video.FilePath) || !File.Exists(video.FilePath))
        {
            _logger.LogWarning("Get comments: video {VideoId} ({Url}) has no file on disk", video.Id, video.Url);
            return new CommentFetchResult(false, [], Loc.T("Comments.DownloadFirst"));
        }

        if (DownloaderChoice.IsFiltered(_settings))
        {
            // It would write the info file again without any comments
            _logger.LogWarning("Get comments: {Downloader} cannot read comments", _settings.YtDlpPath);
            return new CommentFetchResult(false, [], Loc.F("Comments.NeedYtDlp", DownloaderChoice.Name(_settings.YtDlpPath)));
        }

        var maxComments = Math.Max(0, _settings.Download?.MaxComments ?? 500);
        var options = VideoComments.BuildFetchOptions(video.FilePath, maxComments);
        string? route;
        try
        {
            route = await _useRoute(video.Channel?.VpnRoute, cancellationToken).ConfigureAwait(false);
            SettingsProxy.ApplyToFetch(options, _settings, _proxies, route, _logger);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Get comments: {Problem} VideoId={VideoId}, Url={Url}", ex.Message, video.Id, video.Url);
            return new CommentFetchResult(false, [], ex.Message);
        }

        // An info file with a name or folder of its own is replaced where it is
        var ownInfoFile = Data.SeparateFiles.OnDisk(video).LastOrDefault(f => CompanionFilePlacer.KindOf(f) == CompanionFilePlacer.Kind.InfoJson);
        if (ownInfoFile != null)
            options.AddCustomOption("--output", $"infojson:{MetadataRefreshService.EscapeTemplate(ownInfoFile[..^".info.json".Length])}.%(ext)s");
        VpnRoutes.Apply(options, _settings.VpnGateways, route);
        _siteAccess(options);
        _runner.YoutubeDLPath = _settings.YtDlpPath;
        _runner.FFmpegPath = _settings.FFmpegPath;

        _logger.LogInformation("Get comments started: VideoId={VideoId}, Url={Url}, Max={Max}, Route={Route}, Output={Output}",
            video.Id, video.Url, maxComments, route ?? VpnRoutes.Direct, options.Output);
        var result = await _runner.RunVideoDownloadAsync(video.Url, ct: cancellationToken, overrideOptions: options).ConfigureAwait(false);
        if (!result.Success)
        {
            var error = string.Join(" ", YtDlpOutput.GetErrors(result.ErrorOutput)).Trim();
            if (error.Length == 0)
                error = string.Join(" ", result.ErrorOutput ?? []).Trim();
            _logger.LogWarning("Get comments failed: VideoId={VideoId}, Url={Url}, Error={Error}", video.Id, video.Url, error);
            return new CommentFetchResult(false, [], error);
        }

        var path = ownInfoFile ?? VideoComments.InfoFileNextTo(video.FilePath);
        var bytes = await VideoComments.ReadInfoFileAsync(path, cancellationToken).ConfigureAwait(false);
        if (bytes == null)
        {
            _logger.LogWarning("Get comments: yt-dlp wrote no info file at {Path}", path);
            return new CommentFetchResult(false, [], Loc.T("Comments.NoInfoFile"));
        }

        var comments = VideoComments.Read(bytes) ?? [];
        var uploadDate = VideoComments.ReadUploadDate(bytes);
        await _videos.UpdateMetadataAsync(video.Id, new Data.Repositories.VideoMetadataUpdate { CompanionFiles = [path] }).ConfigureAwait(false);
        video.InfoJsonPath = path;
        if (video.KnownUploadDate == null && uploadDate is { } date && await _videos.SetUploadDateIfMissingAsync(video.Id, date).ConfigureAwait(false))
        {
            video.UploadDate = date;
            _logger.LogInformation("Upload date filled from the comments' info file: VideoId={VideoId}, UploadDate={UploadDate:yyyy-MM-dd}", video.Id, date);
        }

        if (_settings.Download?.StoreComments == true)
            await _videos.SaveCommentsAsync(video.Id, comments, cancellationToken).ConfigureAwait(false);
        if (SearchIndex != null)
            await SearchIndex.UpdateIfChangedAsync(video, path, comments, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Get comments finished: VideoId={VideoId}, Count={Count}, File={File}", video.Id, comments.Count, path);
        return new CommentFetchResult(true, comments, null);
    }
}
