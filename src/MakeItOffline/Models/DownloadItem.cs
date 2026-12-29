using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Models;

/// <summary>
/// Represents a single download item in the queue
/// </summary>
public partial class DownloadItem : ShownObject
{
    [ObservableProperty]
    private int _databaseId;

    [ObservableProperty]
    private Guid _queueId = Guid.NewGuid();

    [ObservableProperty]
    private string _id = Guid.NewGuid().ToString();

    [ObservableProperty]
    private string _url = string.Empty;

    private readonly string? _chosenRoute;
    public string? VpnRoute { get => _chosenRoute ?? LibraryDefaults?.Route; init => _chosenRoute = value; }

    internal LibraryDownloadDefaults? LibraryDefaults { get; set; }

    /// <summary>
    /// The profile's --skip-playlist-after-errors: how many failed downloads take the waiting ones of the same channel
    /// or playlist off the queue. Set when the download starts; null when the profile does not ask for it.
    /// </summary>
    internal int? SkipListAfterErrors { get; set; }

    /// <summary>The download profile chosen when the download was added, or null to follow Settings.</summary>
    public int? ProfileId { get; init; }

    /// <summary>Optional yt-dlp <c>--download-sections</c> range (e.g. <c>*01:30-03:00</c>) for clip downloads.</summary>
    public string? DownloadSections { get; init; }

    /// <summary>
    /// The file name chosen in Add Download, without extension (see <see cref="Services.ChosenFileName"/>); null names
    /// the file with the usual file-name rules.
    /// </summary>
    public string? FileName { get; set; }

    /// <summary>
    /// Why the download was skipped instead of failing: its error is one Settings ignores. Null when it was not.
    /// Not kept across restarts.
    /// </summary>
    public string? IgnoredError { get; set; }

    /// <summary>"Always simulate" is on for its video: this run fetches the details instead of the file.</summary>
    internal SimulatedDownload? Simulated { get; set; }

    /// <summary>
    /// The details were fetched and no file was downloaded, because "Always simulate" is on. Its
    /// <see cref="ProgressInfo"/> says for what.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _checkedOnly;

    /// <summary>The status as shown: a download that only checked its video was not cancelled.</summary>
    public string StatusText => EndedAsCheckedOnly ? Loc.T("Queue.CheckedOnly") : Loc.Name(Status);

    /// <summary>The run ended by only checking the video.</summary>
    internal bool EndedAsCheckedOnly => CheckedOnly && Status == DownloadStatus.Cancelled;
    public bool SkipLibrary { get; init; }
    public string? SaveFolder { get; init; }

    /// <summary>The folders the running download writes to: the video's, and the one for unfinished files when it has its own.</summary>
    internal System.Collections.Generic.IReadOnlyList<string> WritesTo { get; set; } = [];

    /// <summary>The channel or playlist it comes from, which adds no videos to the library; null for every other download.</summary>
    public UnlistedSource? Unlisted { get; set; }

    /// <summary>The playlist of <see cref="Unlisted"/>, as it is when the download starts.</summary>
    internal Data.Playlist? UnlistedPlaylist { get; set; }

    /// <summary>Downloaded into the Temporary folder: the video is marked temporary and goes when the app closes.</summary>
    public bool IsTemporary { get; init; }

    /// <summary>The format picked or typed in Add Download (a yt-dlp <c>-f</c> selector); null follows the profile or Settings.</summary>
    public string? FormatSelector { get; init; }

    /// <summary>Subtitle languages picked in Add Download, comma-separated; null follows the profile or Settings.</summary>
    public string? SubtitleLanguages { get; init; }

    /// <summary>Whether one of <see cref="SubtitleLanguages"/> is only auto-generated.</summary>
    public bool AutoSubtitles { get; init; }

    /// <summary>
    /// The custom download that queued it (<see cref="CustomDownload.Id"/>): its mirror, waits and filters apply when it
    /// downloads. Null for any other download. Kept across restarts.
    /// </summary>
    public string? CustomDownloadId { get; init; }

    /// <summary>
    /// Its own speed limit in KB/s, from the schedule that queued it, used instead of the one in Settings → Network;
    /// null follows Settings. Kept across restarts.
    /// </summary>
    public int? SpeedLimitKbps { get; init; }

