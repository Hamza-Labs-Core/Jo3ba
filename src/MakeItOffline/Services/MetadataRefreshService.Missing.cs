using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Fills in the details of a video that Jo3ba did not download itself (only listed by a check, or whose file was found
/// on disk), when its details are opened: only a download reads them all.
/// </summary>
public sealed partial class MetadataRefreshService
{
    private readonly Func<string, CancellationToken, Task<(int Width, int Height)?>> _probePicture;

    /// <summary>Videos the site has answered about since the start: what is still missing, the site does not say either.</summary>
    private readonly ConcurrentDictionary<int, byte> _askedSite = new();

    public async Task<MissingDetailsResult> FillMissingAsync(int videoId, CancellationToken cancellationToken = default)
    {
        var video = await _videos.GetByIdAsync(videoId);
        if (video == null || !(LacksFileDetails(video) || LacksSiteDetails(video)))
            return new MissingDetailsResult(null);

        _logger.LogInformation("Filling in missing details: VideoId={VideoId}, Url={Url}, File={File}", video.Id, video.Url, video.FilePath ?? "(none)");
        // Through the channel's route, like its checks
        var route = video.Channel?.VpnRoute;
        Video? filled = null;
        if (await ReadMissingFromFilesAsync(video, cancellationToken) is { } fromFiles)
            video = filled = await _videos.UpdateMetadataAsync(video.Id, fromFiles) ?? video;

        if (!LacksSiteDetails(video) || !SubscriptionUrls.IsWebAddress(video.Url) || _askedSite.ContainsKey(video.Id))
            return new MissingDetailsResult(filled);

        var fetched = await _subscriptions.FetchVideoAsync(video.Url, route);
        if (!fetched.Success || fetched.Data is not { } data)
        {
            var error = string.Join(" ", YtDlpOutput.GetErrors(fetched.ErrorOutput)).Trim();
            _logger.LogWarning("Missing details not fetched: VideoId={VideoId}, Url={Url}, Error={Error}", video.Id, video.Url, error);
            return new MissingDetailsResult(filled, error);
        }

        _askedSite.TryAdd(video.Id, 0);
        var direct = route == null && !VpnRoutes.UsesVpn(route, _settings.VpnGateways);
        // Its title stays: the site can give another one, which is kept next to it
        if (video.OtherTitle == null && video.OtherTitleFrom(data.Title) is { } otherTitle)
            await _videos.SetOtherTitleAsync(video.Id, otherTitle);
        filled = await _videos.UpdateMetadataAsync(video.Id, OnlyMissing(video, UpdateFrom(data, direct))) ?? filled;
        _logger.LogInformation("Missing details fetched: VideoId={VideoId}, Url={Url}", video.Id, video.Url);
        return new MissingDetailsResult(filled);
    }

    private static bool HasLength(Video video) => video.Duration is { Ticks: > 0 };

    private static bool LacksSiteDetails(Video video) =>
        video.KnownUploadDate == null || !HasLength(video) || video.ViewCount == null;

    private static bool LacksFileDetails(Video video) => !string.IsNullOrEmpty(video.FilePath) &&
        (string.IsNullOrEmpty(video.Quality) || string.IsNullOrEmpty(video.Format) || video.FileSizeBytes == null || !HasLength(video));

    /// <summary>What the video's .info.json and its file say about what is missing; null when they say nothing.</summary>
    private async Task<VideoMetadataUpdate?> ReadMissingFromFilesAsync(Video video, CancellationToken cancellationToken)
    {
        try
        {
            var update = new VideoMetadataUpdate();
            var info = VideoComments.FindInfoFile(video) ??
                (string.IsNullOrEmpty(video.FilePath) ? null : CompanionFilePlacer.FindInfoJson(video.FilePath));
            if (info != null && await VideoComments.ReadInfoFileAsync(info, cancellationToken) is { } bytes &&
                ReadInfoFile(bytes) is { } saved && IsAbout(video, bytes))
                update = OnlyMissing(video, saved);

            if (LacksFileDetails(video) && new FileInfo(video.FilePath!) is { Exists: true } file)
            {
                var picture = string.IsNullOrEmpty(video.Quality) ? await _probePicture(file.FullName, cancellationToken) : null;
                update = update with
                {
                    FileSizeBytes = video.FileSizeBytes == null ? file.Length : null,
                    Format = string.IsNullOrEmpty(video.Format) && file.Extension.Length > 1 ? file.Extension[1..].ToLowerInvariant() : null,
                    Quality = picture is { } size ? FormattableString.Invariant($"{size.Width}x{size.Height}") : null,
                    // The file's own length, also when the site has it: the file can be cut or slightly shorter
                    Duration = HasLength(video) ? null : await _probeDuration(file.FullName, cancellationToken) ?? update.Duration
                };
            }

            return update == new VideoMetadataUpdate { CompanionFiles = update.CompanionFiles } ? null : update;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Could not read the missing details from the files: VideoId={VideoId}, Error={Error}", video.Id, ex.Message);
            return null;
        }
    }

    /// <summary><paramref name="update"/> without the title and without what the library already knows.</summary>
    private static VideoMetadataUpdate OnlyMissing(Video video, VideoMetadataUpdate update) => new()
    {
        Description = string.IsNullOrEmpty(video.Description) ? update.Description : null,
        Uploader = string.IsNullOrEmpty(video.Uploader) ? update.Uploader : null,
        UploadDate = video.KnownUploadDate == null ? update.UploadDate : null,
        Duration = HasLength(video) ? null : update.Duration,
        ViewCount = video.ViewCount == null ? update.ViewCount : null,
        LikeCount = video.LikeCount == null ? update.LikeCount : null,
        AgeLimit = video.AgeLimit == null ? update.AgeLimit : null,
        ThumbnailUrl = string.IsNullOrEmpty(video.ThumbnailUrl) ? update.ThumbnailUrl : null
    };
}
