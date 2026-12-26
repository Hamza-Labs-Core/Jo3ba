using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The comments of the videos a check read, as Tartube's <c>check_fetch_comments</c>. The list a check reads does not hold
/// them, so each video is asked for on its own, after the check: what it found is handed over first.
/// </summary>
public partial class SubscriptionService
{
    /// <summary>After this many failures in a row the site, or the way to it, is down.</summary>
    private const int MaxCommentFailures = 10;

    /// <summary>What a check left to read. <paramref name="AddWarning"/> adds to the check's result on the channel or playlist.</summary>
    private sealed record CommentReads(
        string Name, IReadOnlyList<Video> Videos, string? VpnRoute, Func<string, Task> AddWarning, Action<string>? Log, CancellationToken Stop);

    private readonly object _commentsGate = new();
    private List<CommentReads> _commentReads = [];
    private Task _readingComments = Task.CompletedTask;

    /// <summary>Leaves the files a check found to rename, and the comments of its videos, to <see cref="RunAfterChecksAsync"/>.</summary>
    private void LeaveForAfterCheck(
        SubscriptionFileCheck files,
        List<(Video Video, VideoData Entry)> found,
        Channel? channel,
        Playlist? playlist,
        Action<string>? log = null,
        CancellationToken cancellationToken = default)
    {
        LeaveFilesToRename(channel?.DisplayName ?? playlist!.DisplayName, files, cancellationToken);
        if (!CommentThreads.WantedByListChecks(_settings) || DownloaderChoice.IsFiltered(_settings))
            return;

        // A stream that has not ended has no comments yet, and an empty answer is remembered
        var videos = files.Downloaded.Concat(found.Select(item => item.Video)).Where(video => !video.IsWaitingLivestream)
            .DistinctBy(video => video.Id).ToList();
        if (videos.Count == 0)
            return;
        var reads = new CommentReads(channel?.Name ?? playlist!.Name, videos, channel != null ? channel.VpnRoute : playlist!.VpnRoute,
            channel != null ? note => _channelRepository.AddCheckWarningAsync(channel.Id, note) : note => _playlistRepository.AddCheckWarningAsync(playlist!.Id, note),
            log, cancellationToken);
        lock (_commentsGate)
            _commentReads.Add(reads);
    }

    private Task ReadCommentsOfChecksAsync()
    {
        lock (_commentsGate)
        {
            if (_commentReads.Count == 0)
                return Task.CompletedTask;
            var (reads, previous) = (_commentReads, _readingComments);
            _commentReads = [];
            // Taken before the check gives up its own, so the videos stay those of the open database
            var activity = new LibraryActivity();
            return _readingComments = Task.Run(async () =>
            {
                using (activity)
                {
                    await previous.ConfigureAwait(false);
                    await ReadCommentsAsync(reads).ConfigureAwait(false);
                }
            });
        }
    }

    /// <summary>Reads the comments of the videos that were never asked for. Never fails.</summary>
    private async Task ReadCommentsAsync(IReadOnlyList<CommentReads> checks)
    {
        // Per site: how many requests in a row failed, and why no more are made
        var failures = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var stopped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var warned = false;
        foreach (var check in checks)
        {
            var read = 0;
            var left = 0;
            string? reason = null;
            try
            {
                foreach (var video in check.Videos)
                {
                    check.Stop.ThrowIfCancellationRequested();
                    if (!CommentThreads.WantedByListChecks(_settings))
                        break;
                    if (await _videoRepository.AreCommentsReadAsync(video.Id).ConfigureAwait(false))
                        continue;

                    var site = Uri.TryCreate(video.Url, UriKind.Absolute, out var address) ? address.Host : string.Empty;
                    if (stopped.TryGetValue(site, out var why))
                    {
                        reason = why;
                        left++;
                        continue;
                    }

                    var fetched = await FetchCommentsAsync(video.Url, check.VpnRoute, check.Stop).ConfigureAwait(false);
                    check.Stop.ThrowIfCancellationRequested();
                    if (fetched.Success && fetched.Data != null)
                    {
                        failures[site] = 0;
                        var comments = VideoComments.FromFetched(fetched.Data.Comments);
                        await _videoRepository.SaveCommentsAsync(video.Id, comments, check.Stop).ConfigureAwait(false);
                        read++;
                        check.Log?.Invoke($"  Comments read: {video.Title}: {comments.Count}");
                        continue;
                    }

                    var error = GetCheckError(fetched.ErrorOutput);
                    check.Log?.Invoke($"  Comments not read: {video.Title}: {error}");
                    _logger.LogWarning("Could not read the comments of a checked video: VideoId={VideoId}, Error={Error}", video.Id, error);
                    left++;
                    failures[site] = failures.GetValueOrDefault(site) + 1;
                    if (DownloadService.ParseYtDlpError(fetched.ErrorOutput, video.Url) == YtDlpErrorType.BotDetection)
                        reason = stopped[site] = Loc.Saved("Comments.StoppedBotCheck");
                    else if (failures[site] >= MaxCommentFailures)
                        reason = stopped[site] = Loc.Saved("Comments.StoppedFailures", MaxCommentFailures);
                }

                if (reason != null)
                {
                    var note = $"{reason} {Loc.Saved("Comments.LeftForNextCheck", left)}";
                    check.Log?.Invoke($"[{DateTime.Now:HH:mm:ss}] {note}");
                    _logger.LogWarning("Reading the comments of a check stopped: Source={Name}, Reason={Reason}, Left={Left}", check.Name, reason, left);
                    await check.AddWarning(note).ConfigureAwait(false);
                    warned = true;
                }

                _logger.LogInformation("Comments of a check read: Source={Name}, Videos={Count}, Left={Left}", check.Name, read, left);
            }
            catch (OperationCanceledException) when (check.Stop.IsCancellationRequested)
            {
                check.Log?.Invoke($"[{DateTime.Now:HH:mm:ss}] Stopped while reading comments; the list itself was read and saved");
                _logger.LogInformation("Reading the comments of a check was cancelled: Source={Name}, CommentsRead={Count}", check.Name, read);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Could not keep the comments of a check: Source={Name}, Error={Error}", check.Name, ex.Message);
            }
        }

        if (warned)
            DetailsLoaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Asks for one video with its comments through the first VPN route that answers, else as a check does. It takes no
    /// lease, so no download waits for it, and a failure neither moves the connection to another server nor rests its
    /// server: that is for the downloads and checks which use them.
    /// </summary>
    private async Task<RunResult<VideoData>> FetchCommentsAsync(string url, string? vpnRoute, CancellationToken cancellationToken)
    {
        var route = vpnRoute;
        if (VpnRoutes.UsesVpn(vpnRoute, _settings.VpnGateways))
        {
            route = await _thumbnails.FindRouteAsync(vpnRoute, _workingRoute, cancellationToken).ConfigureAwait(false);
            if (route == null)
                return new RunResult<VideoData>(false, [$"ERROR: VPN route unavailable: '{vpnRoute ?? VpnRoutes.Default}'"], null!);
        }

        OptionSet options;
        try
        {
            options = CreateVideoOptions(route, withComments: true);
        }
        catch (InvalidOperationException ex)
        {
            // Never without a proxy while the proxy list is on
            return new RunResult<VideoData>(false, [$"ERROR: {ex.Message}"], null!);
        }

        return await _ytdl.RunVideoDataFetchAsync(url, overrideOptions: options, ct: cancellationToken).ConfigureAwait(false);
    }
}