    /// <summary>
    /// How many downloads of its batch may run at once (a schedule's own number), set when it starts; null when the
    /// batch has no number of its own. A speed limit for all downloads together is divided by it.
    /// </summary>
    public int? BatchDownloadsAtOnce { get; set; }

    /// <summary>
    /// Downloads a library video again: its old copy is set aside when the transfer starts, and goes only once the
    /// library has the new file (<see cref="Services.RedownloadKeeper"/>). Kept across restarts.
    /// </summary>
    public bool IsRedownload { get; set; }

    /// <summary>
    /// Only puts the video in the library, with the details the site gives, and downloads nothing: Add Download's "Add to
    /// the library without downloading". Kept across restarts.
    /// </summary>
    public bool CheckOnly { get; set; }

    /// <summary>
    /// The library folder the video goes in when this download adds it to the library; its profile, route and "Always
    /// simulate" count for the download. Kept across restarts.
    /// </summary>
    public int? LibraryFolderId { get; set; }

    /// <summary>The recording received nothing for Settings → Subscriptions → "End a recording after" and was ended.</summary>
    internal bool RecordingTimedOut { get; set; }

    /// <summary>The recording is written; yt-dlp merges or repairs it, which gives no new data.</summary>
    internal bool IsRecordingProcessed { get; set; }

    /// <summary>The video whose old copy this download keeps right now.</summary>
    internal int? RedownloadedVideoId { get; set; }

    /// <summary>Ticked in the Queue, for an action on several downloads. Not kept across restarts.</summary>
    [ObservableProperty]
    [property: System.Text.Json.Serialization.JsonIgnore]
    private bool _isSelected;

    public bool CanShowInLibrary => !SkipLibrary && Status == DownloadStatus.Complete;

    /// <summary>
    /// The <see cref="Title"/> of a download until yt-dlp says the real one. It is saved with the queue and compared,
    /// so it is the same in every language; <see cref="ShownTitle"/> is what a window shows.
    /// </summary>
    public const string PendingTitle = "Loading...";

    /// <summary>Whether yt-dlp has not said the title yet. Queues of older versions also have "Fetching video info...".</summary>
    public static bool IsPlaceholderTitle(string? title) =>
        string.IsNullOrWhiteSpace(title)
        || title.Equals(PendingTitle, StringComparison.OrdinalIgnoreCase)
        || title.Equals("Fetching video info...", StringComparison.OrdinalIgnoreCase);

    /// <summary>The title, or "Loading..." in the interface language until it is known.</summary>
    public string ShownTitle => IsPlaceholderTitle(Title) ? Loc.T("Common.Loading") : Title;

    /// <summary>Human-readable clip badge shown when downloading only a section of a video.</summary>
    public string? ClipDisplay => string.IsNullOrWhiteSpace(DownloadSections)
        ? null
        : Loc.F("Queue.Clip", DownloadSections.TrimStart('*'));

    /// <summary>The name of <see cref="ProfileId"/>, looked up when the download is queued or restored.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileDisplay))]
    private string? _profileName;

