using Avalonia.Threading;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

public partial class SubscriptionsViewModel : ViewModelBase
{
    private readonly ISubscriptionService _subscriptionService;
    private readonly BackgroundPollingService _pollingService;
    private readonly IChannelCheckRunner _checkRunner;
    private readonly ILoggerService _logger;
    private readonly AppSettings? _settings;
    private readonly ProfilesService? _profilesService;
    private readonly IChannelAvatarService _avatarService;

    /// <summary>Clipboard copy delegate (overridable in unit tests so tests never touch the OS clipboard).</summary>
    internal Func<string?, Task<bool>> CopyTextAsync { get; set; } = AppLog.CopyAsync;

    public List<string> AvailableVpnRoutes => VpnRoutes.Choices(_settings?.VpnGateways);

    [ObservableProperty]
    private string _selectedVpnRoute = VpnRoutes.Default;

    [ObservableProperty]
    private ObservableCollection<Channel> _channels = new();

    [ObservableProperty]
    private ObservableCollection<Playlist> _playlists = new();

    [ObservableProperty]
    private Channel? _selectedChannel;

    [ObservableProperty]
    private Playlist? _selectedPlaylist;

    [ObservableProperty]
    private bool _isAddSubscriptionDialogOpen = false;

    [ObservableProperty]
    private string _newSubscriptionUrl = string.Empty;

    [ObservableProperty]
    private bool _newSubscriptionAutoDownload = false;

    [ObservableProperty]
    private string _activeTab = "Channels";

    /// <summary>The tab shown: Channels, Playlists or Schedules.</summary>
    [ObservableProperty]
    private int _selectedTabIndex;

    public const int ChannelsTab = 0;
    public const int PlaylistsTab = 1;
    public const int SchedulesTab = 2;

    /// <summary>The Schedules tab; null where the app's services are not available (designer).</summary>
    public ScheduledDownloadViewModel? Schedules { get; }

    public bool HasSchedules => Schedules != null;

    /// <summary>The Rules tab; null where the app's services are not available (designer).</summary>
    public DownloadRulesViewModel? Rules { get; }

    public bool HasRules => Rules != null;

