using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using Video = MakeItOffline.Avalonia.Models.Data.Video;
using VideoLiveStatus = MakeItOffline.Avalonia.Models.Data.VideoLiveStatus;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// What a custom download runs on: channels, playlists and library folders (with their subfolders, and the videos that
/// are in them by themselves).
/// </summary>
public sealed record CustomDownloadTargets(IReadOnlyList<int> ChannelIds, IReadOnlyList<int> PlaylistIds, IReadOnlyList<int> FolderIds)
{
    /// <summary>Single videos, downloaded or not: the person chose each of them.</summary>
    public IReadOnlyList<Video> Videos { get; init; } = [];

    /// <summary>
    /// Every subscribed channel and playlist, as they are when it runs. The switches work as in Check All and Download
    /// pending: one with "Don't check" is not checked, one with "Don't download" is checked and nothing of it is queued.
    /// </summary>
    public bool IsAll { get; init; }

    /// <summary>Also the videos of no channel and no playlist, as with <see cref="IsAll"/>.</summary>
    public bool IncludesOtherVideos { get; init; }

    public static CustomDownloadTargets All { get; } = new([], [], []) { IsAll = true };

    public static CustomDownloadTargets ForVideos(IEnumerable<Video> videos) =>
        new([], [], []) { Videos = videos.DistinctBy(v => v.Url, StringComparer.OrdinalIgnoreCase).ToList() };

    public static CustomDownloadTargets Channel(int id) => new([id], [], []);

    public static CustomDownloadTargets Playlist(int id) => new([], [id], []);

    public static CustomDownloadTargets Folder(int id) => new([], [], [id]);

    public bool IsEmpty => !IsAll && ChannelIds.Count == 0 && PlaylistIds.Count == 0 && FolderIds.Count == 0 && Videos.Count == 0;
}

/// <summary>What one run of a custom download did.</summary>
/// <param name="Sources">The channels and playlists it ran on.</param>
/// <param name="Checked">How many of them were checked for new videos first.</param>
/// <param name="Queued">How many videos were queued.</param>
/// <param name="AlreadyQueued">Videos that were already in the queue (also those a download rule queued during the check).</param>
/// <param name="NotDownloaded">Channels and playlists left out because "Don't download" is on.</param>
public sealed record CustomDownloadOutcome(int Sources, int Checked, int Queued, int AlreadyQueued, int NotDownloaded)
{
    /// <summary>How many single videos it ran on: chosen ones, and those in its library folders by themselves.</summary>
    public int Videos { get; init; }

    /// <summary>Channels and playlists skipped because "Don't check" is on (<see cref="CustomDownloadRunOptions.SkipDontCheck"/>).</summary>
    public int NotChecked { get; init; }

    /// <summary>Videos not queued because its filters are known to leave them out.</summary>
    public int LeftOut { get; init; }

    /// <summary>Chosen videos not queued because they are streams that have not started.</summary>
    public int NotStarted { get; init; }

    /// <summary>How many of the checks failed, and what the last of them said.</summary>
    public int FailedChecks { get; init; }

    public string? LastError { get; init; }

    /// <summary>What the run did, in plain words.</summary>
    public string Describe(CustomDownload set)
    {
        if (Sources + Videos == 0)
            return NotChecked > 0 ? Loc.T("Subscriptions.NothingToCheckAllSkippedShort") : Loc.T("CustomDownloads.NothingToRunOn");
        var text = Sources == 0
            ? Loc.F("CustomDownloads.QueuedVideos", Queued, Videos, set.Name)
            : Loc.F("CustomDownloads.Queued", Queued, Sources, set.Name);
        if (AlreadyQueued > 0)
            text = Loc.Text($"{text} {Loc.F("CustomDownloads.AlreadyQueued", AlreadyQueued)}");
        if (NotDownloaded > 0)
            text = Loc.Text($"{text} {Loc.F("CustomDownloads.DontDownloadSkipped", NotDownloaded)}");
        if (LeftOut > 0)
            text = Loc.Text($"{text} {Loc.F("CustomDownloads.LeftOutByFilters", LeftOut)}");
        if (NotStarted > 0)
            text = Loc.Text($"{text} {Loc.F("CustomDownloads.NotStarted", NotStarted)}");
        if (FailedChecks > 0)
            text = Loc.Text($"{text} {Loc.F("CustomDownloads.ChecksFailed", FailedChecks, LastError)}");
        return text;
    }
}

/// <summary>How a run differs from one the user starts on chosen channels, playlists or folders.</summary>
public sealed record CustomDownloadRunOptions
{
    /// <summary>Shown in the titles of its checks.</summary>
    public CheckTrigger Trigger { get; init; } = CheckTrigger.User;