    /// <summary>"Profile: 720p" when a profile was chosen, else null (the row then shows no profile line).</summary>
    public string? ProfileDisplay => string.IsNullOrWhiteSpace(ProfileName) ? null : Loc.F("ChannelPlaylist.Profile", ProfileName);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VpnRouteDisplay))]
    private string? _activeVpnRoute;

    /// <summary>
    /// The batch it was queued with (Download All, a schedule run, a rule's downloads), whose limits can stop it;
    /// null for a single download. Not kept across restarts.
    /// </summary>
    public Guid? BatchId { get; init; }

    /// <summary>The channel and playlists the video belongs to, e.g. "Channel: Speaker · Playlist: Lectures".</summary>
    [ObservableProperty]
    private string? _source;

    /// <summary>Where the finished download was saved.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenOutputFolder))]
    private string? _filePath;

    /// <summary>Server the active VPN route is connected to (Proton pool connections), e.g. "US-NY#829".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VpnRouteDisplay))]
    private string? _activeVpnServer;

    /// <summary>
    /// The proxy of the Settings proxy list this download uses right now, with its password. Never shown or logged
    /// as it is: use <see cref="ProxyList.Redact"/>. Null when the list is not used. Not kept across restarts.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ActiveProxy { get; set; }

    public string VpnRouteDisplay => ActiveVpnRoute switch
    {
        VpnRoutes.Direct => Loc.T("ChannelPlaylist.Direct"),
        { Length: > 0 } route when !string.IsNullOrWhiteSpace(ActiveVpnServer) => $"VPN: {route} · {ActiveVpnServer}",
        { Length: > 0 } route => $"VPN: {route}",
        _ when VpnRoutes.IsDirect(VpnRoute) => Loc.T("ChannelPlaylist.Direct"),
        _ when !string.IsNullOrWhiteSpace(VpnRoute) => $"VPN: {VpnRoute}",
        _ => Loc.T("ChannelPlaylist.VPNAutomatic")
    };

    /// <summary>The lines kept of each attempt's tool output.</summary>
    internal const int MaxOutputLines = 400;

    /// <summary>The attempts whose output is kept; older ones are forgotten, so memory stays bounded.</summary>
    internal const int MaxAttemptsKept = 5;

    private readonly List<DownloadAttempt> _attempts = new();
    private int _attemptCount;

    /// <summary>
    /// Starts an attempt in this terminal: its output is kept apart from earlier attempts, and the terminal is tied
    /// to this download so "Show terminal" finds it and the terminal can lead back here. Thread-safe.
    /// </summary>
    public DownloadAttempt BeginAttempt(TerminalInstance? terminal)
    {
        DownloadAttempt attempt;
        lock (_attempts)
        {
            attempt = new DownloadAttempt(++_attemptCount, terminal?.Attach(TerminalOwner.For(this)));
            _attempts.Add(attempt);
            while (_attempts.Count > MaxAttemptsKept)
                _attempts.RemoveAt(0);
        }

        NotifyAttemptsChanged();
        return attempt;
    }

    /// <summary>Records how the latest attempt ended, for its label among the earlier attempts.</summary>
    public void EndAttempt(DownloadAttempt attempt, DownloadStatus outcome)
    {
        attempt.Outcome = outcome;
        NotifyAttemptsChanged();
    }

    /// <summary>The kept attempts, oldest first.</summary>
    public IReadOnlyList<DownloadAttempt> Attempts
    {
        get
        {
            lock (_attempts)
                return _attempts.ToArray();
        }
    }

    /// <summary>The kept attempts before the latest, newest first, for "Earlier attempts".</summary>
    public IReadOnlyList<DownloadAttempt> EarlierAttempts
    {
        get
        {
            lock (_attempts)
                return _attempts.Take(_attempts.Count - 1).Reverse().ToArray();
        }
    }

    public DownloadAttempt? LatestAttempt
    {
        get
        {
            lock (_attempts)
                return _attempts.Count == 0 ? null : _attempts[^1];
        }
    }

    /// <summary>It has run at least once since the app started, so there is a terminal or kept output to show.</summary>
    public bool CanShowTerminal => LatestAttempt != null;

    public bool HasEarlierAttempts => EarlierAttempts.Count > 0;

    /// <summary>Why "Show terminal" can or cannot be used.</summary>
    public string ShowTerminalTip => CanShowTerminal
        ? Loc.T("Queue.ShowTerminalTip")
        : Status is DownloadStatus.Queued or DownloadStatus.Paused
            ? Loc.T("Queue.NoTerminalYet")
            : Loc.T("Queue.NoTerminalKept");

    private void NotifyAttemptsChanged()
    {
        void Notify()
        {
            OnPropertyChanged(nameof(Attempts));
            OnPropertyChanged(nameof(EarlierAttempts));
            OnPropertyChanged(nameof(LatestAttempt));
            OnPropertyChanged(nameof(CanShowTerminal));
            OnPropertyChanged(nameof(HasEarlierAttempts));
            OnPropertyChanged(nameof(ShowTerminalTip));
        }

        if (global::Avalonia.Application.Current != null && !global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            global::Avalonia.Threading.Dispatcher.UIThread.Post(Notify);
        else
            Notify();
    }

    /// <summary>
    /// Keeps a line of the download's tool output (the last 400 lines of each attempt) so it can be read after its
    /// terminal is reused. Thread-safe; called for every terminal line.
    /// </summary>
    public void AppendOutput(string line)
    {
        var attempt = LatestAttempt ?? BeginAttempt(null);
        attempt.Append(line);
    }

    /// <summary>The kept tool output of the latest attempt, oldest line first.</summary>
    public string GetOutput() => LatestAttempt?.GetOutput() ?? string.Empty;

    [ObservableProperty]
    private string _domain = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShownTitle))]
    private string _title = PendingTitle;

    [ObservableProperty]
    private string _thumbnailUrl = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(NeedsLogin), nameof(CanShowInLibrary), nameof(IsComplete), nameof(ShowTerminalTip), nameof(CanPause), nameof(CanResume), nameof(CanRetry), nameof(CanCancel), nameof(HasLifecycleActions), nameof(CanOpenOutputFolder))]
    private DownloadStatus _status = DownloadStatus.Queued;

    /// <summary>It failed because the site needs a login: the row offers Add login.</summary>
    public bool NeedsLogin => Status == DownloadStatus.Failed && ErrorType == YtDlpErrorType.AuthRequired;

    /// <summary>Context menu capability flags derived from status and output file path.</summary>
    public bool CanPause => Status == DownloadStatus.Downloading;
    public bool CanResume => Status == DownloadStatus.Paused;
    public bool CanRetry => Status is DownloadStatus.Failed or DownloadStatus.Cancelled;
    public bool CanCancel => Status is DownloadStatus.Queued or DownloadStatus.Downloading or DownloadStatus.Paused;
    public bool IsComplete => Status == DownloadStatus.Complete;
    public bool HasLifecycleActions => CanPause || CanResume || CanRetry || CanCancel;
    public bool CanOpenOutputFolder => Status == DownloadStatus.Complete || !string.IsNullOrWhiteSpace(FilePath);

    [ObservableProperty]
    private double _progress = 0.0;

    [ObservableProperty]
    private string _progressInfo = Loc.T("Library.Queued");

    [ObservableProperty]
    private long _downloadedBytes = 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PartialSummary))]
    private long _totalBytes = 0;

    [ObservableProperty]
    private double _downloadSpeed = 0.0;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    /// <summary>
    /// What yt-dlp warned about in the last attempt (retried requests, JS challenge notes, a subtitle that could not
    /// be fetched). Never the reason a download failed: that is <see cref="ErrorMessage"/>.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarnings))]
    private string _warnings = string.Empty;

    public bool HasWarnings => !string.IsNullOrWhiteSpace(Warnings);

    /// <summary>Bytes of unfinished part files kept on disk after a failed attempt; the next attempt resumes them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PartialSummary))]
    private long _partialBytes;

    /// <summary>"Partial: 229 MB of ~1.2 GB kept for resume", or null when nothing is kept.</summary>
    public string? PartialSummary => PartialBytes <= 0
        ? null
        : TotalBytes > PartialBytes
            ? Loc.F("Queue.PartialOfKept", FormatBytes(PartialBytes), FormatBytes(TotalBytes))
            : Loc.F("Queue.PartialKept", FormatBytes(PartialBytes));

    /// <summary>
    /// What went wrong in the last attempt, which decides whether to try again
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsLogin))]
    private YtDlpErrorType _errorType = YtDlpErrorType.Unknown;

    [ObservableProperty]
    private DateTime _addedDate = DateTime.Now;

    [ObservableProperty]
    private DateTime? _completedDate;

    [ObservableProperty]
    private DateTime? _queuedDate;

    [ObservableProperty]
    private DateTime? _startedDate;

    [ObservableProperty]
    private DownloadPriority _priority = DownloadPriority.Normal;

    [ObservableProperty]
    private int _retryCount = 0;

    /// <summary>
    /// A failed run left a finished file that could not be checked either way. From then on, for as long as this queue
    /// item lives, no attempt deletes its files (whatever Keep partial downloads says), and no automatic retry, route
    /// change, fallback client, merge retry or mirror starts the download again. A retry the user asks for still runs.
    /// </summary>
    public bool KeepUnprovenFiles { get; set; }

    [ObservableProperty]
    private long _fileSizeBytes = 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedSpeed))]
    private double _downloadSpeedBytesPerSecond = 0.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedETA))]
    private TimeSpan? _estimatedTimeRemaining;

    [ObservableProperty]
    private CancellationTokenSource? _cancellationTokenSource;

    /// <summary>
    /// The next time this item can be retried (for exponential backoff)
    /// </summary>
    [ObservableProperty]
    private DateTime? _nextRetryAt;

    /// <summary>
    /// Formatted progress text (e.g., "70% - 150 MB / 215 MB")
    /// </summary>
    public string ProgressText =>
        Status switch
        {
            DownloadStatus.Downloading => $"{Progress.ToString("F1", Loc.Culture)}% - {FormatBytes(DownloadedBytes)} / {FormatBytes(TotalBytes)} - {FormatBytes((long)DownloadSpeedBytesPerSecond)}/s",
            DownloadStatus.Complete => Loc.F("Queue.CompleteWithSize", FormatBytes(TotalBytes)),
            DownloadStatus.Failed => Loc.F("Queue.FailedWith", ErrorMessage),
            DownloadStatus.Cancelled => Loc.T("MainWindow.Cancelled"),
            _ => Loc.Shown(ProgressInfo)
        };

    /// <summary>A download that is not running receives nothing: no speed or time left is shown.</summary>
    partial void OnStatusChanged(DownloadStatus value)
    {
        if (value != DownloadStatus.Downloading)
        {
            DownloadSpeedBytesPerSecond = 0;
            EstimatedTimeRemaining = null;
        }
    }

    // Calculated properties
    public string FormattedFileSize => FormatBytes(FileSizeBytes);
    public string FormattedDownloadedSize => FormatBytes(DownloadedBytes);
    public string FormattedSpeed => $"{FormatBytes((long)DownloadSpeedBytesPerSecond)}/s";
    public string FormattedETA => EstimatedTimeRemaining.HasValue
        ? FormatTimeSpan(EstimatedTimeRemaining.Value)
        : "--:--";

    private static string FormatBytes(long bytes)
    {
        if (bytes == 0) return "0 B";
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        double len = bytes;
        int order = 0;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len /= 1024;
        }
        return $"{len.ToString("0.##", Loc.Culture)} {sizes[order]}";
    }

    private static string FormatTimeSpan(TimeSpan timeSpan)
    {
        if (timeSpan.TotalHours >= 1)
            return $"{(int)timeSpan.TotalHours}:{timeSpan.Minutes:D2}:{timeSpan.Seconds:D2}";
        else
            return $"{timeSpan.Minutes:D2}:{timeSpan.Seconds:D2}";
    }
}

