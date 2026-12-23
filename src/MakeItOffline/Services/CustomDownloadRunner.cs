using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using Video = MakeItOffline.Avalonia.Models.Data.Video;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What a custom download runs on: channels, playlists and library folders (with their subfolders).</summary>
public sealed record CustomDownloadTargets(IReadOnlyList<int> ChannelIds, IReadOnlyList<int> PlaylistIds, IReadOnlyList<int> FolderIds)
{
    /// <summary>The addresses of single videos, downloaded or not: the person chose each of them.</summary>
    public IReadOnlyList<string> VideoUrls { get; init; } = [];

    /// <summary>
    /// Every subscribed channel and playlist, as they are when it runs. The switches work as in Check All and Download
    /// pending: one with "Don't check" is not checked, one with "Don't download" is checked and nothing of it is queued.
    /// </summary>
    public bool IsAll { get; init; }

    public static CustomDownloadTargets All { get; } = new([], [], []) { IsAll = true };

    public static CustomDownloadTargets ForVideos(IEnumerable<string> urls) => new([], [], []) { VideoUrls = urls.Distinct(StringComparer.OrdinalIgnoreCase).ToList() };

    public static CustomDownloadTargets Channel(int id) => new([id], [], []);

    public static CustomDownloadTargets Playlist(int id) => new([], [id], []);

    public static CustomDownloadTargets Folder(int id) => new([], [], [id]);

    public bool IsEmpty => !IsAll && ChannelIds.Count == 0 && PlaylistIds.Count == 0 && FolderIds.Count == 0 && VideoUrls.Count == 0;
}

/// <summary>What one run of a custom download did.</summary>
/// <param name="Sources">The channels and playlists it ran on.</param>
/// <param name="Checked">How many of them were checked for new videos first.</param>
/// <param name="Queued">How many videos were queued.</param>
/// <param name="AlreadyQueued">Videos that were already in the queue (also those a download rule queued during the check).</param>
/// <param name="NotDownloaded">Channels and playlists left out because "Don't download" is on.</param>
public sealed record CustomDownloadOutcome(int Sources, int Checked, int Queued, int AlreadyQueued, int NotDownloaded)
{
    /// <summary>How many single videos it ran on.</summary>
    public int Videos { get; init; }

    /// <summary>Channels and playlists skipped because "Don't check" is on (<see cref="CustomDownloadRunOptions.SkipDontCheck"/>).</summary>
    public int NotChecked { get; init; }

    /// <summary>How many of the checks failed, and what the last of them said.</summary>
    public int FailedChecks { get; init; }

    public string? LastError { get; init; }

    /// <summary>What the run did, in plain words.</summary>
    public string Describe(CustomDownload set)
    {
        if (Sources + Videos == 0)
            return NotChecked > 0 ? Loc.T("Subscriptions.NothingToCheckAllSkippedShort") : Loc.T("CustomDownloads.NothingToRunOn");
        var text = Videos > 0
            ? Loc.F("CustomDownloads.QueuedVideos", Queued, Videos, set.Name)
            : Loc.F("CustomDownloads.Queued", Queued, Sources, set.Name);
        if (AlreadyQueued > 0)
            text += " " + Loc.F("CustomDownloads.AlreadyQueued", AlreadyQueued);
        if (NotDownloaded > 0)
            text += " " + Loc.F("CustomDownloads.DontDownloadSkipped", NotDownloaded);
        if (FailedChecks > 0)
            text += " " + Loc.F("CustomDownloads.ChecksFailed", FailedChecks, LastError);
        return text;
    }
}

/// <summary>How a run differs from one the user starts on chosen channels, playlists or folders.</summary>
public sealed record CustomDownloadRunOptions
{
    /// <summary>Shown in the titles of its checks.</summary>
    public CheckTrigger Trigger { get; init; } = CheckTrigger.User;

    /// <summary>Skip a channel or playlist with "Don't check" on, as schedules do; otherwise its known videos are queued.</summary>
    public bool SkipDontCheck { get; init; }

    /// <summary>Check a channel or playlist with "Don't download" on, as Check All and schedules do; none of its videos is queued.</summary>
    public bool CheckDontDownload { get; init; }

    /// <summary>Queues the videos of each channel or playlist as a batch with these limits, unless they are off.</summary>
    public BatchLimits Limits { get; init; } = BatchLimits.None;

    /// <summary>Called with each batch that was queued.</summary>
    public Action<DownloadBatch>? OnBatch { get; init; }

    /// <summary>Whether to stop before the next channel or playlist.</summary>
    public Func<bool>? ShouldStop { get; init; }
}

/// <summary>
/// Runs a custom download (Tartube's custom downloads) on channels, playlists and library folders: each is checked
/// for new videos first when the set says so, then every video it has that is not downloaded is queued as a download
/// of its own, with the set's profile and the set itself kept with the download (its mirror, waits and filters apply
/// when the video downloads, see <see cref="CustomDownloads"/>).
/// </summary>
public sealed class CustomDownloadRunner
{
    private readonly ISubscriptionService _subscriptions;
    private readonly IChannelCheckRunner? _checks;
    private readonly IDownloadQueueManager _queue;
    private readonly IFolderRepository? _folders;
    private readonly ILivestreamRecorder? _recorder;
    private readonly ILoggerService _logger;

