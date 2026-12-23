using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Channels and playlists that add no videos to the library (<see cref="UnlistedDownloads"/>).</summary>
public partial class SubscriptionService
{
    public async Task SetChannelDontAddVideosAsync(int channelId, bool dontAddVideos)
    {
        await _channelRepository.SetDontAddVideosAsync(channelId, dontAddVideos);
        _logger.LogInformation("Channel switch set: ChannelId={ChannelId}, DontAddVideos={DontAddVideos}", channelId, dontAddVideos);
    }

    public async Task SetPlaylistDontAddVideosAsync(int playlistId, bool dontAddVideos)
    {
        await _playlistRepository.SetDontAddVideosAsync(playlistId, dontAddVideos);
        _logger.LogInformation("Playlist switch set: PlaylistId={PlaylistId}, DontAddVideos={DontAddVideos}", playlistId, dontAddVideos);
    }

    public async Task<bool> AddsNoVideosAsync(int? channelId, int? playlistId) => await AddsNoVideosAsync(
        channelId is int channel ? await _channelRepository.GetByIdAsync(channel) : null,
        playlistId is int playlist ? await _playlistRepository.GetByIdAsync(playlist) : null);

    private async Task<bool> AddsNoVideosAsync(Channel? channel, Playlist? playlist)
    {
        if (channel?.DontAddVideos == true || playlist?.DontAddVideos == true)
            return true;
        if ((channel?.LibraryFolderId ?? playlist?.LibraryFolderId) == null)
            return false;
        var switches = await FolderSwitches.LoadAsync(_folders);
        return channel != null ? switches.AddsNoVideos(channel) : playlist != null && switches.AddsNoVideos(playlist);
    }

    /// <summary>
    /// Whether the check of all subscriptions leaves it out: it adds no videos to the library, and nothing downloads
    /// what the check would find.
    /// </summary>
    private async Task<bool> LeavesOutUnlistedAsync(FolderSwitches switches, Channel? channel, Playlist? playlist)
    {
        var (unlisted, downloads, name) = channel != null
            ? (switches.AddsNoVideos(channel), channel.AutoDownload, channel.Name)
            : (switches.AddsNoVideos(playlist!), playlist!.AutoDownload, playlist.Name);
        if (!unlisted || downloads || await RuleDownloadsFromAsync(channel, playlist))
            return false;
        _logger.LogInformation("Check of all subscriptions skips {Name}: it adds no videos to the library, auto-download is off, and no rule downloads from it", name);
        return true;
    }

    public async Task<bool> RuleDownloadsFromAsync(Channel? channel, Playlist? playlist) =>
        _rules != null && (await _rules.GetEnabledAsync()).Any(rule => RuleEvaluator.CanDownloadFrom(rule, channel, playlist));

    public async Task<bool> RuleDownloadsFromAsync(int? channelId, int? playlistId) => _rules != null && await RuleDownloadsFromAsync(
        channelId is int channel ? await _channelRepository.GetByIdAsync(channel) : null,
        playlistId is int playlist ? await _playlistRepository.GetByIdAsync(playlist) : null);

    public Task<IReadOnlySet<string>> GetUnlistedLeftOutAsync(CustomDownload set) => _videoRepository.GetUnlistedLeftOutAsync(set, DateTime.UtcNow);