    /// <summary>
    /// Skip a channel, playlist or folder with "Don't check" on, as schedules do; otherwise its known videos are queued.
    /// Then the run is one nobody asked for now, so it does not try again what failed today or was cancelled.
    /// </summary>
    public bool SkipDontCheck { get; init; }

    /// <summary>Check a channel or playlist with "Don't download" on, as Check All and schedules do; none of its videos is queued.</summary>
    public bool CheckDontDownload { get; init; }

    /// <summary>The run whose limits its checks and downloads share; null for a run without limits. The caller completes it.</summary>
    public LimitedRun? Run { get; init; }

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
    private readonly FoundVideoQueuer _found;
    private readonly ILoggerService _logger;

    /// <param name="recorder">Records the streams that are live now, for a custom download that takes them.</param>
    public CustomDownloadRunner(ISubscriptionService subscriptions, IChannelCheckRunner? checks, IDownloadQueueManager queue,
        IFolderRepository? folders, ILoggerService? logger = null, ILivestreamRecorder? recorder = null)
    {
        _recorder = recorder;
        _subscriptions = subscriptions;
        _checks = checks;
        _queue = queue;
        _folders = folders;
        _found = new FoundVideoQueuer(queue);
        _logger = logger ?? LoggerService.ForContext<CustomDownloadRunner>();
    }

    private sealed record Source(int? ChannelId, int? PlaylistId, string Name, bool DontCheck, bool DontDownload, bool AddsNoVideos);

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

        var (sources, folderIds) = await ResolveAsync(targets, options.SkipDontCheck).ConfigureAwait(false);
        var skipped = options.SkipDontCheck ? sources.Where(s => s.DontCheck).ToList() : [];
        foreach (var source in skipped)
            _logger.LogInformation("Custom download {Name} skips {Source}: Don't check is on", set.Name, source.Name);
        sources = sources.Except(skipped).ToList();
        var limited = options.Run;
        var failedChecks = 0;
        string? lastError = null;
        var checkedCount = 0;
        var queued = 0;
        var already = 0;
        var notDownloaded = 0;
        var leftOut = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var choices = new DownloadChoices(CustomDownloadId: set.Id);
        using var session = set.CheckFirst ? DownloadSessionTracker.EnterCheck() : null;

        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (options.ShouldStop?.Invoke() == true)
                break;
            if (limited?.Reached is { } reached)
            {
                _logger.LogInformation("Custom download {Name} stops before {Source}: limit reached ({Limit})", set.Name, source.Name, reached);
                break;
            }

            if (source.DontDownload)
            {
                notDownloaded++;
                _logger.LogInformation("Custom download {Name} leaves out {Source}: Don't download is on", set.Name, source.Name);
                if (!options.CheckDontDownload && !targets.IsAll)
                    continue;
            }

