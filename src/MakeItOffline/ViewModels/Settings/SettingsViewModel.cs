using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// A browser yt-dlp can read cookies from, as the Settings list shows it. <see cref="Note"/> says whether it was
/// found on this computer.
/// </summary>
public sealed record CookieBrowserOption(string Id, string Label, string Note = "") : ShownRecord
{
    public bool HasNote => Note.Length > 0;

    public override string ToString() => Label;
}

/// <summary>A browser profile as the Settings list shows it. An empty <see cref="Id"/> is the browser's default profile.</summary>
public sealed record BrowserProfileOption(string Id, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>A proxy kind as the Settings list shows it.</summary>
public sealed record ProxyTypeOption(ProxyType Type, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>How downloads use proxies, as the Settings list shows it: one proxy, or the list in turn.</summary>
public sealed record ProxyModeOption(bool UseList, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>An IP version choice as the Settings list shows it.</summary>
public sealed record IpVersionOption(IpVersion Version, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>What the speed limits are for, as the Settings list shows it.</summary>
public sealed record SpeedLimitScopeOption(bool AllDownloads, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>A choice of days for the timed limits, as the Settings list shows it.</summary>
public sealed record TimedLimitDaysOption(TimedLimitDays Days, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>A geo-restriction choice as the Settings list shows it.</summary>
public sealed record GeoBypassOption(GeoBypassMode Mode, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>
/// The Settings panel: its pages, the search box, saving by itself, and resetting a page to its defaults.
/// The fields of the pages bind to the application's one settings object, which this saves soon after every change.
/// </summary>
public partial class SettingsViewModel : ViewModelBase
{
    /// <summary>How soon after a change it is saved.</summary>
    public DatabaseProfilesViewModel? Databases { get; internal set; }

    public static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    private readonly Func<AppSettings> _getSettings;
    private readonly SettingsAutoSaver _saver;
    private readonly Func<Action, IDisposable> _startTimer;
    private readonly ILoggerService _logger;
    private readonly IBrowserDetector _browserDetector;
    private IDisposable? _timer;
    private bool _checking;
    private IReadOnlyList<DetectedBrowser>? _detectedBrowsers;

    public SettingsViewModel(
        Func<AppSettings> getSettings,
        Func<AppSettings, Task> save,
        SettingsValidator? validator = null,
        Func<Action, IDisposable>? startTimer = null,
        ILoggerService? logger = null,
        IBrowserDetector? browsers = null,
        IMirrorService? mirrorService = null)
    {
        _getSettings = getSettings;
        _browserDetector = browsers ?? new BrowserDetector();
        _logger = logger ?? LoggerService.ForContext<SettingsViewModel>();
        _saver = new SettingsAutoSaver(getSettings, save, validator, _logger);
        _startTimer = startTimer ?? StartDispatcherTimer;
        _selectedCategory = Categories[0];
        Mirrors = new MirrorSettingsViewModel(getSettings, mirrorService, _logger, onChanged: () => _ = CheckForChangesAsync());
        FileNames = new FileNameRulesEditorViewModel(OnFileNamesEdited, _logger);
        RefreshFileNames();
        Problems.Update(_saver.Accept());
    }

    /// <summary>The Mirrors (Invidious / Piped) panel under Settings → Network.</summary>
    public MirrorSettingsViewModel Mirrors { get; }

    /// <summary>How downloaded files are named, under Settings → Downloads (when the channel and profile set none).</summary>
    public FileNameRulesEditorViewModel FileNames { get; }

    private void OnFileNamesEdited(FileNameRules rules)
    {
        Settings.Download ??= new DownloadSettings();
        Settings.Download.FileNames = rules;
        _logger.LogInformation("Settings file names changed: {Rules}", rules);
        _ = CheckForChangesAsync();
    }

    /// <summary>Shows the saved file names again (after Settings opens, a reset or an import).</summary>
    private void RefreshFileNames() => FileNames.Load(Settings.Download?.FileNames);

    public IReadOnlyList<SettingsCategory> Categories { get; } =
    [
        new(SettingsSection.General, Loc.T("Settings.General"), Loc.T("Settings.ThemeAndClipboard"),
            "M3 17v2h6v-2H3zM3 5v2h10V5H3zm10 16v-2h8v-2h-8v-2h-2v6h2zM7 9v2H3v2h4v2h2V9H7zm14 4v-2H11v2h10zm-6-4h2V7h4V5h-4V3h-2v6z"),
        new(SettingsSection.Downloads, Loc.T("Settings.Downloads"), Loc.T("Settings.FolderHowManyAtOnce"),
            "M19 9h-4V3H9v6H5l7 7 7-7zM5 18v2h14v-2H5z"),
        new(SettingsSection.Quality, Loc.T("Settings.Quality"), Loc.T("Settings.QualityProfilesSponsorBlock"),
            "M19 3H5c-1.11 0-2 .9-2 2v14c0 1.1.89 2 2 2h14c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm-8 12H9.5v-2h-2v2H6V9h1.5v2.5h2V9H11v6zm2-6h4c.55 0 1 .45 1 1v4c0 .55-.45 1-1 1h-4V9zm1.5 4.5h2v-3h-2v3z"),
        new(SettingsSection.Subtitles, Loc.T("Settings.Subtitles"), Loc.T("Settings.WhichSubtitlesAreSaved"),
            "M19 4H5c-1.11 0-2 .9-2 2v12c0 1.1.89 2 2 2h14c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2zm-8 7H9.5v-.5h-2v3h2V13H11v1c0 .55-.45 1-1 1H7c-.55 0-1-.45-1-1v-4c0-.55.45-1 1-1h3c.55 0 1 .45 1 1v1zm7 0h-1.5v-.5h-2v3h2V13H18v1c0 .55-.45 1-1 1h-3c-.55 0-1-.45-1-1v-4c0-.55.45-1 1-1h3c.55 0 1 .45 1 1v1z"),
        new(SettingsSection.Subscriptions, Loc.T("Settings.Subscriptions"), Loc.T("Settings.CheckingChannelsForNewVideos"),
            "M20 8H4V6h16v2zm-2-6H6v2h12V2zm4 10v8c0 1.1-.9 2-2 2H4c-1.1 0-2-.9-2-2v-8c0-1.1.9-2 2-2h16c1.1 0 2 .9 2 2zm-6 4l-6-3.27v6.53L16 16z"),
        new(SettingsSection.Network, Loc.T("Settings.Network"), Loc.T("Settings.CookiesSpeedLimitVPNProxy"),
            "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-1 17.93c-3.95-.49-7-3.85-7-7.93 0-.62.08-1.21.21-1.79L9 15v1c0 1.1.9 2 2 2v1.93zm6.9-2.54c-.26-.81-1-1.39-1.9-1.39h-1v-3c0-.55-.45-1-1-1H8v-2h2c.55 0 1-.45 1-1V7h2c1.1 0 2-.9 2-2v-.41c2.93 1.19 5 4.06 5 7.41 0 2.08-.8 3.97-2.1 5.39z"),
        new(SettingsSection.Library, Loc.T("Settings.Library"), Loc.T("Settings.ExportDataFolderBackups"),
            "M2 20h20v-4H2v4zm2-3h2v2H4v-2zM2 4v4h20V4H2zm4 3H4V5h2v2zm-4 7h20v-4H2v4zm2-3h2v2H4v-2z"),
        new(SettingsSection.Tools, Loc.T("Settings.Tools"), Loc.T("Settings.ToolsYtDlpFfmpegAppUpdates"),
            "M22.7 19l-9.1-9.1c.9-2.3.4-5-1.5-6.9-2-2-5-2.4-7.4-1.3L9 6 6 9 1.6 4.7C.4 7.1.9 10.1 2.9 12.1c1.9 1.9 4.6 2.4 6.9 1.5l9.1 9.1c.4.4 1 .4 1.4 0l2.3-2.3c.5-.4.5-1.1.1-1.4z"),
        new(SettingsSection.Advanced, Loc.T("Settings.Advanced"), Loc.T("Settings.LoggingResetEverything"),
            "M9.4 16.6L4.8 12l4.6-4.6L8 6l-6 6 6 6 1.4-1.4zm5.2 0l4.6-4.6-4.6-4.6L16 6l6 6-6 6-1.4-1.4z")
    ];

    /// <summary>The problem of each checked field.</summary>
    public SettingsProblems Problems { get; } = new();

    /// <summary>Raised after a page was reset, so that views showing copies of its values read them again.</summary>
    public event Action<SettingsSection?>? WasReset;

    private AppSettings Settings => _getSettings();

    // ===== Navigation and search =====

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTitle))]
    private SettingsCategory? _selectedCategory;

    partial void OnSelectedCategoryChanged(SettingsCategory? value)
    {
        if (value == null)
        {
            return;
        }

        _logger.LogDebug("Settings page shown: {Section}", value.Section);
        if (IsSearching)
        {
            // Choosing a page leaves the search, to show the whole page
            SearchText = string.Empty;
        }
    }

    public string SelectedTitle => SelectedCategory?.Title ?? string.Empty;

    /// <summary>True when the window is too narrow for the page list; a drop-down picks the page instead.</summary>
    [ObservableProperty]
    private bool _isNarrow;

    /// <summary>Show a page by its section, as the "open settings Network" command does.</summary>
    public void ShowSection(SettingsSection section) =>
        SelectedCategory = Categories.First(c => c.Section == section);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching))]
    private string _searchText = string.Empty;

    partial void OnSearchTextChanged(string value)
    {
        if (!IsSearching)
        {
            foreach (var category in Categories)
            {
                category.MatchCount = -1;
            }

            SearchSummary = string.Empty;
        }
    }

    public bool IsSearching => SettingsSearch.Words(SearchText).Count > 0;

    /// <summary>How many settings match, or that none does.</summary>
    [ObservableProperty]
    private string _searchSummary = string.Empty;

    /// <summary>
    /// The view counts the matching settings of every page and reports them here.
    /// </summary>
    public void ReportMatches(IReadOnlyDictionary<SettingsSection, int> matches)
    {
        foreach (var category in Categories)
        {
            category.MatchCount = IsSearching ? matches.GetValueOrDefault(category.Section) : -1;
        }

        var total = matches.Values.Sum();
        SearchSummary = !IsSearching
            ? string.Empty
            : total switch
            {
                0 => Loc.F("Settings.NoSettingMatches", SearchText.Trim()),
                1 => Loc.T("Settings.OneSettingMatches"),
                _ => Loc.F("Settings.SettingsMatch", total)
            };
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    // ===== Saving =====

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveError))]
    [NotifyPropertyChangedFor(nameof(IsSaved))]
    private SettingsSaveState _saveState = SettingsSaveState.Idle;

    [ObservableProperty]
    private string _saveStatusText = IdleText;

    /// <summary>Why saving failed, for copying into a bug report.</summary>
    [ObservableProperty]
    private string _saveError = string.Empty;

    public bool HasSaveError => SaveState == SettingsSaveState.Failed;

    public bool IsSaved => SaveState == SettingsSaveState.Saved;

    public static string IdleText => Loc.T("Settings.ChangesAreSavedAutomatically");
    public static string SavedText => Loc.T("Settings.AllChangesSaved");

    /// <summary>Start watching for changes: Settings was opened.</summary>
    /// <remarks>
    /// What was saved last stays the baseline, so a field left wrong when Settings was closed still shows its
    /// problem, and still waits to be saved, when Settings opens again.
    /// </remarks>
    public void Open()
    {
        RefreshFileNames();
        RefreshDownloader();
        RefreshPlayer();
        RefreshExtras();
        ShowState(SettingsSaveState.Idle, null);
        _ = CheckForChangesAsync();
        _timer ??= _startTimer(() => _ = CheckForChangesAsync());
        WatchBandwidth(Settings.Bandwidth);
        IsConfirmingResetAll = false;
        PendingSettingsImport = null;
        _logger.LogInformation("Settings opened on {Section}", SelectedCategory?.Title ?? "no page");
    }

    /// <summary>Save what is left and stop watching: Settings was closed.</summary>
    public async Task CloseAsync()
    {
        _timer?.Dispose();
        _timer = null;
        SearchText = string.Empty;
        WatchBandwidth(null);
        IsConfirmingResetAll = false;
        await SaveNowAsync();
    }

    /// <summary>Save now, without waiting for the timer. Tries again a save that failed before.</summary>
    public async Task<SettingsSaveResult> SaveNowAsync()
    {
        var result = await _saver.SaveIfChangedAsync(retryFailed: true);
        Show(result);
        return result;
    }

    /// <summary>Check for changes and save them; the timer calls this while Settings is open.</summary>
    public async Task CheckForChangesAsync()
    {
        if (_checking)
        {
            return;
        }

        _checking = true;
        try
        {
            Show(await _saver.SaveIfChangedAsync());
        }
        finally
        {
            _checking = false;
        }
    }

    private void Show(SettingsSaveResult result)
    {
        Problems.Update(result.Problems);
        ShowState(result.State, result.Error);
    }

    private void ShowState(SettingsSaveState state, string? error)
    {
        SaveState = state;
        SaveError = error ?? string.Empty;
        SaveStatusText = state switch
        {
            SettingsSaveState.Saved => SavedText,
            SettingsSaveState.Invalid => Problems.ErrorCount == 1
                ? Loc.T("Settings.NotSavedOneFieldNeeds")
                : Loc.F("Settings.NotSavedFieldsNeedFixing", Problems.ErrorCount),
            SettingsSaveState.Failed => Loc.T("Settings.YourChangesCouldNotBe"),
            _ => IdleText
        };
    }

    private static IDisposable StartDispatcherTimer(Action tick)
    {
        var timer = new DispatcherTimer { Interval = SaveDelay };
        timer.Tick += (_, _) => tick();
        timer.Start();
        return new TimerHandle(timer);
    }

    private sealed class TimerHandle(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }

    // ===== Resetting =====

    /// <summary>Put one page back to its defaults. The parameter is the page's section.</summary>
    [RelayCommand]
    private void ResetSection(SettingsSection section)
    {
        _logger.LogInformation("Settings page reset to defaults: {Section}", section);
        SettingsDefaults.Reset(Settings, section);
        AfterReset(section);
    }

    /// <summary>True while "Reset all settings" waits to be confirmed.</summary>
    [ObservableProperty]
    private bool _isConfirmingResetAll;

    [RelayCommand]
    private void AskToResetAll() => IsConfirmingResetAll = true;

    [RelayCommand]
    private void CancelResetAll() => IsConfirmingResetAll = false;

    /// <summary>Put every page back to its defaults.</summary>
    [RelayCommand]
    private void ResetAll()
    {
        IsConfirmingResetAll = false;
        _logger.LogInformation("All settings reset to defaults");
        SettingsDefaults.ResetAll(Settings);
        AfterReset(null);
    }

    private void AfterReset(SettingsSection? section)
    {
        OnPropertyChanged(nameof(DelayBetweenDownloadsSeconds));
        OnPropertyChanged(nameof(DelayBetweenDownloadsMaxSeconds));
        _editingCustomPath = false;
        RefreshDownloader();
        RefreshPlayer();
        RefreshExtras();
        OnCookieBrowserChanged();
        OnPropertyChanged(nameof(SelectedProxyType));
        OnPropertyChanged(nameof(ProxyEnabled));
        OnProxyModeChanged();
        OnPropertyChanged(nameof(SelectedIpVersion));
        OnPropertyChanged(nameof(SelectedGeoBypass));
        OnPropertyChanged(nameof(SelectedTimedLimitDays));
        OnPropertyChanged(nameof(SelectedSpeedLimitScope));
        OnPropertyChanged(nameof(UsesGeoBypassCountry));
        OnPropertyChanged(nameof(UsesGeoBypassIpBlock));
        Mirrors.RefreshFromSettings();
        RefreshFileNames();
        OnPropertyChanged(nameof(SelectedLogLevel));
        OnPropertyChanged(nameof(BandwidthLimitText));
        WasReset?.Invoke(section);
        _ = CheckForChangesAsync();
    }

    // ===== Fields that need a translation between what is shown and what is saved =====

    /// <summary>The pause between starting two downloads, in seconds (saved in milliseconds).</summary>
    public decimal DelayBetweenDownloadsSeconds
    {
        get => Settings.DelayBetweenDownloadsMs / 1000m;
        set
        {
            var milliseconds = (int)Math.Round(Math.Clamp(value, 0m, 600m) * 1000m);
            if (milliseconds == Settings.DelayBetweenDownloadsMs)
            {
                return;
            }

            Settings.DelayBetweenDownloadsMs = milliseconds;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// The longest pause between starting two downloads, in seconds (saved in milliseconds). Above the pause, each
    /// pause is a random time between the two; 0 keeps every pause the same.
    /// </summary>
    public decimal DelayBetweenDownloadsMaxSeconds
    {
        get => Settings.DelayBetweenDownloadsMaxMs / 1000m;
        set
        {
            var milliseconds = (int)Math.Round(Math.Clamp(value, 0m, 3600m) * 1000m);
            if (milliseconds == Settings.DelayBetweenDownloadsMaxMs)
            {
                return;
            }

            Settings.DelayBetweenDownloadsMaxMs = milliseconds;
            _logger.LogInformation("Longest pause between downloads changed to {Milliseconds}ms", milliseconds);
            OnPropertyChanged();
        }
    }

    // ===== Playback (General) =====

    /// <summary>The choices of "Play videos with", in the order of <see cref="VideoPlayerChoice"/>.</summary>
    public IReadOnlyList<ShownLabel> PlayerChoices { get; } =
        [Loc.T("General.PlayerBuiltIn"), Loc.T("General.PlayerSystemDefault"), Loc.T("General.PlayerAnotherProgram")];

    /// <summary>What plays videos, as the text shown in "Play videos with".</summary>
    public ShownLabel PlayerChoice
    {
        get
        {
            var index = (int)Settings.VideoPlayer;
            return index >= 0 && index < PlayerChoices.Count ? PlayerChoices[index] : PlayerChoices[0];
        }
        set
        {
            var index = PlayerChoices.ToList().IndexOf(value);
            if (index < 0 || (VideoPlayerChoice)index == Settings.VideoPlayer)
                return;
            Settings.VideoPlayer = (VideoPlayerChoice)index;
            _logger.LogInformation("Video player chosen: {Player}", Settings.VideoPlayer);
            RefreshPlayer();
        }
    }

    /// <summary>The choices of "Card size", in the order of <see cref="CardSize"/> (LI27).</summary>
    public IReadOnlyList<ShownLabel> CardSizeChoices { get; } =
    [
        Loc.T("Settings.General.CardSizeTiny"), Loc.T("Settings.General.CardSizeSmall"), Loc.T("Settings.General.CardSizeMedium"),
        Loc.T("Settings.General.CardSizeLarge"), Loc.T("Settings.General.CardSizeEnormous")
    ];

    /// <summary>The gallery's card size, as the text shown in "Card size".</summary>
    public ShownLabel CardSizeChoice
    {
        get
        {
            var index = (int)Settings.LibraryCardSize;
            return index >= 0 && index < CardSizeChoices.Count ? CardSizeChoices[index] : CardSizeChoices[(int)CardSize.Small];
        }
        set
        {
            var index = CardSizeChoices.ToList().IndexOf(value);
            if (index < 0 || (CardSize)index == Settings.LibraryCardSize)
                return;
            Settings.LibraryCardSize = (CardSize)index;
            _logger.LogInformation("Gallery card size chosen: {CardSize}", Settings.LibraryCardSize);
            OnPropertyChanged();
        }
    }

    /// <summary>Whether a player program is chosen, which shows its path and arguments.</summary>
    public bool IsExternalPlayer => Settings.VideoPlayer == VideoPlayerChoice.External;

    private IReadOnlyList<DetectedPlayer>? _detectedPlayers;

    /// <summary>mpv, VLC, MPC-HC, IINA and other players installed in the usual places or on the PATH.</summary>
    public IReadOnlyList<DetectedPlayer> DetectedPlayers => _detectedPlayers ??= FindPlayers();

    public bool HasDetectedPlayers => DetectedPlayers.Count > 0;

    /// <summary>Choosing a found player puts its path in "Player program".</summary>
    public DetectedPlayer? SelectedDetectedPlayer
    {
        get => DetectedPlayers.FirstOrDefault(p => string.Equals(p.Path, Settings.ExternalPlayerPath?.Trim(), StringComparison.OrdinalIgnoreCase));
        set
        {
            if (value == null || value == SelectedDetectedPlayer)
                return;
            Settings.ExternalPlayerPath = value.Path;
            _logger.LogInformation("Video player program chosen from the found players: {Player}", value.Name);
            RefreshPlayer();
        }
    }

    /// <summary>The program that plays videos when "Another program" is chosen.</summary>
    public string ExternalPlayerPath
    {
        get => Settings.ExternalPlayerPath;
        set
        {
            if (value == Settings.ExternalPlayerPath)
                return;
            Settings.ExternalPlayerPath = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedDetectedPlayer));
        }
    }

    private IReadOnlyList<DetectedPlayer> FindPlayers()
    {
        try
        {
            var found = ExternalPlayer.Detect();
            _logger.LogInformation("Video players found: {Players}", found.Count == 0 ? "none" : string.Join(", ", found.Select(p => p.Name)));
            return found;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Looking for video players failed: {Error}", ex.Message);
            return [];
        }
    }

    private void RefreshPlayer()
    {
        OnPropertyChanged(nameof(CardSizeChoice));
        OnPropertyChanged(nameof(PlayerChoice));
        OnPropertyChanged(nameof(IsExternalPlayer));
        OnPropertyChanged(nameof(ExternalPlayerPath));
        OnPropertyChanged(nameof(SelectedDetectedPlayer));
    }

    private bool _editingCustomPath;

    /// <summary>The value of <see cref="DownloaderChoice"/> for yt-dlp's own downloader.</summary>
    public const string BuiltInDownloader = "native";

    public IReadOnlyList<FormChoice<string>> DownloaderChoices { get; } =
    [
        new(BuiltInDownloader, Loc.T("Settings.BuiltInYtDlp")), new("aria2c", "aria2c"), new("streamlink", "streamlink"),
        new("ffmpeg", "ffmpeg"), new("Custom", Loc.T("Settings.Downloads.DownloaderCustom"))
    ];

    /// <summary>The value of the chosen one of <see cref="DownloaderChoices"/>.</summary>
    public string DownloaderChoice
    {
        get
        {
            if (_editingCustomPath) return "Custom";
            return Settings.Download.ExternalDownloader?.Trim().ToLowerInvariant() switch
            {
                null or "" or BuiltInDownloader => BuiltInDownloader,
                "aria2c" => "aria2c",
                "streamlink" => "streamlink",
                "ffmpeg" => "ffmpeg",
                _ => "Custom"
            };
        }
        set
        {
            if (value == null || value == DownloaderChoice) return;
            _editingCustomPath = value == "Custom";
            Settings.Download.ExternalDownloader = value == BuiltInDownloader || _editingCustomPath ? null : value;
            Settings.Download.ExternalDownloaderArgs = null;
            RefreshDownloader();
        }
    }

    public bool HasDownloader => DownloaderChoice != BuiltInDownloader;
    public bool CanBrowseDownloader => HasDownloader && DownloaderChoice != "ffmpeg";

    public string? DownloaderPath
    {
        get => DownloaderChoice switch
        {
            "aria2c" => Settings.Download.Aria2Path,
            "streamlink" => Settings.Download.StreamlinkPath,
            "Custom" => Settings.Download.ExternalDownloader,
            _ => null
        };
        set
        {
            if (value == DownloaderPath) return;
            switch (DownloaderChoice)
            {
                case "aria2c": Settings.Download.Aria2Path = value; break;
                case "streamlink": Settings.Download.StreamlinkPath = value; break;
                case "Custom": Settings.Download.ExternalDownloader = value; break;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(DownloaderStatus));
            OnPropertyChanged(nameof(StreamlinkFound));
        }
    }

    public string? DownloaderArgs
    {
        get => Settings.Download.ExternalDownloaderArgs;
        set
        {
            if (value == Settings.Download.ExternalDownloaderArgs) return;
            Settings.Download.ExternalDownloaderArgs = value;
            OnPropertyChanged();
        }
    }

    public string DownloaderStatus => ExternalDownloaderDetector.Resolve(Settings, null) is { } tool
        ? Loc.F("Settings.FoundAt", tool.Executable)
        : Loc.T("Settings.NotFoundOnPATHOr");

    /// <summary>Where Streamlink is, for Tools &amp; updates.</summary>
    public string StreamlinkFound => ExternalDownloaderDetector.FindStreamlink(Settings) is { } path
        ? Loc.F("Settings.FoundAt", path)
        : Loc.T("MainWindow.NotFound");

    /// <summary>Uses the Streamlink that Tools &amp; updates installed.</summary>
    internal void UseStreamlink(string path)
    {
        Settings.Download.StreamlinkPath = path;
        RefreshDownloader();
    }

    [RelayCommand]
    private void UseAriaPreset()
    {
        DownloaderChoice = "aria2c";
        DownloaderArgs = "aria2c:-x 8 -s 8 -k 1M";
        OnPropertyChanged(nameof(DownloaderArgs));
    }

    // ===== Saved with each video: where the files end up, and errors and warnings to ignore =====

    /// <summary>Next to the video, in a sub-folder, or deleted after the download (see <see cref="CompanionPlacement"/>).</summary>
    public IReadOnlyList<ShownLabel> CompanionPlacementChoices { get; } =
        [Loc.T("Settings.Downloads.PlacementNextToVideo"), Loc.T("Settings.Downloads.PlacementSubFolder"), Loc.T("Settings.Downloads.PlacementDelete")];

    public int ThumbnailPlacementIndex
    {
        get => (int)Settings.Download.ThumbnailPlacement;
        set => SetPlacement(value, Settings.Download.ThumbnailPlacement, p => Settings.Download.ThumbnailPlacement = p, "thumbnail");
    }

    public int DescriptionPlacementIndex
    {
        get => (int)Settings.Download.DescriptionPlacement;
        set => SetPlacement(value, Settings.Download.DescriptionPlacement, p => Settings.Download.DescriptionPlacement = p, "description");
    }

    public int InfoJsonPlacementIndex
    {
        get => (int)Settings.Download.InfoJsonPlacement;
        set => SetPlacement(value, Settings.Download.InfoJsonPlacement, p => Settings.Download.InfoJsonPlacement = p, "video details");
    }

    public int SubtitlePlacementIndex
    {
        get => (int)Settings.Download.SubtitlePlacement;
        set => SetPlacement(value, Settings.Download.SubtitlePlacement, p => Settings.Download.SubtitlePlacement = p, "subtitles");
    }

    private void SetPlacement(int index, CompanionPlacement current, Action<CompanionPlacement> save, string what)
    {
        if (index < 0 || !Enum.IsDefined(typeof(CompanionPlacement), index) || (CompanionPlacement)index == current)
            return;
        save((CompanionPlacement)index);
        _logger.LogInformation("Files saved with each video: {What} now {Placement}", what, (CompanionPlacement)index);
        OnPropertyChanged(nameof(ThumbnailPlacementIndex));
        OnPropertyChanged(nameof(DescriptionPlacementIndex));
        OnPropertyChanged(nameof(InfoJsonPlacementIndex));
        OnPropertyChanged(nameof(SubtitlePlacementIndex));
    }

    /// <summary>Errors and warnings to ignore, one per line (<see cref="Services.IgnoredMessages"/>).</summary>
    public string? IgnoredMessages
    {
        get => Settings.Download.IgnoredMessages;
        set
        {
            if (value == Settings.Download.IgnoredMessages) return;
            Settings.Download.IgnoredMessages = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IgnoredMessagesProblem));
        }
    }

    /// <summary>Read the ignored lines as regular expressions.</summary>
    public bool IgnoredMessagesAreRegex
    {
        get => Settings.Download.IgnoredMessagesAreRegex;
        set
        {
            if (value == Settings.Download.IgnoredMessagesAreRegex) return;
            Settings.Download.IgnoredMessagesAreRegex = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IgnoredMessagesProblem));
        }
    }

    /// <summary>A line of the list that is not a regular expression (it is left out), or null.</summary>
    public string? IgnoredMessagesProblem =>
        Services.IgnoredMessages.Validate(Settings.Download.IgnoredMessages, Settings.Download.IgnoredMessagesAreRegex);

    // ===== Library & storage: clips =====

    /// <summary>In the order of <see cref="ClipNameFormat"/>.</summary>
    public IReadOnlyList<ShownLabel> ClipNameChoices { get; } =
    [
        Loc.T("Settings.Library.ClipNameNumberTitle"), Loc.T("Settings.Library.ClipNameNumber"), Loc.T("Settings.Library.ClipNameTitle"),
        Loc.T("Settings.Library.ClipNameTitleNumber"), Loc.T("Settings.Library.ClipNameVideoNumber"), Loc.T("Settings.Library.ClipNameVideoTitle"),
        Loc.T("Settings.Library.ClipNameVideoNumberTitle"), Loc.T("Settings.Library.ClipNameVideoTitleNumber")
    ];

    public int ClipNameIndex
    {
        get => (int)(Settings.Clips ??= new ClipSettings()).NameFormat;
        set
        {
            if (!Enum.IsDefined(typeof(ClipNameFormat), value) || value == ClipNameIndex)
                return;
            Settings.Clips.NameFormat = (ClipNameFormat)value;
            _logger.LogInformation("Clip names: {Format}", Settings.Clips.NameFormat);
            OnPropertyChanged();
        }
    }

    /// <summary>In the order of <see cref="CsvSeparator"/>.</summary>
    public IReadOnlyList<ShownLabel> CsvSeparatorChoices { get; } =
        [Loc.T("Settings.Library.CsvSeparatorComma"), Loc.T("Settings.Library.CsvSeparatorBar")];

    public int CsvSeparatorIndex
    {
        get => (int)Settings.CsvSeparator;
        set
        {
            if (!Enum.IsDefined(typeof(CsvSeparator), value) || value == CsvSeparatorIndex)
                return;
            Settings.CsvSeparator = (CsvSeparator)value;
            _logger.LogInformation("CSV exports are written with: {Separator}", Settings.CsvSeparator);
            OnPropertyChanged();
        }
    }

    /// <summary>In the order of <see cref="FileMatchMethod"/>.</summary>
    public IReadOnlyList<ShownLabel> FileMatchChoices { get; } =
    [
        Loc.T("Settings.Library.FileMatchAutomatic"), Loc.T("Settings.Library.FileMatchExact"),
        Loc.T("Settings.Library.FileMatchFirst"), Loc.T("Settings.Library.FileMatchIgnoreLast")
    ];

    public int FileMatchIndex
    {
        get => (int)Settings.FileMatchMethod;
        set
        {
            if (!Enum.IsDefined(typeof(FileMatchMethod), value) || value == FileMatchIndex)
                return;
            Settings.FileMatchMethod = (FileMatchMethod)value;
            _logger.LogInformation("Scan Files compares names by: {Method}", Settings.FileMatchMethod);
            OnPropertyChanged();
        }
    }

    /// <summary>In the order of <see cref="ClipDestination"/>.</summary>
    public IReadOnlyList<ShownLabel> ClipDestinationChoices { get; } =
    [
        Loc.T("Settings.Library.ClipPlaceFolderBeside"), Loc.T("Settings.Library.ClipPlaceWithVideo"),
        Loc.T("Settings.Library.ClipPlaceShared"), Loc.T("Settings.Library.ClipPlaceSharedPerVideo")
    ];

    public int ClipDestinationIndex
    {
        get => (int)(Settings.Clips ??= new ClipSettings()).Destination;
        set
        {
            if (!Enum.IsDefined(typeof(ClipDestination), value) || value == ClipDestinationIndex)
                return;
            Settings.Clips.Destination = (ClipDestination)value;
            _logger.LogInformation("Clip destination: {Destination}", Settings.Clips.Destination);
            OnPropertyChanged();
        }
    }

    private void RefreshDownloader()
    {
        OnPropertyChanged(nameof(ClipNameIndex));
        OnPropertyChanged(nameof(FileMatchIndex));
        OnPropertyChanged(nameof(ClipDestinationIndex));
        OnPropertyChanged(nameof(ThumbnailPlacementIndex));
        OnPropertyChanged(nameof(DescriptionPlacementIndex));
        OnPropertyChanged(nameof(InfoJsonPlacementIndex));
        OnPropertyChanged(nameof(SubtitlePlacementIndex));
        OnPropertyChanged(nameof(IgnoredMessages));
        OnPropertyChanged(nameof(IgnoredMessagesAreRegex));
        OnPropertyChanged(nameof(IgnoredMessagesProblem));
        OnPropertyChanged(nameof(DownloaderChoice));
        OnPropertyChanged(nameof(HasDownloader));
        OnPropertyChanged(nameof(CanBrowseDownloader));
        OnPropertyChanged(nameof(DownloaderPath));
        OnPropertyChanged(nameof(DownloaderArgs));
        OnPropertyChanged(nameof(DownloaderStatus));
        OnPropertyChanged(nameof(StreamlinkFound));
    }

    // ===== Browser cookies: the browsers and profiles found on this computer =====

    /// <summary>The browsers found on this computer; looked for the first time the Network page asks.</summary>
    private IReadOnlyList<DetectedBrowser> DetectedBrowsers => _detectedBrowsers ??= _browserDetector.Detect();

    private DetectedBrowser? FoundBrowser(string? id) =>
        DetectedBrowsers.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>"Don't use cookies", then the browsers found on this computer, then the others yt-dlp supports.</summary>
    public IReadOnlyList<CookieBrowserOption> CookieBrowsers
    {
        get
        {
            var options = new List<CookieBrowserOption> { new("none", Loc.T("Settings.DonTUseCookies")) };
            options.AddRange(DetectedBrowsers.Select(b => new CookieBrowserOption(b.Id, b.Name, Loc.T("Settings.Found"))));
            options.AddRange(BrowserDetector.Supported
                .Where(b => FoundBrowser(b.Id) == null && (b.Id != "safari" || OperatingSystem.IsMacOS()))
                .Select(b => new CookieBrowserOption(b.Id, b.Name, Loc.T("Settings.NotFound"))));
            return options;
        }
    }

    public CookieBrowserOption SelectedCookieBrowser
    {
        get => CookieBrowsers.FirstOrDefault(b => string.Equals(b.Id, Settings.Download.CookiesFromBrowser, StringComparison.OrdinalIgnoreCase))
               ?? CookieBrowsers[0];
        set
        {
            if (value == null || string.Equals(value.Id, Settings.Download.CookiesFromBrowser, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            Settings.Download.CookiesFromBrowser = value.Id;
            // A profile of the browser chosen before means nothing to this one
            Settings.Download.BrowserProfile = null;
            _logger.LogInformation("Cookies browser chosen: {Browser}, found on this computer: {Found}", value.Id, FoundBrowser(value.Id) != null);
            OnCookieBrowserChanged();
        }
    }

    private void OnCookieBrowserChanged()
    {
        OnPropertyChanged(nameof(SelectedCookieBrowser));
        OnPropertyChanged(nameof(UsesCookies));
        OnPropertyChanged(nameof(BrowserProfiles));
        OnPropertyChanged(nameof(SelectedBrowserProfile));
        OnPropertyChanged(nameof(HasFoundProfiles));
        OnPropertyChanged(nameof(TypesBrowserProfile));
        OnPropertyChanged(nameof(CookieBrowserNote));
        OnPropertyChanged(nameof(HasCookieBrowserNote));
    }

    /// <summary>The profile only matters when cookies are read from a browser.</summary>
    public bool UsesCookies => SelectedCookieBrowser.Id != "none";

    /// <summary>The chosen browser was found and has profiles to pick from.</summary>
    public bool HasFoundProfiles => UsesCookies && FoundBrowser(SelectedCookieBrowser.Id) is { Profiles.Count: > 0 };

    /// <summary>The profile is typed when the browser's profiles could not be found (it is not installed here, or is portable).</summary>
    public bool TypesBrowserProfile => UsesCookies && FoundBrowser(SelectedCookieBrowser.Id) == null;

    /// <summary>The chosen browser's profiles, after "Default profile". A saved profile that was not found stays in the list.</summary>
    public IReadOnlyList<BrowserProfileOption> BrowserProfiles
    {
        get
        {
            var options = new List<BrowserProfileOption> { new(string.Empty, Loc.T("Settings.Network.DefaultProfile")) };
            if (FoundBrowser(SelectedCookieBrowser.Id) is { } browser)
            {
                options.AddRange(browser.Profiles.Select(p => new BrowserProfileOption(p.Id,
                    browser.Id == "firefox" || p.Name == p.Id ? p.Name : $"{p.Name} ({p.Id})")));
            }

            var saved = Settings.Download.BrowserProfile;
            if (!string.IsNullOrEmpty(saved) && options.All(o => o.Id != saved))
                options.Add(new BrowserProfileOption(saved, Loc.F("Settings.NotFoundFormat", saved)));
            return options;
        }
    }

    public BrowserProfileOption SelectedBrowserProfile
    {
        get => BrowserProfiles.FirstOrDefault(p => p.Id == (Settings.Download.BrowserProfile ?? string.Empty)) ?? BrowserProfiles[0];
        set
        {
            if (value == null || value.Id == (Settings.Download.BrowserProfile ?? string.Empty))
            {
                return;
            }

            Settings.Download.BrowserProfile = value.Id.Length == 0 ? null : value.Id;
            _logger.LogInformation("Browser profile chosen for cookies: {IsDefault}", value.Id.Length == 0 ? "default" : "a named profile");
            OnPropertyChanged();
        }
    }

    /// <summary>What to know about the chosen browser: that it was not found, or that it locks its cookies on Windows.</summary>
    public string? CookieBrowserNote
    {
        get
        {
            var choice = SelectedCookieBrowser;
            if (choice.Id == "none")
            {
                return DetectedBrowsers.Count == 0
                    ? Loc.T("Settings.NoSupportedBrowserWasFound")
                    : Loc.F("Settings.FoundOnThisComputer", Loc.Join(", ", DetectedBrowsers.Select(b => b.Name)));
            }

            var found = FoundBrowser(choice.Id);
            if (found == null)
                return Loc.F("Settings.WasNotFoundOnThisComputer", choice.Label);
            if (found.IsChromiumBased && OperatingSystem.IsWindows())
            {
                return Loc.Together(Loc.F("Settings.OnWindowsEncryptsItsCookies", choice.Label), Loc.T("Settings.IfVideosStillAskYou"));
            }

            return null;
        }
    }

    public bool HasCookieBrowserNote => !string.IsNullOrEmpty(CookieBrowserNote);

    /// <summary>Look for browsers again, after one was installed while the app was open.</summary>
    [RelayCommand]
    private void DetectBrowsers()
    {
        _detectedBrowsers = null;
        OnPropertyChanged(nameof(CookieBrowsers));
        OnCookieBrowserChanged();
    }

    public static IReadOnlyList<ProxyTypeOption> ProxyTypes { get; } =
    [
        new(ProxyType.Http, "HTTP"),
        new(ProxyType.Https, "HTTPS"),
        new(ProxyType.Socks4, "SOCKS4"),
        new(ProxyType.Socks4a, "SOCKS4A"),
        new(ProxyType.Socks5, "SOCKS5"),
        new(ProxyType.Socks5h, "SOCKS5H")
    ];

    /// <summary>
    /// Whether downloads go through the proxy. Turning it on picks HTTP when no kind was chosen yet.
    /// </summary>
    public bool ProxyEnabled
    {
        get => Settings.Proxy.IsEnabled;
        set
        {
            if (value == Settings.Proxy.IsEnabled)
            {
                return;
            }

            Settings.Proxy.IsEnabled = value;
            if (value && Settings.Proxy.ProxyType == ProxyType.None)
            {
                Settings.Proxy.ProxyType = ProxyType.Http;
                OnPropertyChanged(nameof(SelectedProxyType));
            }

            _logger.LogInformation("Proxy turned {State}", value ? "on" : "off");
            OnPropertyChanged();
            OnProxyModeChanged();
        }
    }

    public IReadOnlyList<ProxyModeOption> ProxyModes { get; } =
    [
        new(false, Loc.T("Settings.Network.ProxyModeOne")),
        new(true, Loc.T("Settings.Network.ProxyModeRotate"))
    ];

    /// <summary>One proxy, or each new download takes the next proxy of the list.</summary>
    public ProxyModeOption SelectedProxyMode
    {
        get => ProxyModes.First(m => m.UseList == Settings.Proxy.UseList);
        set
        {
            if (value == null || value.UseList == Settings.Proxy.UseList)
            {
                return;
            }

            Settings.Proxy.UseList = value.UseList;
            _logger.LogInformation("Proxy mode changed to {Mode}", value.UseList ? "list" : "one proxy");
            OnProxyModeChanged();
        }
    }

    /// <summary>Whether the fields of the one proxy are shown.</summary>
    public bool UsesSingleProxy => Settings.Proxy.UsesSingleProxy;

    /// <summary>Whether the proxy list is shown.</summary>
    public bool UsesProxyList => Settings.Proxy.RotatesList;

    /// <summary>The proxy list, one address per line.</summary>
    public string ProxyListText
    {
        get => Settings.Proxy.ProxyList;
        set
        {
            if (value == Settings.Proxy.ProxyList)
            {
                return;
            }

            Settings.Proxy.ProxyList = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ProxyListSummary));
        }
    }

    /// <summary>How many usable proxies the list has, e.g. "3 proxies".</summary>
    public string ProxyListSummary
    {
        get
        {
            var count = ProxyList.Parse(Settings.Proxy.ProxyList).Count;
            return count == 1 ? Loc.T("Settings.Network.ProxyCountOne") : Loc.F("Settings.Network.ProxyCountMany", count);
        }
    }

    private void OnProxyModeChanged()
    {
        OnPropertyChanged(nameof(SelectedProxyMode));
        OnPropertyChanged(nameof(UsesSingleProxy));
        OnPropertyChanged(nameof(UsesProxyList));
        OnPropertyChanged(nameof(ProxyListText));
        OnPropertyChanged(nameof(ProxyListSummary));
    }

    public IReadOnlyList<IpVersionOption> IpVersions { get; } =
    [
        new(IpVersion.Any, Loc.T("Settings.Network.IpAutomatic")),
        new(IpVersion.IPv4, Loc.T("Settings.Network.IpV4Only")),
        new(IpVersion.IPv6, Loc.T("Settings.Network.IpV6Only"))
    ];

    /// <summary>IPv4 only, IPv6 only or either: one choice, so both can never be on.</summary>
    public IpVersionOption SelectedIpVersion
    {
        get => IpVersions.First(v => v.Version == Settings.Network.IpVersion);
        set
        {
            if (value == null || value.Version == Settings.Network.IpVersion)
            {
                return;
            }

            Settings.Network.IpVersion = value.Version;
            _logger.LogInformation("IP version changed to {IpVersion}", value.Version);
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<SpeedLimitScopeOption> SpeedLimitScopes { get; } =
    [
        new(false, Loc.T("Settings.Network.LimitForEach")),
        new(true, Loc.T("Settings.Network.LimitForAll"))
    ];

    /// <summary>Whether the speed limits are for each download or for all of them together.</summary>
    public SpeedLimitScopeOption SelectedSpeedLimitScope
    {
        get => SpeedLimitScopes.First(s => s.AllDownloads == Settings.Bandwidth.LimitIsForAllDownloads);
        set
        {
            if (value == null || value.AllDownloads == Settings.Bandwidth.LimitIsForAllDownloads)
            {
                return;
            }

            Settings.Bandwidth.LimitIsForAllDownloads = value.AllDownloads;
            _logger.LogInformation("Speed limits are for all downloads together: {AllDownloads}", value.AllDownloads);
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<TimedLimitDaysOption> TimedLimitDayChoices { get; } =
        Enum.GetValues<TimedLimitDays>().Select(days => new TimedLimitDaysOption(days, Loc.T($"TimedLimitDays.{days}"))).ToList();

    /// <summary>The days the timed limits of the speed limit apply on.</summary>
    public TimedLimitDaysOption SelectedTimedLimitDays
    {
        get => TimedLimitDayChoices.FirstOrDefault(d => d.Days == Settings.Bandwidth.ScheduleDays) ?? TimedLimitDayChoices[0];
        set
        {
            if (value == null || value.Days == Settings.Bandwidth.ScheduleDays)
            {
                return;
            }

            Settings.Bandwidth.ScheduleDays = value.Days;
            _logger.LogInformation("Timed limits days changed to {Days}", value.Days);
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<GeoBypassOption> GeoBypassModes { get; } =
    [
        new(GeoBypassMode.Default, Loc.T("Settings.Network.GeoBypassDefault")),
        new(GeoBypassMode.Always, Loc.T("Settings.Network.GeoBypassAlways")),
        new(GeoBypassMode.Country, Loc.T("Settings.Network.GeoBypassCountryChoice")),
        new(GeoBypassMode.IpBlock, Loc.T("Settings.Network.GeoBypassIpBlockChoice")),
        new(GeoBypassMode.Never, Loc.T("Settings.Network.GeoBypassNever"))
    ];

    /// <summary>How yt-dlp gets around a site's country restriction: one choice.</summary>
    public GeoBypassOption SelectedGeoBypass
    {
        get => GeoBypassModes.First(m => m.Mode == Settings.Network.GeoBypass);
        set
        {
            if (value == null || value.Mode == Settings.Network.GeoBypass)
            {
                return;
            }

            Settings.Network.GeoBypass = value.Mode;
            _logger.LogInformation("Geo-restriction bypass changed to {GeoBypass}", value.Mode);
            OnPropertyChanged();
            OnPropertyChanged(nameof(UsesGeoBypassCountry));
            OnPropertyChanged(nameof(UsesGeoBypassIpBlock));
        }
    }

    /// <summary>Whether the country code field shows: only when yt-dlp pretends to be in a country.</summary>
    public bool UsesGeoBypassCountry => Settings.Network.GeoBypass == GeoBypassMode.Country;

    /// <summary>Whether the address block field shows: only when yt-dlp pretends to have an address of it.</summary>
    public bool UsesGeoBypassIpBlock => Settings.Network.GeoBypass == GeoBypassMode.IpBlock;

    public ProxyTypeOption? SelectedProxyType
    {
        get => ProxyTypes.FirstOrDefault(t => t.Type == Settings.Proxy.ProxyType);
        set
        {
            if (value == null || value.Type == Settings.Proxy.ProxyType)
            {
                return;
            }

            Settings.Proxy.ProxyType = value.Type;
            OnPropertyChanged();
        }
    }

    /// <summary>The log levels: the value is what is saved.</summary>
    public static IReadOnlyList<FormChoice<string>> LogLevels { get; } =
    [
        new("Debug", Loc.T("Settings.Advanced.LogLevelDebug")), new("Information", Loc.T("Settings.Advanced.LogLevelInformation")),
        new("Warning", Loc.T("Settings.Advanced.LogLevelWarning")), new("Error", Loc.T("Common.Error"))
    ];

    public string SelectedLogLevel
    {
        get => LogLevels.FirstOrDefault(l => string.Equals(l.Value, Settings.LogLevel, StringComparison.OrdinalIgnoreCase))?.Value ?? "Information";
        set
        {
            if (string.IsNullOrEmpty(value) || value == Settings.LogLevel)
            {
                return;
            }

            Settings.LogLevel = value;
            _logger.LogInformation("Log detail chosen: {Level}", value);
            OnPropertyChanged();
        }
    }

    /// <summary>The speed limit in plain words, like "2 MB/s".</summary>
    public string BandwidthLimitText => FormatSpeed(Settings.Bandwidth.LimitKbps);

    public static string FormatSpeed(int kilobytesPerSecond) => kilobytesPerSecond >= 1024
        ? Loc.Text($"= {kilobytesPerSecond / 1024.0:0.#} MB/s")
        : Loc.Text($"= {kilobytesPerSecond} KB/s");

    /// <summary>Set the speed limit to one of the quick choices, in KB/s.</summary>
    [RelayCommand]
    private void SetBandwidthLimit(int kilobytesPerSecond)
    {
        Settings.Bandwidth.LimitKbps = kilobytesPerSecond;
        Settings.Bandwidth.LimitEnabled = true;
        OnPropertyChanged(nameof(BandwidthLimitText));
    }

    private BandwidthSettings? _watchedBandwidth;

    /// <summary>Keep the text next to the speed limit up to date while it is typed.</summary>
    private void WatchBandwidth(BandwidthSettings? bandwidth)
    {
        if (_watchedBandwidth != null)
        {
            _watchedBandwidth.PropertyChanged -= Bandwidth_PropertyChanged;
        }

        _watchedBandwidth = bandwidth;
        if (bandwidth != null)
        {
            bandwidth.PropertyChanged += Bandwidth_PropertyChanged;
        }

        OnPropertyChanged(nameof(BandwidthLimitText));
    }

    private void Bandwidth_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BandwidthSettings.LimitKbps) or null)
        {
            OnPropertyChanged(nameof(BandwidthLimitText));
        }
    }
}