/// <summary>
/// Download status enum
/// </summary>
public enum DownloadStatus
{
    Queued,
    Downloading,
    Complete,
    Failed,
    Cancelled,
    Paused
}

/// <summary>
/// Download priority levels for queue management
/// </summary>
public enum DownloadPriority
{
    Low = 0,
    Normal = 1,
    High = 2
}

/// <summary>
/// One run of a download: the terminal run it used and its own output (the last
/// <see cref="DownloadItem.MaxOutputLines"/> lines), kept while the download stays in the queue.
/// </summary>
public sealed class DownloadAttempt(int number, string? runId) : ShownItem
{
    private readonly Queue<string> _lines = new();

    public int Number { get; } = number;

    /// <summary>The <see cref="TerminalInstance.RunId"/> of its terminal, or null when it had none.</summary>
    public string? RunId { get; } = runId;

    public DateTime StartedAt { get; } = DateTime.Now;

    /// <summary>How it ended, or null while it runs.</summary>
    public DownloadStatus? Outcome { get; internal set; }

    public string Label => Loc.F("Queue.AttemptLabel", Number, StartedAt.ToString("HH:mm:ss", Loc.Culture),
        Outcome is { } outcome
            ? Loc.T(outcome switch
            {
                DownloadStatus.Complete => "Library.Complete",
                DownloadStatus.Cancelled => "MainWindow.Cancelled",
                DownloadStatus.Paused => "Common.Paused",
                DownloadStatus.Queued => "Library.Queued",
                _ => "Common.Failed"
            })
            : Loc.T("Queue.Running"));

    public void Append(string line)
    {
        lock (_lines)
        {
            _lines.Enqueue(line);
            while (_lines.Count > DownloadItem.MaxOutputLines)
                _lines.Dequeue();
        }
    }

    public string GetOutput()
    {
        lock (_lines)
            return string.Join(Environment.NewLine, _lines);
    }
}
