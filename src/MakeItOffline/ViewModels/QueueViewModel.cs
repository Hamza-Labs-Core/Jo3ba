using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for the Queue Management UI
/// </summary>
public partial class QueueViewModel : ViewModelBase
{
    private readonly IDownloadQueueManager _queueManager;
    private readonly ILoggerService _logger;
    private readonly IBatchImportService _batchImportService;
    private readonly IPlaylistInfoService? _playlistInfoService;
    private readonly IDuplicateDetectionService? _duplicateDetectionService;
    private readonly DispatcherTimer _statisticsTimer;
    private readonly AppSettings? _settings;
    private readonly ProfilesService? _profilesService;

    public List<FormChoice<string>> AvailableVpnRoutes => VpnRoutes.Choices(_settings?.VpnGateways);

    /// <summary>"Use settings (no profile)" and every download profile, loaded each time Add URL opens.</summary>
    [ObservableProperty]
    private List<ProfileChoice> _availableProfiles = [ProfileChoice.UseSettings];

    [ObservableProperty]
    private ProfileChoice? _selectedProfile = ProfileChoice.UseSettings;

    /// <summary>Finishes when the profiles of the open Add URL dialog are listed.</summary>
    internal Task ProfileChoicesLoaded { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    private string _selectedVpnRoute = VpnRoutes.Default;

    [ObservableProperty]
    private ObservableCollection<DownloadItem> _queueItems;

    [ObservableProperty]
    private DownloadItem? _selectedItem;

    [ObservableProperty]
    private int _maxConcurrentDownloads;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueueItems))]
    [NotifyPropertyChangedFor(nameof(HasActiveDownloads))]
    [NotifyPropertyChangedFor(nameof(HasPausedDownloads))]
    [NotifyPropertyChangedFor(nameof(HasCompletedDownloads))]
    [NotifyPropertyChangedFor(nameof(HasFailedDownloads))]
    private DownloadQueueStatistics _statistics = new();

    public bool HasQueueItems => QueueItems.Count > 0 || Statistics.TotalItems > 0;
    public bool HasActiveDownloads => Statistics.ActiveItems > 0 || QueueItems.Any(i => i.Status == DownloadStatus.Downloading);
    /// <summary>Something to resume: paused downloads, or a queue held because a drive was below the free-space limit.</summary>
    public bool HasPausedDownloads => Statistics.PausedItems > 0 || QueueItems.Any(i => i.Status == DownloadStatus.Paused) ||
                                      IsHeldForDiskSpace || DownloadsWaitForStart;

    /// <summary>
    /// The queue is held (Stop queue, Pause all, a full drive) and downloads wait in it. Shown above the status bar on
    /// every page: a video added from the Library would otherwise stay on "Queued" without a reason.
    /// </summary>
    public bool DownloadsWaitForStart => _queueManager.IsPausedByUser && QueueItems.Any(i => i.Status == DownloadStatus.Queued);

    /// <summary>The queue was paused because a drive was below the free-space limit; Resume all checks again.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPausedDownloads))]
    private bool _isHeldForDiskSpace;
    public bool HasCompletedDownloads => Statistics.CompletedItems > 0 || QueueItems.Any(i => i.Status == DownloadStatus.Complete);
    public bool HasFailedDownloads => Statistics.FailedItems > 0 || QueueItems.Any(i => i.Status == DownloadStatus.Failed);

    [ObservableProperty]
    private string _formattedTotalSpeed = "0 B/s";

    [ObservableProperty]
    private string _newUrl = string.Empty;

    [ObservableProperty]
    private bool _isAddUrlDialogOpen = false;

    [ObservableProperty]
    private bool _isAddMultipleDialogOpen = false;

    [ObservableProperty]
    private bool _isClearAllConfirmDialogOpen = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAddButton))]
    private bool _isPlaylistMode = false;

    [ObservableProperty]
    private int _playlistVideoCount = 0;

    [ObservableProperty]
    private string _playlistTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAddButton))]
    private bool _hasDuplicateWarning = false;

    [ObservableProperty]
    private string _duplicateWarningMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DuplicateFolder), nameof(HasDuplicateFolder))]
    private DuplicateCheckResult? _duplicateCheckResult = null;

    /// <summary>Add is replaced by Download anyway / Skip while a duplicate is shown.</summary>
    public bool ShowAddButton => !IsPlaylistMode && !HasDuplicateWarning;

    /// <summary>The folder of the first match that has a file (or a channel folder), for Open folder.</summary>
    public string? DuplicateFolder => DuplicateCheckResult?.Matches
        .Select(m => m.MatchType == MatchType.Channel ? m.FilePath : System.IO.Path.GetDirectoryName(m.FilePath ?? string.Empty))
        .FirstOrDefault(f => !string.IsNullOrWhiteSpace(f));

    public bool HasDuplicateFolder => DuplicateFolder != null;

    // Retain one-off picks only while confirming the same URL from Add Download.
    private (DownloadChoices Choices, string? SaveFolder)? _duplicateOptions;

    /// <summary>A different address is a new question: for a duplicate and for a livestream.</summary>
    partial void OnNewUrlChanged(string value)
    {
        _duplicateOptions = null;
        PendingLivestream = null;
        if (HasDuplicateWarning)
        {
            HasDuplicateWarning = false;
            DuplicateWarningMessage = string.Empty;
            DuplicateCheckResult = null;
        }
    }

    /// <summary>
    /// What the duplicate warning says: the best match's title, where it is (channel and playlist, as in the
    /// downloads list) and its file.
    /// </summary>
    internal static string DescribeDuplicate(DuplicateCheckResult result)
    {
        var best = result.Matches
            .OrderBy(m => m.MatchType == MatchType.Queued ? 0 : m.MatchType == MatchType.Channel ? 2 : 1)
            .ThenByDescending(m => m.Confidence)
            .First();
        var where = best.MatchType switch
        {
            MatchType.Queued => Loc.F("Queue.IsAlreadyInTheDownloadQueue",
                best.QueueStatus is { } status ? Loc.Name(status) : Loc.T("Queue.Waiting")),
            MatchType.Channel => Loc.T("Queue.IsAChannelAlreadyInYourLibrary"),
            _ => Loc.T("Queue.IsAlreadyInYourLibrary")
        };
        var text = Loc.F("Queue.DuplicateFound", best.VideoTitle, where);
        if (!string.IsNullOrWhiteSpace(best.Source) && best.MatchType != MatchType.Channel)
            text = Loc.Together(text, $" {best.Source}.");
        if (!string.IsNullOrWhiteSpace(best.FilePath))
            text = Loc.Together(text, best.MatchType == MatchType.Channel ? Loc.F("Queue.Folder", best.FilePath) : Loc.F("Queue.File", best.FilePath));
        else if (best.MatchType is MatchType.UrlExact or MatchType.VideoId)
            text = Loc.Together(text, Loc.T("Queue.ItHasNotBeenDownloaded"));
        if (result.Matches.Count > 1)
            text = Loc.Together(text, Loc.F("Queue.Matches", result.Matches.Count));
        return text;
    }

    /// <summary>Where the address already is, in the library or the queue; null when it is in neither.</summary>
    internal async Task<string?> DescribeDuplicateOfAsync(string url)
    {
        if (_duplicateDetectionService == null)
            return null;
        var result = await _duplicateDetectionService.CheckForDuplicatesAsync(url.Trim());
        return result.HasDuplicates ? DescribeDuplicate(result) : null;
    }

    /// <summary>
    /// Shows this dialog with the duplicate warning when the address is already in the library or queue (used by
    /// the Add Download dialog of the main window). Returns false, doing nothing, when it is not a duplicate.
    /// </summary>
    public async Task<bool> WarnIfDuplicateAsync(string url, string? vpnRoute, int? profileId,
        DownloadChoices? choices = null, string? saveFolder = null)
    {
        if (_duplicateDetectionService == null || string.IsNullOrWhiteSpace(url))
            return false;

        var result = await _duplicateDetectionService.CheckForDuplicatesAsync(url.Trim());
        if (!result.HasDuplicates)
            return false;

        ShowAddUrlDialog();
        NewUrl = url.Trim();
        if (vpnRoute != null)
            SelectedVpnRoute = vpnRoute;
        await ProfileChoicesLoaded;
        if (!IsAddUrlDialogOpen || NewUrl.Trim() != url.Trim())
            return true;
        SelectedProfile = AvailableProfiles.FirstOrDefault(p => p.Id == profileId) ?? SelectedProfile;
        _duplicateOptions = (choices ?? DownloadChoices.None, saveFolder);
        ShowDuplicate(result);
        return true;
    }

    /// <summary>
    /// Add Download on a playlist's page, or on a stream that has not ended: opens Add URL, which shows the playlist or
    /// offers to record. Returns false for anything else.
    /// </summary>
    public async Task<bool> AskAboutPlaylistOrLivestreamAsync(string url, string? vpnRoute, int? profileId)
    {
        url = url.Trim();
        // A video opened from a playlist (watch?v=…&list=…) is that video
        var isPlaylist = _playlistInfoService != null && IsPlaylistUrl(url) && url.Contains("playlist?list=", StringComparison.OrdinalIgnoreCase);
        if (!isPlaylist && !await AskBeforeQueueingLivestreamAsync(url, VpnRoutes.Selection(vpnRoute), profileId))
            return false;

        // Another address in the box takes the question back, so it is asked again once the box is filled
        var stream = PendingLivestream;
        ShowAddUrlDialog();
        NewUrl = url;
        PendingLivestream = isPlaylist ? null : stream;
        if (vpnRoute != null)
            SelectedVpnRoute = vpnRoute;
        await ProfileChoicesLoaded;
        if (!IsAddUrlDialogOpen || NewUrl.Trim() != url)
            return true;
        SelectedProfile = AvailableProfiles.FirstOrDefault(p => p.Id == profileId) ?? SelectedProfile;
        if (isPlaylist)
            await AddUrlAsync();
        return true;
    }

    private void ShowDuplicate(DuplicateCheckResult result)
    {
        HasDuplicateWarning = true;
        DuplicateCheckResult = result;
        DuplicateWarningMessage = DescribeDuplicate(result);
        _logger.LogWarning("Duplicate detected for URL: {Url} - {MatchCount} matches found: {Message}",
            result.CheckedUrl, result.Matches.Count, DuplicateWarningMessage);
    }

    /// <summary>Asks for the login form with the site of this address filled in (a download that needs a login).</summary>
    public static event Action<string>? LoginRequested;

    /// <summary>Opens Settings → Site logins with the site of a failed download filled in.</summary>
    public static void RequestLogin(string url)
    {
        LoggerService.ForContext<QueueViewModel>().LogInformation("Login asked for: {Url}", url);
        LoginRequested?.Invoke(url);
    }

    /// <summary>Raised with a channel's page entered in Add URL, its VPN route and profile: opens + Add in Subscriptions.</summary>
    public event Func<string, string?, int?, Task>? SubscribeRequested;

    [RelayCommand]
    private void AddLoginFor(DownloadItem? item)
    {
        if (item == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "AddLoginFor", item.Url });
        RequestLogin(item.Url);
    }

    [RelayCommand]
    private void OpenDuplicateFolder()
    {
        var folder = DuplicateFolder;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "OpenDuplicateFolder", Folder = folder });
        var existing = folder == null ? null : SubscriptionsViewModel.ExistingFolder(folder);
        if (existing == null)
        {
            _logger.LogWarning("The folder of the duplicate is not available: {Folder}", folder ?? "(none)");
            return;
        }

        try
        {
            SystemShell.Start(new System.Diagnostics.ProcessStartInfo { FileName = existing, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not open the folder of the duplicate: {Folder}", existing);
        }
    }

    // Operations history - shared service
    public ObservableCollection<OperationHistoryEntry> OperationsHistory => OperationsHistoryService.Instance.Operations;

    /// <summary>Aggregated failed downloads and failed background operations shown in the Errors tab.</summary>
    public ObservableCollection<QueueErrorEntry> ErrorEntries { get; } = new();

    // Terminal - shared service for live tool output (multiple terminals)
    public TerminalService TerminalState => TerminalService.Instance;

    public const int DownloadsTabIndex = 0;
    public const int OperationsTabIndex = 1;
    public const int TerminalTabIndex = 2;
    public const int ErrorsTabIndex = 3;

    /// <summary>Clipboard copy delegate (overridable in unit tests so tests never touch the OS clipboard).</summary>
    internal Func<string?, Task<bool>> CopyTextAsync { get; set; } = AppLog.CopyAsync;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloadsTabSelected))]
    private int _selectedTabIndex;

    public bool IsDownloadsTabSelected => SelectedTabIndex == DownloadsTabIndex;

    [ObservableProperty]
    private bool _wrapTerminalOutput = true;

    private readonly IMirrorService? _mirrorService;

    public QueueViewModel(
        IDownloadQueueManager queueManager,
        ILoggerService logger,
        IBatchImportService batchImportService,
        IPlaylistInfoService? playlistInfoService = null,
        IDuplicateDetectionService? duplicateDetectionService = null,
        AppSettings? settings = null,
        ProfilesService? profilesService = null,
        IMirrorService? mirrorService = null)
    {
        _profilesService = profilesService;
        _queueManager = queueManager;
        _queueManager.PausedByUserChanged += (_, _) => Dispatcher.UIThread.Post(NotifyQueueActionStates);
        _queueManager.PausedForDiskSpace += (_, _) => Dispatcher.UIThread.Post(() => IsHeldForDiskSpace = true);
        _logger = logger;
        _batchImportService = batchImportService;
        _playlistInfoService = playlistInfoService;
        _duplicateDetectionService = duplicateDetectionService;
        _settings = settings;
        _mirrorService = mirrorService ?? (settings != null ? new MirrorService(settings, logger) : null);
        _queueItems = _queueManager.QueueItems;
        _maxConcurrentDownloads = _queueManager.MaxConcurrentDownloads;
        if (settings != null)
        {
            // Settings → Downloads has the same number
            settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AppSettings.MaxConcurrentDownloads))
                    Dispatcher.UIThread.Post(() => MaxConcurrentDownloads = settings.MaxConcurrentDownloads);
            };
        }

        _queueItems.CollectionChanged += OnQueueItemsCollectionChanged;
        foreach (var item in _queueItems)
            item.PropertyChanged += OnQueueItemPropertyChanged;

        OperationsHistory.CollectionChanged += OnOperationsHistoryCollectionChanged;
        foreach (var op in OperationsHistory)
            op.PropertyChanged += OnOperationEntryPropertyChanged;
        RefreshErrorEntries();

        // Setup statistics timer
        _statisticsTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _statisticsTimer.Tick += async (_, _) => await UpdateStatisticsAsync();
        _statisticsTimer.Start();

        // Initial statistics update
        _ = UpdateStatisticsAsync();

        _logger.LogDebug("QueueViewModel initialized with {Count} items", _queueItems.Count);
    }

    private void OnQueueItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (DownloadItem item in e.OldItems)
                item.PropertyChanged -= OnQueueItemPropertyChanged;
        }
        if (e.NewItems != null)
        {
            foreach (DownloadItem item in e.NewItems)
                item.PropertyChanged += OnQueueItemPropertyChanged;
        }
        CountSelection();
        NotifyQueueActionStates();
        RefreshErrorEntries();
    }

    private void OnOperationsHistoryCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (OperationHistoryEntry op in e.OldItems)
                op.PropertyChanged -= OnOperationEntryPropertyChanged;
        }
        if (e.NewItems != null)
        {
            foreach (OperationHistoryEntry op in e.NewItems)
                op.PropertyChanged += OnOperationEntryPropertyChanged;
        }
        // A removed operation (or the history cleared) is not kept alive by the selection
        if (SelectedOperation != null && !OperationsHistory.Contains(SelectedOperation))
            SelectedOperation = null;
        RefreshErrorEntries();
    }

    private void OnOperationEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(OperationHistoryEntry.Status) or nameof(OperationHistoryEntry.ErrorMessage))
            RefreshErrorEntries();
    }

    private void OnQueueItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DownloadItem.IsSelected))
            CountSelection();
        if (e.PropertyName is nameof(DownloadItem.Status) or nameof(DownloadItem.ErrorMessage))
        {
            NotifyQueueActionStates();
            RefreshErrorEntries();
        }
        if (e.PropertyName is nameof(DownloadItem.Status) or nameof(DownloadItem.DownloadSpeedBytesPerSecond))
        {
            if (global::Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
                Dispatcher.UIThread.Post(ShowTotalSpeed);
            else
                ShowTotalSpeed();
        }
    }

    /// <summary>Rebuilds <see cref="ErrorEntries"/> from failed downloads and failed background operations.</summary>
    internal void RefreshErrorEntries()
    {
        void Rebuild()
        {
            var entries = new List<QueueErrorEntry>();

            foreach (var item in QueueItems.Where(i => i.Status == DownloadStatus.Failed))
            {
                var title = DownloadItem.IsPlaceholderTitle(item.Title)
                    ? item.Url
                    : item.Title;
                var message = string.IsNullOrWhiteSpace(item.ErrorMessage)
                    ? Loc.T("General.Failed")
                    : Loc.Shown(item.ErrorMessage);
                var when = item.CompletedDate ?? item.StartedDate ?? item.AddedDate;
                entries.Add(new QueueErrorEntry(Loc.T("Action.Download"), title, message, item.Url, when, item.QueueId));
            }

            foreach (var op in OperationsHistory.Where(o => o.Status == OperationStatus.Failed))
            {
                var message = string.IsNullOrWhiteSpace(op.ErrorMessage)
                    ? (string.IsNullOrWhiteSpace(op.Description) ? Loc.T("Queue.OperationFailed") : op.Description)
                    : Loc.Shown(op.ErrorMessage);
                var when = op.EndTime ?? op.StartTime;
                entries.Add(new QueueErrorEntry(Loc.Name(op.OperationType), op.Title, message, null, when, null));
            }

            entries.Sort((a, b) => b.Timestamp.CompareTo(a.Timestamp));

            ErrorEntries.Clear();
            foreach (var entry in entries)
                ErrorEntries.Add(entry);
        }

        if (global::Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
            Dispatcher.UIThread.Post(Rebuild);
        else
            Rebuild();
    }

    /// <summary>The sum of the speeds on the running downloads, updated with them so the two always agree.</summary>
    private void ShowTotalSpeed()
    {
        var total = QueueItems.Where(i => i.Status == DownloadStatus.Downloading).Sum(i => i.DownloadSpeedBytesPerSecond);
        FormattedTotalSpeed = Loc.Text($"{FormatBytes((long)total)}/s");
    }

    private void NotifyQueueActionStates()
    {
        OnPropertyChanged(nameof(HasQueueItems));
        OnPropertyChanged(nameof(HasActiveDownloads));
        OnPropertyChanged(nameof(HasPausedDownloads));
        OnPropertyChanged(nameof(DownloadsWaitForStart));
        OnPropertyChanged(nameof(HasCompletedDownloads));
        OnPropertyChanged(nameof(HasFailedDownloads));
    }

    private async Task UpdateStatisticsAsync()
    {
        try
        {
            Statistics = await _queueManager.GetStatisticsAsync();
            ShowTotalSpeed();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating queue statistics");
        }
    }

    partial void OnMaxConcurrentDownloadsChanged(int value)
    {
        _queueManager.MaxConcurrentDownloads = value;
        // The download service reads the setting; without this it kept the startup value
        if (_settings != null)
            _settings.MaxConcurrentDownloads = value;
        _logger.LogInformation("Max concurrent downloads changed to {Count}", value);

        // Resize terminal pool if no downloads are active
        if (Services.TerminalService.Instance.CanResizePool())
        {
            Services.TerminalService.Instance.InitializePool(value);
            _logger.LogInformation("Terminal pool resized to {SlotCount} slots", value);
        }
        else
        {
            // Slots can be added while downloads run; too many do no harm
            Services.TerminalService.Instance.EnsureSlots(value);
        }
    }

    #region Add URL Commands

    [RelayCommand]
    private void ShowAddUrlDialog()
    {
        ResetVpnRoute();
        ProfileChoicesLoaded = LoadProfileChoicesAsync();
        NewUrl = string.Empty;
        IsPlaylistMode = false;
        PlaylistVideoCount = 0;
        PlaylistTitle = string.Empty;
        HasDuplicateWarning = false;
        DuplicateWarningMessage = string.Empty;
        DuplicateCheckResult = null;
        IsAddUrlDialogOpen = true;
    }

    [RelayCommand]
    private void CloseAddUrlDialog()
    {
        IsAddUrlDialogOpen = false;
        IsPlaylistMode = false;
    }

    [RelayCommand]
    private async Task AddUrlAsync()
    {
        if (string.IsNullOrWhiteSpace(NewUrl))
        {
            _logger.LogWarning("Attempted to add empty URL");
            return;
        }

        try
        {
            var trimmedUrl = NewUrl.Trim();
            var route = VpnRoutes.Selection(SelectedVpnRoute);
            var profile = SelectedProfile ?? ProfileChoice.UseSettings;

            // A channel's page is no video: + Add in Subscriptions takes it
            if (SubscribeRequested != null && SubscriptionUrls.IsListPage(trimmedUrl) && !IsPlaylistUrl(trimmedUrl))
            {
                IsAddUrlDialogOpen = false;
                NewUrl = string.Empty;
                await SubscribeRequested(trimmedUrl, SelectedVpnRoute, profile.Id);
                return;
            }

            // An upcoming or live stream would fail or download unfinished: ask whether to record it instead. Asked
            // before the duplicate check, which would only say the library knows it (not downloaded yet).
            if (!IsPlaylistUrl(trimmedUrl) && await AskBeforeQueueingLivestreamAsync(trimmedUrl, route, profile.Id))
                return;

            // Check for duplicates if service is available
            if (_duplicateDetectionService != null)
            {
                var duplicateResult = await _duplicateDetectionService.CheckForDuplicatesAsync(trimmedUrl);

                if (duplicateResult.HasDuplicates)
                {
                    ShowDuplicate(duplicateResult);
                    return;
                }
            }

            // Check if this is a playlist URL
            if (IsPlaylistUrl(trimmedUrl) && _playlistInfoService != null)
            {
                _logger.LogInformation("Detected playlist URL, fetching info: {Url}", trimmedUrl);

                // Fetch playlist info
                var playlistInfo = route == null
                    ? await _playlistInfoService.GetPlaylistInfoAsync(trimmedUrl)
                    : await _playlistInfoService.GetPlaylistInfoAsync(trimmedUrl, route);

                if (playlistInfo != null)
                {
                    // Switch to playlist mode and show info
                    IsPlaylistMode = true;
                    PlaylistTitle = playlistInfo.Title;
                    PlaylistVideoCount = playlistInfo.VideoCount;

                    _logger.LogInformation("Playlist detected: Title={Title}, VideoCount={Count}",
                        playlistInfo.Title, playlistInfo.VideoCount);

                    return;
                }
                else
                {
                    _logger.LogWarning("Failed to fetch playlist info, treating as single URL: {Url}", trimmedUrl);
                }
            }

            // A playlist address whose playlist was not found is added as one video: the same livestream question
            if (IsPlaylistUrl(trimmedUrl) && await AskBeforeQueueingLivestreamAsync(trimmedUrl, route, profile.Id))
                return;

            // Add as single URL
            await QueueOnRouteAsync(trimmedUrl, route, profile.Id);
            _logger.LogInformation("Added URL to queue: {Url}, Profile={Profile}", trimmedUrl, profile.Name);
            IsAddUrlDialogOpen = false;
            NewUrl = string.Empty;
            IsPlaylistMode = false;
            HasDuplicateWarning = false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add URL to queue: {Url}", NewUrl);
        }
    }

    [RelayCommand]
    private async Task DownloadPlaylistAsync()
    {
        if (string.IsNullOrWhiteSpace(NewUrl) || _playlistInfoService == null)
        {
            _logger.LogWarning("Cannot download playlist: URL is empty or playlist service not available");
            return;
        }

        try
        {
            var trimmedUrl = NewUrl.Trim();
            var route = VpnRoutes.Selection(SelectedVpnRoute);
            var profile = SelectedProfile ?? ProfileChoice.UseSettings;
            _logger.LogInformation("Downloading playlist: URL={Url}, Profile={Profile}",
                trimmedUrl, profile.Name);

            // The videos of the playlist that the profile takes
            var videos = await PlaylistVideosAsync(trimmedUrl, route, profile.Id);

            if (videos.Count == 0)
            {
                _logger.LogWarning("No videos to download in playlist: {Url}", trimmedUrl);
                PlaylistNote = Loc.T("Queue.PlaylistNothingToDownload");
                return;
            }

            var videoUrls = videos.Select(v => v.Url).ToList();
            await QueueBatchOnRouteAsync(videoUrls, route, profile.Id);

            _logger.LogInformation("Added {Count} videos from playlist to queue", videos.Count);

            IsAddUrlDialogOpen = false;
            NewUrl = string.Empty;
            IsPlaylistMode = false;
        }
        catch (PlaylistReadException ex)
        {
            _logger.LogWarning("The playlist could not be read: {Url}: {Error}", NewUrl, ex.Message);
            PlaylistNote = Loc.T("Queue.PlaylistNotRead");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to download playlist: {Url}", NewUrl);
        }
    }

    [RelayCommand]
    private void CancelPlaylistMode()
    {
        IsPlaylistMode = false;
        PlaylistTitle = string.Empty;
        PlaylistVideoCount = 0;
    }

    [RelayCommand]
    private void SkipDuplicate()
    {
        _logger.LogInformation("User chose to skip duplicate URL: {Url}", NewUrl);
        HasDuplicateWarning = false;
        DuplicateWarningMessage = string.Empty;
        DuplicateCheckResult = null;
        IsAddUrlDialogOpen = false;
        NewUrl = string.Empty;
    }

    [RelayCommand]
    private async Task DownloadAnywayAsync()
    {
        if (string.IsNullOrWhiteSpace(NewUrl))
        {
            _logger.LogWarning("Cannot download anyway: URL is empty");
            return;
        }

        try
        {
            var trimmedUrl = NewUrl.Trim();
            _logger.LogInformation("User chose to download anyway despite duplicates: {Url}", trimmedUrl);

            // Nothing would happen: say so instead of closing as if it was added
            if (_queueManager.IsInQueue(trimmedUrl))
            {
                _logger.LogInformation("Already in the queue: {Url}", trimmedUrl);
                DuplicateWarningMessage = Loc.T("Queue.AlreadyInTheQueue");
                return;
            }

            // Add to queue without checking duplicates again
            await _queueManager.RemoveEndedAsync(trimmedUrl);
            var route = VpnRoutes.Selection(SelectedVpnRoute);
            if (_duplicateOptions is { } options && (!options.Choices.IsEmpty || !string.IsNullOrWhiteSpace(options.SaveFolder)))
                await _queueManager.AddToQueueAsync(trimmedUrl, DownloadPriority.Normal, route, SelectedProfile?.Id,
                    null, false, options.SaveFolder, options.Choices);
            else
                await QueueOnRouteAsync(trimmedUrl, route, SelectedProfile?.Id);
            _logger.LogInformation("Added URL to queue (override duplicates): {Url}", trimmedUrl);

            IsAddUrlDialogOpen = false;
            NewUrl = string.Empty;
            HasDuplicateWarning = false;
            DuplicateWarningMessage = string.Empty;
            DuplicateCheckResult = null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add URL to queue (download anyway): {Url}", NewUrl);
        }
    }

    [RelayCommand]
    private async Task ImportUrlsFromFileAsync()
    {
        try
        {
            _logger.LogInformation("Opening file picker for URL import");

            var topLevel = global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                ? desktop.MainWindow
                : null;

            if (topLevel == null)
            {
                _logger.LogError("Could not get top level window for file picker");
                return;
            }

            var filePath = await FilePickers.PickFileAsync(topLevel, new FilePickerOpenOptions
            {
                Title = Loc.T("Queue.ImportURLsFromFile2"),
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType(Loc.T("Queue.TextFiles"))
                    {
                        Patterns = new[] { "*.txt" }
                    },
                    new FilePickerFileType(Loc.T("Queue.CSVFiles"))
                    {
                        Patterns = new[] { "*.csv" }
                    },
                    new FilePickerFileType(Loc.T("Queue.AllFiles"))
                    {
                        Patterns = new[] { "*.*" }
                    }
                }
            });

            if (filePath == null)
            {
                _logger.LogDebug("File picker cancelled by user");
                return;
            }

            _logger.LogInformation("Selected file for import: {FilePath}", filePath);

            await ImportUrlFileAsync(filePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to import URLs from file");
        }
    }

    /// <summary>
    /// Opens Add multiple URLs with the addresses of a file, where they are downloaded or only added to the library, and
    /// into which library folder.
    /// </summary>
    internal async Task ImportUrlFileAsync(string filePath)
    {
        var urls = await _batchImportService.ParseUrlFileAsync(filePath);
        if (urls.Count == 0)
        {
            _logger.LogWarning("No valid URLs found in file: {FilePath}", filePath);
            return;
        }

        OpenAddMultiple(urls, skipLibrary: false);
        _logger.LogInformation("Read {ImportedCount} URLs from file into Add multiple URLs", urls.Count);
    }

    #endregion

    #region Queue Control Commands

    [RelayCommand]
    private async Task StartQueueAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "StartQueue", QueuedCount = Statistics.QueuedItems });
        try
        {
            await _queueManager.StartQueueAsync();
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.QueueStarted,
                new { QueuedCount = Statistics.QueuedItems, ActiveCount = Statistics.ActiveItems });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event: {Event}, Error: {Error}", LogEvents.QueueStarted, ex.Message);
        }
    }

    [RelayCommand]
    private async Task StopQueueAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "StopQueue" });
        try
        {
            await _queueManager.StopQueueAsync();
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.QueueStopped,
                new { ActiveCount = Statistics.ActiveItems });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event: {Event}, Error: {Error}", LogEvents.QueueStopped, ex.Message);
        }
    }

    [RelayCommand]
    private async Task PauseAllAsync()
    {
        var activeCount = Statistics.ActiveItems;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "PauseAll", ActiveCount = activeCount });
        try
        {
            await _queueManager.PauseAllAsync();
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.DownloadPaused,
                new { PausedCount = activeCount });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event: {Event}, Error: {Error}", LogEvents.DownloadPaused, ex.Message);
        }
    }

    [RelayCommand]
    private async Task ResumeAllAsync()
    {
        var pausedCount = Statistics.PausedItems;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ResumeAll", PausedCount = pausedCount });
        try
        {
            IsHeldForDiskSpace = false;
            await _queueManager.ResumeAllAsync();
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.DownloadResumed,
                new { ResumedCount = pausedCount });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event: {Event}, Error: {Error}", LogEvents.DownloadResumed, ex.Message);
        }
    }

    [RelayCommand]
    private async Task ClearCompletedAsync()
    {
        var completedCount = Statistics.CompletedItems;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ClearCompleted", CompletedCount = completedCount });
        try
        {
            await _queueManager.ClearCompletedAsync();
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.QueueCleared,
                new { ClearedCount = completedCount, Type = "Completed" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event: {Event}, Error: {Error}", LogEvents.QueueCleared, ex.Message);
        }
    }

    [RelayCommand]
    private async Task RetryAllFailedAsync()
    {
        var failedCount = Statistics.FailedItems;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RetryAllFailed", FailedCount = failedCount });
        try
        {
            await _queueManager.RetryAllFailedAsync();
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.DownloadRetry,
                new { RetryCount = failedCount, Type = "AllFailed" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event: {Event}, Error: {Error}", LogEvents.DownloadRetry, ex.Message);
        }
    }

    [RelayCommand]
    private async Task ShowClearAllConfirmDialogAsync()
    {
        if (QueueItems.Count == 0)
        {
            return;
        }

        if (_settings?.ConfirmBeforeClearQueue != false)
        {
            IsClearAllConfirmDialogOpen = true;
            return;
        }

        _logger.LogInformation("Clearing queue immediately (confirmation skipped)");
        await ClearAllAsync();
    }

    [RelayCommand]
    private void CloseClearAllConfirmDialog()
    {
        IsClearAllConfirmDialogOpen = false;
    }

    [RelayCommand]
    private async Task ClearAllAsync()
    {
        IsClearAllConfirmDialogOpen = false;
        try
        {
            await _queueManager.ClearAllAsync();
            _logger.LogInformation("Cleared all queue items");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to clear queue");
        }
    }

    #endregion

    #region Item Commands

    [RelayCommand]
    private async Task PauseAsync(Guid queueId)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "PauseDownload", QueueId = queueId });
        try
        {
            await _queueManager.PauseDownloadAsync(queueId);
            _logger.LogDebug("Paused download: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to pause download: {QueueId}", queueId);
        }
    }

    [RelayCommand]
    private async Task ResumeAsync(Guid queueId)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ResumeDownload", QueueId = queueId });
        try
        {
            await _queueManager.ResumeDownloadAsync(queueId);
            _logger.LogDebug("Resumed download: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to resume download: {QueueId}", queueId);
        }
    }

    [RelayCommand]
    private async Task CancelAsync(Guid queueId)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "CancelDownload", QueueId = queueId });
        try
        {
            await _queueManager.CancelDownloadAsync(queueId);
            _logger.LogDebug("Cancelled download: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to cancel download: {QueueId}", queueId);
        }
    }

    // Download details dialog: full error and the download's own tool output
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailsOpen), nameof(DetailsText))]
    private DownloadItem? _detailsItem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsText))]
    private string _detailsOutput = string.Empty;

    public bool IsDetailsOpen => DetailsItem != null;

    /// <summary>Everything the details dialog shows, for "Copy details".</summary>
    public string DetailsText => DetailsItem == null
        ? string.Empty
        : string.Join(Environment.NewLine, new[]
            {
                DetailsItem.Title,
                DetailsItem.Url,
                DetailsItem.Source,
                string.IsNullOrEmpty(DetailsItem.FilePath) ? null : Loc.F("Queue.SavedFormat", DetailsItem.FilePath),
                Loc.F("Queue.Status", DetailsItem.Status, DetailsItem.VpnRouteDisplay),
                string.IsNullOrEmpty(DetailsItem.ErrorMessage) ? null : DetailsItem.ErrorMessage,
                DetailsItem.PartialSummary,
                DetailsItem.HasWarnings ? Loc.F("Queue.WarningsList", Environment.NewLine, DetailsItem.Warnings) : null,
                "",
                DetailsOutput
            }.Where(line => line != null));

    /// <summary>Copies what an operation did: its title, type, status, time, description, error and tool output.</summary>
    [RelayCommand]
    private async Task CopyOperationAsync(OperationHistoryEntry? entry)
    {
        if (entry == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "CopyOperationOutput", OperationId = entry.Id, entry.Title, entry.OperationType });
        var lines = new List<string?>
        {
            $"{entry.Title} ({Loc.Name(entry.OperationType)}, {Loc.Name(entry.Status)}, {entry.DurationFormatted})",
            string.IsNullOrEmpty(entry.Description) ? null : entry.Description,
            string.IsNullOrEmpty(entry.ErrorMessage) ? null : Loc.F("Queue.Error", entry.ErrorMessage),
            entry.GetOutput() is { Length: > 0 } kept ? Environment.NewLine + kept : null
        };
        await CopyTextAsync(string.Join(Environment.NewLine, lines.Where(l => l != null)));
    }

    /// <summary>
    /// Opens the Terminal tab on this operation's terminal while it still shows its output, or else on a copy of
    /// the output the operation kept.
    /// </summary>
    [RelayCommand]
    private Task OpenOperationTerminalAsync(OperationHistoryEntry? entry)
    {
        if (entry == null)
            return Task.CompletedTask;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ShowOperationTerminal", OperationId = entry.Id, entry.Title, entry.OperationType, entry.TerminalRunId });

        var kept = entry.GetOutput();
        var content = !string.IsNullOrWhiteSpace(kept)
            ? kept
            : string.IsNullOrWhiteSpace(entry.ErrorMessage)
                ? entry.Description
                : $"{entry.Description}{Environment.NewLine}{entry.ErrorMessage}".Trim();

        var failed = entry.Status == OperationStatus.Failed;
        // By its run, or by the operation itself when it had no terminal: never by title, which two operations share
        TerminalState.ShowRun(entry.TerminalRunId, TerminalOwner.For(entry), entry.Title, content, failed);
        SelectedTabIndex = TerminalTabIndex;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Opens the Terminal tab on the latest attempt of this download: its terminal while it still shows it, or else
    /// a copy of the output the download kept. Closes the details dialog when it was opened from there.
    /// </summary>
    [RelayCommand]
    private void ShowDownloadTerminal(DownloadItem? item)
    {
        if (item?.LatestAttempt is not { } attempt)
        {
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
                new { Action = "ShowDownloadTerminal", item?.QueueId, Available = false });
            return;
        }

        ShowAttempt(item, attempt);
    }

    /// <summary>Opens the Terminal tab on an earlier attempt of the download shown in the details dialog.</summary>
    [RelayCommand]
    private void ShowAttemptTerminal(DownloadAttempt? attempt)
    {
        if (attempt == null || DetailsItem == null)
            return;
        ShowAttempt(DetailsItem, attempt);
    }

    private void ShowAttempt(DownloadItem item, DownloadAttempt attempt)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ShowDownloadTerminal", item.QueueId, Attempt = attempt.Number, attempt.RunId });

        var title = item.Attempts.Count > 1 ? Loc.F("Queue.TitleAttempt", item.ShownTitle, attempt.Number) : item.ShownTitle;
        TerminalState.ShowRun(attempt.RunId, TerminalOwner.For(item), title, attempt.GetOutput(),
            (attempt.Outcome ?? item.Status) == DownloadStatus.Failed);
        DetailsItem = null;
        SelectedTabIndex = TerminalTabIndex;
    }

    /// <summary>Asks the view to scroll to a download or operation and focus it (the way back from a terminal).</summary>
    public event Action<object>? RevealRequested;

    /// <summary>The operation last reached from its terminal, shown highlighted in the Operations tab.</summary>
    [ObservableProperty]
    private OperationHistoryEntry? _selectedOperation;

    /// <summary>From the selected terminal back to its download or operation, when it is still in the list.</summary>
    [RelayCommand]
    private void GoToTerminalOwner()
    {
        var owner = TerminalState.SelectedTerminal?.Owner;
        if (owner == null)
            return;

        object? target = owner.Kind == TerminalOwnerKind.Download
            ? QueueItems.FirstOrDefault(i => i.QueueId.ToString() == owner.Id)
            : OperationsHistory.FirstOrDefault(o => o.Id == owner.Id);
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "GoToTerminalOwner", Owner = owner.Kind.ToString(), OwnerId = owner.Id, Found = target != null });

        switch (target)
        {
            case DownloadItem item:
                SelectedItem = item;
                SelectedTabIndex = DownloadsTabIndex;
                break;
            case OperationHistoryEntry operation:
                SelectedOperation = operation;
                SelectedTabIndex = OperationsTabIndex;
                break;
            default:
                SelectedTabIndex = owner.Kind == TerminalOwnerKind.Download ? DownloadsTabIndex : OperationsTabIndex;
                _logger.LogWarning("The {Kind} of terminal {Title} is no longer in the list", owner.Kind, owner.Title);
                return;
        }

        RevealRequested?.Invoke(target);
    }

    /// <summary>Copies a download item's URL to the clipboard.</summary>
    [RelayCommand]
    private async Task CopyUrlAsync(DownloadItem? item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Url))
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "CopyQueueUrl", item.QueueId, item.Url });
        await CopyTextAsync(item.Url);
    }

    [RelayCommand]
    private void ShowDetails(DownloadItem? item)
    {
        if (item == null)
            return;
        DetailsOutput = item.GetOutput() is { Length: > 0 } output
            ? output
            : Loc.T("Queue.NoToolOutputYetIt");
        DetailsItem = item;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ShowDownloadDetails", item.QueueId, item.Status });
    }

    [RelayCommand]
    private void CloseDetails() => DetailsItem = null;

    /// <summary>Raised to show a finished download in the Library (the main window navigates there).</summary>
    public event Action<string>? ShowInLibraryRequested;

    private static Data.Repositories.IVideoRepository VideoRepository() =>
        App.ServiceProvider?.GetService(typeof(Data.Repositories.IVideoRepository)) as Data.Repositories.IVideoRepository
        ?? new Data.Repositories.VideoRepository(new Data.SimpleDbContextFactory());

    /// <summary>
    /// The library entry of a finished download, with its file. Queue items restored after a restart have
    /// no path of their own, so it comes from the library.
    /// </summary>
    public async Task<Models.Data.Video?> GetDownloadedVideoAsync(DownloadItem? item)
    {
        if (item == null)
            return null;
        var video = item.SkipLibrary ? null : await VideoRepository().GetByUrlAsync(item.Url);
        var path = !string.IsNullOrWhiteSpace(item.FilePath) && System.IO.File.Exists(item.FilePath) ? item.FilePath : video?.FilePath;
        if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
        {
            _logger.LogWarning("Downloaded file not found: QueueId={QueueId}, Url={Url}, Path={Path}", item.QueueId, item.Url, path ?? "(none)");
            item.ErrorMessage = Loc.Saved("Queue.TheDownloadedFileWasNot");
            return null;
        }

        item.FilePath = path;
        video ??= new Models.Data.Video { Url = item.Url, Title = item.Title };
        video.FilePath = path;
        return video;
    }

    /// <summary>Raised to remove the video of a finished download (the main window shows the Library's question).</summary>
    public event Action<Models.Data.Video>? RemoveVideoRequested;

    /// <summary>
    /// Remove from library… of a finished download: the Library asks whether its files go too, as for any video. One whose
    /// file is gone can still be removed.
    /// </summary>
    [RelayCommand]
    private async Task RemoveVideoAsync(DownloadItem? item)
    {
        if (item is not { CanShowInLibrary: true })
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "RemoveDownloadedVideo", item.QueueId });
        try
        {
            if (await VideoRepository().GetByUrlAsync(item.Url) is { } video)
            {
                RemoveVideoRequested?.Invoke(video);
                return;
            }

            _logger.LogWarning("The video of download {QueueId} is not in the library: {Url}", item.QueueId, item.Url);
            item.ErrorMessage = Loc.Saved("Queue.TheVideoIsNotInTheLibrary");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not remove the video of download {QueueId}", item.QueueId);
            item.ErrorMessage = ex.Message;
        }
    }

    /// <summary>Raised to convert a finished download (the main window shows the Library's dialog).</summary>
    public event Action<Models.Data.Video>? ConvertRequested;

    /// <summary>Convert format… of a finished download.</summary>
    [RelayCommand]
    private async Task ConvertAsync(DownloadItem? item)
    {
        if (item == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ConvertDownload", item.QueueId });
        try
        {
            if (await GetDownloadedVideoAsync(item) is { } video)
                ConvertRequested?.Invoke(video);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not open the conversion of download {QueueId}", item.QueueId);
            item.ErrorMessage = ex.Message;
        }
    }

    /// <summary>
    /// Download and watch of a download that has not ended well yet: puts it first (starting it again if it was paused,
    /// failed or was cancelled), waits for it, and gives the video to play. Null when it was not downloaded.
    /// </summary>
    public async Task<Models.Data.Video?> DownloadAndWatchAsync(DownloadItem? item, CancellationToken cancellationToken = default)
    {
        if (item == null || _queueManager == null)
            return null;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "DownloadAndWatchFromQueue", item.QueueId, item.Status });
        try
        {
            if (item.Status != DownloadStatus.Complete)
            {
                await _queueManager.SetPriorityAsync(item.QueueId, DownloadPriority.High);
                if (item.CanRetry)
                    await _queueManager.RetryDownloadAsync(item.QueueId);
                else if (item.CanResume)
                    await _queueManager.ResumeDownloadAsync(item.QueueId);
                if (await DownloadAndWatch.WaitForFileAsync(_queueManager, item.Url, cancellationToken) == null)
                    return null;
            }

            return await GetDownloadedVideoAsync(item);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Download and watch failed for {QueueId}", item.QueueId);
            item.ErrorMessage = ex.Message;
            return null;
        }
    }

    /// <summary>The mirrors a download's page can be opened on, from Settings.</summary>
    public IReadOnlyList<MirrorInstance> Mirrors => _mirrorService?.GetMirrors() ?? [];

    /// <summary>Opens the download's page on one of the mirrors.</summary>
    public void OpenOnMirror(DownloadItem item, MirrorInstance mirror)
    {
        if (!Uri.TryCreate(_mirrorService?.TryGetMirrorUrl(item.Url, mirror), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            _logger.LogWarning("Download {QueueId} has no page on mirror {Mirror}", item.QueueId, mirror.Name);
            return;
        }

        try
        {
            SystemShell.Start(new System.Diagnostics.ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
            _logger.LogInformation("Opened download on mirror {Mirror}: {Url}", mirror.Name, uri.AbsoluteUri);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not open download {QueueId} on mirror {Mirror}", item.QueueId, mirror.Name);
        }
    }

    /// <summary>Opens the folder of a finished download with the file selected, or falls back to an existing parent folder.</summary>
    [RelayCommand]
    private async Task ShowInFolderAsync(DownloadItem? item)
    {
        if (item == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "OpenOutputFolder", item.QueueId, item.FilePath });

        var previousError = item.ErrorMessage;
        var video = await GetDownloadedVideoAsync(item);
        if (video?.FilePath != null)
        {
            try
            {
                if (OperatingSystem.IsWindows())
                    SystemShell.Start("explorer.exe", $"/select,\"{video.FilePath}\"");
                else if (OperatingSystem.IsMacOS())
                    SystemShell.StartWith("open", "-R", video.FilePath);
                else
                    SystemShell.StartWith("xdg-open", System.IO.Path.GetDirectoryName(video.FilePath) ?? string.Empty);
                _logger.LogInformation("Showed downloaded file in folder: {Path}", video.FilePath);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to show downloaded file in folder: {Path}", video.FilePath);
            }
            return;
        }

        var parentDir = string.IsNullOrWhiteSpace(item.FilePath)
            ? null
            : System.IO.Path.GetDirectoryName(item.FilePath);
        var existingFolder = parentDir == null ? null : SubscriptionsViewModel.ExistingFolder(parentDir);
        if (existingFolder == null)
        {
            if (item.Status == DownloadStatus.Failed && !string.IsNullOrWhiteSpace(previousError))
                item.ErrorMessage = previousError;
            return;
        }

        item.ErrorMessage = previousError;
        try
        {
            SystemShell.Start(new System.Diagnostics.ProcessStartInfo { FileName = existingFolder, UseShellExecute = true });
            _logger.LogInformation("Opened output folder: {Folder}", existingFolder);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open output folder: {Folder}", existingFolder);
        }
    }

    /// <summary>Shows a finished download in the Library.</summary>
    [RelayCommand]
    private void ShowInLibrary(DownloadItem? item)
    {
        if (item == null || item.SkipLibrary || string.IsNullOrWhiteSpace(item.Title))
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ShowDownloadInLibrary", item.QueueId });
        ShowInLibraryRequested?.Invoke(item.Title);
    }

    /// <summary>Opens the download's web page in the default browser (via mirror when enabled).</summary>
    [RelayCommand]
    private void OpenUrl(DownloadItem? item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.Url))
        {
            return;
        }

        var resolvedUrl = _mirrorService?.ResolveBrowserUrl(item.Url) ?? item.Url;
        if (!Uri.TryCreate(resolvedUrl, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            return;
        }

        try
        {
            SystemShell.Start(new System.Diagnostics.ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
            _logger.LogInformation("Opened download URL in browser: {Url} (Original: {OriginalUrl})", uri.AbsoluteUri, item.Url);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open download URL: {Url}", item.Url);
        }
    }

    [RelayCommand]
    private async Task RetryAsync(Guid queueId)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RetryDownload", QueueId = queueId });
        try
        {
            await _queueManager.RetryDownloadAsync(queueId);
            _logger.LogDebug("Retrying download: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to retry download: {QueueId}", queueId);
        }
    }

    [RelayCommand]
    private async Task RemoveAsync(Guid queueId)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RemoveFromQueue", QueueId = queueId });
        try
        {
            await _queueManager.RemoveFromQueueAsync(queueId);
            _logger.LogDebug("Removed from queue: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove from queue: {QueueId}", queueId);
        }
    }

    #endregion

    #region Reordering Commands

    [RelayCommand]
    private async Task MoveUpAsync(Guid queueId)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "MoveUp", QueueId = queueId });
        try
        {
            await _queueManager.MoveUpAsync(queueId);
            _logger.LogDebug("Moved up: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to move up: {QueueId}", queueId);
        }
    }

    [RelayCommand]
    private async Task MoveDownAsync(Guid queueId)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "MoveDown", QueueId = queueId });
        try
        {
            await _queueManager.MoveDownAsync(queueId);
            _logger.LogDebug("Moved down: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to move down: {QueueId}", queueId);
        }
    }

    [RelayCommand]
    private async Task MoveToTopAsync(Guid? queueId)
    {
        queueId ??= SelectedItem?.QueueId;
        if (queueId is not { } id) return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "MoveToTop", QueueId = id });
        try
        {
            await _queueManager.MoveToTopAsync(id);
            _logger.LogDebug("Moved to top: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to move to top: {QueueId}", queueId);
        }
    }

    [RelayCommand]
    private async Task MoveToBottomAsync(Guid? queueId)
    {
        queueId ??= SelectedItem?.QueueId;
        if (queueId is not { } id) return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "MoveToBottom", QueueId = id });
        try
        {
            await _queueManager.MoveToBottomAsync(id);
            _logger.LogDebug("Moved to bottom: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to move to bottom: {QueueId}", queueId);
        }
    }

    #endregion

    #region Priority Commands

    [RelayCommand]
    private async Task SetPriorityHighAsync(Guid? queueId)
    {
        queueId ??= SelectedItem?.QueueId;
        if (queueId is not { } id) return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "SetPriority", Priority = DownloadPriority.High, QueueId = id });
        try
        {
            await _queueManager.SetPriorityAsync(id, DownloadPriority.High);
            _logger.LogDebug("Set priority to High: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set priority: {QueueId}", queueId);
        }
    }

    [RelayCommand]
    private async Task SetPriorityNormalAsync(Guid? queueId)
    {
        queueId ??= SelectedItem?.QueueId;
        if (queueId is not { } id) return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "SetPriority", Priority = DownloadPriority.Normal, QueueId = id });
        try
        {
            await _queueManager.SetPriorityAsync(id, DownloadPriority.Normal);
            _logger.LogDebug("Set priority to Normal: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set priority: {QueueId}", queueId);
        }
    }

    [RelayCommand]
    private async Task SetPriorityLowAsync(Guid? queueId)
    {
        queueId ??= SelectedItem?.QueueId;
        if (queueId is not { } id) return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "SetPriority", Priority = DownloadPriority.Low, QueueId = id });
        try
        {
            await _queueManager.SetPriorityAsync(id, DownloadPriority.Low);
            _logger.LogDebug("Set priority to Low: {QueueId}", queueId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to set priority: {QueueId}", queueId);
        }
    }

    #endregion

    #region Helper Methods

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
        return Loc.Text($"{len:0.##} {sizes[order]}");
    }

    /// <summary>
    /// Detects if a URL is a playlist URL (primarily YouTube playlists)
    /// </summary>
    /// <param name="url">The URL to check</param>
    /// <returns>True if the URL is a playlist URL, false otherwise</returns>
    public bool IsPlaylistUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        try
        {
            // YouTube playlist detection
            // Matches: youtube.com/playlist?list= or youtube.com/watch?v=...&list=
            if (url.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
                url.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))
            {
                // Check for playlist parameter
                if (url.Contains("playlist?list=", StringComparison.OrdinalIgnoreCase) ||
                    url.Contains("&list=", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            // If URL parsing fails, assume it's not a playlist
            return false;
        }
    }

    #endregion

    #region Operations History

    [RelayCommand]
    private void ClearOperationsHistory()
    {
        OperationsHistoryService.Instance.ClearAll();
    }

    [RelayCommand]
    private void ClearCompletedHistory()
    {
        OperationsHistoryService.Instance.ClearCompleted();
    }

    [RelayCommand]
    private async Task RetryErrorEntryAsync(QueueErrorEntry? entry)
    {
        if (entry?.DownloadQueueId is not Guid queueId)
            return;

        _logger.LogInformation("Retrying failed download from Errors tab: {QueueId}", queueId);
        await RetryAsync(queueId);
    }

    [RelayCommand]
    private async Task CopyErrorEntryAsync(QueueErrorEntry? entry)
    {
        if (entry == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "CopyErrorEntry", entry.Source, entry.Title });

        await CopyTextAsync(TextOf(entry));
    }

    /// <summary>An error's name, address and message as text: what copying it, or dragging it into another app, gives.</summary>
    internal static string TextOf(QueueErrorEntry entry)
    {
        var lines = new List<string?>
        {
            $"[{entry.TimestampFormatted}] [{entry.Source}] {entry.Title}",
            string.IsNullOrWhiteSpace(entry.Url) ? null : Loc.F("Queue.URL", entry.Url),
            Loc.F("Queue.Error", entry.Message)
        };
        return string.Join(Environment.NewLine, lines.Where(l => l != null));
    }

    [RelayCommand]
    private async Task ClearErrorsAsync()
    {
        var failedIds = QueueItems
            .Where(i => i.Status == DownloadStatus.Failed)
            .Select(i => i.QueueId)
            .ToList();

        _logger.LogInformation("Clearing {Count} failed downloads and failed operations from Errors tab", failedIds.Count);
        foreach (var id in failedIds)
        {
            try
            {
                await _queueManager.RemoveFromQueueAsync(id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to remove failed queue item {QueueId}", id);
            }
        }

        OperationsHistoryService.Instance.ClearFailed();
        RefreshErrorEntries();
    }

    [RelayCommand]
    private void ClearCompletedTerminals()
    {
        TerminalService.Instance.ClearCompleted();
    }

    [RelayCommand]
    private async Task DownloadFoundVideosAsync(OperationHistoryEntry? entry)
    {
        if (entry == null || entry.FoundVideos.Count == 0)
            return;

        var videoCount = entry.FoundVideos.Count;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "DownloadFoundVideos", VideoCount = videoCount, Operation = entry.OperationType });

        try
        {
            var limits = _settings == null ? null : BatchLimits.FromSettings(_settings);
            await new FoundVideoQueuer(_queueManager).QueueAsync(entry, limits);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event: {Event}, Error: {Error}", LogEvents.BatchDownload, ex.Message);
            entry.Description = Loc.F("Queue.ErrorQueueingVideos", ex.Message);
        }
    }

    private void ResetVpnRoute()
    {
        OnPropertyChanged(nameof(AvailableVpnRoutes));
        SelectedVpnRoute = VpnRoutes.Default;
    }

    internal async Task ReloadDatabaseAsync()
    {
        SelectedItem = null;
        RefreshErrorEntries();
        await UpdateStatisticsAsync();
        await (ProfileChoicesLoaded = LoadProfileChoicesAsync());
    }

    private async Task LoadProfileChoicesAsync()
    {
        var choices = await ProfileChoice.LoadAsync(_profilesService, _logger);
        AvailableProfiles = choices;
        SelectedProfile = choices[0];
    }

    private async Task QueueOnRouteAsync(string url, string? route, int? profileId = null)
    {
        await _queueManager.RemoveEndedAsync(url);
        await (profileId != null
            ? _queueManager.AddToQueueAsync(url, Models.DownloadPriority.Normal, route, profileId)
            : route == null
                ? _queueManager.AddToQueueAsync(url)
                : _queueManager.AddToQueueAsync(url, Models.DownloadPriority.Normal, route));
    }

    private async Task QueueBatchOnRouteAsync(List<string> urls, string? route, int? profileId = null)
    {
        if (route == null && profileId == null)
        {
            await _queueManager.AddBatchToQueueAsync(urls);
            return;
        }

        foreach (var url in urls)
            await QueueOnRouteAsync(url, route, profileId);
    }

    /// <summary>Stops the periodic queue statistics timer (used on shutdown and in headless UI tests).</summary>
    public void StopTimers()
    {
        _statisticsTimer.Stop();
    }

    #endregion
}