    [ObservableProperty]
    private SubscriptionStats? _stats;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckSelected))]
    [NotifyPropertyChangedFor(nameof(CanCheckProfile))]
    private bool _isCheckingSubscriptions = false;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    // View mode (List or Grid)
    [ObservableProperty]
    private bool _isGridView = false;

    // Check progress tracking
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckSelected))]
    [NotifyPropertyChangedFor(nameof(CanCheckProfile))]
    private bool _isCheckingInProgress = false;

    [ObservableProperty]
    private int _checkProgressCurrent = 0;

    [ObservableProperty]
    private int _checkProgressTotal = 0;

    [ObservableProperty]
    private string _checkProgressMessage = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCheckAllCommand))]
    private bool _isCancellingCheck;

    private CancellationTokenSource? _checkAllCts;

    private int MaxParallelChecks => Math.Clamp(_settings?.MaxConcurrentDownloads ?? 3, 1, 6);

    /// <summary>
    /// Whether a refresh runs on the window's thread, so its database queries move to a background thread. A finished
    /// download, and every channel a check fetches, refresh these rows. Tests set it to check the queries move.
    /// </summary>
    internal Func<bool> IsOnUiThread { get; set; } = () => UiThread.IsCurrent;

    private static void PostToUi(Action action)
    {
        if (global::Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
            Dispatcher.UIThread.Post(action);
        else
            action();
    }

    // Filtered collections for search
    public ObservableCollection<Channel> FilteredChannels { get; } = new();
    public ObservableCollection<Playlist> FilteredPlaylists { get; } = new();

    private readonly IMirrorService? _mirrorService;

    /// <summary>True when at least one valid enabled mirror is configured.</summary>
    public bool HasConfiguredMirror => _mirrorService?.HasConfiguredMirror ?? false;

    public void NotifyMirrorSettingsChanged() => OnPropertyChanged(nameof(HasConfiguredMirror));

    public SubscriptionsViewModel(
        ISubscriptionService subscriptionService,
        BackgroundPollingService pollingService,
        AppSettings? settings = null,
        IChannelCheckRunner? checkRunner = null,
        ScheduledDownloadViewModel? schedules = null,
        ProfilesService? profilesService = null,
        IFolderRepository? folderRepository = null,
        DownloadRulesViewModel? rules = null,
        IChannelAvatarService? avatarService = null,
        IDownloadQueueManager? queue = null,
        ISettingsService? settingsService = null,
        IMirrorService? mirrorService = null)
    {
        _profilesService = profilesService;
        _logger = LoggerService.ForContext<SubscriptionsViewModel>();
        _subscriptionService = subscriptionService;
        _pollingService = pollingService;
        _settings = settings;
        _avatarService = avatarService ?? App.ServiceProvider?.GetService<IChannelAvatarService>() ?? new ChannelAvatarService();
        _mirrorService = mirrorService
            ?? (settings != null ? new MirrorService(settings, _logger) : App.ServiceProvider?.GetService<IMirrorService>());
        _checkRunner = checkRunner ?? new ChannelCheckRunner(subscriptionService);
        Schedules = schedules;
        _folderRepository = folderRepository;
        LibraryFolders = folderRepository == null ? null : new LibraryFolderPickerViewModel(folderRepository);
        Rules = rules;
        _queue = queue;
        _settingsService = settingsService;
        CheckProfiles = new(settings?.SubscriptionCheckProfiles ?? []);
        if (queue != null)
            queue.DownloadEnded += (_, _) => PostToUi(RequestCoalescedRefresh);

        _subscriptionService.DetailsLoaded += (_, _) => PostToUi(() =>
        {
            // Interactive checks already refresh the whole run at the end.
            if (!IsCheckingInProgress && !IsCheckingChannel && !IsCheckingPlaylist)
                RequestCoalescedRefresh();
        });
        Import = new SubscriptionImportViewModel(_subscriptionService, settings, checkChannels: CheckImportedChannelsAsync, refresh: RefreshAsync);

        // Load initial data
        _ = LoadSubscriptionsAsync();
        _ = LoadStatsAsync();
    }

    // Constructor for design-time
    public SubscriptionsViewModel()
    {
        _logger = LoggerService.ForContext<SubscriptionsViewModel>();
        var factory = new SimpleDbContextFactory();
        var channelRepo = new ChannelRepository(factory);
        var playlistRepo = new PlaylistRepository(factory);
        var videoRepo = new VideoRepository(factory);
        var settings = new AppSettings();

        _folderRepository = new FolderRepository(factory);
        _subscriptionService = new SubscriptionService(channelRepo, playlistRepo, videoRepo, settings, folderRepository: _folderRepository);
        _pollingService = new BackgroundPollingService(_subscriptionService, settings);
        _avatarService = new ChannelAvatarService();
        _checkRunner = new ChannelCheckRunner(_subscriptionService);
        Import = new SubscriptionImportViewModel(_subscriptionService, settings);
    }

    /// <summary>The Import… dialog: YouTube subscriptions from a Takeout or OPML file.</summary>
    public SubscriptionImportViewModel Import { get; }

    /// <summary>
    /// Checks the channels an import just added, one after another like Check All, each as its own operation
    /// with its own Download All.
    /// </summary>
    private async Task CheckImportedChannelsAsync(IReadOnlyList<int> channelIds)
    {
        if (IsCheckingSubscriptions || IsCheckingInProgress)
        {
            _logger.LogWarning("Imported channels not checked now: a check is running. Count={Count}", channelIds.Count);
            _ = ShowCheckStatusAsync(Loc.T("Subscriptions.ACheckIsRunningThe"), 5000);
            return;
        }

        _checkAllCts?.Dispose();
        _checkAllCts = new CancellationTokenSource();
        var ct = _checkAllCts.Token;

        IsCheckingSubscriptions = true;
        IsCheckingInProgress = true;
        IsCancellingCheck = false;
        CheckProgressTotal = channelIds.Count;
        CheckProgressCurrent = 0;
        var found = 0;
        var completed = 0;
        var limited = StartLimitedRun(downloads: false);
        var activeNames = new ConcurrentDictionary<string, byte>();
        try
        {
            _logger.LogInformation("Checking imported channels in parallel: Count={Count}, Parallelism={Parallelism}",
                channelIds.Count, MaxParallelChecks);

            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxParallelChecks,
                CancellationToken = ct
            };

            try
            {
                await Parallel.ForEachAsync(channelIds, options, async (id, token) =>
                {
                    if (limited?.Reached != null)
                        return;
                    var channel = await _subscriptionService.GetChannelByIdAsync(id);
                    if (channel != null)
                    {
                        var key = $"c:{channel.Id}:{channel.Name}";
                        activeNames[key] = 0;
                        UpdateParallelCheckMessage(activeNames);
                        try
                        {
                            var added = (await RunChannelCheckForRunAsync(channel, token, limited: limited)).Result.NewVideos.Count;
                            Interlocked.Add(ref found, added);
                        }
                        finally
                        {
                            activeNames.TryRemove(key, out _);
                        }
                    }

                    var done = Interlocked.Increment(ref completed);
                    PostToUi(() => CheckProgressCurrent = done);
                    UpdateParallelCheckMessage(activeNames);
                });
            }
            finally
            {
                if (limited != null)
                    await limited.CompleteAsync();
            }

            _logger.LogInformation("Checked imported channels: Checked={Checked}/{Count}, Found={Found}, Limit={Limit}",
                completed, channelIds.Count, found, limited?.Reached ?? "(not reached)");
            if (limited?.Reached is { } reached)
                _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CheckStoppedAtLimit", reached, completed, channelIds.Count), 5000);
            await LoadSubscriptionsAsync();
            await LoadStatsAsync();
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Checking imported channels cancelled: Completed={Completed}/{Total}, Found={Found}",
                completed, channelIds.Count, found);
            await LoadSubscriptionsAsync();
            await LoadStatsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Checking imported channels failed");
        }
        finally
        {
            _checkAllCts?.Dispose();
            _checkAllCts = null;
            IsCancellingCheck = false;
            CheckingChannelId = null;
            IsCheckingSubscriptions = false;
            IsCheckingInProgress = false;
            CheckProgressMessage = string.Empty;
        }
    }

    // A download can finish while a check or another download is refreshing the same rows.
    private int _rowsVersion;
    private int _statsVersion;
    private int _refreshInFlight;
    private int _refreshPending;

    private void RequestCoalescedRefresh()
    {
        if (Interlocked.Exchange(ref _refreshInFlight, 1) == 1)
        {
            Interlocked.Exchange(ref _refreshPending, 1);
            return;
        }

        _ = RunCoalescedRefreshAsync();
    }

    private async Task RunCoalescedRefreshAsync()
    {
        try
        {
            do
            {
                Interlocked.Exchange(ref _refreshPending, 0);
                await RefreshAsync();
            }
            while (Interlocked.Exchange(ref _refreshPending, 0) == 1);
        }
        finally
        {
            Interlocked.Exchange(ref _refreshInFlight, 0);
            if (Interlocked.Exchange(ref _refreshPending, 0) == 1)
                RequestCoalescedRefresh();
        }
    }

    internal async Task ReloadDatabaseAsync()
    {
        CancelEditPlaylistUrl();
        CancelEditChannelUrls();
        IsChannelDetailsOpen = false;
        IsCheckStatusVisible = false;
        SelectedChannel = null;
        SelectedPlaylist = null;
        await RefreshAsync();
        await (ProfileChoicesLoaded = LoadProfileChoicesAsync());
    }

    private async Task LoadSubscriptionsAsync()
    {
        try
        {
            var version = Interlocked.Increment(ref _rowsVersion);
            // Counting pending videos reads the whole videos table; only the rows are swapped in on the UI thread
            var (channels, playlists) = await UiThread.QueryAsync("subscription rows", async () => (
                (await _subscriptionService.GetAllChannelSubscriptionsAsync()).ToList(),
                (await _subscriptionService.GetAllPlaylistSubscriptionsAsync()).ToList()), IsOnUiThread);
            if (version != Volatile.Read(ref _rowsVersion))
                return;
            SyncCheckProfilesFromSettings();
            ReplaceRows(channels, playlists);

            ApplySearchFilter();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading subscriptions");
        }
    }

    partial void OnSearchQueryChanged(string value)
    {
        ApplySearchFilter();
    }

    private void ApplySearchFilter()
    {
        FilteredChannels.Clear();
        FilteredPlaylists.Clear();

        var query = SearchQuery?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(query))
        {
            foreach (var channel in Channels)
                FilteredChannels.Add(channel);
            foreach (var playlist in Playlists)
                FilteredPlaylists.Add(playlist);
        }
        else
        {
            foreach (var channel in Channels.Where(c =>
                (c.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                c.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (c.Url?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)))
            {
                FilteredChannels.Add(channel);
            }

            foreach (var playlist in Playlists.Where(p =>
                (p.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                p.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                (p.Url?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)))
            {
                FilteredPlaylists.Add(playlist);
            }
        }
    }

    private async Task LoadStatsAsync()
    {
        try
        {
            var version = Interlocked.Increment(ref _statsVersion);
            var stats = await UiThread.QueryAsync("subscription stats", _subscriptionService.GetSubscriptionStatsAsync, IsOnUiThread);
            if (version == Volatile.Read(ref _statsVersion))
                Stats = stats;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading subscription stats");
        }
    }

    [RelayCommand]
    private void ShowAddSubscriptionDialog()
    {
        OnPropertyChanged(nameof(AvailableVpnRoutes));
        SelectedVpnRoute = VpnRoutes.Default;
        NewSubscriptionUrl = string.Empty;
        NewSubscriptionAutoDownload = false;
        NewSubscriptionProfile = ProfileChoice.UseSettings;
        ClearNewChannelSourceChoices();
        ProfileChoicesLoaded = LoadProfileChoicesAsync();
        AddResultSummary = string.Empty;
        AddResultDetails = string.Empty;
        IsAddSubscriptionDialogOpen = true;
    }

    [RelayCommand]
    private void CloseAddSubscriptionDialog()
    {
        if (IsAddingMany || IsAddingChannelSources)
            return;
        IsAddSubscriptionDialogOpen = false;
        AddResultSummary = string.Empty;
        AddResultDetails = string.Empty;
    }

    // ===== Several addresses at once =====

    /// <summary>The addresses pasted into + Add are being added; the dialog shows how far it got.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAddSubscription))]
    private bool _isAddingMany;

    [ObservableProperty]
    private int _addManyDone;

    [ObservableProperty]
    private int _addManyTotal;

    /// <summary>What adding several addresses did, e.g. "12 added, 2 merged into existing channels".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAddResult), nameof(CanAddSubscription), nameof(AddResultText))]
    private string _addResultSummary = string.Empty;

    /// <summary>One line per address.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddResultText))]
    private string _addResultDetails = string.Empty;

    public bool HasAddResult => !string.IsNullOrEmpty(AddResultSummary);

    /// <summary>The add buttons show until the addresses are added; then the result and Close.</summary>
    public bool CanAddSubscription => !IsAddingMany && !IsAddingChannelSources && !HasAddResult;

    /// <summary>What "Copy result" copies: the summary and every line.</summary>
    public string AddResultText => string.IsNullOrEmpty(AddResultDetails)
        ? AddResultSummary
        : AddResultSummary + Environment.NewLine + AddResultDetails;

    [RelayCommand]
    private async Task AddSubscriptionAsync()
    {
        var urls = Channel.ParseUrls(NewSubscriptionUrl);
        if (urls.Count == 0 || !CanAddSubscription)
            return;
        if (urls.Count > 1)
        {
            await AddManySubscriptionsAsync(urls);
            return;
        }

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "AddSubscription", AutoDownload = NewSubscriptionAutoDownload });

        try
        {
            var url = urls[0];
            var sourceKinds = NewChannelSourceKinds;

            // Determine if it's a channel or playlist
            if (SubscriptionUrls.IsPlaylistUrl(url))
            {
                // It's a playlist
                var playlist = _settings == null
                    ? await _subscriptionService.SubscribeToPlaylistAsync(url, NewSubscriptionAutoDownload)
                    : await _subscriptionService.SubscribeToPlaylistAsync(url, NewSubscriptionAutoDownload, SelectedVpnRoute);
                ActiveTab = "Playlists";
                _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.SubscriptionAdded,
                    new { Type = "Playlist", Id = playlist.Id, Name = playlist.Name, AutoDownload = NewSubscriptionAutoDownload });
                await ApplyNewSubscriptionProfileAsync(null, playlist.Id);
            }
            else
            {
                // It's a channel
                var channel = _settings == null
                    ? await _subscriptionService.SubscribeToChannelAsync(url, NewSubscriptionAutoDownload)
                    : await _subscriptionService.SubscribeToChannelAsync(url, NewSubscriptionAutoDownload, SelectedVpnRoute);
                ActiveTab = "Channels";
                _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.SubscriptionAdded,
                    new { Type = "Channel", Id = channel.Id, Name = channel.Name, AutoDownload = NewSubscriptionAutoDownload });
                await ApplyNewSubscriptionProfileAsync(channel.Id, null);
                if (sourceKinds != ChannelSourceKinds.None)
                {
                    // The dialog stays open to show which tabs and playlists were added
                    await AddNewChannelSourcesAsync(channel, sourceKinds);
                    await LoadSubscriptionsAsync();
                    await LoadStatsAsync();
                    return;
                }
            }

            IsAddSubscriptionDialogOpen = false;
            await LoadSubscriptionsAsync();
            await LoadStatsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event: {Event}, Data: {@Data}", LogEvents.SubscriptionAdded,
                new { Url = NewSubscriptionUrl, Success = false, Error = ex.Message });
        }
    }

    /// <summary>
    /// Adds every pasted address at once: new ones are added, ones already in the library are merged or left
    /// alone, and the dialog shows what happened to each.
    /// </summary>
    private async Task AddManySubscriptionsAsync(IReadOnlyList<string> urls)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "AddSubscriptions", Count = urls.Count, AutoDownload = NewSubscriptionAutoDownload });
        IsAddingMany = true;
        AddManyDone = 0;
        AddManyTotal = urls.Count;
        try
        {
            var candidates = Services.Import.SubscriptionListParser.FromUrls(urls);
            var result = await _subscriptionService.AddManyAsync(candidates, NewSubscriptionAutoDownload,
                _settings == null ? null : SelectedVpnRoute, new Progress<int>(done => AddManyDone = done));
            foreach (var line in result.Lines.Where(l => l.Outcome is Models.Import.AddOutcome.Added or Models.Import.AddOutcome.Resubscribed))
                await ApplyNewSubscriptionProfileAsync(line.ChannelId, line.PlaylistId);
            AddResultDetails = result.Details;
            AddResultSummary = result.Summary;
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.SubscriptionAdded,
                new
                {
                    Type = "Many",
                    Count = urls.Count,
                    result.Added,
                    result.Merged,
                    result.Resubscribed,
                    result.AlreadySubscribed,
                    result.Failed,
                    Summary = result.Summary
                });
            await LoadSubscriptionsAsync();
            await LoadStatsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event: {Event}, Data: {@Data}", LogEvents.SubscriptionAdded,
                new { Type = "Many", Count = urls.Count, Success = false, Error = ex.Message });
            AddResultDetails = string.Empty;
            AddResultSummary = Loc.F("Subscriptions.AddingStoppedWhatWasAdded", ex.Message);
        }
        finally
        {
            IsAddingMany = false;
        }
    }

    [RelayCommand]
    private async Task SubscribeLibraryItemAsync(object? row)
    {
        try
        {
            if (row is Channel channel)
                await _subscriptionService.SubscribeToChannelAsync(channel.Url, channel.AutoDownload, channel.VpnRoute);
            else if (row is Playlist playlist)
                await _subscriptionService.SubscribeToPlaylistAsync(playlist.Url, playlist.AutoDownload, playlist.VpnRoute);
            else
                return;

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not subscribe to library item");
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CouldNotSubscribe", ex.Message));
        }
    }

    [RelayCommand]
    private async Task UnsubscribeChannelAsync(Channel? channel)
    {
        if (channel == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "UnsubscribeChannel", ChannelId = channel.Id, ChannelName = channel.Name });

        try
        {
            await _subscriptionService.UnsubscribeFromChannelAsync(channel.Id);
            channel.IsCheckedForRun = false;
            channel.PropertyChanged -= RowChanged;
            Channels.Remove(channel);
            ApplySearchFilter();
            // Rows read before the removal, or swapped in since the row was picked, would bring it back
            await RefreshAsync();
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.SubscriptionRemoved,
                new { Type = "Channel", Id = channel.Id, Name = channel.Name });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event: {Event}, Data: {@Data}", LogEvents.SubscriptionRemoved,
                new { Type = "Channel", Id = channel.Id, Success = false, Error = ex.Message });
        }
    }

    [RelayCommand]
    private async Task UnsubscribePlaylistAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "UnsubscribePlaylist", PlaylistId = playlist.Id, PlaylistName = playlist.Name });

        try
        {
            await _subscriptionService.UnsubscribeFromPlaylistAsync(playlist.Id);
            playlist.IsCheckedForRun = false;
            playlist.PropertyChanged -= RowChanged;
            Playlists.Remove(playlist);
            ApplySearchFilter();
            // Rows read before the removal, or swapped in since the row was picked, would bring it back
            await RefreshAsync();
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.SubscriptionRemoved,
                new { Type = "Playlist", Id = playlist.Id, Name = playlist.Name });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Event: {Event}, Data: {@Data}", LogEvents.SubscriptionRemoved,
                new { Type = "Playlist", Id = playlist.Id, Success = false, Error = ex.Message });
        }
    }

    // Pending "remove from library": one channel or one playlist
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemoveConfirmOpen), nameof(PendingRemovalName), nameof(RemoveConfirmTitle))]
    private object? _pendingRemoval;

    public bool IsRemoveConfirmOpen => PendingRemoval != null;

    public string? PendingRemovalName => PendingRemoval switch
    {
        Channel channel => channel.Name,
        Playlist playlist => playlist.Name,
        _ => null
    };

    public string RemoveConfirmTitle => PendingRemoval is Playlist
        ? Loc.T("Subscriptions.RemovePlaylistFromLibrary")
        : Loc.T("Library.RemoveChannelFromLibrary");

    private SourceRemovalViewModel? _sourceRemoval;
    public SourceRemovalViewModel SourceRemoval => _sourceRemoval ??= new(
        () => DbFactory, _logger, () => AppDownloadFolder, (_, _) => RefreshAsync());

    [RelayCommand]
    private async Task RequestRemoveChannelAsync(Channel? channel)
    {
        if (channel == null)
            return;

        if (_settings?.ConfirmBeforeRemoveChannel != false)
        {
            PendingRemoval = channel;
            return;
        }

        if (_settings.DeleteChannelFilesWithoutAsking)
        {
            await SourceRemoval.RemoveWithoutAskingAsync(channel);
            return;
        }

        _logger.LogInformation("Removing channel from library (confirmation skipped): {ChannelId} {Name}", channel.Id, channel.Name);
        await RemovePendingEntryCoreAsync(channel);
    }

    [RelayCommand]
    private async Task RequestRemovePlaylistAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;

        if (_settings?.ConfirmBeforeRemoveChannel != false)
        {
            PendingRemoval = playlist;
            return;
        }

        if (_settings.DeleteChannelFilesWithoutAsking)
        {
            await SourceRemoval.RemoveWithoutAskingAsync(playlist);
            return;
        }

        _logger.LogInformation("Removing playlist from library (confirmation skipped): {PlaylistId} {Name}", playlist.Id, playlist.Name);
        await RemovePendingEntryCoreAsync(playlist);
    }

    [RelayCommand]
    private void CancelRemove() => PendingRemoval = null;

    /// <summary>
    /// Removes the channel or playlist and its video entries from the library. Files on disk are kept.
    /// </summary>
    [RelayCommand]
    private async Task ConfirmRemoveAsync()
    {
        var pending = PendingRemoval;
        PendingRemoval = null;
        await RemovePendingEntryCoreAsync(pending);
    }

    /// <summary>Removes the channel or playlist and its videos from the database; tests set their own.</summary>
    internal Func<object, Task>? RemoveEntryAsync { get; set; }

    private Task RemoveEntryFromDatabaseAsync(object entry)
    {
        var removal = new LibraryRemoval(
            App.ServiceProvider?.GetService<Microsoft.EntityFrameworkCore.IDbContextFactory<MakeItOfflineDbContext>>() ?? new SimpleDbContextFactory(),
            _logger, RemovedVideoDownloads.LeaveAppQueueAsync);
        return entry is Channel channel ? removal.RemoveChannelAsync(channel.Id) : removal.RemovePlaylistAsync(((Playlist)entry).Id);
    }

    internal async Task RemovePendingEntryCoreAsync(object? pending)
    {
        if (pending == null)
            return;

        var remove = RemoveEntryAsync ?? RemoveEntryFromDatabaseAsync;
        try
        {
            switch (pending)
            {
                case Channel channel:
                    _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
                        new { Action = "RemoveChannelFromLibrary", ChannelId = channel.Id, ChannelName = channel.Name });
                    await remove(channel);
                    // The list may have been read again meanwhile, with other objects for the same rows
                    foreach (var row in Channels.Where(c => c.Id == channel.Id).ToList())
                    {
                        row.IsCheckedForRun = false;
                        row.PropertyChanged -= RowChanged;
                        Channels.Remove(row);
                    }
                    break;
                case Playlist playlist:
                    _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
                        new { Action = "RemovePlaylistFromLibrary", PlaylistId = playlist.Id, PlaylistName = playlist.Name });
                    await remove(playlist);
                    foreach (var row in Playlists.Where(p => p.Id == playlist.Id).ToList())
                    {
                        row.IsCheckedForRun = false;
                        row.PropertyChanged -= RowChanged;
                        Playlists.Remove(row);
                    }
                    break;
                default:
                    return;
            }

            ApplySearchFilter();
            // Reading the list again drops an older read that still has the removed row
            await LoadSubscriptionsAsync();
            await LoadStatsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove {Name} from the library", PendingRemovalName ?? pending.ToString() ?? "");
        }
    }

    // ===== Open in browser / mirror =====

    [RelayCommand]
    private void OpenChannelInBrowser(Channel? channel)
    {
        if (channel == null || string.IsNullOrWhiteSpace(channel.Url))
            return;
        OpenWebUrl(channel.Url, useMirrorExplicitly: false, $"channel '{channel.Name}'");
    }

    [RelayCommand]
    private void OpenChannelInMirror(Channel? channel)
    {
        if (channel == null || string.IsNullOrWhiteSpace(channel.Url))
            return;
        OpenWebUrl(channel.Url, useMirrorExplicitly: true, $"channel '{channel.Name}'");
    }

    [RelayCommand]
    private void OpenPlaylistInBrowser(Playlist? playlist)
    {
        if (playlist == null || string.IsNullOrWhiteSpace(playlist.Url))
            return;
        OpenWebUrl(playlist.Url, useMirrorExplicitly: false, $"playlist '{playlist.Name}'");
    }

    [RelayCommand]
    private void OpenPlaylistInMirror(Playlist? playlist)
    {
        if (playlist == null || string.IsNullOrWhiteSpace(playlist.Url))
            return;
        OpenWebUrl(playlist.Url, useMirrorExplicitly: true, $"playlist '{playlist.Name}'");
    }

    private void OpenWebUrl(string url, bool useMirrorExplicitly, string label)
    {
        var targetUrl = useMirrorExplicitly
            ? _mirrorService?.TryGetMirrorUrl(url)
            : (_mirrorService?.ResolveBrowserUrl(url) ?? url);

        if (string.IsNullOrWhiteSpace(targetUrl)
            || !Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            _logger.LogWarning("Could not open {Label} URL (explicitMirror={ExplicitMirror}): {Url}",
                label, useMirrorExplicitly, url);
            return;
        }

        try
        {
            SystemShell.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });
            _logger.LogInformation("Opened {Label} in browser: {TargetUrl} (Original: {OriginalUrl}, ExplicitMirror={ExplicitMirror})",
                label, uri.AbsoluteUri, url, useMirrorExplicitly);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open {Label} URL: {Url}", label, targetUrl);
        }
    }

    // ===== Folders =====

    /// <summary>Opens the folder the channel's videos are downloaded into.</summary>
    [RelayCommand]
    private async Task OpenChannelFolderAsync(Channel? channel)
    {
        if (channel == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "OpenChannelFolder", ChannelId = channel.Id, ChannelName = channel.Name });
        var folder = channel.DownloadFolder;
        if (string.IsNullOrWhiteSpace(folder))
        {
            // The folder its next download would get, saved to the channel like a download does
            folder = await new VideoRepository(DbFactory).GetChannelFolderAsync(
                channel.Id, AppDownloadFolder, Services.Import.TartubeLocator.FindDataDirectory());
            channel.DownloadFolder = folder;
        }

        OpenFolder(folder ?? AppDownloadFolder, channel.Name);
    }

    /// <summary>Opens the folder the playlist's videos are downloaded into.</summary>
    [RelayCommand]
    private async Task OpenPlaylistFolderAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "OpenPlaylistFolder", PlaylistId = playlist.Id, PlaylistName = playlist.Name });
        var folder = playlist.DownloadFolder;
        if (string.IsNullOrWhiteSpace(folder) && playlist.ChannelId is int channelId)
            folder = await new VideoRepository(DbFactory).GetChannelFolderAsync(
                channelId, AppDownloadFolder, Services.Import.TartubeLocator.FindDataDirectory());
        OpenFolder(folder ?? AppDownloadFolder, playlist.Name);
    }

    /// <summary>
    /// Opens the library folder: the one the channels' folders are in (Tartube's data folder for an imported
    /// library), or the app's download folder when there is none.
    /// </summary>
    [RelayCommand]
    private void OpenLibraryFolder()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "OpenLibraryFolder" });
        OpenFolder(LibraryFolder(Channels.Select(c => c.DownloadFolder), AppDownloadFolder,
            Services.Import.TartubeLocator.FindDataDirectory()), "Library");
    }

    /// <summary>The folder most channel folders are in, outside the app's own folder; else Tartube's; else the app's.</summary>
    internal static string LibraryFolder(IEnumerable<string?> channelFolders, string appFolder, string? tartubeFolder) =>
        LibraryFolderRepair.PickLibraryRoot(channelFolders
            .Where(f => !string.IsNullOrWhiteSpace(f) && !LibraryFolderRepair.IsInside(f!, appFolder))
            .Select(f => f!))
        ?? tartubeFolder
        ?? appFolder;

    /// <summary>
    /// The folder to open: the given one, or when it does not exist yet (nothing downloaded there), the
    /// nearest folder above it that does. Null when not even its drive is there.
    /// </summary>
    internal static string? ExistingFolder(string folder)
    {
        var current = folder;
        while (!string.IsNullOrEmpty(current) && !System.IO.Directory.Exists(current))
            current = System.IO.Path.GetDirectoryName(System.IO.Path.TrimEndingDirectorySeparator(current));
        return string.IsNullOrEmpty(current) ? null : current;
    }

    private void OpenFolder(string folder, string what)
    {
        var existing = ExistingFolder(folder);
        if (existing == null)
        {
            _logger.LogWarning("Folder of {What} is not available: {Folder}", what, folder);
            _ = ShowCheckStatusAsync($"{folder} is not available. Is its drive connected?", 5000);
            return;
        }

        try
        {
            SystemShell.Start(new System.Diagnostics.ProcessStartInfo { FileName = existing, UseShellExecute = true });
            _logger.LogInformation("Opened folder of {What}: {Folder}", what, existing);
            if (!string.Equals(existing, folder, StringComparison.OrdinalIgnoreCase))
                _ = ShowCheckStatusAsync($"{folder} does not exist yet; opened {existing}", 5000);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not open folder {Folder}", existing);
            _ = ShowCheckStatusAsync(Loc.F("Library.CouldNotOpen", existing, ex.Message), 5000);
        }
    }

    // ===== Misplaced videos =====

    /// <summary>The videos found in the app's own download folder; the move dialog is open while set.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMoveVideosOpen), nameof(MoveVideosTotal))]
    private IReadOnlyList<MisplacedVideo>? _misplacedVideos;

    [ObservableProperty]
    private string _moveVideosSummary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoveVideosResult), nameof(CanMoveVideos))]
    private string _moveVideosResult = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMoveVideos))]
    private bool _isMovingVideos;

    [ObservableProperty]
    private int _moveVideosDone;

    public bool IsMoveVideosOpen => MisplacedVideos != null;
    public bool HasMoveVideosResult => !string.IsNullOrEmpty(MoveVideosResult);
    public bool CanMoveVideos => !IsMovingVideos && !HasMoveVideosResult;

    private string AppDownloadFolder => DownloadService.AppDownloadFolder(_settings);

    private static Microsoft.EntityFrameworkCore.IDbContextFactory<MakeItOfflineDbContext> DbFactory =>
        App.ServiceProvider?.GetService<Microsoft.EntityFrameworkCore.IDbContextFactory<MakeItOfflineDbContext>>() ?? new SimpleDbContextFactory();

    private MisplacedVideoMover CreateMover() => new(DbFactory, _logger);

    /// <summary>Lists every channel's videos that were downloaded into the app's folder instead of the channel's folder.</summary>
    [RelayCommand]
    private Task FindMisplacedVideosAsync() => FindMisplacedAsync(null);

    /// <summary>Lists this channel's videos that were downloaded into the app's folder instead of its folder.</summary>
    [RelayCommand]
    private Task FindMisplacedChannelVideosAsync(Channel? channel) =>
        channel == null ? Task.CompletedTask : FindMisplacedAsync(channel);

    private async Task FindMisplacedAsync(Channel? channel)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "FindMisplacedVideos", ChannelId = channel?.Id, ChannelName = channel?.Name });
        var appFolder = AppDownloadFolder;
        try
        {
            var mover = CreateMover();
            var found = await Task.Run(() => mover.FindAsync(appFolder, Services.Import.TartubeLocator.FindDataDirectory(), channel?.Id));
            var leftovers = await Task.Run(() => mover.FindLeftoversAsync(appFolder, channel?.Id));
            if (found.Count == 0 && leftovers.Count == 0)
            {
                _ = ShowCheckStatusAsync(channel == null
                    ? Loc.T("Subscriptions.NothingToMoveEveryChannel")
                    : Loc.F("Subscriptions.NothingToMoveFor", channel.DisplayName), 4000);
                return;
            }

            _leftovers = leftovers;
            MoveVideosSummary = DescribeMisplaced(found, appFolder, leftovers.Count);
            MoveVideosResult = string.Empty;
            MoveVideosDone = 0;
            MisplacedVideos = found;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not look for misplaced videos in {Folder}", appFolder);
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CouldNotLookForVideos", ex.Message), 5000);
        }
    }

    internal static string DescribeMisplaced(IReadOnlyList<MisplacedVideo> videos, string appFolder, int leftoverFiles = 0)
    {
        var lines = new List<string>();
        if (videos.Count > 0)
        {
            var channels = videos.GroupBy(v => (v.ChannelName, v.TargetFolder))
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key.ChannelName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            lines.Add($"{videos.Count} video(s) of {channels.Count} channel(s) are in {appFolder}. They move to:");
            lines.AddRange(channels.Take(15).Select(g => $"• {g.Key.ChannelName} → {g.Key.TargetFolder} ({g.Count()})"));
            if (channels.Count > 15)
                lines.Add($"…and {channels.Count - 15} more channel(s)");
            lines.Add(Loc.T("Subscriptions.ThumbnailsInfoFilesAndSubtitles"));
        }

        if (leftoverFiles > 0)
            lines.Add($"{leftoverFiles} thumbnail, subtitle and info file(s) in {appFolder} belong to videos already in their folders. They move next to their videos.");
        lines.Add(Loc.T("Subscriptions.TheLibraryKeepsTrackOf"));
        return string.Join(Environment.NewLine, lines);
    }

    private IReadOnlyList<LeftoverFile> _leftovers = Array.Empty<LeftoverFile>();

    /// <summary>How many steps the move takes: each video and each left-behind file.</summary>
    public int MoveVideosTotal => (MisplacedVideos?.Count ?? 0) + _leftovers.Count;

    /// <summary>Moves the listed videos into their channels' folders.</summary>
    [RelayCommand]
    private async Task ConfirmMoveVideosAsync()
    {
        var videos = MisplacedVideos;
        if (videos == null || !CanMoveVideos)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "MoveMisplacedVideos", Count = videos.Count });
        IsMovingVideos = true;
        var appFolder = AppDownloadFolder;
        try
        {
            var progress = new Progress<int>(done => MoveVideosDone = done);
            var leftovers = _leftovers;
            var result = await Task.Run(() => CreateMover().MoveAsync(videos, appFolder, progress, default, leftovers));
            var lines = new List<string>();
            if (videos.Count > 0)
                lines.Add(Loc.F("Subscriptions.MovedOfVideoS", result.Moved, videos.Count));
            if (leftovers.Count > 0)
                lines.Add(Loc.F("Subscriptions.MovedOfThumbnailSubtitleAnd", result.FilesMoved, leftovers.Count));
            if (result.Skipped.Count > 0)
            {
                lines.Add($"{result.Skipped.Count} stayed where they are:");
                lines.AddRange(result.Skipped.Select(reason => "• " + reason));
            }

            MoveVideosResult = string.Join(Environment.NewLine, lines);
            await LoadSubscriptionsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Moving misplaced videos failed");
            MoveVideosResult = Loc.F("Subscriptions.MovingStopped", ex.Message);
        }
        finally
        {
            IsMovingVideos = false;
        }
    }

    [RelayCommand]
    private void CloseMoveVideos()
    {
        if (IsMovingVideos)
            return;
        MisplacedVideos = null;
        _leftovers = Array.Empty<LeftoverFile>();
        MoveVideosResult = string.Empty;
    }

    // ===== Download profile of a channel or playlist =====

    /// <summary>"Use settings (no profile)" and every profile, for + Add and the profile dialog.</summary>
    [ObservableProperty]
    private List<ProfileChoice> _availableProfiles = [ProfileChoice.UseSettings];

    /// <summary>The profile chosen in + Add.</summary>
    [ObservableProperty]
    private ProfileChoice? _newSubscriptionProfile = ProfileChoice.UseSettings;

    /// <summary>Done when the profile pickers have their entries.</summary>
    internal Task ProfileChoicesLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>The channel or playlist whose profile is being chosen; the dialog is open while set.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditProfileOpen), nameof(EditingProfileName))]
    private object? _editingProfileOf;

    [ObservableProperty]
    private ProfileChoice? _editingProfileChoice;

    [ObservableProperty]
    private string _editProfileError = string.Empty;

    /// <summary>Whether the channel or playlist in the profile dialog names files its own way.</summary>
    [ObservableProperty]
    private bool _editingUsesOwnFileNames;

    /// <summary>Its own file names, used before its profile's and Settings' when <see cref="EditingUsesOwnFileNames"/> is on.</summary>
    public FileNameRulesEditorViewModel EditingFileNames { get; } = new();

    public bool IsEditProfileOpen => EditingProfileOf != null;

    public string EditingProfileName => EditingProfileOf switch
    {
        Channel channel => channel.Name ?? channel.Url,
        Playlist playlist => playlist.Name ?? playlist.Url,
        _ => string.Empty
    };

    /// <summary>Profiles are read each time a picker opens, so profiles made in Settings show without a restart.</summary>
    private async Task LoadProfileChoicesAsync()
    {
        AvailableProfiles = await ProfileChoice.LoadAsync(_profilesService, _logger);
    }

    /// <summary>Opens the profile dialog for a channel or a playlist, with its profile selected.</summary>
    [RelayCommand]
    private async Task EditProfileAsync(object? subscription)
    {
        var (id, name, profileId, fileNames) = subscription switch
        {
            Channel channel => (channel.Id, channel.Name, channel.DownloadProfileId, channel.FileNameRules),
            Playlist playlist => (playlist.Id, playlist.Name, playlist.DownloadProfileId, playlist.FileNameRules),
            _ => (0, null, null, null)
        };
        if (id == 0)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "EditDownloadProfile", Type = subscription!.GetType().Name, Id = id, Name = name, ProfileId = profileId });
        await (ProfileChoicesLoaded = LoadProfileChoicesAsync());
        EditingProfileChoice = AvailableProfiles.FirstOrDefault(c => c.Id == profileId) ?? ProfileChoice.UseSettings;
        EditingUsesOwnFileNames = fileNames != null;
        EditingFileNames.Load(fileNames);
        EditProfileError = profileId != null && EditingProfileChoice.Id == null
            ? Loc.T("Subscriptions.ItsProfileNoLongerExists")
            : string.Empty;
        EditingProfileOf = subscription;
    }

    /// <summary>Raised to open the profile editor for the chosen profile, or for a new one (null).</summary>
    public event Action<int?>? ProfileEditorRequested;

    /// <summary>Edit profile… beside the list; without a chosen profile it makes a new one.</summary>
    [RelayCommand]
    private void OpenProfileEditor() => ProfileEditorRequested?.Invoke(EditingProfileChoice?.Id);

    /// <summary>A profile was saved in the editor: while the profile dialog is open, it is in the list and chosen.</summary>
    public async Task ProfileSavedAsync(DownloadProfile saved)
    {
        if (!IsEditProfileOpen)
            return;
        await (ProfileChoicesLoaded = LoadProfileChoicesAsync());
        EditingProfileChoice = AvailableProfiles.FirstOrDefault(c => c.Id == saved.Id) ?? EditingProfileChoice;
        EditProfileError = string.Empty;
    }

    [RelayCommand]
    private void CancelEditProfile()
    {
        _logger.LogInformation("Download profile dialog closed without saving: {Name}", EditingProfileName);
        EditingProfileOf = null;
        EditProfileError = string.Empty;
    }

    /// <summary>
    /// Saves the chosen profile. Videos queued from now on (by a check, Download All or auto-download) use it;
    /// videos already in the queue keep what they had.
    /// </summary>
    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        var subscription = EditingProfileOf;
        if (subscription == null)
            return;

        var choice = EditingProfileChoice ?? ProfileChoice.UseSettings;
        var fileNames = EditingUsesOwnFileNames ? EditingFileNames.ToRules() : null;
        if (fileNames != null && FileNameTemplate.ValidateRules(fileNames) is { } fileNamesProblem)
        {
            EditProfileError = fileNamesProblem;
            _logger.LogWarning("Download profile not saved for {Name}: {Error}", EditingProfileName, fileNamesProblem);
            return;
        }

        try
        {
            if (subscription is Channel channel)
            {
                await _subscriptionService.SetChannelDownloadProfileAsync(channel.Id, choice.Id);
                await _subscriptionService.SetChannelFileNamesAsync(channel.Id, fileNames);
            }
            else if (subscription is Playlist playlist)
            {
                await _subscriptionService.SetPlaylistDownloadProfileAsync(playlist.Id, choice.Id);
                await _subscriptionService.SetPlaylistFileNamesAsync(playlist.Id, fileNames);
            }

            var name = EditingProfileName;
            EditingProfileOf = null;
            EditProfileError = string.Empty;
            await LoadSubscriptionsAsync();
            _ = ShowCheckStatusAsync($"{name}: {(choice.Id == null ? "follows Settings" : $"profile {choice.Name}")}");
        }
        catch (ArgumentException ex)
        {
            EditProfileError = ex.Message.Split(" (Parameter")[0];
            _logger.LogWarning("Download profile not saved for {Name}: {Error}", EditingProfileName, EditProfileError);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving the download profile of {Name}", EditingProfileName);
            EditProfileError = Loc.F("DownloadRules.CouldNotSave", ex.Message);
        }
    }

    /// <summary>The profile chosen in + Add, for a channel or playlist that was just added.</summary>
    private async Task ApplyNewSubscriptionProfileAsync(int? channelId, int? playlistId)
    {
        if (NewSubscriptionProfile?.Id is not int profileId)
            return;

        try
        {
            if (channelId is int channel)
                await _subscriptionService.SetChannelDownloadProfileAsync(channel, profileId);
            else if (playlistId is int playlist)
                await _subscriptionService.SetPlaylistDownloadProfileAsync(playlist, profileId);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            _logger.LogWarning("The profile {Profile} was not set on the new subscription: {Error}", NewSubscriptionProfile.Name, ex.Message);
        }
    }

    // ===== Channel / Playlist download folder =====

    /// <summary>The channel or playlist whose download folder is being edited; the dialog is open while set.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditDownloadFolderOpen))]
    [NotifyPropertyChangedFor(nameof(EditingDownloadFolderName))]
    private object? _editingDownloadFolderOf;

    [ObservableProperty]
    private string _editDownloadFolderPath = string.Empty;

    [ObservableProperty]
    private string _editDownloadFolderError = string.Empty;

    public bool IsEditDownloadFolderOpen => EditingDownloadFolderOf != null;

    public string EditingDownloadFolderName => EditingDownloadFolderOf switch
    {
        Channel channel => channel.DisplayName,
        Playlist playlist => playlist.DisplayName,
        _ => string.Empty
    };

    [RelayCommand]
    private void EditDownloadFolder(object? subscription)
    {
        var (id, name, folder) = subscription switch
        {
            Channel channel => (channel.Id, channel.Name, channel.DownloadFolder),
            Playlist playlist => (playlist.Id, playlist.Name, playlist.DownloadFolder),
            _ => (0, null, null)
        };
        if (id == 0)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "EditDownloadFolder", Type = subscription!.GetType().Name, Id = id, Name = name, Folder = folder });
        EditDownloadFolderPath = folder ?? string.Empty;
        EditDownloadFolderError = string.Empty;
        EditingDownloadFolderOf = subscription;
    }

    [RelayCommand]
    private void ClearDownloadFolder()
    {
        EditDownloadFolderPath = string.Empty;
        EditDownloadFolderError = string.Empty;
    }

    [RelayCommand]
    private void CancelEditDownloadFolder()
    {
        _logger.LogInformation("Download folder dialog closed without saving: {Name}", EditingDownloadFolderName);
        EditingDownloadFolderOf = null;
        EditDownloadFolderError = string.Empty;
    }

    [RelayCommand]
    private async Task SaveDownloadFolderAsync()
    {
        var subscription = EditingDownloadFolderOf;
        if (subscription == null)
            return;

        var raw = EditDownloadFolderPath;
        try
        {
            if (subscription is Channel channel)
                await _subscriptionService.SetChannelDownloadFolderAsync(channel.Id, raw);
            else if (subscription is Playlist playlist)
                await _subscriptionService.SetPlaylistDownloadFolderAsync(playlist.Id, raw);

            var name = EditingDownloadFolderName;
            var savedLabel = string.IsNullOrWhiteSpace(raw) ? "default library folder" : raw.Trim();
            EditingDownloadFolderOf = null;
            EditDownloadFolderError = string.Empty;
            await LoadSubscriptionsAsync();
            _ = ShowCheckStatusAsync($"{name}: folder set to {savedLabel}");
        }
        catch (ArgumentException ex)
        {
            EditDownloadFolderError = ex.Message.Split(" (Parameter")[0];
            _logger.LogWarning("Download folder not saved for {Name}: {Error}", EditingDownloadFolderName, EditDownloadFolderError);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving download folder of {Name}", EditingDownloadFolderName);
            EditDownloadFolderError = Loc.F("DownloadRules.CouldNotSave", ex.Message);
        }
    }

    // ===== Channel / Playlist VPN route & Copy URL =====

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditVpnRouteOpen))]
    [NotifyPropertyChangedFor(nameof(EditingVpnRouteName))]
    private object? _editingVpnRouteOf;

    [ObservableProperty]
    private string _editingVpnRouteChoice = VpnRoutes.Default;

    [ObservableProperty]
    private string _editVpnRouteError = string.Empty;

    public bool IsEditVpnRouteOpen => EditingVpnRouteOf != null;

    public string EditingVpnRouteName => EditingVpnRouteOf switch
    {
        Channel channel => channel.DisplayName,
        Playlist playlist => playlist.DisplayName,
        _ => string.Empty
    };

    [RelayCommand]
    private void EditVpnRoute(object? subscription)
    {
        var (id, name, route) = subscription switch
        {
            Channel channel => (channel.Id, channel.Name, channel.VpnRoute),
            Playlist playlist => (playlist.Id, playlist.Name, playlist.VpnRoute),
            _ => (0, null, null)
        };
        if (id == 0)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "EditVpnRoute", Type = subscription!.GetType().Name, Id = id, Name = name, CurrentRoute = route });

        OnPropertyChanged(nameof(AvailableVpnRoutes));
        EditingVpnRouteChoice = string.IsNullOrWhiteSpace(route) ? VpnRoutes.Default : route;
        EditVpnRouteError = string.Empty;
        EditingVpnRouteOf = subscription;
    }

    [RelayCommand]
    private void CancelEditVpnRoute()
    {
        _logger.LogInformation("VPN route dialog closed without saving: {Name}", EditingVpnRouteName);
        EditingVpnRouteOf = null;
        EditVpnRouteError = string.Empty;
    }

    [RelayCommand]
    private async Task SaveVpnRouteAsync()
    {
        var subscription = EditingVpnRouteOf;
        if (subscription == null)
            return;

        var selected = VpnRoutes.Selection(EditingVpnRouteChoice);
        try
        {
            if (subscription is Channel channel)
                await _subscriptionService.SetChannelVpnRouteAsync(channel.Id, selected);
            else if (subscription is Playlist playlist)
                await _subscriptionService.SetPlaylistVpnRouteAsync(playlist.Id, selected);

            var name = EditingVpnRouteName;
            EditingVpnRouteOf = null;
            EditVpnRouteError = string.Empty;
            await LoadSubscriptionsAsync();
            _ = ShowCheckStatusAsync($"{name}: VPN route set to {selected ?? VpnRoutes.Default}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving VPN route of {Name}", EditingVpnRouteName);
            EditVpnRouteError = Loc.F("DownloadRules.CouldNotSave", ex.Message);
        }
    }

    [RelayCommand]
    private async Task CopySubscriptionUrlAsync(object? subscription)
    {
        var (url, name, type) = subscription switch
        {
            Channel channel => (channel.Url, channel.Name, "Channel"),
            Playlist playlist => (playlist.Url, playlist.Name, "Playlist"),
            _ => (null, null, null)
        };

        if (string.IsNullOrWhiteSpace(url))
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "CopySubscriptionUrl", Type = type, Name = name, Url = url });

        if (await CopyTextAsync(url))
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.CopiedURLFor", name));
    }

    // ===== Channel addresses =====

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditPlaylistUrlOpen))]
    private Playlist? _editingUrlPlaylist;

    public bool IsEditPlaylistUrlOpen => EditingUrlPlaylist != null;

    [RelayCommand]
    private void EditPlaylistUrl(Playlist? playlist)
    {
        if (playlist == null)
            return;

        EditUrlsText = playlist.Url;
        EditUrlsError = string.Empty;
        EditFeed(playlist.FeedUrl, LivestreamFeedReader.DefaultFeed(playlist));
        EditingUrlPlaylist = playlist;
    }

    [RelayCommand]
    private void CancelEditPlaylistUrl()
    {
        EditingUrlPlaylist = null;
        EditUrlsError = string.Empty;
    }

    [RelayCommand]
    private async Task SavePlaylistUrlAsync()
    {
        if (EditingUrlPlaylist is not { } playlist)
            return;

        try
        {
            var address = EditUrlsText.Trim();
            await _subscriptionService.SetPlaylistFeedAsync(playlist.Id, EditedFeed);
            await _subscriptionService.UpdatePlaylistUrlAsync(playlist.Id, address);
            playlist.Url = address;
            playlist.PlaylistId = SubscriptionUrls.PlaylistIdOf(address);
            CancelEditPlaylistUrl();
            await LoadSubscriptionsAsync();
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.PlaylistUrlSaved", playlist.DisplayName));
        }
        catch (ArgumentException ex)
        {
            EditUrlsError = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the URL of PlaylistId={PlaylistId}", playlist.Id);
            EditUrlsError = Loc.F("DownloadRules.CouldNotSave", ex.Message);
        }
    }

    /// <summary>The feed read for new livestreams, in the dialog that edits the addresses.</summary>
    [ObservableProperty]
    private string _editFeedText = string.Empty;

    private string _defaultFeed = string.Empty;

    /// <summary>The feed to save; null while it is the site's own, so that it follows a changed address.</summary>
    private string? EditedFeed => string.Equals(EditFeedText.Trim(), _defaultFeed, StringComparison.OrdinalIgnoreCase) ? null : EditFeedText;

    private void EditFeed(string? feed, string? defaultFeed)
    {
        _defaultFeed = defaultFeed ?? string.Empty;
        EditFeedText = feed ?? _defaultFeed;
    }

    [RelayCommand]
    private void ResetEditedFeed() => EditFeedText = _defaultFeed;

    [RelayCommand]
    private void OpenEditedFeed()
    {
        var address = EditFeedText.Trim();
        if (!SubscriptionUrls.IsWebAddress(address))
        {
            EditUrlsError = Loc.T("Subscriptions.EnterFeedUrl");
            return;
        }

        try
        {
            _logger.LogInformation("Feed opened in the browser: {Url}", address);
            SystemShell.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not open the feed {Url}", address);
            EditUrlsError = ex.Message;
        }
    }

    /// <summary>The channel whose addresses are being edited; the dialog is open while set.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditUrlsOpen))]
    private Channel? _editingUrlsChannel;

    /// <summary>The addresses being edited, one per line; the first is the main one.</summary>
    [ObservableProperty]
    private string _editUrlsText = string.Empty;

    [ObservableProperty]
    private string _editUrlsError = string.Empty;

    public bool IsEditUrlsOpen => EditingUrlsChannel != null;

    [RelayCommand]
    private void EditChannelUrls(Channel? channel)
    {
        if (channel == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "EditChannelUrls", ChannelId = channel.Id, ChannelName = channel.Name });
        EditUrlsText = string.Join(Environment.NewLine, channel.AllUrls);
        EditUrlsError = string.Empty;
        EditFeed(channel.FeedUrl, LivestreamFeedReader.DefaultFeed(channel));
        EditingUrlsChannel = channel;
    }

    [RelayCommand]
    private void CancelEditChannelUrls()
    {
        EditingUrlsChannel = null;
        EditUrlsError = string.Empty;
    }

    /// <summary>
    /// Saves the edited addresses of the channel. Its next check reads all of them.
    /// </summary>
    [RelayCommand]
    private async Task SaveChannelUrlsAsync()
    {
        var channel = EditingUrlsChannel;
        if (channel == null)
            return;

        try
        {
            await _subscriptionService.SetChannelFeedAsync(channel.Id, EditedFeed);
            var saved = await _subscriptionService.UpdateChannelUrlsAsync(channel.Id, Channel.ParseUrls(EditUrlsText));
            EditingUrlsChannel = null;
            EditUrlsError = string.Empty;
            await LoadSubscriptionsAsync();
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.AddressesSaved", saved.DisplayName, saved.AllUrls.Count));
        }
        catch (ArgumentException ex)
        {
            EditUrlsError = ex.Message.Split(" (Parameter")[0];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving the addresses of channel {ChannelId}", channel.Id);
            EditUrlsError = Loc.F("DownloadRules.CouldNotSave", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ToggleChannelAutoDownloadAsync(Channel? channel)
    {
        if (channel == null)
            return;

        try
        {
            channel.AutoDownload = !channel.AutoDownload;
            await _subscriptionService.UpdateChannelSettingsAsync(channel.Id, channel.AutoDownload);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating channel settings: {ChannelId}", channel.Id);
        }
    }

    [RelayCommand]
    private async Task ToggleChannelFavoriteAsync(Channel? channel)
    {
        if (channel == null)
            return;

        var next = !channel.IsFavorite;
        try
        {
            var factory = App.ServiceProvider?.GetService<Microsoft.EntityFrameworkCore.IDbContextFactory<MakeItOfflineDbContext>>()
                          ?? new SimpleDbContextFactory();
            await using var context = await factory.CreateDbContextAsync();
            await context.Channels
                .Where(c => c.Id == channel.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(c => c.IsFavorite, next));

            channel.IsFavorite = next;
            _logger.LogInformation("Channel favourite toggled: ChannelId={ChannelId}, Name={Name}, IsFavorite={IsFavorite}",
                channel.Id, channel.Name, next);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to update favourite state for channel {ChannelId}", channel.Id);
        }
    }

    [RelayCommand]
    private async Task TogglePlaylistAutoDownloadAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;

        try
        {
            playlist.AutoDownload = !playlist.AutoDownload;
            await _subscriptionService.UpdatePlaylistSettingsAsync(playlist.Id, playlist.AutoDownload);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating playlist settings: {PlaylistId}", playlist.Id);
        }
    }


    [ObservableProperty]
    private bool _isCheckingChannel = false;

    [ObservableProperty]
    private int? _checkingChannelId = null;

    [ObservableProperty]
    private bool _isCheckingPlaylist = false;

    [ObservableProperty]
    private int? _checkingPlaylistId = null;


    [ObservableProperty]
    private bool _isChannelDetailsOpen = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsProfile))]
    private Channel? _detailsChannel = null;

    [ObservableProperty]
    private ChannelStatistics? _detailsStats = null;

    /// <summary>The download history graph of the channel in the details panel; read when its tab is opened.</summary>
    [ObservableProperty]
    private DownloadHistoryViewModel? _detailsHistory = null;

    /// <summary>Reads the download history of a channel; the app's own, or the one a test gives.</summary>
    internal IDownloadHistoryService? HistoryService
    {
        get => _historyService ??= App.ServiceProvider?.GetService<IDownloadHistoryService>();
        set => _historyService = value;
    }

    private IDownloadHistoryService? _historyService;

    [ObservableProperty]
    private bool _isRefreshingAvatar = false;

    /// <summary>The details panel's "Profile: …" line.</summary>
    public string DetailsProfile => DetailsChannel?.DownloadProfile is { } profile
        ? Loc.F("Subscriptions.Profile", profile.Name)
        : Loc.T("Subscriptions.ProfileNoneFollowsSettings");

    [ObservableProperty]
    private ObservableCollection<Video> _channelVideos = new();

    [ObservableProperty]
    private string _checkStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _isCheckStatusVisible = false;

    // Event to navigate to library filtered by channel/playlist
    public event Action<int, string>? NavigateToChannelVideos;
    public event Action<int, string>? NavigateToPlaylistVideos;

    [RelayCommand]
    private async Task CheckChannelForVideosAsync(Channel? channel)
    {
        if (channel == null || IsCheckingChannel)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "CheckChannel", ChannelId = channel.Id, ChannelName = channel.Name });

        IsCheckingChannel = true;
        CheckingChannelId = channel.Id;
        try
        {
            await RunChannelCheckAsync(channel, _rowChecks.Token);
            await LoadSubscriptionsAsync();
            await LoadStatsAsync();
        }
        finally
        {
            IsCheckingChannel = false;
            CheckingChannelId = null;
        }
    }

    /// <summary>
    /// A run of checks, and of downloads when <paramref name="downloads"/>, whose limits of Settings count over all of it;
    /// null without limits. It must be completed.
    /// </summary>
    private LimitedRun? StartLimitedRun(bool downloads)
    {
        var limits = _settings == null ? BatchLimits.None : BatchLimits.FromSettings(_settings);
        return limits.IsOff ? null : new LimitedRun(limits, downloads);
    }

    /// <summary>
    /// Checks one channel as its own operation, with its live output in a terminal and a download button for what it finds.
    /// </summary>
    /// <returns>The number of videos found that are not downloaded.</returns>
    private async Task<int> RunChannelCheckAsync(Channel channel, CancellationToken cancellationToken = default) =>
        (await RunChannelCheckForRunAsync(channel, cancellationToken)).Result.NewVideos.Count;

    private Task<ChannelCheckRun> RunChannelCheckForRunAsync(Channel channel, CancellationToken cancellationToken = default,
        CheckTrigger trigger = CheckTrigger.User, LimitedRun? limited = null) =>
        limited != null
            ? _checkRunner.CheckChannelAsync(channel.Id, trigger, limited, cancellationToken)
            : cancellationToken.CanBeCanceled
            ? _checkRunner.CheckChannelAsync(channel.Id, trigger, cancellationToken)
            : _checkRunner.CheckChannelAsync(channel.Id, trigger);

    /// <summary>
    /// Download Selected: queues what one check found, on its route. With limits in Settings, everything the run queues is
    /// one batch. Nothing is queued for a channel or playlist with "Don't download" on.
    /// </summary>
    /// <returns>How many videos were queued.</returns>
    private async Task<int> QueueFoundAsync(FoundVideoQueuer queuer, ChannelCheckRun run, Channel? channel, Playlist? playlist, LimitedRun? limited)
    {
        var name = channel?.Name ?? playlist?.Name ?? "(unknown)";
        if (!run.Result.Success || run.Operation.FoundVideos.Count == 0)
            return 0;
        if (channel?.DontDownload == true || playlist?.DontDownload == true)
        {
            _logger.LogInformation("Download Selected does not queue the {Found} new video(s) of {Name}: Don't download is on",
                run.Operation.FoundVideos.Count, name);
            return 0;
        }

        try
        {
            var queued = await queuer.QueueFoundAsync(run.Operation, null, run: limited);
            _logger.LogInformation("Download Selected queued {Queued} of {Total} video(s) of {Name}", queued.Added, queued.Total, name);
            return queued.Added;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Download Selected could not queue the new videos of {Name}", name);
            return 0;
        }
    }

    [RelayCommand]
    private async Task CheckPlaylistForVideosAsync(Playlist? playlist)
    {
        if (playlist == null || IsCheckingPlaylist)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "CheckPlaylist", PlaylistId = playlist.Id, PlaylistName = playlist.Name });

        IsCheckingPlaylist = true;
        CheckingPlaylistId = playlist.Id;
        try
        {
            await RunPlaylistCheckAsync(playlist, _rowChecks.Token);
            await LoadSubscriptionsAsync();
            await LoadStatsAsync();
        }
        finally
        {
            IsCheckingPlaylist = false;
            CheckingPlaylistId = null;
        }
    }

    /// <summary>
    /// Checks one playlist as its own operation, with its live output in a terminal and a download button for what it finds.
    /// </summary>
    /// <returns>The number of videos found that are not downloaded.</returns>
    private async Task<int> RunPlaylistCheckAsync(Playlist playlist, CancellationToken cancellationToken = default) =>
        (await RunPlaylistCheckForRunAsync(playlist, cancellationToken)).Result.NewVideos.Count;

    private Task<ChannelCheckRun> RunPlaylistCheckForRunAsync(Playlist playlist, CancellationToken cancellationToken = default,
        CheckTrigger trigger = CheckTrigger.User, LimitedRun? limited = null) =>
        limited != null
            ? _checkRunner.CheckPlaylistAsync(playlist.Id, trigger, limited, cancellationToken)
            : cancellationToken.CanBeCanceled
            ? _checkRunner.CheckPlaylistAsync(playlist.Id, trigger, cancellationToken)
            : _checkRunner.CheckPlaylistAsync(playlist.Id, trigger);

    /// <summary>Opens the Schedules tab with a new schedule for this channel.</summary>
    [RelayCommand]
    private async Task ScheduleChannelAsync(Channel? channel)
    {
        if (channel == null || Schedules == null)
            return;

        SelectedTabIndex = SchedulesTab;
        await Schedules.ShowAddForChannelAsync(channel);
    }

    [RelayCommand]
    private void ViewChannelVideos(Channel? channel)
    {
        if (channel == null)
            return;

        // The Library hosts the same details panel: close it so it does not cover the videos it leads to
        if (IsChannelDetailsOpen)
            CloseChannelDetails();

        NavigateToChannelVideos?.Invoke(channel.Id, channel.Name ?? "Channel");
    }

    [RelayCommand]
    private void ViewPlaylistVideos(Playlist? playlist)
    {
        if (playlist == null)
            return;

        // The Library hosts the playlist's details panel too: close it so it does not cover the videos
        PlaylistDetails.IsOpen = false;
        NavigateToPlaylistVideos?.Invoke(playlist.Id, playlist.Name ?? "Playlist");
    }


    private const int MaxDetailVideos = 50;

    [RelayCommand]
    private async Task ShowChannelDetailsAsync(Channel? channel)
    {
        if (channel == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ShowChannelDetails", ChannelId = channel.Id, ChannelName = channel.Name });

        PlaylistDetails.IsOpen = false;
        DetailsChannel = channel;
        DetailsStats = null;
        DetailsHistory = HistoryService is { } history ? new DownloadHistoryViewModel(history, channel.Id) : null;
        ChannelVideos.Clear();

        try
        {
            DetailsStats = await _subscriptionService.GetChannelStatisticsAsync(channel.Id);
            foreach (var video in await _subscriptionService.GetChannelVideosAsync(channel.Id, MaxDetailVideos))
            {
                ChannelVideos.Add(video);
            }

            _logger.LogInformation("Showing details for channel {ChannelName} with {Count} videos (Total={Total}, Downloaded={Downloaded})",
                channel.Name, ChannelVideos.Count, DetailsStats?.TotalVideos ?? 0, DetailsStats?.DownloadedCount ?? 0);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading details for channel {ChannelId}", channel.Id);
        }

        IsChannelDetailsOpen = true;

        // Auto-cache avatar and banner after the details panel is already visible so the UI opens immediately.
        var needsAvatar = !channel.HasLocalPicture && !string.IsNullOrWhiteSpace(channel.ThumbnailUrl);
        var needsBanner = !channel.HasLocalBanner && !string.IsNullOrWhiteSpace(channel.BannerUrl);
        if ((needsAvatar || needsBanner) && !VpnRoutes.UsesVpn(channel.VpnRoute, _settings?.VpnGateways))
        {
            await CacheChannelDetailsMediaInBackgroundAsync(channel);
        }
    }

    private async Task CacheChannelDetailsMediaInBackgroundAsync(Channel channel)
    {
        try
        {
            await CacheAndPersistChannelMediaAsync(channel, forceRefresh: false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Background channel media cache failed for {ChannelId}: {Error}", channel.Id, ex.Message);
        }
    }

    [RelayCommand]
    private async Task RefreshChannelAvatarAsync(Channel? channel)
    {
        if (channel == null || IsRefreshingAvatar)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "RefreshChannelAvatar", ChannelId = channel.Id, ChannelName = channel.Name });

        IsRefreshingAvatar = true;
        try
        {
            if (string.IsNullOrWhiteSpace(channel.ThumbnailUrl) && !VpnRoutes.UsesVpn(channel.VpnRoute, _settings?.VpnGateways))
            {
                await _subscriptionService.FetchChannelMetadataAsync(channel);
            }

            await CacheAndPersistChannelMediaAsync(channel, forceRefresh: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to refresh channel avatar for {ChannelId}", channel.Id);
        }
        finally
        {
            IsRefreshingAvatar = false;
        }
    }

    internal async Task CacheAndPersistChannelMediaAsync(Channel channel, bool forceRefresh)
    {
        var cached = await _avatarService.CacheChannelMediaAsync(channel, null, null, forceRefresh);
        var updatedAvatar = !string.IsNullOrWhiteSpace(cached.AvatarFilePath) ? cached.AvatarFilePath : null;
        var updatedBanner = !string.IsNullOrWhiteSpace(cached.BannerFilePath) ? cached.BannerFilePath : null;

        if (updatedAvatar != null)
        {
            if (forceRefresh && string.Equals(channel.ThumbnailFilePath, updatedAvatar, StringComparison.OrdinalIgnoreCase))
                PostToUi(() => { channel.ThumbnailFilePath = null; channel.ThumbnailFilePath = updatedAvatar; });
            else
                PostToUi(() => channel.ThumbnailFilePath = updatedAvatar);
        }
        if (updatedBanner != null)
        {
            if (forceRefresh && string.Equals(channel.BannerFilePath, updatedBanner, StringComparison.OrdinalIgnoreCase))
                PostToUi(() => { channel.BannerFilePath = null; channel.BannerFilePath = updatedBanner; });
            else
                PostToUi(() => channel.BannerFilePath = updatedBanner);
        }

        if (updatedAvatar != null || updatedBanner != null)
            await _subscriptionService.UpdateChannelMediaPathsAsync(channel.Id, updatedAvatar, updatedBanner);
    }

    /// <summary>Copies a value from the channel details panel, such as its address or folder.</summary>
    [RelayCommand]
    private async Task CopyDetailsTextAsync(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "CopyChannelDetailsText", ChannelId = DetailsChannel?.Id, Text = text });

        if (await CopyTextAsync(text))
            _ = ShowCheckStatusAsync(Loc.T("Subscriptions.Copied"));
    }

    [RelayCommand]
    private void CloseChannelDetails()
    {
        _logger.LogInformation("Closing channel details for {ChannelId}", DetailsChannel?.Id);
        IsChannelDetailsOpen = false;
        DetailsChannel = null;
        DetailsStats = null;
        DetailsHistory = null;
        ChannelVideos.Clear();
    }

    /// <summary>Which message <see cref="ShowCheckStatusAsync"/> showed last: only its own timer hides it.</summary>
    private int _checkStatusShown;

    /// <summary>
    /// Shows <paramref name="message"/> for <paramref name="durationMs"/>. A message shown later stays up for its own
    /// time: the timer of an earlier, shorter message does not hide it.
    /// </summary>
    internal async Task ShowCheckStatusAsync(string message, int durationMs = 3000)
    {
        var shown = Interlocked.Increment(ref _checkStatusShown);
        CheckStatusMessage = message;
        IsCheckStatusVisible = true;
        await Task.Delay(durationMs);
        if (Volatile.Read(ref _checkStatusShown) == shown)
            IsCheckStatusVisible = false;
    }

    private void UpdateParallelCheckMessage(ConcurrentDictionary<string, byte> activeKeys)
    {
        var names = activeKeys.Keys
            .Select(k =>
            {
                var idx = k.IndexOf(':', 2);
                return idx >= 0 && idx + 1 < k.Length ? k[(idx + 1)..] : k;
            })
            .Take(3)
            .ToList();
        var activeCount = activeKeys.Count;
        var message = activeCount switch
        {
            0 => IsCancellingCheck ? Loc.T("Subscriptions.CancellingCheck") : Loc.T("Subscriptions.FinishingChecks"),
            1 => Loc.F("Subscriptions.Checking", names[0]),
            _ when activeCount <= 3 => $"Checking {activeCount} in parallel: {string.Join(", ", names)}...",
            _ => $"Checking {activeCount} in parallel: {string.Join(", ", names)}..."
        };

        PostToUi(() =>
        {
            if (IsCheckingInProgress && !IsCancellingCheck)
                CheckProgressMessage = message;
        });
    }

    private bool CanCancelCheckAll => IsCheckingInProgress && !IsCancellingCheck;

    [RelayCommand(CanExecute = nameof(CanCancelCheckAll))]
    private void CancelCheckAll()
    {
        if (!IsCheckingInProgress || IsCancellingCheck)
            return;

        IsCancellingCheck = true;
        CheckProgressMessage = Loc.T("Subscriptions.CancellingCheck");
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "CancelCheckAll" });
        try
        {
            _checkAllCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already completed and disposed.
        }
    }

    [RelayCommand]
    private Task CheckAllNowAsync() => RunChecksAsync(Channels.ToList(), Playlists.ToList());

    /// <param name="download">
    /// Download Selected: queue what each check finds, as its Download All button does, except for those with
    /// "Don't download" on.
    /// </param>
    /// <returns>False when it was stopped, or another check was running.</returns>
    private async Task<bool> RunChecksAsync(List<Channel> channelsList, List<Playlist> playlistsList, bool download = false)
    {
        if (IsCheckingSubscriptions || IsCheckingInProgress)
            return false;

        // "Don't check" leaves a channel or playlist out of Check All and of ticked checks; only its own Check runs it
        var askedFor = channelsList.Count + playlistsList.Count;
        var switches = await FolderSwitches.LoadAsync(_folderRepository);
        if (IsCheckingSubscriptions || IsCheckingInProgress)
            return false;
        channelsList = SubscriptionSwitches.Checkable(channelsList, "Check of subscriptions", _logger, switches.NoChecks);
        playlistsList = SubscriptionSwitches.Checkable(playlistsList, "Check of subscriptions", _logger, switches.NoChecks);
        if (!download)
            await LeaveOutUnlistedAsync(switches, channelsList, playlistsList);
        if (askedFor > 0 && channelsList.Count + playlistsList.Count == 0)
        {
            _ = ShowCheckStatusAsync(Loc.T("Subscriptions.NothingToCheckAllSkipped"));
            return true;
        }

        _checkAllCts?.Dispose();
        _checkAllCts = new CancellationTokenSource();
        var ct = _checkAllCts.Token;

        IsCheckingSubscriptions = true;
        IsCheckingInProgress = true;
        IsCancellingCheck = false;
        CancelCheckAllCommand.NotifyCanExecuteChanged();

        // Each channel and playlist is its own operation with its own terminal (the pool reuses the oldest
        // finished one) and its own download button for what it finds. Checks run in parallel with bounded concurrency.
        var totalFound = 0;
        var totalQueued = 0;
        var completed = 0;
        var queuer = download && _queue != null ? new FoundVideoQueuer(_queue) : null;
        var limited = StartLimitedRun(downloads: queuer != null);
        if (download && queuer == null)
            _logger.LogWarning("Download Selected only checks: the download queue is not available");
        var totalCount = channelsList.Count + playlistsList.Count;
        var activeNames = new ConcurrentDictionary<string, byte>();

        // One session for all of them, so the Recent view keeps what the first of them found; and one notice at the end
        var session = DownloadSessionTracker.EnterCheck();
        var notices = OperationNotices.Group();
        var ended = string.Empty;
        try
        {
            CheckProgressTotal = totalCount;
            CheckProgressCurrent = 0;
            _logger.LogInformation("Checking subscriptions in parallel: Channels={Channels}, Playlists={Playlists}, Parallelism={Parallelism}, Download={Download}",
                channelsList.Count, playlistsList.Count, MaxParallelChecks, download);

            var workItems = channelsList
                .Select(c => (IsChannel: true, Channel: (Channel?)c, Playlist: (Playlist?)null, Key: $"c:{c.Id}:{c.Name}"))
                .Concat(playlistsList.Select(p => (IsChannel: false, Channel: (Channel?)null, Playlist: (Playlist?)p, Key: $"p:{p.Id}:{p.Name}")))
                .ToList();

            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxParallelChecks,
                CancellationToken = ct
            };

            try
            {
                await Parallel.ForEachAsync(workItems, options, async (item, token) =>
                {
                    if (limited?.Reached != null)
                        return;
                    activeNames[item.Key] = 0;
                    UpdateParallelCheckMessage(activeNames);
                    try
                    {
                        var run = item.IsChannel
                            ? await RunChannelCheckForRunAsync(item.Channel!, token, DownloadTrigger(download, switches.AddsNoVideos(item.Channel!)), limited)
                            : await RunPlaylistCheckForRunAsync(item.Playlist!, token, DownloadTrigger(download, switches.AddsNoVideos(item.Playlist!)), limited);
                        Interlocked.Add(ref totalFound, run.Result.NewVideos.Count);
                        // Cancelled while its pictures were saved: what it found stays offered on the operation
                        if (queuer != null && !token.IsCancellationRequested)
                            Interlocked.Add(ref totalQueued, await QueueFoundAsync(queuer, run, item.Channel, item.Playlist, limited));
                    }
                    finally
                    {
                        activeNames.TryRemove(item.Key, out _);
                    }

                    var done = Interlocked.Increment(ref completed);
                    PostToUi(() => CheckProgressCurrent = done);
                    UpdateParallelCheckMessage(activeNames);
                });
            }
            finally
            {
                if (limited != null)
                    await limited.CompleteAsync();
            }

            CheckProgressMessage = totalFound == 0
                ? Loc.T("Subscriptions.NoNewVideosFound")
                : queuer != null
                    ? Loc.F("Subscriptions.DownloadSelectedQueued", totalQueued, totalFound)
                    : Loc.F("Subscriptions.FoundVideoSToDownload", totalFound);
            if (limited?.Reached is { } reached)
                CheckProgressMessage += " " + Loc.F("Subscriptions.CheckStoppedAtLimit", reached, completed, totalCount);
            _logger.LogInformation("Checked subscriptions: Found={Found}, Queued={Queued}, Checked={Checked}/{Total}, Limit={Limit}",
                totalFound, totalQueued, completed, totalCount, limited?.Reached ?? "(not reached)");
            ended = CheckProgressMessage;

            await LoadSubscriptionsAsync();
            await LoadStatsAsync();

            // Keep message visible briefly (abort immediately if cancelled)
            await Task.Delay(2000, ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            var cancelledMsg = Loc.F("Subscriptions.CheckCancelledCheckedVideoS", completed, totalCount, totalFound);
            _logger.LogInformation("Subscription check cancelled: Completed={Completed}/{Total}, Found={Found}",
                completed, totalCount, totalFound);
            await LoadSubscriptionsAsync();
            await LoadStatsAsync();
            _ = ShowCheckStatusAsync(cancelledMsg, 5000);
            ended = cancelledMsg;
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking subscriptions");
            await RefreshAsync();
            CheckProgressMessage = ended = Loc.T("Subscriptions.ErrorDuringCheck");
            return true;
        }
        finally
        {
            session?.Dispose();
            notices.Dispose();
            OperationNotices.Raise(Loc.T("OperationNotices.SubscriptionCheck"), ended);
            _checkAllCts?.Dispose();
            _checkAllCts = null;
            IsCancellingCheck = false;
            CheckingChannelId = null;
            CheckingPlaylistId = null;
            IsCheckingSubscriptions = false;
            IsCheckingInProgress = false;
            CheckProgressMessage = string.Empty;
            CancelCheckAllCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await LoadSubscriptionsAsync();
        await LoadStatsAsync();
    }

    [RelayCommand]
    private void ToggleViewMode()
    {
        IsGridView = !IsGridView;
    }
}