            OperationHistoryEntry? operation = null;
            List<PendingDownload> unlisted = [];
            // A source that adds no videos to the library is always listed: its videos are not known from before
            var lists = source.AddsNoVideos && !source.DontDownload;
            if (set.CheckFirst || lists)
            {
                var trigger = lists ? CheckTrigger.UserDownload : options.Trigger;
                if (source.DontCheck)
                    _logger.LogInformation("Custom download {Name} does not check {Source}: Don't check is on", set.Name, source.Name);
                else if (_checks == null)
                    _logger.LogWarning("Custom download {Name} cannot check {Source} here; its known videos are queued", set.Name, source.Name);
                else
                {
                    var run = (source.ChannelId, limited) switch
                    {
                        (int channelId, null) => await _checks.CheckChannelAsync(channelId, trigger, cancellationToken).ConfigureAwait(false),
                        (int channelId, _) => await _checks.CheckChannelAsync(channelId, trigger, limited, cancellationToken).ConfigureAwait(false),
                        (null, null) => await _checks.CheckPlaylistAsync(source.PlaylistId!.Value, trigger, cancellationToken).ConfigureAwait(false),
                        _ => await _checks.CheckPlaylistAsync(source.PlaylistId!.Value, trigger, limited, cancellationToken).ConfigureAwait(false)
                    };
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!run.Result.Success && limited?.Reached != null)
                        break;
                    checkedCount++;
                    if (run.Result.Success)
                    {
                        operation = run.Operation;
                    }
                    else
                    {
                        failedChecks++;
                        lastError = run.Result.ErrorMessage;
                    }

                    _logger.LogInformation("Custom download {Name} checked {Source}: Success={Success}, New={New}",
                        set.Name, source.Name, run.Result.Success, run.Result.NewVideos.Count);
                    unlisted = UnlistedDownloads.Pending(
                        run.Result.NewVideos.Where(v => v.Unlisted != null && !v.SkipAutomaticDownload), run.Operation.VpnRoute);
                }
            }

            if (source.DontDownload)
                continue;

            // Streams that are live now are no pending videos: they are recorded, through the same recorder as the
            // livestream watcher, so one that it already records is not recorded twice
            IReadOnlyList<Video> streams = [];
            if (CustomDownloads.RecordsLiveStreams(set))
            {
                if (_recorder == null)
                    _logger.LogWarning("Custom download {Name} cannot record here; the live streams of {Source} are left out", set.Name, source.Name);
                else
                    streams = await _subscriptions.GetLiveNowAsync(source.ChannelId, source.PlaylistId).ConfigureAwait(false);
            }

            // With only live streams the pending videos are all something else, so they need not be looked at one by one
            IReadOnlyList<PendingDownload> pending = set.Livestreams == CustomDownloadLivestreams.OnlyBroadcasting
                ? []
                : set.HasFilters
                    ? await _subscriptions.GetPendingDownloadsAsync(source.ChannelId, source.PlaylistId, set).ConfigureAwait(false)
                    : await _subscriptions.GetPendingDownloadsAsync(source.ChannelId, source.PlaylistId).ConfigureAwait(false);
            if (set.HasFilters && unlisted.Count > 0)
            {
                var before = await _subscriptions.GetUnlistedLeftOutAsync(set).ConfigureAwait(false);
                unlisted = unlisted.Select(v => v with { LeftOutBefore = before?.Contains(v.Url) == true }).ToList();
            }

            await QueueAsync(streams, unlisted.Concat(pending), operation).ConfigureAwait(false);
        }

        // Videos in the library folders by themselves, after those of the channels and playlists, which know their profile
        // and route. A stream is recorded with its channel or when it is chosen.
        var single = 0;
        if (set.Livestreams != CustomDownloadLivestreams.OnlyBroadcasting && limited?.Reached == null && options.ShouldStop?.Invoke() != true)
        {
            List<PendingDownload> inFolders = [];
            if (folderIds.Count > 0)
                inFolders.AddRange(await _subscriptions.GetPendingOfFoldersAsync(folderIds, set, options.SkipDontCheck).ConfigureAwait(false) ?? []);
            if (targets.IsAll || targets.IncludesOtherVideos)
                inFolders.AddRange(await _subscriptions.GetPendingOfFoldersAsync(null, set, options.SkipDontCheck).ConfigureAwait(false) ?? []);
            inFolders = inFolders.Where(v => !seen.Contains(v.Url)).DistinctBy(v => v.Url, StringComparer.OrdinalIgnoreCase).ToList();
            single = inFolders.Count;
            if (single > 0)
            {
                _logger.LogInformation("Custom download {Name} takes {Count} video(s) that are in no channel or playlist of the run", set.Name, single);
                await QueueAsync([], inFolders, null).ConfigureAwait(false);
            }
        }

        // Chosen videos: a stream that is live is recorded, as an ordinary download of it would fail
        var notStarted = targets.Videos.Count(v => v.LiveStatus == VideoLiveStatus.Upcoming);
        var liveChosen = targets.Videos.Where(v => v.LiveStatus == VideoLiveStatus.Live).ToList();
        if (liveChosen.Count > 0 && (_recorder == null || !CustomDownloads.RecordsLiveStreams(set)))
        {
            _logger.LogInformation("Custom download {Name} leaves out {Count} chosen live stream(s)", set.Name, liveChosen.Count);
            leftOut += liveChosen.Count;
            liveChosen = [];
        }

        await QueueAsync(liveChosen, targets.Videos.Where(v => !v.IsWaitingLivestream && !string.IsNullOrWhiteSpace(v.Url)).Select(v => new PendingDownload(v.Url, null, null)), null)
            .ConfigureAwait(false);

        var outcome = new CustomDownloadOutcome(sources.Count, checkedCount, queued, already, notDownloaded)
        {
            Videos = targets.Videos.Count + single,
            LeftOut = leftOut,
            NotStarted = notStarted,
            NotChecked = skipped.Count,
            FailedChecks = failedChecks,
            LastError = lastError
        };
        _logger.LogInformation("Custom download {Name} ({Id}) done: {@Outcome}", set.Name, set.Id, outcome);
        return outcome;

        HashSet<string> ActiveUrls() => (_queue.QueueItems?.ToList() ?? [])
            // One that is only added to the library is downloaded instead
            .Where(q => !q.CheckOnly && q.Status is DownloadStatus.Queued or DownloadStatus.Downloading or DownloadStatus.Paused)
            .Select(q => q.Url)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        async Task QueueAsync(IReadOnlyList<Video> streams, IEnumerable<PendingDownload> videos, OperationHistoryEntry? operation)
        {
            var active = ActiveUrls();
            var inQueue = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool IsNew(string url)
            {
                if (active.Contains(url))
                    inQueue.Add(url);
                if (!seen.Add(url))
                    return false;
                if (!active.Contains(url))
                    return true;
                already++;
                return false;
            }

            var toRecord = streams.Where(stream => IsNew(stream.Url)).ToList();
            var toQueue = new List<PendingDownload>();
            foreach (var video in videos)
            {
                if (!IsNew(video.Url))
                    continue;
                if (CustomDownloads.IsKnownLeftOut(set, video))
                    leftOut++;
                else
                    toQueue.Add(video with { ProfileId = set.ProfileId ?? video.ProfileId, Choices = choices with { Unlisted = video.Unlisted } });
            }

            var total = toRecord.Count + toQueue.Count;
            var added = 0;
            DownloadBatch? batch = null;
            try
            {
                if (total > 0 && limited is { Limits.IsOff: false })
                {
                    foreach (var video in toQueue)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await _queue.RemoveEndedAsync(video.Url).ConfigureAwait(false);
                    }

                    // Recordings and videos count towards the same limits
                    (batch, added) = await limited.QueueAsync(_queue, toQueue, toRecord.Count == 0 ? null : first => RecordAsync(toRecord, first))
                        .ConfigureAwait(false);
                    inQueue.UnionWith(toRecord.Select(s => s.Url).Concat(toQueue.Select(v => v.Url)));
                }
                else
                {
                    await RecordAsync(toRecord, null).ConfigureAwait(false);
                    foreach (var video in toQueue)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            // One at a time: the queue's database work must not overlap
                            await _queue.RemoveEndedAsync(video.Url).ConfigureAwait(false);
                            await _queue.AddToQueueAsync(video.Url, DownloadPriority.Normal, video.VpnRoute, video.ProfileId,
                                null, video.Unlisted != null, null, video.Choices).ConfigureAwait(false);
                            added++;
                            inQueue.Add(video.Url);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger.LogError(ex, "Custom download {Name} could not queue {Url}", set.Name, video.Url);
                        }
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
            }
            finally
            {
                queued += added;
                if (operation != null)
                    await _found.ShowQueuedAsync(operation, inQueue, added, total, batch).ConfigureAwait(false);
            }

            async Task RecordAsync(IReadOnlyList<Video> live, DownloadBatch? into)
            {
                foreach (var stream in live)
                {
                    // Not thrown: a batch goes on until it knows all its videos
                    if (cancellationToken.IsCancellationRequested)
                        return;
                    try
                    {
                        await _queue.RemoveEndedAsync(stream.Url).ConfigureAwait(false);
                        if (!await _recorder!.RecordAsync(stream, new RecordingChoices(set.ProfileId, into)).ConfigureAwait(false) || into != null)
                            continue;
                        added++;
                        inQueue.Add(stream.Url);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogError(ex, "Custom download {Name} could not record {Url}", set.Name, stream.Url);
                    }
                }
            }
        }
    }

    /// <summary>
    /// The channels and playlists to run on: those chosen, then those in the chosen library folders and their
    /// subfolders, each once. Removed ones are left out. With them the folders whose own videos it takes.
    /// </summary>
    private async Task<(IReadOnlyList<Source> Sources, IReadOnlyCollection<int> FolderIds)> ResolveAsync(CustomDownloadTargets targets, bool skipDontCheck)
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
                    c.DontDownload || switches.SkipDownload(c.LibraryFolderId), switches.AddsNoVideos(c)))
            .Concat(playlists
                .Where(p => targets.IsAll && p.IsSubscribed || chosenPlaylists.Contains(p.Id) || p.LibraryFolderId is int id && folderIds.Contains(id))
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => new Source(null, p.Id, p.DisplayName, p.DontCheck || switches.SkipCheck(p.LibraryFolderId),
                    p.DontDownload || switches.SkipDownload(p.LibraryFolderId), switches.AddsNoVideos(p))))
            .ToList();

        var missing = targets.ChannelIds.Count(id => channels.All(c => c.Id != id)) + targets.PlaylistIds.Count(id => playlists.All(p => p.Id != id));
        if (missing > 0)
            _logger.LogInformation("Custom download: {Missing} chosen channel(s) or playlist(s) are gone and are left out", missing);
        return (sources, folderIds.Where(id => !skipDontCheck || !switches.SkipCheck(id)).ToList());
    }
}