    /// <param name="recorder">Records the live streams of a custom download that wants only broadcasting livestreams.</param>
    public CustomDownloadRunner(ISubscriptionService subscriptions, IChannelCheckRunner? checks, IDownloadQueueManager queue,
        IFolderRepository? folders, ILoggerService? logger = null, ILivestreamRecorder? recorder = null)
    {
        _recorder = recorder;
        _subscriptions = subscriptions;
        _checks = checks;
        _queue = queue;
        _folders = folders;
        _logger = logger ?? LoggerService.ForContext<CustomDownloadRunner>();
    }

    private sealed record Source(int? ChannelId, int? PlaylistId, string Name, bool DontCheck, bool DontDownload);

    public async Task<CustomDownloadOutcome> RunAsync(CustomDownload set, CustomDownloadTargets targets, CancellationToken cancellationToken = default,
        CustomDownloadRunOptions? options = null)
    {
        options ??= new CustomDownloadRunOptions();
        _logger.LogInformation(
            "Custom download {Name} ({Id}) starts: All={All}, Channels={Channels}, Playlists={Playlists}, Folders={Folders}, CheckFirst={CheckFirst}, " +
            "Profile={Profile}, FromMirror={FromMirror}, Mirror={Mirror}, Waits={Min}-{Max}s, OnlyWithSubtitles={Subtitles} ({Languages}), Livestreams={Livestreams}",
            set.Name, set.Id, targets.IsAll, string.Join(",", targets.ChannelIds), string.Join(",", targets.PlaylistIds), string.Join(",", targets.FolderIds),
            set.CheckFirst, set.ProfileId?.ToString() ?? "(own)", set.FromMirror, set.MirrorId ?? "(active)", set.MinWaitSeconds ?? 0,
            set.MaxWaitSeconds ?? 0, set.OnlyWithSubtitles, set.SubtitleLanguages ?? "any", set.Livestreams);

        var sources = await ResolveAsync(targets).ConfigureAwait(false);
        var skipped = options.SkipDontCheck ? sources.Where(s => s.DontCheck).ToList() : [];
        foreach (var source in skipped)
            _logger.LogInformation("Custom download {Name} skips {Source}: Don't check is on", set.Name, source.Name);
        sources = sources.Except(skipped).ToList();
        var failedChecks = 0;
        string? lastError = null;
        var checkedCount = 0;
        var queued = 0;
        var already = 0;
        var notDownloaded = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var choices = new DownloadChoices(CustomDownloadId: set.Id);

        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (options.ShouldStop?.Invoke() == true)
                break;
            if (source.DontDownload)
            {
                notDownloaded++;
                _logger.LogInformation("Custom download {Name} leaves out {Source}: Don't download is on", set.Name, source.Name);
                if (!options.CheckDontDownload && !targets.IsAll)
                    continue;
            }

            if (set.CheckFirst)
            {
                if (source.DontCheck)
                    _logger.LogInformation("Custom download {Name} does not check {Source}: Don't check is on", set.Name, source.Name);
                else if (_checks == null)
                    _logger.LogWarning("Custom download {Name} cannot check {Source} here; its known videos are queued", set.Name, source.Name);
                else
                {
                    var run = source.ChannelId is int channelId
                        ? await _checks.CheckChannelAsync(channelId, options.Trigger, cancellationToken).ConfigureAwait(false)
                        : await _checks.CheckPlaylistAsync(source.PlaylistId!.Value, options.Trigger, cancellationToken).ConfigureAwait(false);
                    checkedCount++;
                    if (!run.Result.Success)
                    {
                        failedChecks++;
                        lastError = run.Result.ErrorMessage;
                    }

                    _logger.LogInformation("Custom download {Name} checked {Source}: Success={Success}, New={New}",
                        set.Name, source.Name, run.Result.Success, run.Result.NewVideos.Count);
                }
            }

            if (source.DontDownload)
                continue;
            if (set.Livestreams == CustomDownloadLivestreams.OnlyBroadcasting)
            {
                // The pending videos are all something else, so they need not be looked at one by one
                await RecordAsync(await _subscriptions.GetLiveNowAsync(source.ChannelId, source.PlaylistId).ConfigureAwait(false)).ConfigureAwait(false);
                continue;
            }

            var pending = await _subscriptions.GetPendingDownloadsAsync(source.ChannelId, source.PlaylistId).ConfigureAwait(false);
            await QueueAsync(pending).ConfigureAwait(false);
        }

        await QueueAsync(targets.VideoUrls.Select(url => new PendingDownload(url, null, null))).ConfigureAwait(false);