    /// <summary>
    /// Lists a channel or playlist that adds no videos to the library. The found videos are not saved and say where
    /// they come from (<see cref="Video.Unlisted"/>); those in the library already are returned as any check does.
    /// "Stop after N known videos" is not used: without rows a failed download could not be found again behind them.
    /// </summary>
    /// <param name="countFound">Counts each video that is not in the library; gives the limit when the check is to stop there.</param>
    private async Task<ChannelCheckResult> ListUnlistedAsync(Channel? channel, Playlist? playlist, Action<string>? output, CancellationToken cancellationToken,
        CheckCommandLog? command = null, Func<string?>? countFound = null)
    {
        var name = channel?.Name ?? playlist!.Name;
        var folder = channel != null ? channel.LibraryFolderId : playlist!.LibraryFolderId;
        var result = new ChannelCheckResult { ChannelName = name, Url = channel?.Url ?? playlist!.Url };
        void Log(string line)
        {
            var stamped = $"[{DateTime.Now:HH:mm:ss}] {line}";
            output?.Invoke(stamped);
            result.ToolOutput.Add(stamped);
        }

        var files = await StartFileCheckAsync(channel, playlist);
        if (files.Switches.SkipDownload(folder) || folder is int id && files.Switches.Simulated.Contains(id))
        {
            // Nothing may be downloaded from it, and there is nothing else to do for it
            result.Success = true;
            Log($"{name} adds no videos to the library, and its library folder allows no downloads: nothing to do");
            _logger.LogInformation("Not listing {Name}: it adds no videos to the library, and its library folder allows no downloads", name);
            return result;
        }

        var cancelled = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log($"Listing {name}. Its videos are not added to the library.");
            command ??= new CheckCommandLog(line => { output?.Invoke(line); result.ToolOutput.Add(line); }, _settings);
            var range = channel != null ? PlaylistRange.For(channel) : PlaylistRange.For(playlist!);
            var route = channel != null ? channel.VpnRoute : playlist!.VpnRoute;
            RunResult<VideoData> fetched;
            int max;
            int[] starts = [0];
            if (channel != null)
            {
                (fetched, starts) = await FetchChannelForCheckAsync(channel, cancellationToken, command);
                max = MaxEntries(channel, starts);
            }
            else
            {
                fetched = await FetchThroughRouteAsync(playlist!.Url, route,
                    r => CreateFetchOptions(r, range, PlaylistOrders.For(playlist)), cancellationToken, command);
                max = MaxEntries(playlist);
            }

            result.Warnings = GetCheckWarnings(fetched.ErrorOutput);
            if (!fetched.Success || fetched.Data == null)
            {
                result.ErrorMessage = VpnRoutes.DescribeError(route, GetCheckError(fetched.ErrorOutput));
                Log($"[ERROR] {result.ErrorMessage}");
                return result;
            }

            var entries = fetched.Data.Entries ?? [];
            result.TotalEntriesFound = entries.Length;
            var downloaded = (await _videoRepository.GetUnlistedDownloadsAsync(channel?.Id, playlist?.Id))
                .Select(SubscriptionEntries.KeyOf).ToHashSet(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var position = 0;
            var nested = new NestedLists(this, entries, starts, new KnownVideoLimit(0, starts), route,
                () => ReachedMaxNew(range, result.NewVideos.Count, name, Log), Log, cancellationToken);
            await foreach (var entry in nested.ReadAsync(max))
            {
                cancellationToken.ThrowIfCancellationRequested();
                position++;
                if (string.IsNullOrEmpty(entry.ID))
                    continue;
                var (existing, skip) = await CheckEntryAsync(entry, files, Log);
                if (skip)
                    continue;
                var url = entry.WebpageUrl;
                if (existing?.IsDownloaded == true || existing == null && downloaded.Contains(SubscriptionEntries.KeyOf(url)))
                {
                    result.ExistingVideosSkipped++;
                    Log($"  Downloaded before: {entry.ID}");
                    continue;
                }

                if (!seen.Add(SubscriptionEntries.KeyOf(existing?.Url ?? url)))
                    continue;
                if (ReachedMaxNew(range, result.NewVideos.Count, name, Log))
                    break;
                var video = existing ?? Unlisted(entry, url, channel?.Id ?? playlist!.ChannelId, new UnlistedSource(channel?.Id, playlist?.Id, position));
                if (existing == null && video.IsWaitingLivestream)
                {
                    Log($"  Livestream that has not ended, left out: {entry.ID}");
                    continue;
                }

                result.NewVideos.Add(files.Switches.ForQueue(video, folder));
                Log($"  {(existing == null ? "Not in the library" : "In the library, not downloaded")}: {entry.ID} - {entry.Title ?? "Untitled"}");
                if (existing == null && StopsAtRunLimit(countFound, name, output == null ? null : line => { output(line); result.ToolOutput.Add(line); }) != null)
                {
                    result.StoppedEarly = true;
                    break;
                }
            }

            result.Success = true;
            result.TotalEntriesFound = nested.Listed.Count;
            Log($"{result.NewVideos.Count} to download, {result.ExistingVideosSkipped} downloaded before, {result.TotalEntriesFound} listed");
            _logger.LogInformation("Listed {Name} without adding videos to the library: ToDownload={New}, Before={Before}, Listed={Total}",
                name, result.NewVideos.Count, result.ExistingVideosSkipped, result.TotalEntriesFound);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            throw;
        }
        catch (Exception ex)
        {
            result.ErrorMessage = ex.Message;
            Log($"[ERROR] {ex.Message}");
            _logger.LogError(ex, "Could not list {Name}, which adds no videos to the library", name);
        }
        finally
        {
            if (!cancelled)
            {
                if (channel != null)
                    await RecordCheckAsync(_channelRepository.RecordCheckAsync, channel.Id, result.ErrorMessage, result.Warnings);
                else
                    await RecordCheckAsync(_playlistRepository.RecordCheckAsync, playlist!.Id, result.ErrorMessage, result.Warnings);
            }

            DetailsLoaded?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    /// <summary>A found video that is not saved. Rules and the queue read it like a video of the library.</summary>
    private static Video Unlisted(VideoData entry, string url, int? channelId, UnlistedSource source) => new()
    {
        Url = url,
        Title = entry.Title ?? "Untitled",
        Description = entry.Description,
        Duration = entry.Duration.HasValue ? TimeSpan.FromSeconds(entry.Duration.Value) : null,
        UploadDate = entry.UploadDate,
        Uploader = entry.Uploader,
        ViewCount = entry.ViewCount,
        AgeLimit = entry.AgeLimit,
        ExpectedFileSizeBytes = ExpectedFileSize.Of(entry),
        LikeCount = entry.LikeCount,
        LiveStatus = LiveStatusText.FromVideoData(entry),
        ChannelId = channelId,
        Status = Models.Data.DownloadStatus.Queued,
        CreatedAt = DateTime.UtcNow,
        Unlisted = source
    };
}
