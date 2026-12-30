using Avalonia.Threading;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Avalonia.Services.Proton;
using MakeItOffline.Avalonia.ViewModels.Settings;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    private DownloadService _downloadService;
    private readonly IYtDlpRunner? _ytDlpRunner;
    private readonly SettingsService _settingsService;
    private readonly IVideoRepository _videoRepository;
    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly LibraryViewModel _libraryViewModel;
    private readonly SubscriptionsViewModel _subscriptionsViewModel;
    private readonly BackgroundPollingService? _pollingService;
    // The Schedules tab of Subscriptions; a field so that the command line finds it while the tab is not shown
    private readonly ScheduledDownloadViewModel? _scheduledDownloadViewModel;

    /// <summary>The Schedules tab of Subscriptions, when the app's services made one.</summary>
    public ScheduledDownloadViewModel? Schedules => _scheduledDownloadViewModel;
    private readonly QueueViewModel? _queueViewModel;

    /// <summary>The Queue page, also for the notice above the status bar; null when it could not be set up.</summary>
    public QueueViewModel? QueuePage => _queueViewModel;
    private readonly ILoggerService _logger;
    private IClipboardMonitorService? _clipboardMonitorService;
    private readonly IDownloadQueueManager? _downloadQueueManager;
    private readonly IAppUpdateService? _appUpdateService;
    private readonly INotificationService? _notificationService;
    private readonly IVpnGatewayManager? _vpnGatewayManager;
    private readonly IProtonVpnExportService? _protonVpnExportService;
    private readonly IMirrorService _mirrorService;
    private readonly ProfilesService _profilesService;
    private readonly ViewModels.Settings.DownloadProfilesViewModel _downloadProfiles;
    private AppUpdateCheckResult? _latestAppUpdateCheck;
    private IThemeService? _themeService;
    private Action? _detachDatabaseSwitched;

    internal void DetachDatabaseProfileEvents()
    {
        _detachDatabaseSwitched?.Invoke();
        _detachDatabaseSwitched = null;
        if (_localization != null)
            _localization.LanguageChanged -= OnLocalizationLanguageChanged;
    }

    [ObservableProperty]
    private string _title = "Jo3ba";

    /// <summary>
    /// List of available themes for selection
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<ThemeInfo> _availableThemes = new();

    /// <summary>
    /// Currently selected theme
    /// </summary>
    [ObservableProperty]
    private ThemeInfo? _selectedTheme;

    [ObservableProperty]
    private ObservableCollection<DownloadItem> _downloadItems = new();

    [ObservableProperty]
    private ObservableCollection<DownloadItem> _activeDownloads = new();

    [ObservableProperty]
    private ObservableCollection<DownloadItem> _completedDownloads = new();

    [ObservableProperty]
    private DownloadItem? _selectedDownloadItem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLibraryActive))]
    [NotifyPropertyChangedFor(nameof(IsQueueActive))]
    [NotifyPropertyChangedFor(nameof(IsSubscriptionsActive))]
    [NotifyPropertyChangedFor(nameof(ShowMainLeftRail))]
    private string _currentView = "Downloads";

    [ObservableProperty]
    private object _currentContentViewModel;

    partial void OnCurrentContentViewModelChanged(object value) => _libraryViewModel.IsShown = value == _libraryViewModel;

    // Computed properties for tab highlighting
    public bool IsLibraryActive => CurrentView == "Library";
    public bool IsQueueActive => CurrentView == "Queue";
    public bool IsSubscriptionsActive => CurrentView == "Subscriptions";

    [ObservableProperty]
    private bool _isAddDownloadDialogOpen = false;

    [ObservableProperty] private bool _skipLibrary;
    [ObservableProperty] private string? _saveFolder;

    [ObservableProperty]
    private bool _isSettingsWindowOpen = false;

    [ObservableProperty]
    private bool _isSettingsOverlayVisible = false;

    [ObservableProperty]
    private bool _isUrlDragOver = false;

    [ObservableProperty]
    private bool _isShortcutsHelpOpen = false;

    [RelayCommand]
    private void OpenShortcutsHelp()
    {
        _logger.LogInformation("Opening Keyboard Shortcuts help overlay");
        IsShortcutsHelpOpen = true;
    }

    [RelayCommand]
    private void CloseShortcutsHelp()
    {
        _logger.LogDebug("Closing Keyboard Shortcuts help overlay");
        IsShortcutsHelpOpen = false;
    }

    [ObservableProperty]
    private string _newDownloadUrl = string.Empty;

    /// <summary>
    /// The formats yt-dlp offers for the URL in Add Download (DL29). The first entry, "Profile's quality", follows the
    /// profile or Settings; picking another downloads that format.
    /// </summary>
    public ObservableCollection<FormatChoice> AvailableVideoFormats { get; } = new();

    /// <summary>The subtitle languages yt-dlp offers for the URL, to tick for this download (DL29).</summary>
    public ObservableCollection<SubtitleChoice> AvailableSubtitles { get; } = new();

    /// <summary>The format picked for this download; the first entry (or none) follows the profile.</summary>
    [ObservableProperty]
    private FormatChoice? _selectedFormat;

    public bool HasAvailableFormats => AvailableVideoFormats.Count > 0;

    public bool HasAvailableSubtitles => AvailableSubtitles.Count > 0;

    /// <summary>Add Download: download into the library's Temporary folder, emptied when Jo3ba closes (LI25).</summary>
    [ObservableProperty]
    private bool _temporaryDownload;

    /// <summary>
    /// Add Download: put the video in the library with its details, listed as not downloaded (Tartube's "just check the
    /// videos"). What is picked for the file itself does not count then.
    /// </summary>
    [ObservableProperty]
    private bool _addWithoutDownloading;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ListFormatsCommand))]
    private bool _isListingFormats;

    [ObservableProperty]
    private string? _formatListStatus;

    private bool CanListFormats => !IsListingFormats;

    /// <summary>The URL the lists are for; a changed URL clears them, so a pick never goes to another video.</summary>
    private string? _listedUrl;
    private CancellationTokenSource? _listing;

    private void OpenLibraryFormats(string url)
    {
        OpenAddDownloadWithUrl(url);
        _ = ListFormatsAsync();
    }

    private void CancelFormatListing()
    {
        _listing?.Cancel();
        _listing = null;
        IsListingFormats = false;
        FormatListStatus = null;
        ClearFormatLists();
    }

    [RelayCommand(CanExecute = nameof(CanListFormats))]
    private async Task ListFormatsAsync()
    {
        if (string.IsNullOrWhiteSpace(NewDownloadUrl))
        {
            FormatListStatus = Loc.T("MainWindow.EnterAVideoURLFirst");
            return;
        }

        var url = NewDownloadUrl.Trim();
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ListFormatsAndSubtitles", Url = url });
        using var listing = new CancellationTokenSource();
        _listing = listing;
        IsListingFormats = true;
        FormatListStatus = Loc.T("MainWindow.FetchingAvailableFormats");
        ClearFormatLists();
        try
        {
            var item = new DownloadItem { Url = url, VpnRoute = VpnRoutes.Selection(SelectedVpnRoute), SkipLibrary = SkipLibrary };
            var (choices, error) = await _downloadService.ListFormatsAsync(item, listing.Token);
            if (listing.IsCancellationRequested || !string.Equals(NewDownloadUrl.Trim(), url, StringComparison.Ordinal))
            {
                _logger.LogInformation("The URL changed while its formats were listed; the list for {Url} is dropped", url);
                return;
            }

            if (choices.Formats.Count > 0)
            {
                AvailableVideoFormats.Add(FormatChoice.ProfileQuality);
                foreach (var format in choices.Formats)
                    AvailableVideoFormats.Add(new FormatChoice(format));
                SelectedFormat = AvailableVideoFormats[0];
            }

            foreach (var subtitle in choices.Subtitles)
                AvailableSubtitles.Add(new SubtitleChoice(subtitle));
            _listedUrl = url;
            OnPropertyChanged(nameof(HasAvailableFormats));
            OnPropertyChanged(nameof(HasAvailableSubtitles));
            var found = Loc.F("Download.FoundFormatsAndSubtitles", choices.Formats.Count, choices.Subtitles.Count);
            // Formats and subtitles can be listed apart, and one of the two may fail
            FormatListStatus = error == null ? found
                : choices.Formats.Count + choices.Subtitles.Count == 0 ? error : Loc.Text($"{found} {error.Trim()}");
        }
        finally
        {
            if (_listing == listing)
            {
                _listing = null;
                IsListingFormats = false;
            }
        }
    }

    private void ClearFormatLists()
    {
        AvailableVideoFormats.Clear();
        AvailableSubtitles.Clear();
        SelectedFormat = null;
        _listedUrl = null;
        OnPropertyChanged(nameof(HasAvailableFormats));
        OnPropertyChanged(nameof(HasAvailableSubtitles));
    }

    partial void OnNewDownloadUrlChanged(string value)
    {
        if (_listing != null || (_listedUrl != null && !string.Equals(value?.Trim(), _listedUrl, StringComparison.Ordinal)))
            CancelFormatListing();
        if (_previewedUrl != null && !string.Equals(value?.Trim(), _previewedUrl, StringComparison.Ordinal))
            ClearLinkPreview();
    }

    /// <summary>
    /// What Add Download picked on top of the profile: the Temporary folder, a format, subtitle languages and a file
    /// name. A format string typed in the dialog wins over a format picked from the list.
    /// </summary>
    internal DownloadChoices PickedChoices()
    {
        var format = string.IsNullOrWhiteSpace(DownloadFormatString) ? SelectedFormat?.Format?.Selector : DownloadFormatString.Trim();
        var (languages, automatic) = FormatListingService.SubtitleArguments(
            AvailableSubtitles.Where(s => s.IsSelected).Select(s => s.Track));
        return new DownloadChoices(TemporaryDownload && !SkipLibrary, format, languages, automatic, ChosenFileName.Normalize(DownloadFileName));
    }

    public List<FormChoice<string>> AvailableVpnRoutes => VpnRoutes.Choices(Settings.VpnGateways);

    [ObservableProperty]
    private string _selectedVpnRoute = VpnRoutes.Default;

    /// <summary>"Use settings (no profile)" and every download profile, loaded each time Add Download opens.</summary>
    [ObservableProperty]
    private List<ProfileChoice> _availableProfiles = [ProfileChoice.UseSettings];

    [ObservableProperty]
    private ProfileChoice? _selectedProfile = ProfileChoice.UseSettings;

    /// <summary>Finishes when the profiles of the open Add Download dialog are listed.</summary>
    internal Task ProfileChoicesLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>The Download profiles section of Settings.</summary>
    public ViewModels.Settings.DownloadProfilesViewModel DownloadProfiles => _downloadProfiles;

    // A new list each time: VpnGatewayManager changes the settings list in place, and a binding skips a list it already has
    public IReadOnlyList<ManagedVpnRoute> ManagedVpnRoutes => Settings.ManagedVpnRoutes.ToList();

    public bool HasManagedVpnRoutes => Settings.ManagedVpnRoutes.Count > 0;

    [ObservableProperty]
    private bool _isVpnImportBusy;

    [ObservableProperty]
    private string _vpnImportStatus = Loc.T("MainWindow.SelectAFolderToImport");

    [ObservableProperty]
    private string _protonServerSummary = string.Empty;

    private IReadOnlyList<ProtonBrowserOption>? _protonBrowserOptions;

    /// <summary>
    /// Browsers installed on this computer (the list Windows offers for web links), for the "Open in" menu.
    /// Detected again each time the menu opens, so a browser installed while the app runs shows up.
    /// </summary>
    public IReadOnlyList<ProtonBrowserOption> ProtonBrowserOptions => _protonBrowserOptions ??= DetectProtonBrowsers();

    public void RefreshProtonBrowserOptions()
    {
        _protonBrowserOptions = DetectProtonBrowsers();
        OnPropertyChanged(nameof(ProtonBrowserOptions));
    }

    private IReadOnlyList<ProtonBrowserOption> DetectProtonBrowsers()
    {
        try
        {
            var browsers = ProtonBrowserSession.ListBrowsers()
                .Select(browser => new ProtonBrowserOption(browser.Name, browser.Path, browser.IsSupported))
                .ToList();
            _logger.LogInformation("Detected {Count} browsers for Proton sign-in: {Browsers}",
                browsers.Count, string.Join(", ", browsers.Select(browser =>
                    browser.IsSupported ? browser.Name : Loc.F("MainWindow.NotSupported", browser.Name))));
            return browsers;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to detect installed browsers");
            return [];
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SubtitleLanguagesDisplay))]
    [NotifyPropertyChangedFor(nameof(BandwidthDisplay))]
    [NotifyPropertyChangedFor(nameof(SponsorBlock))]
    [NotifyPropertyChangedFor(nameof(Subtitles))]
    [NotifyPropertyChangedFor(nameof(Livestreams))]
    private AppSettings _settings = new();

    private ViewModels.Settings.SubtitleSettingsViewModel? _subtitles;

    /// <summary>Settings → Subtitles, for the settings shown now.</summary>
    public ViewModels.Settings.SubtitleSettingsViewModel Subtitles
    {
        get
        {
            if (_subtitles == null || !ReferenceEquals(_subtitles.Settings, Settings.Subtitle))
            {
                Settings.Subtitle ??= new SubtitleSettings();
                _subtitles = new ViewModels.Settings.SubtitleSettingsViewModel(Settings.Subtitle);
            }

            return _subtitles;
        }
    }

    private LivestreamOptions? _livestreams;
    private LivestreamSettings? _livestreamsSource;

    /// <summary>The combo boxes of Settings → Subscriptions → Livestreams, for the settings shown now.</summary>
    public LivestreamOptions Livestreams
    {
        get
        {
            Settings.Livestreams ??= new LivestreamSettings();
            if (_livestreams == null || !ReferenceEquals(_livestreamsSource, Settings.Livestreams))
            {
                _livestreamsSource = Settings.Livestreams;
                _livestreams = new LivestreamOptions(Settings.Livestreams);
            }

            return _livestreams;
        }
    }

    private SponsorBlockOptions? _sponsorBlock;
    private DownloadSettings? _sponsorBlockSource;

    /// <summary>SponsorBlock in Settings → Download Behavior, for the settings shown now.</summary>
    public SponsorBlockOptions SponsorBlock
    {
        get
        {
            if (_sponsorBlock == null || !ReferenceEquals(_sponsorBlockSource, Settings.Download))
            {
                _sponsorBlockSource = Settings.Download;
                _sponsorBlock = new SponsorBlockOptions(Settings.Download);
            }

            return _sponsorBlock;
        }
    }

    // Saving copies the saved values into the same settings object, download settings included, so SponsorBlock
    // must follow when they are replaced, not only when the whole settings object is
    partial void OnSettingsChanged(AppSettings? oldValue, AppSettings newValue)
    {
        if (oldValue != null)
            oldValue.PropertyChanged -= OnSettingsPropertyChanged;
        newValue.PropertyChanged += OnSettingsPropertyChanged;
    }

    private void OnSettingsPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSettings.Download) or null)
        {
            if (Dispatcher.UIThread.CheckAccess())
                OnPropertyChanged(nameof(SponsorBlock));
            else
                Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(SponsorBlock)));
        }

        if (e.PropertyName is nameof(AppSettings.Subtitle) or null)
        {
            if (Dispatcher.UIThread.CheckAccess())
                OnPropertyChanged(nameof(Subtitles));
            else
                Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(Subtitles)));
        }

        if (e.PropertyName is nameof(AppSettings.Livestreams) or null)
        {
            if (Dispatcher.UIThread.CheckAccess())
                OnPropertyChanged(nameof(Livestreams));
            else
                Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(Livestreams)));
        }

        if (e.PropertyName is nameof(AppSettings.SubscriptionBackgroundChecks) or null)
            PostBackgroundCheckStatus();
    }

    /// <summary>
    /// Display string for bandwidth limit
    /// </summary>
    public string BandwidthDisplay
    {
        get
        {
            // The limit now: the timed limits' during their hours, else the usual one
            if (Settings?.Bandwidth?.SpeedLimitKbpsAt(DateTime.Now) is not int kbps)
            {
                return Loc.T("MainWindow.Unlimited");
            }

            if (kbps >= 1024)
            {
                var mbps = kbps / 1024.0;
                return string.Create(Loc.Culture, $"{mbps:F1} MB/s");
            }
            else
            {
                return string.Create(Loc.Culture, $"{kbps:F1} KB/s");
            }
        }
    }

    /// <summary>
    /// Display string for subtitle languages
    /// </summary>
    public string SubtitleLanguagesDisplay
    {
        get
        {
            if (Settings?.Subtitle == null || !Settings.Subtitle.AutoDownload)
            {
                return Loc.T("MainWindow.Disabled");
            }

            if (Settings.Subtitle.DownloadAllLanguages)
            {
                return Loc.T("MainWindow.AllAvailableLanguages");
            }

            if (Settings.Subtitle.PreferredLanguages.Count == 0)
            {
                return Loc.T("MainWindow.NoLanguagesSelected");
            }

            var languageNames = new System.Collections.Generic.List<string>();
            foreach (var code in Settings.Subtitle.PreferredLanguages)
            {
                var lang = SubtitleLanguage.GetByCode(code);
                languageNames.Add(lang?.ShownName ?? code.ToUpperInvariant());
            }

            return string.Join(", ", languageNames);
        }
    }

    // Background import tracking
    [ObservableProperty]
    private bool _isBackgroundImportActive = false;

    [ObservableProperty]
    private double _importProgressPercent = 0;

    [ObservableProperty]
    private string _importProgressMessage = string.Empty;

    private ImportWizardView? _importWizardWindow;
    private readonly BackgroundImportService _backgroundImportService;
    private readonly BackgroundJobService _backgroundJobService;

    [ObservableProperty]
    private StatusBarViewModel _statusBarViewModel;

    [ObservableProperty]
    private ClipboardNotificationViewModel? _clipboardNotificationViewModel;

    [ObservableProperty]
    private bool _isClipboardNotificationVisible = false;

    /// <summary>
    /// ViewModel for hosting app-wide notifications
    /// </summary>
    [ObservableProperty]
    private NotificationHostViewModel? _notificationHostViewModel;

    // ===== Application Self-Update State (Settings overlay) =====
    [ObservableProperty]
    private string _appVersion = AppUpdateService.GetInformationalAppVersion();

    [ObservableProperty]
    private string _appUpdateStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppUpdateNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(CheckForAppUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadAppUpdateCommand))]
    private bool _isCheckingAppUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppUpdateNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(CheckForAppUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadAppUpdateCommand))]
    private bool _isDownloadingAppUpdate;

    [ObservableProperty]
    private double _appUpdateProgress;

    [ObservableProperty]
    private bool _isAppUpdateAvailable;

    [ObservableProperty]
    private bool _isAppUpdateReadyToRestart;

    /// <summary>Restart &amp; Update was pressed: the app is closing so the updater can install the new version.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RestartForUpdateButtonText))]
    [NotifyCanExecuteChangedFor(nameof(RestartAndApplyAppUpdateCommand))]
    private bool _isRestartingForUpdate;

    public string RestartForUpdateButtonText => IsRestartingForUpdate ? Loc.T("MainWindow.Restarting") : Loc.T("Settings.Tools.RestartUpdate");

    private bool CanRestartForUpdate => !IsRestartingForUpdate;

    /// <summary>Installs the downloaded update; the app's service unless a test sets another.</summary>
    internal IAppUpdateService? AppUpdater { get; set; }

    /// <summary>Closes the app for the updater; replaced in tests.</summary>
    internal Action? ShutdownOverride { get; set; }

    /// <summary>How long the "Restarting…" state is on screen before the app starts closing, so it is drawn first.</summary>
    internal TimeSpan RestartPaintDelay { get; set; } = TimeSpan.FromMilliseconds(150);

    public bool IsAppUpdateNotBusy => !IsCheckingAppUpdate && !IsDownloadingAppUpdate;

    // ===== yt-dlp update (Settings overlay) =====
    [ObservableProperty]
    private string _ytDlpUpdateStatusText = string.Empty;

    /// <summary>How the last yt-dlp update ended: true when it worked, false when it failed, null while none has run.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(YtDlpUpdateFailed), nameof(YtDlpUpdateWorked))]
    private bool? _ytDlpUpdateSucceeded;

    public bool YtDlpUpdateFailed => YtDlpUpdateSucceeded == false;

    public bool YtDlpUpdateWorked => YtDlpUpdateSucceeded == true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsYtDlpUpdateNotBusy), nameof(YtDlpUpdateButtonText))]
    [NotifyCanExecuteChangedFor(nameof(UpdateYtDlpCommand))]
    private bool _isUpdatingYtDlp;

    public string YtDlpUpdateButtonText => IsUpdatingYtDlp ? Loc.T("MainWindow.Updating") : Loc.T("MainWindow.UpdateYtDlpButton");

    public bool IsYtDlpUpdateNotBusy => !IsUpdatingYtDlp;

    /// <summary>Updates yt-dlp; the app's service unless a test sets another.</summary>
    internal IUpdateService? YtDlpUpdater { get; set; }

    /// <summary>The Backups part of Settings.</summary>
    public ViewModels.Settings.BackupSettingsViewModel Backups { get; }

    /// <summary>The Settings panel: its pages, search, saving by itself and resetting.</summary>
    public ViewModels.Settings.SettingsViewModel SettingsScreen { get; }

    private ILocalizationService? _localization;
    public IReadOnlyList<InterfaceLanguage> AvailableLanguages => _localization?.Choices ?? [];

    public InterfaceLanguage? SelectedLanguage
    {
        get => _localization?.Choice;
        set
        {
            if (value != null && _localization != null)
            {
                _localization.SetLanguage(value.Code);
                _settingsService.SaveSettings();
            }
        }
    }

    internal void InitializeLocalization(ILocalizationService localization)
    {
        if (_localization != null)
            _localization.LanguageChanged -= OnLocalizationLanguageChanged;

        _localization = localization;
        OnPropertyChanged(nameof(AvailableLanguages));
        ApplyLanguage();
        _localization.LanguageChanged += OnLocalizationLanguageChanged;
    }

    private void OnLocalizationLanguageChanged(object? sender, EventArgs e)
    {
        ApplyLanguage();
    }

    private void ApplyLanguage()
    {
        OnPropertyChanged(nameof(SelectedLanguage));
        UpdateBackgroundCheckStatus();
    }

    private ViewModels.Settings.SettingsViewModel CreateSettingsScreen()
    {
        var screen = new ViewModels.Settings.SettingsViewModel(() => Settings, SaveAndApplySettingsAsync, mirrorService: _mirrorService);
        screen.WasReset += OnSettingsWereReset;
        return screen;
    }

    /// <summary>Write the settings and give downloads the new values.</summary>
    private async Task SaveAndApplySettingsAsync(AppSettings settings)
    {
        await _settingsService.SaveSettingsAsync(settings);
        RecreateDownloadService();
        _libraryViewModel?.NotifyMirrorSettingsChanged();
        _subscriptionsViewModel?.NotifyMirrorSettingsChanged();
    }

    /// <summary>A reset can change the theme; show and apply the one the settings now have.</summary>
    private void OnSettingsWereReset(Models.SettingsSection? section)
    {
        if (section is null or Models.SettingsSection.General)
        {
            SelectedTheme = AvailableThemes.FirstOrDefault(t => t.Id == Settings.Theme) ?? SelectedTheme;
            ApplyLayoutFromSettings(save: false);
            _localization?.SetLanguage(Settings.Language);
        }

        if (section is null or Models.SettingsSection.Network)
        {
            _libraryViewModel?.NotifyMirrorSettingsChanged();
            _subscriptionsViewModel?.NotifyMirrorSettingsChanged();
        }
    }

    /// <summary>Rebuild search index, in the Data Management part of Settings.</summary>
    public ViewModels.Settings.SearchIndexSettingsViewModel SearchIndex { get; }

    /// <summary>Database integrity check and VACUUM/tidy, in Settings → Library &amp; storage.</summary>
    public ViewModels.Settings.DatabaseMaintenanceViewModel DatabaseMaintenance { get; }

    /// <summary>Show tray icon is on, but this desktop has no tray to put it in (Linux without a StatusNotifierItem host).</summary>
    public bool IsTrayMissing => Settings.Window.ShowTrayIcon && !TrayViewModel.IsTrayAvailable && !SystemShell.IsSuppressed
                                 && App.ServiceProvider != null;

    private void ObserveWindowSettings()
    {
        Settings.Window.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Models.WindowSettings.StartWithSystem))
                StartupRegistrationService.Apply(Settings.Window.StartWithSystem);
        };
    }

    /// <summary>The Site logins part of Settings.</summary>
    public ViewModels.Settings.SiteLoginsViewModel SiteLogins { get; private set; } = null!;

    /// <summary>Export Data and Import Data in Settings → Data Management.</summary>
    public ViewModels.Settings.DataTransferViewModel DataTransfer { get; private set; } = null!;

    private void InitializeDataTransfer(IDbContextFactory<MakeItOfflineDbContext> contextFactory, IBackupService backups)
    {
        var export = App.ServiceProvider?.GetService<ILibraryExportService>()
                     ?? new LibraryExportService(_videoRepository, new ChannelRepository(contextFactory), new PlaylistRepository(contextFactory),
                         new TagRepository(contextFactory), new CollectionRepository(contextFactory), new ProfileRepository(contextFactory),
                         Settings, _logger, contextFactory);
        DataTransfer = new ViewModels.Settings.DataTransferViewModel(export, backups);
        DataTransfer.LibraryImported += ReadLibraryAgain;
    }

    private void ReadLibraryAgain() => Dispatcher.UIThread.Post(() =>
    {
        _logger.LogInformation("Library imported: reading it again");
        _subscriptionsViewModel.RefreshCommand.Execute(null);
        _libraryViewModel.RefreshCommand.Execute(null);
        // A Tartube import may have added some
        Schedules?.RefreshCustomDownloads();
    });

    /// <summary>
    /// The Site logins part of Settings, and the "Add login" of a download that needs one, which opens its form
    /// with the site filled in.
    /// </summary>
    private void InitializeSiteLogins(IDbContextFactory<MakeItOfflineDbContext> contextFactory)
    {
        var credentials = App.ServiceProvider?.GetService<ICredentialService>()
                          ?? new CredentialService(new SiteCredentialRepository(contextFactory), _logger);
        SiteLogins = new ViewModels.Settings.SiteLoginsViewModel(credentials);
        QueueViewModel.LoginRequested += url => Dispatcher.UIThread.Post(() =>
        {
            NavigateToSettings();
            SettingsScreen.ShowSection(Models.SettingsSection.Network);
            SiteLogins.StartAdd(credentials.ExtractDomain(url));
        });
    }

    /// <summary>Settings > Storage: drives, Analyze, the free-space limit and auto-delete.</summary>
    public ViewModels.Settings.StorageSettingsViewModel Storage { get; }

    /// <summary>Settings > Library &amp; storage > Download history: the whole library's graph, read when first shown.</summary>
    public DownloadHistoryViewModel DownloadHistory { get; }

    private readonly System.Threading.Timer? _diskSpaceTimer;

    partial void OnSettingsChanged(AppSettings value) => Backups?.Refresh();

    /// <summary>
    /// Constructor for DI - uses injected services
    /// </summary>
    public MainWindowViewModel(
        IDbContextFactory<MakeItOfflineDbContext> contextFactory,
        IVideoRepository videoRepository,
        SettingsService settingsService,
        IChannelRepository channelRepository,
        IPlaylistRepository playlistRepository,
        IDownloadQueueManager downloadQueueManager,
        BackgroundJobService backgroundJobService,
        IAppUpdateService? appUpdateService = null,
        INotificationService? notificationService = null,
        IVpnGatewayManager? vpnGatewayManager = null,
        IProtonVpnExportService? protonVpnExportService = null,
        ProfilesService? profilesService = null,
        ScheduledDownloadViewModel? schedules = null,
        IBackupService? backupService = null,
        IMirrorService? mirrorService = null,
        ILocalizationService? localizationService = null)
        : this(
            contextFactory,
            videoRepository,
            settingsService,
            channelRepository,
            playlistRepository,
            downloadQueueManager,
            backgroundJobService,
            ytDlpRunner: null,
            appUpdateService: appUpdateService,
            notificationService: notificationService,
            vpnGatewayManager: vpnGatewayManager,
            protonVpnExportService: protonVpnExportService,
            profilesService: profilesService,
            schedules: schedules,
            backupService: backupService,
            mirrorService: mirrorService)
    {
    }

    internal MainWindowViewModel(
        IDbContextFactory<MakeItOfflineDbContext> contextFactory,
        IVideoRepository videoRepository,
        SettingsService settingsService,
        IChannelRepository channelRepository,
        IPlaylistRepository playlistRepository,
        IDownloadQueueManager downloadQueueManager,
        BackgroundJobService backgroundJobService,
        IYtDlpRunner? ytDlpRunner,
        IAppUpdateService? appUpdateService = null,
        INotificationService? notificationService = null,
        IVpnGatewayManager? vpnGatewayManager = null,
        IProtonVpnExportService? protonVpnExportService = null,
        ProfilesService? profilesService = null,
        ScheduledDownloadViewModel? schedules = null,
        IBackupService? backupService = null,
        IMirrorService? mirrorService = null,
        ILocalizationService? localizationService = null)
    {
        _logger = LoggerService.ForContext<MainWindowViewModel>();
        _profilesService = profilesService ?? new ProfilesService(new ProfileRepository(contextFactory));
        _downloadProfiles = new ViewModels.Settings.DownloadProfilesViewModel(_profilesService);
        _settingsService = settingsService;
        _contextFactory = contextFactory;
        _videoRepository = videoRepository;
        _downloadQueueManager = downloadQueueManager;
        _ytDlpRunner = ytDlpRunner;
        _appUpdateService = appUpdateService;
        _notificationService = notificationService;
        _vpnGatewayManager = vpnGatewayManager;
        _protonVpnExportService = protonVpnExportService;

        // Load settings
        Settings = _settingsService.Settings;
        _mirrorService = mirrorService ?? new MirrorService(() => Settings, _logger);
        AppVersion = _appUpdateService?.GetCurrentVersion() ?? AppUpdateService.GetInformationalAppVersion();
        SyncStagedAppUpdateState();

        // Initialize download service
        _downloadService = CreateDownloadService();

        // Backups part of Settings
        var backups = backupService ?? new BackupService(Settings, _logger);
        Backups = new ViewModels.Settings.BackupSettingsViewModel(backups, () => Settings, downloadQueueManager);
        SettingsScreen = CreateSettingsScreen();
        SearchIndex = new ViewModels.Settings.SearchIndexSettingsViewModel(_contextFactory);
        DatabaseMaintenance = new ViewModels.Settings.DatabaseMaintenanceViewModel(_contextFactory);
        ObserveWindowSettings();
        InitializeSiteLogins(contextFactory);
        Storage = new ViewModels.Settings.StorageSettingsViewModel(() => Settings, new StorageOverview(_contextFactory),
            App.ServiceProvider?.GetService<IAutoDeleteService>() ?? new AutoDeleteService(_contextFactory, () => Settings),
            OperationsHistoryService.Instance);
        DownloadHistory = new DownloadHistoryViewModel(
            App.ServiceProvider?.GetService<IDownloadHistoryService>() ?? new DownloadHistoryService(_contextFactory), channelId: null);

        // A drive below the free-space limit pauses the queue; say so once (Resume all starts it again), also as an
        // OS notification when those are on
        downloadQueueManager.PausedForDiskSpace += (_, message) => Dispatcher.UIThread.Post(() =>
        {
            _logger.LogWarning("Downloads paused for disk space: {Message}", message);
            _notificationService?.ShowEvent(Services.DesktopNotifications.AppEvent.LowDiskSpace, new AppNotification
            {
                Type = NotificationType.Warning,
                Title = Loc.T("MainWindow.DownloadsPausedLowDiskSpace"),
                Message = Loc.Shown(message),
                AutoDismissSeconds = 20
            }, screen: "Queue");
        });

        // Initialize library view model
        _libraryViewModel = new LibraryViewModel(_videoRepository, _contextFactory,
            settings: Settings,
            folderRepository: App.ServiceProvider?.GetService<IFolderRepository>(),
            videoStateService: App.ServiceProvider?.GetService<IVideoStateService>(),
            hoverPreviewService: App.ServiceProvider?.GetService<IHoverPreviewService>(),
            mirrorService: _mirrorService);

        if ((localizationService ?? App.ServiceProvider?.GetService<ILocalizationService>()) is { } initialLocalization)
            InitializeLocalization(initialLocalization);

        // Initialize subscriptions view model
        // Share subscription updates with scheduled and startup checks.
        var avatarService = App.ServiceProvider?.GetService<IChannelAvatarService>() ?? new ChannelAvatarService();
        var subscriptionService = App.ServiceProvider?.GetService<ISubscriptionService>()
            ?? new Services.SubscriptionService(channelRepository, playlistRepository, _videoRepository, Settings,
                App.ServiceProvider?.GetService<IVpnGatewayManager>(), avatarService, new FolderRepository(_contextFactory));
        // The running service, so the next check time shown in Settings is the real one
        var pollingService = App.ServiceProvider?.GetService<BackgroundPollingService>()
            ?? new Services.BackgroundPollingService(subscriptionService, Settings);
        _pollingService = pollingService;
        HookBackgroundCheckStatus();
        _scheduledDownloadViewModel = schedules;
        // Checks from the Subscriptions screen judge the download rules too
        var checkRunner = new ChannelCheckRunner(subscriptionService, App.ServiceProvider?.GetService<IDownloadRuleService>(), downloadQueueManager, Settings);
        _subscriptionsViewModel = new SubscriptionsViewModel(subscriptionService, pollingService, Settings, checkRunner, schedules,
            profilesService: _profilesService,
            folderRepository: App.ServiceProvider?.GetService<IFolderRepository>(),
            rules: App.ServiceProvider?.GetService<DownloadRulesViewModel>(),
            avatarService: avatarService,
            queue: downloadQueueManager,
            settingsService: _settingsService,
            mirrorService: _mirrorService);
        _subscriptionsViewModel.LibraryFolderChanged += (_, _) => _ = _libraryViewModel.ReloadLibraryFoldersAsync();
        _subscriptionsViewModel.LibraryItemRenamed += (_, _) => _ = _libraryViewModel.ReloadAfterRenameAsync();
        _subscriptionsViewModel.VideosMarked += (_, _) => _ = _libraryViewModel.UpdateRowsAsync();
        HookAutoDelete();

        // Wire up navigation events
        _subscriptionsViewModel.NavigateToChannelVideos += OnNavigateToChannelVideos;
        _subscriptionsViewModel.NavigateToPlaylistVideos += OnNavigateToPlaylistVideos;
        _libraryViewModel.FormatPickerRequested += OpenLibraryFormats;
        HookCustomDownloads(subscriptionService, checkRunner);

        // Initialize queue view model
        var batchImportService = new Services.BatchImportService(_logger);
        var playlistInfoService = new Services.PlaylistInfoService(Settings.YtDlpPath, _logger, Settings, App.ServiceProvider?.GetService<DownloadService>());
        _queueViewModel = new QueueViewModel(downloadQueueManager, _logger, batchImportService, playlistInfoService,
            duplicateDetectionService: App.ServiceProvider?.GetService<IDuplicateDetectionService>(), settings: Settings,
            profilesService: _profilesService, mirrorService: _mirrorService);
        _queueViewModel.ShowInLibraryRequested += OnShowInLibrary;
        _queueViewModel.ConvertRequested += OnConvertDownload;
        _queueViewModel.RemoveVideoRequested += OnRemoveDownloadedVideo;
        _queueViewModel.SubscribeRequested += OpenAddSubscriptionAsync;
        HookLibraryDialogs();
        InitializeDataTransfer(contextFactory, backups);

        // Initialize background import service
        var dbContext = _contextFactory.CreateDbContext();
        var importService = new TartubeImportService(dbContext, channelRepository, playlistRepository, _videoRepository, new TartubeDataMapper());
        var importCoordinator = new TartubeImportCoordinator(importService, settingsService: _settingsService);
        _backgroundImportService = new BackgroundImportService(importCoordinator);
        _backgroundImportService.ImportCompleted += OnImportCompleted;

        if (contextFactory is DatabaseProfileService profiles)
        {
            var databases = new DatabaseProfilesViewModel(profiles, _logger);
            SettingsScreen.Databases = databases;
            profiles.Queue = downloadQueueManager as DownloadQueueManager;
            profiles.IsBusy = () => !databases.Reloaded.IsCompleted || downloadQueueManager.ActiveDownloadCount > 0
                || _libraryViewModel.IsLoading
                || _subscriptionsViewModel.IsCheckingInProgress
                || _subscriptionsViewModel.IsCheckingChannel || _subscriptionsViewModel.IsCheckingPlaylist
                || _subscriptionsViewModel.IsCheckingSubscriptions || _backgroundImportService.IsImporting
                || _subscriptionsViewModel.IsAddingMany || _subscriptionsViewModel.IsMovingVideos
                || Storage.IsBusy || DatabaseMaintenance.IsBusy || SearchIndex.IsBusy || Backups.IsBusy || DataTransfer.IsBusy;
            EventHandler onSwitched = (_, _) => databases.Reloaded = ReloadDatabaseAsync();
            profiles.DatabaseSwitched += onSwitched;
            _detachDatabaseSwitched = () => profiles.DatabaseSwitched -= onSwitched;

            async Task ReloadDatabaseAsync()
            {
                if (global::Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
                {
                    await Dispatcher.UIThread.InvokeAsync(ReloadDatabaseAsync);
                    return;
                }

                var active = profiles.GetActiveProfile();
                _logger.LogInformation("Reloading UI for switched database {ProfileId} ({Name}) at {Path}",
                    active.Id, active.Name, active.DatabasePath);
                try
                {
                    importService.ChangeDatabase(contextFactory.CreateDbContext());
                    Storage.Candidates.Clear();
                    Storage.PreviewGroups.Clear();
                    Storage.Totals = null;
                    Storage.IsConfirmingDelete = false;
                    Storage.PreviewText = Storage.StatusText = null;
                    SearchIndex.StatusText = DatabaseMaintenance.StatusText = null;
                    Backups.StatusText = null;
                    Backups.Refresh();
                    await _profilesService.InitializeDefaultProfilesAsync();
                    await Task.WhenAll(
                        _libraryViewModel.ReloadDatabaseAsync(),
                        _subscriptionsViewModel.ReloadDatabaseAsync(),
                        _subscriptionsViewModel.Rules?.ReloadDatabaseAsync() ?? Task.CompletedTask,
                        _queueViewModel.ReloadDatabaseAsync(),
                        Storage.ReloadDatabaseAsync(),
                        ProfileChoicesLoaded = LoadProfileChoicesAsync(),
                        _downloadProfiles.LoadAsync(),
                        SiteLogins.LoadAsync(),
                        RefreshProtonServerSummaryAsync(),
                        _scheduledDownloadViewModel?.ReloadDatabaseAsync() ?? Task.CompletedTask);
                    if (profiles.Queue != null)
                        await profiles.Queue.ReloadPersistedQueueAsync();
                    _logger.LogInformation("Finished reloading UI for database {ProfileId}", active.Id);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to reload UI after switching to database {ProfileId}", active.Id);
                    throw;
                }
            }
        }

        // Initialize status bar
        _backgroundJobService = backgroundJobService;
        _backgroundJobService.TrackDownloads(downloadQueueManager, action => Dispatcher.UIThread.Post(action));
        _libraryViewModel.WatchDownloads(downloadQueueManager);
        _libraryViewModel.WatchChecks();
        _statusBarViewModel = _backgroundJobService.StatusBarViewModel;

        // The status bar shows the download drive's free space when it gets low (read off the UI thread every minute)
        _diskSpaceTimer = new System.Threading.Timer(_ =>
        {
            var limit = Settings.WarnBelowFreeGb;
            var space = limit > 0 && SystemDriveInfoProvider.Instance.RootOf(Settings.DownloadFolder) is { } root
                ? SystemDriveInfoProvider.Instance.Get(root)
                : null;
            Dispatcher.UIThread.Post(() =>
            {
                var warned = _statusBarViewModel.HasLowDiskSpace;
                _statusBarViewModel.ShowDiskSpace(space, limit);
                if (warned || !_statusBarViewModel.HasLowDiskSpace)
                    return;
                _logger.LogWarning("The download drive is below the warning limit of {Limit} GB: {Space}", limit, _statusBarViewModel.LowDiskSpaceText);
                _notificationService?.ShowEvent(Services.DesktopNotifications.AppEvent.LowDiskSpace, new AppNotification
                {
                    Type = NotificationType.Warning,
                    Title = Loc.T("StatusBar.LowDiskSpace"),
                    Message = _statusBarViewModel.LowDiskSpaceText,
                    AutoDismissSeconds = 20
                }, screen: "Queue");
            });
        }, null, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1));

        // Clipboard monitoring will be initialized later
        _clipboardMonitorService = null;

        // Set default view
        _currentContentViewModel = _libraryViewModel;
        _currentView = "Library";
        InitializeUiRedesignShell();

        _logger.LogInformation("MainWindowViewModel initialized via DI");
    }

    /// <summary>
    /// Parameterless constructor for design-time support
    /// </summary>
    public MainWindowViewModel()
    {
        // Initialize logger
        _logger = LoggerService.ForContext<MainWindowViewModel>();

        // Initialize services (fallback for design-time)
        _settingsService = new SettingsService();
        _contextFactory = new SimpleDbContextFactory();
        _videoRepository = new VideoRepository(_contextFactory);
        _profilesService = new ProfilesService(new ProfileRepository(_contextFactory));
        _downloadProfiles = new ViewModels.Settings.DownloadProfilesViewModel(_profilesService);

        // Initialize download service with default settings
        _mirrorService = new MirrorService(() => Settings, _logger);
        _downloadService = new DownloadService(Settings, _videoRepository, _logger, mirrorService: _mirrorService);

        // Backups part of Settings
        Backups = new ViewModels.Settings.BackupSettingsViewModel(new BackupService(Settings, _logger), () => Settings);
        SettingsScreen = CreateSettingsScreen();
        SearchIndex = new ViewModels.Settings.SearchIndexSettingsViewModel(_contextFactory);
        DatabaseMaintenance = new ViewModels.Settings.DatabaseMaintenanceViewModel(_contextFactory);
        ObserveWindowSettings();
        InitializeSiteLogins(_contextFactory);
        Storage = new ViewModels.Settings.StorageSettingsViewModel(() => Settings, new StorageOverview(_contextFactory),
            new AutoDeleteService(_contextFactory, () => Settings));
        DownloadHistory = new DownloadHistoryViewModel(new DownloadHistoryService(_contextFactory), channelId: null);

        // Initialize library view model
        _libraryViewModel = new LibraryViewModel(_videoRepository, _contextFactory,
            settings: Settings,
            folderRepository: App.ServiceProvider?.GetService<IFolderRepository>(),
            videoStateService: App.ServiceProvider?.GetService<IVideoStateService>(),
            hoverPreviewService: App.ServiceProvider?.GetService<IHoverPreviewService>());

        // Initialize subscriptions view model
        var channelRepo = new Data.Repositories.ChannelRepository(_contextFactory);
        var playlistRepo = new Data.Repositories.PlaylistRepository(_contextFactory);
        var subscriptionService = new Services.SubscriptionService(channelRepo, playlistRepo, _videoRepository, Settings, folderRepository: new FolderRepository(_contextFactory));
        var pollingService = new Services.BackgroundPollingService(subscriptionService, Settings);
        _pollingService = pollingService;
        HookBackgroundCheckStatus();
        _subscriptionsViewModel = new SubscriptionsViewModel(subscriptionService, pollingService,
            folderRepository: App.ServiceProvider?.GetService<IFolderRepository>());
        _subscriptionsViewModel.LibraryFolderChanged += (_, _) => _ = _libraryViewModel.ReloadLibraryFoldersAsync();
        _subscriptionsViewModel.LibraryItemRenamed += (_, _) => _ = _libraryViewModel.ReloadAfterRenameAsync();
        _subscriptionsViewModel.VideosMarked += (_, _) => _ = _libraryViewModel.UpdateRowsAsync();

        // Wire up navigation events from subscriptions to library
        _subscriptionsViewModel.NavigateToChannelVideos += OnNavigateToChannelVideos;
        _subscriptionsViewModel.NavigateToPlaylistVideos += OnNavigateToPlaylistVideos;
        _libraryViewModel.FormatPickerRequested += OpenLibraryFormats;
        HookCustomDownloads(subscriptionService, null);
        InitializeDataTransfer(_contextFactory, new BackupService(Settings, _logger));

        // Initialize queue view model (requires DownloadQueueManager)
        try
        {
            var queueRepo = new Data.Repositories.DownloadQueueRepository(_contextFactory);
            var throttleService = new Services.DownloadThrottleService(Settings, _logger);
            var queueManager = new Services.DownloadQueueManager(queueRepo, _downloadService, _logger, throttleService, Settings);
            _downloadQueueManager = queueManager;
            var batchImportService = new Services.BatchImportService(_logger);
            _queueViewModel = new QueueViewModel(queueManager, _logger, batchImportService, profilesService: _profilesService);
            _queueViewModel.ShowInLibraryRequested += OnShowInLibrary;
            _queueViewModel.ConvertRequested += OnConvertDownload;
            _queueViewModel.RemoveVideoRequested += OnRemoveDownloadedVideo;
            _queueViewModel.SubscribeRequested += OpenAddSubscriptionAsync;
            HookLibraryDialogs();
            _logger.LogInformation("Queue management initialized successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize queue management. Queue view will not be available.");
            _queueViewModel = null;
            _downloadQueueManager = null;
        }

        // Initialize background import service (TartubeImportService uses DbContext directly)
        var dbContext = _contextFactory.CreateDbContext();
        var importService = new TartubeImportService(dbContext, channelRepo, playlistRepo, _videoRepository, new TartubeDataMapper());
        var importCoordinator = new TartubeImportCoordinator(importService, settingsService: _settingsService);
        _backgroundImportService = new BackgroundImportService(importCoordinator);

        // Subscribe to import completion events
        _backgroundImportService.ImportCompleted += OnImportCompleted;

        // Initialize background job service and status bar
        _backgroundJobService = new BackgroundJobService();
        _statusBarViewModel = _backgroundJobService.StatusBarViewModel;

        // Initialize clipboard monitoring (will be injected via DI in real app)
        // For now, we'll leave it null and it will be injected later
        _clipboardMonitorService = null;

        // Set default view to Library
        _currentContentViewModel = _libraryViewModel;
        _currentView = "Library";
        InitializeUiRedesignShell();

        // Load settings asynchronously and recreate service
        _ = InitializeAsync();
    }

    /// <summary>
    /// Initialize clipboard monitoring service (called after DI injection if available)
    /// </summary>
    public void InitializeClipboardMonitoring(
        IClipboardMonitorService clipboardService,
        IDownloadQueueManager queueManager,
        ISubscriptionService subscriptionService,
        Microsoft.Extensions.Logging.ILogger<ClipboardNotificationViewModel> notificationLogger)
    {
        if (_clipboardMonitorService != null)
        {
            _logger.LogWarning("Clipboard monitoring already initialized");
            return;
        }

        _clipboardMonitorService = clipboardService;

        // Initialize clipboard notification view model
        ClipboardNotificationViewModel = new ClipboardNotificationViewModel(
            notificationLogger,
            queueManager,
            subscriptionService,
            _downloadService);

        // Subscribe to clipboard URL detection events
        clipboardService.UrlDetected += OnUrlDetected;

        // Changing how the clipboard is watched in Settings takes effect right away
        Settings.ClipboardMonitor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(ClipboardMonitorSettings.Enabled)
                or nameof(ClipboardMonitorSettings.ContinuousMonitoring)
                or nameof(ClipboardMonitorSettings.PollingIntervalSeconds)))
            {
                return;
            }

            clipboardService.StopMonitoring();
            if (Settings.ClipboardMonitor.Enabled)
            {
                _ = clipboardService.StartMonitoringAsync();
            }
        };

        // Subscribe to notification close event
        if (ClipboardNotificationViewModel != null)
        {
            ClipboardNotificationViewModel.CloseRequested += (s, e) =>
            {
                IsClipboardNotificationVisible = false;
            };
        }

        _logger.LogInformation("Clipboard monitoring initialized in MainWindowViewModel");
    }

    /// <summary>
    /// Handle clipboard URL detection
    /// </summary>
    private async void OnUrlDetected(object? sender, UrlDetectionResult urlResult)
    {
        try
        {
            _logger.LogInformation("URL detected from clipboard: {Type} - {Url}", urlResult.UrlType, urlResult.NormalizedUrl);

            // Check if auto-add is enabled
            if (Settings?.ClipboardMonitor?.AutoAddToQueue == true && _downloadQueueManager != null)
            {
                // Auto-add to queue without showing notification
                _logger.LogInformation("Auto-adding URL to queue: {Url}", urlResult.NormalizedUrl);
                await _downloadQueueManager.AddToQueueAsync(urlResult.NormalizedUrl);
            }
            else
            {
                // Show notification popup
                await ShowClipboardNotificationAsync(urlResult);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to handle detected URL: {Url}", urlResult.NormalizedUrl);
        }
    }

    /// <summary>
    /// Show clipboard notification with detected URL
    /// </summary>
    private async System.Threading.Tasks.Task ShowClipboardNotificationAsync(UrlDetectionResult urlResult)
    {
        if (ClipboardNotificationViewModel == null)
        {
            _logger.LogWarning("Cannot show clipboard notification - ViewModel not initialized");
            return;
        }

        try
        {
            _logger.LogInformation("Showing clipboard notification for: {Url}", urlResult.NormalizedUrl);

            // Show notification with preview enabled
            var showPreview = Settings?.ClipboardMonitor?.ShowPreviewInfo ?? true;
            await ClipboardNotificationViewModel.ShowNotificationAsync(urlResult, showPreview);

            // Set visibility
            IsClipboardNotificationVisible = true;

            // Auto-dismiss if configured
            var timeout = Settings?.ClipboardMonitor?.NotificationTimeoutSeconds ?? 0;
            if (timeout > 0)
            {
                _ = ClipboardNotificationViewModel.AutoDismissAfterAsync(timeout);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to show clipboard notification");
        }
    }

    private async System.Threading.Tasks.Task InitializeAsync()
    {
        await LoadSettingsAsync();
        RecreateDownloadService();
    }

    private async Task LoadSettingsAsync()
    {
        try
        {
            Settings = await _settingsService.LoadSettingsAsync();
            ApplyLayoutFromSettings(save: false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load settings");
            Settings = new AppSettings();
        }
    }

    private DownloadService CreateDownloadService() =>
        new(Settings, _videoRepository, _logger, App.ServiceProvider?.GetService<ICredentialService>(), _ytDlpRunner, _vpnGatewayManager,
            App.ServiceProvider?.GetService<IProfileRepository>(), _mirrorService);

    private void RecreateDownloadService()
    {
        // Recreate download service with updated settings, and with the site logins and profiles of the app
        _downloadService = CreateDownloadService();
    }

    /// <summary>
    /// Initialize theme service (called after DI injection)
    /// </summary>
    public void InitializeThemeService(IThemeService themeService)
    {
        _themeService = themeService;

        // Populate available themes
        AvailableThemes.Clear();
        foreach (var theme in themeService.AvailableThemes)
        {
            AvailableThemes.Add(theme);
        }

        // Set current theme selection
        var currentThemeId = Settings?.Theme ?? "ClassicDark";
        SelectedTheme = AvailableThemes.FirstOrDefault(t => t.Id == currentThemeId)
                        ?? AvailableThemes.FirstOrDefault(t => t.Id == "ClassicDark");
        NotifyThemeDisplayChanged();

        _logger.LogInformation("Theme service initialized. Current theme: {Theme}", SelectedTheme?.Id);
    }

    /// <summary>
    /// Handle theme selection change
    /// </summary>
    partial void OnSelectedThemeChanged(ThemeInfo? value)
    {
        NotifyThemeDisplayChanged();

        if (value == null || _themeService == null)
            return;

        try
        {
            _themeService.SetTheme(value.Id);
            _logger.LogInformation("Theme changed to: {Theme}", value.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to change theme to: {Theme}", value.Id);
        }
    }

    [RelayCommand]
    private void ShowAddDownloadDialog()
    {
        OpenAddDownloadWithUrl(string.Empty);
        CopiedLinkTaken = TakeCopiedLinkAsync();
    }

    /// <summary>Optional yt-dlp format string (-f) in the Add Download dialog; empty uses the profile or Settings.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddDownloadOptionsError), nameof(HasAddDownloadOptionsError))]
    private string _downloadFormatString = string.Empty;

    /// <summary>Optional file name (without extension) in the Add Download dialog; empty names the file as usual.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddDownloadOptionsError), nameof(HasAddDownloadOptionsError))]
    private string _downloadFileName = string.Empty;

    /// <summary>Why the format string or the file name in Add Download cannot be used, or null.</summary>
    public string? AddDownloadOptionsError =>
        ProfileValidator.ValidateFormatString(DownloadFormatString) ?? ChosenFileName.Validate(DownloadFileName);

    /// <summary>Why the download could not be put in the queue, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAddDownloadError))]
    private string? _addDownloadError;

    public bool HasAddDownloadError => AddDownloadError != null;

    public bool HasAddDownloadOptionsError => AddDownloadOptionsError != null;

    /// <summary>Optional clip start timestamp (e.g. "0:30" or "00:01:15") in Add Download dialog.</summary>
    [ObservableProperty]
    private string _clipStartTime = string.Empty;

    /// <summary>Optional clip end timestamp (e.g. "2:00" or blank for end) in Add Download dialog.</summary>
    [ObservableProperty]
    private string _clipEndTime = string.Empty;

    /// <summary>Validation error shown when clip start/end timestamps are malformed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasClipRangeError))]
    private string? _clipRangeError;

    public bool HasClipRangeError => !string.IsNullOrWhiteSpace(ClipRangeError);

    /// <summary>Opens the Add Download dialog pre-filled with a URL (e.g. from drag-and-drop).</summary>
    public void OpenAddDownloadWithUrl(string url)
    {
        OnPropertyChanged(nameof(AvailableVpnRoutes));
        SelectedVpnRoute = VpnRoutes.Default;
        AddDownloadError = null;
        ClipStartTime = string.Empty;
        ClipEndTime = string.Empty;
        ClipRangeError = null;
        DownloadFormatString = string.Empty;
        DownloadFileName = string.Empty;
        ProfileChoicesLoaded = LoadProfileChoicesAsync();
        CancelFormatListing();
        ClearLinkPreview();
        SkipLibrary = false;
        TemporaryDownload = false;
        AddWithoutDownloading = false;
        SaveFolder = DownloadService.AppDownloadFolder(Settings);
        IsAddDownloadDialogOpen = true;
        NewDownloadUrl = url?.Trim() ?? string.Empty;
    }

    /// <summary>Handles URLs dropped onto the main window: 1 URL opens Add Download; 2+ open Queue Add Multiple URLs.</summary>
    public void HandleDroppedUrls(IReadOnlyList<string> urls)
    {
        if (urls.Count == 0)
            return;

        if (IsSettingsOverlayVisible)
            _ = CloseSettingsOverlayCommand.ExecuteAsync(null);

        if (urls.Count == 1)
        {
            _logger.LogInformation("Dropped 1 URL onto window; opening Add Download dialog: {Url}", urls[0]);
            OpenAddDownloadWithUrl(urls[0]);
            return;
        }

        _logger.LogInformation("Dropped {Count} URLs onto window; opening Queue Add Multiple URLs dialog", urls.Count);
        NavigateToQueue();
        if (_queueViewModel != null)
        {
            _queueViewModel.OpenAddMultiple(urls, skipLibrary: false);
        }
        else
        {
            OpenAddDownloadWithUrl(urls[0]);
        }
    }

    /// <summary>Whether the drag over the window brings video or audio files and no links.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDropZones))]
    [NotifyPropertyChangedFor(nameof(DropTitle))]
    [NotifyPropertyChangedFor(nameof(DropText))]
    private bool _isFileDrag;

    public string DropTitle => Loc.T(IsFileDrag ? "Main.DropFilesToAdd" : "Main.DropLinkToAddDownload");

    public string DropText => Loc.T(IsFileDrag ? "Main.DroppedFilesStay" : "Main.DropAVideoPlaylistOr");

    /// <summary>
    /// Video and audio files dropped on the window are added to the library, into the library folder that is open
    /// (Tartube: the folder selected in the Videos tab).
    /// </summary>
    public Task HandleDroppedFilesAsync(IReadOnlyList<string> files)
    {
        if (files.Count == 0)
            return Task.CompletedTask;
        _logger.LogInformation("Dropped {Count} video or audio files onto the window", files.Count);
        if (IsSettingsOverlayVisible)
            _ = CloseSettingsOverlayCommand.ExecuteAsync(null);
        var toOpenFolder = IsLibraryActive;
        if (!IsLibraryActive)
            NavigateToLibrary();
        return _libraryViewModel.AddChosenFilesAsync(files, toOpenFolder);
    }

    /// <summary>For the command line, which cannot drag: drops these files (one per line) on the window.</summary>
    [RelayCommand]
    private Task DropFilesAsync(string? files) =>
        HandleDroppedFilesAsync(UrlDropParser.MediaFiles((files ?? string.Empty).Split(['\r', '\n', '|'], StringSplitOptions.RemoveEmptyEntries)));

    /// <summary>Refreshes the active page (Library or Subscriptions) on F5 / Ctrl+R.</summary>
    public void RefreshActiveView()
    {
        if (IsLibraryActive && _libraryViewModel != null)
        {
            _logger.LogDebug("Shortcut refresh: Library");
            _ = _libraryViewModel.RefreshCommand.ExecuteAsync(null);
        }
        else if (IsSubscriptionsActive && _subscriptionsViewModel != null)
        {
            _logger.LogDebug("Shortcut refresh: Subscriptions");
            if (_subscriptionsViewModel.RefreshCommand.CanExecute(null))
                _subscriptionsViewModel.RefreshCommand.Execute(null);
        }
    }

    private async Task LoadProfileChoicesAsync()
    {
        var choices = await ProfileChoice.LoadAsync(_profilesService, _logger);
        AvailableProfiles = choices;
        SelectedProfile = choices[0];
    }

    [RelayCommand]
    private void CloseAddDownloadDialog()
    {
        IsAddDownloadDialogOpen = false;
        ClipStartTime = string.Empty;
        ClipEndTime = string.Empty;
        ClipRangeError = null;
        DownloadFormatString = string.Empty;
        DownloadFileName = string.Empty;
        CancelFormatListing();
        TemporaryDownload = false;
    }

    /// <summary>
    /// Puts the video in the library without downloading it: the queue fetches its details, on the route and with the
    /// profile chosen. As in Tartube, one that is already there is not added again.
    /// </summary>
    private async Task AddToLibraryOnlyAsync(string url)
    {
        AddDownloadError = null;
        if (_downloadQueueManager == null)
            return;

        try
        {
            if (_queueViewModel != null && await _queueViewModel.DescribeDuplicateOfAsync(url) is { } duplicate)
            {
                _logger.LogInformation("Add to the library without downloading: {Url} is a duplicate", url);
                AddDownloadError = duplicate;
                return;
            }

            await _downloadQueueManager.RemoveEndedAsync(url);
            await _downloadQueueManager.AddToQueueAsync(url, DownloadPriority.Normal, VpnRoutes.Selection(SelectedVpnRoute),
                SelectedProfile?.Id, null, false, null, new DownloadChoices(CheckOnly: true));
            _logger.LogInformation("Added without downloading: {Url}, Profile={Profile}", url, SelectedProfile?.Name ?? "(settings)");
            CloseAddDownloadDialog();
            NavigateToQueue();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add without downloading: {Url}", url);
            AddDownloadError = Loc.F("AddDownload.CouldNotAdd", ex.Message);
        }
    }

    private static bool IsChannelPage(string url) =>
        SubscriptionUrls.IsListPage(url) && !url.Contains("playlist?list=", StringComparison.OrdinalIgnoreCase);

    private Task OpenAddSubscriptionAsync(string url, string? vpnRoute, int? profileId)
    {
        _logger.LogInformation("Add download: {Url} is a channel; opening + Add in Subscriptions", url);
        NavigateToSubscriptions();
        return _subscriptionsViewModel.OpenAddSubscriptionAsync(url, vpnRoute, profileId);
    }

    [RelayCommand]
    private async Task AddDownloadAsync()
    {
        if (string.IsNullOrWhiteSpace(NewDownloadUrl))
            return;

        if (AddWithoutDownloading)
        {
            await AddToLibraryOnlyAsync(NewDownloadUrl.Trim());
            return;
        }

        if (!DownloadSectionParser.TryBuild(ClipStartTime, ClipEndTime, out var downloadSections, out var clipError))
        {
            ClipRangeError = clipError;
            _logger.LogWarning("Invalid clip range in Add Download dialog: Start='{Start}', End='{End}' ({Error})",
                ClipStartTime, ClipEndTime, clipError ?? "");
            return;
        }

        ClipRangeError = null;
        AddDownloadError = null;

        if (AddDownloadOptionsError is { } optionsError)
        {
            _logger.LogWarning("Add download: the format or file name cannot be used ({Error})", optionsError);
            return;
        }

        // The queue shows the progress, and starts by itself
        if (_downloadQueueManager != null)
        {
            var url = NewDownloadUrl.Trim();
            var profile = SelectedProfile ?? ProfileChoice.UseSettings;
            var skipLibrary = SkipLibrary;
            var choices = PickedChoices();
            // A temporary download goes into the Temporary folder, whatever folder was chosen
            var saveFolder = choices.IsTemporary ? TemporaryVideos.FolderIn(DownloadService.AppDownloadFolder(Settings)) : SaveFolder;
            // Leave the normal destination unset so the library can organise a video by its source.
            if (!skipLibrary && saveFolder == DownloadService.AppDownloadFolder(Settings))
                saveFolder = null;

            // For these the queue's dialog does not ask about duplicates, and nothing would be added
            if ((skipLibrary || downloadSections != null) && _downloadQueueManager.IsInQueue(url))
            {
                _logger.LogInformation("Add download: already in the queue: {Url}", url);
                AddDownloadError = Loc.T("Queue.AlreadyInTheQueue");
                return;
            }

            var entered = (Folder: SaveFolder, Profile: SelectedProfile, Route: SelectedVpnRoute, Clip: (ClipStartTime, ClipEndTime),
                Format: DownloadFormatString, FileName: DownloadFileName, Temporary: TemporaryDownload);
            CancelFormatListing();
            TemporaryDownload = false;
            IsAddDownloadDialogOpen = false;
            NewDownloadUrl = string.Empty;
            ClipStartTime = string.Empty;
            ClipEndTime = string.Empty;
            DownloadFormatString = string.Empty;
            DownloadFileName = string.Empty;

            // A channel's page is no video: + Add in Subscriptions takes it (Tartube makes a channel of it too)
            if (!skipLibrary && IsChannelPage(url))
            {
                await OpenAddSubscriptionAsync(url, SelectedVpnRoute, profile.Id);
                return;
            }

            // A playlist's page, or a stream that has not ended: the queue's dialog shows the playlist or offers to record
            if (!skipLibrary && downloadSections == null && choices.IsEmpty && saveFolder == null && _queueViewModel != null &&
                await _queueViewModel.AskAboutPlaylistOrLivestreamAsync(url, SelectedVpnRoute, profile.Id))
            {
                _logger.LogInformation("Add download: {Url} is a playlist or a livestream; asking in the queue", url);
                NavigateToQueue();
                return;
            }

            // Already in the library or queue: the queue's dialog asks Download anyway / Skip / Open folder
            if (!skipLibrary && downloadSections == null &&
                _queueViewModel != null &&
                await _queueViewModel.WarnIfDuplicateAsync(url, SelectedVpnRoute, profile.Id, choices, saveFolder))
            {
                _logger.LogInformation("Add download: {Url} is a duplicate; asking in the queue", url);
                NavigateToQueue();
                return;
            }

            try
            {
                await _downloadQueueManager.RemoveEndedAsync(url);
                if (!choices.IsEmpty)
                {
                    await _downloadQueueManager.AddToQueueAsync(url, DownloadPriority.Normal, VpnRoutes.Selection(SelectedVpnRoute),
                        profile.Id, downloadSections, skipLibrary, saveFolder, choices);
                }
                else if (skipLibrary || (!string.IsNullOrWhiteSpace(saveFolder) && saveFolder != DownloadService.AppDownloadFolder(Settings)))
                {
                    await _downloadQueueManager.AddToQueueAsync(url, DownloadPriority.Normal, VpnRoutes.Selection(SelectedVpnRoute),
                        profile.Id, downloadSections, skipLibrary, saveFolder);
                }
                else if (downloadSections != null)
                {
                    await _downloadQueueManager.AddToQueueAsync(url, DownloadPriority.Normal, VpnRoutes.Selection(SelectedVpnRoute), profile.Id, downloadSections);
                }
                else if (profile.Id == null)
                {
                    await _downloadQueueManager.AddToQueueAsync(url, DownloadPriority.Normal, VpnRoutes.Selection(SelectedVpnRoute));
                }
                else
                {
                    await _downloadQueueManager.AddToQueueAsync(url, DownloadPriority.Normal, VpnRoutes.Selection(SelectedVpnRoute), profile.Id);
                }

                _logger.LogInformation("Download added: {Url}, Profile={Profile}, Clip={Clip}, Temporary={Temporary}, Format={Format}, Subtitles={Subtitles}, FileName={FileName}",
                    url, profile.Name, downloadSections ?? "(full)", choices.IsTemporary, choices.FormatSelector ?? "(profile)",
                    choices.SubtitleLanguages ?? "(profile)", choices.FileName ?? "(usual)");
                NavigateToQueue();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to add download: {Url}", url);
                // Nothing was queued: show what was entered again, and why
                OpenAddDownloadWithUrl(url);
                await ProfileChoicesLoaded;
                (SaveFolder, SelectedVpnRoute, SkipLibrary) = (entered.Folder, entered.Route, skipLibrary);
                SelectedProfile = AvailableProfiles.FirstOrDefault(p => p.Id == entered.Profile?.Id) ?? SelectedProfile;
                (ClipStartTime, ClipEndTime) = entered.Clip;
                (DownloadFormatString, DownloadFileName, TemporaryDownload) = (entered.Format, entered.FileName, entered.Temporary);
                AddDownloadError = Loc.F("AddDownload.CouldNotAdd", ex.Message);
            }

            return;
        }

        var downloadItem = new DownloadItem
        {
            Url = NewDownloadUrl,
            VpnRoute = VpnRoutes.Selection(SelectedVpnRoute),
            ProfileId = SelectedProfile?.Id,
            DownloadSections = downloadSections,
            FormatSelector = PickedChoices().FormatSelector,
            FileName = ChosenFileName.Normalize(DownloadFileName),
            SkipLibrary = SkipLibrary,
            SaveFolder = SaveFolder,
            Status = DownloadStatus.Queued,
            ProgressInfo = Loc.T("MainWindow.FetchingInfo")
        };

        DownloadItems.Add(downloadItem);
        IsAddDownloadDialogOpen = false;
        NewDownloadUrl = string.Empty;

        // Start download process in background
        _ = Task.Run(async () =>
        {
            try
            {
                // Fetch video info first
                var videoInfo = await _downloadService.FetchVideoInfoAsync(downloadItem);

                if (videoInfo != null)
                {
                    // Start actual download
                    await _downloadService.DownloadVideoAsync(downloadItem);
                }
            }
            catch (Exception ex)
            {
                downloadItem.Status = DownloadStatus.Failed;
                downloadItem.ErrorMessage = ex.Message;
            }
        });
    }

    [RelayCommand]
    private void NavigateToDownloads()
    {
        CurrentView = "Downloads";
        CurrentContentViewModel = this;
    }

    [RelayCommand]
    private void NavigateToQueue()
    {
        if (_queueViewModel != null)
        {
            CurrentView = "Queue";
            CurrentContentViewModel = _queueViewModel;
        }
        else
        {
            _logger.LogWarning("Queue view not available");
        }
    }

    internal void ShowTerminal(TerminalInstance terminal)
    {
        if (_queueViewModel == null)
            return;

        _ = CloseSettingsOverlayCommand.ExecuteAsync(null);
        NavigateToQueue();
        _queueViewModel.SelectedTabIndex = QueueViewModel.TerminalTabIndex;
        if (_queueViewModel.TerminalState.Sessions.Contains(terminal))
            _queueViewModel.TerminalState.SelectedTerminal = terminal;
    }

    /// <summary>Shows a screen by name, for the tray and a click on an OS notification ("Queue", "Subscriptions").</summary>
    public void ShowScreen(string screen)
    {
        _logger.LogInformation("Showing screen {Screen}", screen);
        IsSettingsOverlayVisible = false;
        switch (screen)
        {
            case "Queue":
                NavigateToQueue();
                break;
            case "Subscriptions":
                NavigateToSubscriptions();
                break;
            default:
                NavigateToLibrary();
                break;
        }
    }

    /// <summary>Check all subscriptions, each as its own operation, as the Subscriptions screen does (for the tray).</summary>
    public Task CheckAllSubscriptionsAsync() => _subscriptionsViewModel.CheckAllNowCommand.ExecuteAsync(null);

    public Task DownloadAllSubscriptionsAsync() => _subscriptionsViewModel.DownloadAllAsync();

    /// <summary>Ends every check that runs, and a custom download that checks or queues.</summary>
    public void StopSubscriptionChecks()
    {
        _subscriptionsViewModel.StopChecks();
        RunCustomDownloadCommand.Cancel();
    }

    internal Task RefreshLibraryAfterPlaybackAsync() => _libraryViewModel.UpdatePlayedRowsAsync();

    [RelayCommand]
    private void NavigateToLibrary()
    {
        CurrentView = "Library";
        CurrentContentViewModel = _libraryViewModel;
        _ = _libraryViewModel.RefreshSystemViewCountsAsync();
        // Playlists may have been added to the channel shown
        _ = _libraryViewModel.LoadChannelPlaylistsAsync();
    }

    /// <summary>Shows a finished download in the Library: all channels, searched by its title.</summary>
    private void OnShowInLibrary(string title)
    {
        _logger.LogInformation("Showing download in library: {Title}", title);
        _libraryViewModel.ClearChannelFilterCommand.Execute(null);
        _libraryViewModel.SearchQuery = title;
        CurrentView = "Library";
        CurrentContentViewModel = _libraryViewModel;
    }

    /// <summary>What the Library's and Subscriptions' dialogs and menus need from elsewhere in the window.</summary>
    private void HookLibraryDialogs()
    {
        _libraryViewModel.DownloadOutsideRequested += urls =>
        {
            NavigateToQueue();
            _queueViewModel?.OpenAddMultiple(urls, skipLibrary: true);
        };
        _libraryViewModel.VideoCommand.Describe = source => source switch
        {
            Models.Data.Channel channel => _downloadService.DescribeSourceCommandAsync(isChannel: true, channel.Id),
            Models.Data.Playlist playlist => _downloadService.DescribeSourceCommandAsync(isChannel: false, playlist.Id),
            _ => _downloadService.DescribeCommandAsync((Models.Data.Video)source)
        };
        _libraryViewModel.VideoCommand.RunTest = (command, token) => SystemInfo.SimulateAsync(Settings, command, cancellationToken: token);
        _libraryViewModel.DownloadOptions.EditProfileRequested += id => _ = _downloadProfiles.OpenEditorAsync(id);
        _subscriptionsViewModel.ProfileEditorRequested += id => _ = _downloadProfiles.OpenEditorAsync(id);
        _downloadProfiles.ProfileSaved += profile =>
        {
            _libraryViewModel.DownloadOptions.ProfileSaved(profile);
            _ = _subscriptionsViewModel.ProfileSavedAsync(profile);
        };
    }

    /// <summary>Convert format… of a finished download: the dialog is the Library's.</summary>
    private void OnConvertDownload(Models.Data.Video video)
    {
        NavigateToLibrary();
        _libraryViewModel.OpenConvertVideoCommand.Execute(video);
    }

    /// <summary>Remove from library… of a finished download: the question is the Library's.</summary>
    private void OnRemoveDownloadedVideo(Models.Data.Video video)
    {
        NavigateToLibrary();
        _libraryViewModel.RequestDeleteVideoCommand.Execute(video);
    }

    private async void OnNavigateToChannelVideos(int channelId, string channelName)
    {
        _logger.LogInformation("Navigating to library filtered by channel: {ChannelName} (ID: {ChannelId})", channelName, channelId);

        // Set the filter first, because the view shows the filters that are set when it is shown
        var loading = _libraryViewModel.SetChannelFilterAsync(channelId);

        CurrentView = "Library";
        CurrentContentViewModel = _libraryViewModel;
        await loading;
    }

    private async void OnNavigateToPlaylistVideos(int playlistId, string playlistName)
    {
        _logger.LogInformation("Navigating to library filtered by playlist: {PlaylistName} (ID: {PlaylistId})", playlistName, playlistId);

        // Set the filter first, because the view shows the filters that are set when it is shown
        var loading = _libraryViewModel.SetPlaylistFilterAsync(playlistId);

        CurrentView = "Library";
        CurrentContentViewModel = _libraryViewModel;
        await loading;
    }

    [RelayCommand]
    private void NavigateToSubscriptions()
    {
        CurrentView = "Subscriptions";
        CurrentContentViewModel = _subscriptionsViewModel;
        _ = _subscriptionsViewModel.RefreshFoldersInUseAsync();
    }

    /// <summary>Playlists live in Subscriptions, on their own tab.</summary>
    [RelayCommand]
    private void NavigateToPlaylists()
    {
        NavigateToSubscriptions();
        _subscriptionsViewModel.SelectedTabIndex = SubscriptionsViewModel.PlaylistsTab;
    }

    /// <summary>Channels live in Subscriptions, on their own tab.</summary>
    [RelayCommand]
    private void NavigateToChannels()
    {
        NavigateToSubscriptions();
        _subscriptionsViewModel.SelectedTabIndex = SubscriptionsViewModel.ChannelsTab;
    }

    /// <summary>Opens Settings at one page, as the welcome screen does for choosing where downloads go.</summary>
    public void OpenSettingsAt(Models.SettingsSection section)
    {
        NavigateToSettings();
        SettingsScreen.ShowSection(section);
    }

    [RelayCommand]
    private void NavigateToSettings()
    {
        SyncStagedAppUpdateState();
        Backups.Refresh();
        SettingsScreen.Open();
        _ = SiteLogins.LoadAsync();
        RefreshDropZones();
        RefreshCustomDownloads();
        OnPropertyChanged(nameof(IsTrayMissing));
        IsSettingsOverlayVisible = true;
        _ = RefreshProtonServerSummaryAsync();
        _ = _downloadProfiles.LoadAsync();
    }

    [RelayCommand]
    private async Task CloseSettingsOverlay()
    {
        if (!IsSettingsOverlayVisible)
        {
            return;
        }

        IsSettingsOverlayVisible = false;
        await SettingsScreen.CloseAsync();
    }

    /// <summary>Runs setup trying browsers in automatic order (Brave first).</summary>
    [RelayCommand]
    private Task RunProtonAutomaticSetup() => RunProtonSetupAsync(null);

    /// <summary>Runs setup in the browser picked from the "Open in" menu.</summary>
    [RelayCommand]
    private Task RunProtonSetupIn(ProtonBrowserOption? browser) =>
        browser is { IsSupported: false } ? Task.CompletedTask : RunProtonSetupAsync(browser);

    private async Task RunProtonSetupAsync(ProtonBrowserOption? browser)
    {
        if (_protonVpnExportService == null)
        {
            VpnImportStatus = Loc.T("MainWindow.AutomaticProtonSetupIsUnavailable");
            return;
        }
        if (IsVpnImportBusy)
            return;

        IsVpnImportBusy = true;
        VpnImportStatus = browser == null
            ? Loc.T("MainWindow.PreparingAutomaticProtonSetup")
            : Loc.F("MainWindow.PreparingProtonSetupIn", browser.Name);
        _logger.LogInformation("Proton setup requested: Browser={Browser}", browser?.Name ?? "automatic");
        try
        {
            var progress = new Progress<string>(message => VpnImportStatus = Loc.Shown(message));
            var result = await _protonVpnExportService.RunSetupAsync(browser?.Path, progress);
            VpnImportStatus = result.Success
                ? result.Message
                : Loc.F("MainWindow.AutomaticSetupFailedYouCan", result.Message);
            OnPropertyChanged(nameof(ManagedVpnRoutes));
            OnPropertyChanged(nameof(HasManagedVpnRoutes));
            OnPropertyChanged(nameof(AvailableVpnRoutes));
            await RefreshProtonServerSummaryAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected failure during automatic Proton setup");
            VpnImportStatus = Loc.F("MainWindow.AutomaticSetupFailedUseFolder", ex.Message);
        }
        finally
        {
            IsVpnImportBusy = false;
        }
    }

    /// <summary>
    /// Updates the "N Proton servers usable, M blocked" line shown under the setup buttons.
    /// </summary>
    public async Task RefreshProtonServerSummaryAsync()
    {
        if (_vpnGatewayManager == null)
            return;
        try
        {
            var counts = await _vpnGatewayManager.GetProtonServerCountsAsync();
            ProtonServerSummary = counts.Usable == 0 && counts.Blocked == 0
                ? string.Empty
                : Loc.F("MainWindow.ProtonServersSummary", counts.Usable, counts.Blocked);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read Proton server counts");
        }
    }

    [RelayCommand]
    private async Task ClearBlockedVpnServers()
    {
        if (_vpnGatewayManager == null)
            return;
        try
        {
            var count = await _vpnGatewayManager.UnblockProtonServersAsync();
            VpnImportStatus = count == 0
                ? Loc.T("MainWindow.NoProtonServersWereBlocked")
                : Loc.F(count == 1 ? "MainWindow.Cleared1BlockedProtonServer" : "MainWindow.ClearedBlockedProtonServers", count);
            await RefreshProtonServerSummaryAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to clear blocked VPN servers");
            VpnImportStatus = Loc.F("MainWindow.CouldNotClearBlockedServers", ex.Message);
        }
    }

    public async Task ImportVpnConfigsFromFolderAsync(string folder)
    {
        if (_vpnGatewayManager == null)
        {
            VpnImportStatus = Loc.T("MainWindow.TheVPNGatewayManagerIs");
            return;
        }

        IsVpnImportBusy = true;
        VpnImportStatus = Loc.T("MainWindow.ImportingAllWireGuardConfigs");
        try
        {
            var result = await _vpnGatewayManager.ImportWireGuardConfigsFromFolderAsync(folder);
            VpnImportStatus = result.Errors.Count > 0
                ? Loc.Join(" ", result.Errors.Prepend(result.Message).Select(Loc.Shown))
                : Loc.Shown(result.Message);
            OnPropertyChanged(nameof(ManagedVpnRoutes));
            OnPropertyChanged(nameof(HasManagedVpnRoutes));
            OnPropertyChanged(nameof(AvailableVpnRoutes));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to bulk import WireGuard configs");
            VpnImportStatus = Loc.F("ImportWizard.ImportFailed2", ex.Message);
        }
        finally
        {
            IsVpnImportBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveVpnRoute(ManagedVpnRoute? route)
    {
        if (route == null || _vpnGatewayManager == null)
            return;
        try
        {
            if (await _vpnGatewayManager.RemoveRouteAsync(route.Name))
            {
                VpnImportStatus = Loc.F("MainWindow.Removed", route.Name);
                OnPropertyChanged(nameof(ManagedVpnRoutes));
                OnPropertyChanged(nameof(HasManagedVpnRoutes));
                OnPropertyChanged(nameof(AvailableVpnRoutes));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove managed VPN route");
            VpnImportStatus = Loc.F("MainWindow.RemoveFailed", ex.Message);
        }
    }

    /// <summary>
    /// Save Settings now instead of a moment later. Settings saves by itself; this is for code and commands that
    /// need the file written before they go on.
    /// </summary>
    [RelayCommand]
    private async Task SaveSettings()
    {
        var result = await SettingsScreen.SaveNowAsync();
        _logger.LogInformation("Settings saved on request: {State}", result.State);
    }

    [RelayCommand]
    private void CancelDownload(DownloadItem? item)
    {
        if (item != null)
        {
            item.Status = DownloadStatus.Cancelled;
            item.ProgressInfo = Loc.T("MainWindow.Cancelled");
        }
    }

    [RelayCommand]
    private void RetryDownload(DownloadItem? item)
    {
        if (item != null)
        {
            item.Status = DownloadStatus.Queued;
            item.Progress = 0;
            item.ProgressInfo = Loc.T("MainWindow.Retrying");

            // Restart download in background
            _ = Task.Run(async () =>
            {
                try
                {
                    await _downloadService.DownloadVideoAsync(item);
                }
                catch (Exception ex)
                {
                    item.Status = DownloadStatus.Failed;
                    item.ErrorMessage = ex.Message;
                }
            });
        }
    }

    [RelayCommand]
    private void RemoveDownload(DownloadItem? item)
    {
        if (item != null)
        {
            DownloadItems.Remove(item);
        }
    }

    [RelayCommand]
    private void ViewLogs()
    {
        if (global::Avalonia.Application.Current?.ApplicationLifetime is not
            global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner } desktop)
            return;
        if (desktop.Windows.OfType<LogViewerWindow>().FirstOrDefault() is { } window)
        {
            window.Activate();
            return;
        }
        new LogViewerWindow().Show(owner);
    }

    // ===== Background Import Management =====

    /// <summary>
    /// Store reference to import wizard window for reopening
    /// </summary>
    public void SetImportWizardWindow(ImportWizardView window)
    {
        _importWizardWindow = window;

        // Subscribe to background import service property changes
        _backgroundImportService.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(BackgroundImportService.IsImporting))
            {
                IsBackgroundImportActive = _backgroundImportService.IsImporting;
            }
            else if (e.PropertyName == nameof(BackgroundImportService.ProgressPercent))
            {
                ImportProgressPercent = _backgroundImportService.ProgressPercent;
            }
            else if (e.PropertyName == nameof(BackgroundImportService.ProgressMessage))
            {
                ImportProgressMessage = _backgroundImportService.ProgressMessage;
            }
        };
    }

    /// <summary>
    /// Get the background import service (for ImportWizardViewModel to use)
    /// </summary>
    public BackgroundImportService GetBackgroundImportService() => _backgroundImportService;

    /// <summary>
    /// Show/reopen the import wizard window
    /// </summary>
    [RelayCommand]
    private void ShowImportProgress()
    {
        if (_importWizardWindow != null)
        {
            _importWizardWindow.Show();
            _importWizardWindow.Activate();
            _logger.LogInformation("Reopened import wizard window");
        }
    }

    /// <summary>
    /// Hide import progress indicator (import continues in background)
    /// </summary>
    [RelayCommand]
    private void HideImportProgress()
    {
        IsBackgroundImportActive = false;
        _logger.LogInformation("Hidden import progress indicator");
    }

    /// <summary>
    /// Handle import completion event
    /// </summary>
    private void OnImportCompleted(object? sender, ImportCompletedEventArgs e)
    {
        _logger.LogInformation("Import completed event received. Success: {Success}", e.Result.Success);
        if (e.Result.Success)
            ReadLibraryAgain();

        // Auto-hide progress indicator after 5 seconds on completion
        _ = Task.Run(async () =>
        {
            await Task.Delay(5000);
            IsBackgroundImportActive = false;
        });
    }

    /// <summary>
    /// Open the File Scanner window to match video files to database records
    /// </summary>
    [RelayCommand]
    private void ShowFileScanner()
    {
        var fileScannerWindow = new FileScannerView();

        // Subscribe to scan completed event to refresh library
        fileScannerWindow.ScanCompleted += async (sender, args) =>
        {
            _logger.LogInformation("File scan completed - refreshing library view");

            // Refresh the library view if it's currently displayed or initialized
            if (_libraryViewModel != null)
            {
                await _libraryViewModel.RefreshCommand.ExecuteAsync(null);
                _logger.LogInformation("Library view refreshed after file scan");
            }
        };

        fileScannerWindow.Show();
        _logger.LogInformation("Opened file scanner window");
    }

    private void SyncStagedAppUpdateState()
    {
        if (_appUpdateService?.StagedUpdate is { } staged)
        {
            IsAppUpdateAvailable = false;
            IsAppUpdateReadyToRestart = true;
            AppUpdateStatusText = Loc.F("MainWindow.ReadyToInstallVRestart", staged.Version);
        }
    }

    [RelayCommand(CanExecute = nameof(IsAppUpdateNotBusy))]
    private async Task CheckForAppUpdatesAsync()
    {
        var updater = _appUpdateService ?? App.ServiceProvider?.GetService(typeof(IAppUpdateService)) as IAppUpdateService;
        if (updater == null)
        {
            AppUpdateStatusText = Loc.T("MainWindow.UpdateServiceIsUnavailable");
            return;
        }

        try
        {
            IsCheckingAppUpdate = true;
            AppUpdateStatusText = Loc.T("MainWindow.CheckingForJo3baUpdates");

            var result = await updater.CheckForUpdatesAsync();
            _latestAppUpdateCheck = result;

            if (!result.Success)
            {
                AppUpdateStatusText = Loc.Shown(result.ErrorMessage) ?? Loc.T("MainWindow.FailedToCheckForApp");
                _notificationService?.ShowWarning(Loc.T("MainWindow.AppUpdateCheckFailed"), AppUpdateStatusText);
                return;
            }

            await _settingsService.SaveSettingsAsync(Settings);

            if (updater.StagedUpdate != null &&
                string.Equals(updater.StagedUpdate.Version, result.LatestVersion, StringComparison.OrdinalIgnoreCase))
            {
                SyncStagedAppUpdateState();
                return;
            }

            if (result.UpdateAvailable)
            {
                IsAppUpdateAvailable = result.CanDownloadInApp;
                IsAppUpdateReadyToRestart = false;
                AppUpdateStatusText = result.CanDownloadInApp
                    ? Loc.F("MainWindow.UpdateAvailableV", result.LatestVersion)
                    : Loc.F("MainWindow.UpdateVIsAvailableOn", result.LatestVersion);
            }
            else
            {
                IsAppUpdateAvailable = false;
                IsAppUpdateReadyToRestart = false;
                AppUpdateStatusText = Loc.F("MainWindow.YouReUpToDate", result.CurrentVersion);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking for app updates");
            AppUpdateStatusText = Loc.F("MainWindow.ErrorCheckingForUpdates", ex.Message);
        }
        finally
        {
            IsCheckingAppUpdate = false;
        }
    }

    /// <summary>
    /// Updates yt-dlp to its latest release (yt-dlp -U, or pip when pip installed it) and shows the version it ends on.
    /// </summary>
    [RelayCommand(CanExecute = nameof(IsYtDlpUpdateNotBusy))]
    private async Task UpdateYtDlpAsync()
    {
        var updater = YtDlpUpdater ?? App.ServiceProvider?.GetService(typeof(IUpdateService)) as IUpdateService;
        if (updater == null)
        {
            YtDlpUpdateStatusText = Loc.T("MainWindow.UpdateServiceIsUnavailable");
            YtDlpUpdateSucceeded = false;
            return;
        }

        var before = Settings.Update.InstalledYtDlpVersion;
        try
        {
            IsUpdatingYtDlp = true;
            YtDlpUpdateSucceeded = null;
            YtDlpUpdateStatusText = Loc.T("MainWindow.UpdatingYtDlp");
            _logger.LogInformation("User started a yt-dlp update from Settings: Installed={Version}", before);

            var success = await updater.UpdateYtDlpAsync();
            var version = await updater.GetInstalledYtDlpVersionAsync();
            if (!string.IsNullOrEmpty(version))
            {
                Settings.Update.InstalledYtDlpVersion = version;
            }

            if (!success)
            {
                YtDlpUpdateStatusText = Loc.T("MainWindow.YtDlpUpdateFailedSeeTerminal");
                YtDlpUpdateSucceeded = false;
                _logger.LogWarning("yt-dlp update from Settings failed");
                UpdateService.ShowUpdateFailure(_notificationService, updater);
                return;
            }

            Settings.Update.LatestYtDlpVersion = version;
            Settings.Update.LastYtDlpUpdateCheck = DateTime.Now;
            await _settingsService.SaveSettingsAsync(Settings);

            var updated = !string.IsNullOrEmpty(before) && !string.Equals(before, version, StringComparison.OrdinalIgnoreCase);
            YtDlpUpdateStatusText = updated
                ? Loc.F("MainWindow.UpdatedYtDlpFromTo", before, version)
                : Loc.F("MainWindow.YtDlpIsTheLatestVersion", version);
            YtDlpUpdateSucceeded = true;
            // A toast too, since the result line can be out of view and a check that finds nothing new is quick
            _notificationService?.ShowSuccess(updated ? Loc.T("MainWindow.YtDlpUpdated") : Loc.T("MainWindow.YtDlpIsUpToDate"), YtDlpUpdateStatusText);
            _logger.LogInformation("yt-dlp update from Settings finished: {Before} -> {After}", before, version);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating yt-dlp from Settings");
            YtDlpUpdateStatusText = Loc.F("MainWindow.YtDlpUpdateFailedWith", ex.Message);
            YtDlpUpdateSucceeded = false;
        }
        finally
        {
            IsUpdatingYtDlp = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsAppUpdateNotBusy))]
    private async Task DownloadAppUpdateAsync()
    {
        var updater = _appUpdateService ?? App.ServiceProvider?.GetService(typeof(IAppUpdateService)) as IAppUpdateService;
        if (updater == null)
            return;

        if (_latestAppUpdateCheck == null || !_latestAppUpdateCheck.UpdateAvailable)
        {
            await CheckForAppUpdatesAsync();
            if (_latestAppUpdateCheck == null || !_latestAppUpdateCheck.UpdateAvailable)
                return;
        }

        try
        {
            IsDownloadingAppUpdate = true;
            AppUpdateProgress = 0;
            AppUpdateStatusText = Loc.F("MainWindow.DownloadingV", _latestAppUpdateCheck.LatestVersion);

            using var progress = new Common.OperationProgress<AppUpdateDownloadProgress>(p =>
            {
                AppUpdateProgress = p.Percentage;
                AppUpdateStatusText = Loc.Text($"{p.Stage} ({p.Percentage:F0}%)");
            });

            var staged = await updater.DownloadAndStageUpdateAsync(_latestAppUpdateCheck, progress);
            if (staged != null)
            {
                IsAppUpdateAvailable = false;
                IsAppUpdateReadyToRestart = true;
                AppUpdateStatusText = Loc.F("MainWindow.UpdateVVerifiedAndReady", staged.Version);
                _notificationService?.ShowSuccess(
                    Loc.T("MainWindow.UpdateReady"),
                    Loc.F("MainWindow.Jo3baVIsStagedClick", staged.Version));
            }
            else
            {
                AppUpdateStatusText = updater.LastErrorMessage ?? Loc.T("MainWindow.UpdateFailedSeeQueueTerminal");
                AppUpdateService.ShowAppUpdateFailure(_notificationService, updater);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error downloading app update");
            AppUpdateStatusText = Loc.F("MainWindow.UpdateFailed", ex.Message);
            AppUpdateService.ShowAppUpdateFailure(_notificationService, updater, ex.Message);
        }
        finally
        {
            IsDownloadingAppUpdate = false;
        }
    }

    /// <summary>
    /// Closes the app so the updater installs the downloaded version and opens it again. "Restarting…" and a note are
    /// drawn before closing starts, since closing can take several seconds with downloads, the player and VPN routes.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRestartForUpdate))]
    private async Task RestartAndApplyAppUpdateAsync()
    {
        var updater = AppUpdater ?? _appUpdateService ?? App.ServiceProvider?.GetService(typeof(IAppUpdateService)) as IAppUpdateService;
        if (updater?.StagedUpdate is not { } staged)
        {
            AppUpdateStatusText = Loc.T("MainWindow.NoDownloadedUpdateIsReady");
            IsAppUpdateReadyToRestart = false;
            return;
        }

        var shutdown = ShutdownOverride;
        if (shutdown == null &&
            global::Avalonia.Application.Current?.ApplicationLifetime is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            shutdown = () => desktop.Shutdown();
        }

        if (shutdown == null)
        {
            AppUpdateStatusText = Loc.T("MainWindow.CouldNotCloseTheApp");
            return;
        }

        _logger.LogInformation("User pressed Restart & Update: Version={Version}", staged.Version);
        IsRestartingForUpdate = true;
        AppUpdateStatusText = Loc.F("MainWindow.ClosingToInstallVThe", staged.Version);
        // A toast as well: Restart & Update is also on the "Update ready" toast, away from Settings
        _notificationService?.ShowInfo(Loc.T("MainWindow.InstallingTheUpdate"), AppUpdateStatusText);
        await Task.Delay(RestartPaintDelay);

        if (!updater.LaunchUpdateAndShutdown(staged, shutdown, out var error))
        {
            IsRestartingForUpdate = false;
            AppUpdateStatusText = error ?? Loc.T("MainWindow.CouldNotStartTheUpdater");
            _logger.LogWarning("Restart & Update could not start the updater: {Error}", AppUpdateStatusText);
            AppUpdateService.ShowAppUpdateFailure(_notificationService, updater, AppUpdateStatusText);
        }
    }
}

/// <summary>
/// An installed browser for the "Open in" menu. Unsupported browsers (no Chromium automation) are shown disabled.
/// </summary>
public sealed record ProtonBrowserOption(string Name, string Path, bool IsSupported = true) : ShownRecord
{
    public override string ToString() => IsSupported ? Name : Loc.F("MainWindow.NotSupported", Name);
}