        var outcome = new CustomDownloadOutcome(sources.Count, checkedCount, queued, already, notDownloaded)
        {
            Videos = targets.VideoUrls.Count,
            NotChecked = skipped.Count,
            FailedChecks = failedChecks,
            LastError = lastError
        };
        _logger.LogInformation("Custom download {Name} ({Id}) done: {@Outcome}", set.Name, set.Id, outcome);
        return outcome;

        HashSet<string> ActiveUrls() => (_queue.QueueItems?.ToList() ?? [])
            .Where(q => q.Status is DownloadStatus.Queued or DownloadStatus.Downloading or DownloadStatus.Paused)
            .Select(q => q.Url)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        async Task RecordAsync(IReadOnlyList<Video> streams)
        {
            if (_recorder == null)
            {
                _logger.LogWarning("Custom download {Name} cannot record here; {Count} live stream(s) left out", set.Name, streams.Count);
                return;
            }

            var active = ActiveUrls();
            foreach (var stream in streams)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!seen.Add(stream.Url))
                    continue;
                if (active.Contains(stream.Url))
                {
                    already++;
                    continue;
                }

                try
                {
                    if (await _recorder.RecordAsync(stream).ConfigureAwait(false))
                        queued++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Custom download {Name} could not record {Url}", set.Name, stream.Url);
                }
            }
        }

        async Task QueueAsync(IEnumerable<PendingDownload> items)
        {
            var active = ActiveUrls();
            var batched = new List<PendingDownload>();
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!seen.Add(item.Url))
                    continue;
                if (active.Contains(item.Url))
                {
                    already++;
                    continue;
                }

                try
                {
                    // One at a time: the queue's database work must not overlap
                    await _queue.RemoveEndedAsync(item.Url).ConfigureAwait(false);
                    if (!options.Limits.IsOff)
                    {
                        batched.Add(item with { ProfileId = set.ProfileId ?? item.ProfileId, Choices = choices });
                        continue;
                    }

                    await _queue.AddToQueueAsync(item.Url, DownloadPriority.Normal, item.VpnRoute, set.ProfileId ?? item.ProfileId,
                        null, false, null, choices).ConfigureAwait(false);
                    queued++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Custom download {Name} could not queue {Url}", set.Name, item.Url);
                }
            }

            if (batched.Count == 0)
                return;
            var batch = await _queue.AddBatchToQueueAsync(batched, options.Limits).ConfigureAwait(false);
            queued += batch.Queued;
            options.OnBatch?.Invoke(batch);
        }
    }

    /// <summary>
    /// The channels and playlists to run on: those chosen, then those in the chosen library folders and their
    /// subfolders, each once. Removed ones are left out.
    /// </summary>
    private async Task<IReadOnlyList<Source>> ResolveAsync(CustomDownloadTargets targets)
    {
        var channels = (await _subscriptions.GetAllChannelSubscriptionsAsync().ConfigureAwait(false)).ToList();
        var playlists = (await _subscriptions.GetAllPlaylistSubscriptionsAsync().ConfigureAwait(false)).ToList();

        var rows = _folders == null ? [] : await _folders.GetAllAsync().ConfigureAwait(false);
        var switches = new FolderSwitches(rows);
        var folderIds = new HashSet<int>();
        if (targets.FolderIds.Count > 0)
        {
            if (_folders == null)
            {
                _logger.LogWarning("Custom download: library folders cannot be read here; {Count} folder(s) left out", targets.FolderIds.Count);
            }
            else
            {
                var folders = rows.Select(f => (f.Id, f.ParentFolderId)).ToList();
                foreach (var folderId in targets.FolderIds)
                    folderIds.UnionWith(LibraryFolderTree.SubtreeIds(folders, folderId));
            }
        }

        var chosenChannels = targets.ChannelIds.ToHashSet();
        var chosenPlaylists = targets.PlaylistIds.ToHashSet();
        var sources = channels
            .Where(c => targets.IsAll && c.IsSubscribed || chosenChannels.Contains(c.Id) || c.LibraryFolderId is int id && folderIds.Contains(id))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => new Source(c.Id, null, c.DisplayName, c.DontCheck || switches.SkipCheck(c.LibraryFolderId),
                    c.DontDownload || switches.SkipDownload(c.LibraryFolderId)))
            .Concat(playlists
                .Where(p => targets.IsAll && p.IsSubscribed || chosenPlaylists.Contains(p.Id) || p.LibraryFolderId is int id && folderIds.Contains(id))
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => new Source(null, p.Id, p.DisplayName, p.DontCheck || switches.SkipCheck(p.LibraryFolderId),
                    p.DontDownload || switches.SkipDownload(p.LibraryFolderId))))
            .ToList();

        var missing = targets.ChannelIds.Count(id => channels.All(c => c.Id != id)) + targets.PlaylistIds.Count(id => playlists.All(p => p.Id != id));
        if (missing > 0)
            _logger.LogInformation("Custom download: {Missing} chosen channel(s) or playlist(s) are gone and are left out", missing);
        return sources;
    }
}
