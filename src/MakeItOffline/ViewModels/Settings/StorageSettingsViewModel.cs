using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// The Storage part of Settings: free space of every drive the library uses, library totals on Analyze, the
/// free-space limit that pauses downloads, and auto-delete of old downloads. Its switch is the master switch: turning
/// it on asks first (<see cref="AutoDeleteConfirmViewModel"/>) and is saved only after "Turn on auto-delete". Preview
/// and Delete now (with its own confirmation) list what goes per channel, playlist and library folder.
/// </summary>
public partial class StorageSettingsViewModel : ViewModelBase
{
    private readonly Func<AppSettings> _getSettings;
    private readonly StorageOverview _overview;
    private readonly IAutoDeleteService _autoDelete;
    private readonly IOperationsHistoryService? _history;
    private readonly ILoggerService _logger;
    private readonly Action<Action> _later;
    private bool _drivesLoaded;
    private AppSettings? _watched;
    private bool _isAsking;
    private bool? _shownSwitch;

    /// <param name="later">Runs an action after the current one (the UI thread's queue); tests run it at once.</param>
    public StorageSettingsViewModel(Func<AppSettings> getSettings, StorageOverview overview, IAutoDeleteService autoDelete,
        IOperationsHistoryService? history = null, Action<Action>? later = null)
    {
        _getSettings = getSettings;
        _overview = overview;
        _autoDelete = autoDelete;
        _history = history;
        _later = later ?? (action => global::Avalonia.Threading.Dispatcher.UIThread.Post(action));
        _logger = LoggerService.ForContext<StorageSettingsViewModel>();
        Candidates.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasCandidates));
    }

    /// <summary>The settings the storage values are saved in.</summary>
    public AppSettings Settings
    {
        get
        {
            var settings = _getSettings();
            Watch(settings);
            return settings;
        }
    }

    /// <summary>
    /// The auto-delete switch. Turning it on only asks; it is on once "Turn on auto-delete" is pressed. Reset and the
    /// like turning it off show here too.
    /// </summary>
    public bool AutoDeleteSwitch
    {
        get => _shownSwitch ?? Settings.AutoDeleteEnabled;
        set
        {
            if (value == Settings.AutoDeleteEnabled)
                return;

            if (!value)
            {
                Settings.AutoDeleteEnabled = false;
                _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TurnOffAutoDelete" });
                return;
            }

            // Not on yet: the switch shows off again until the question is answered
            _later(ShowSwitchAgain);
            if (!_isAsking)
                _ = AskToTurnOnAsync();
        }
    }

    /// <summary>
    /// Asks before auto-delete is turned on, with what would be deleted right now, and turns it on only on "Turn on
    /// auto-delete". Returns whether it is on.
    /// </summary>
    public async Task<bool> AskToTurnOnAsync()
    {
        _isAsking = true;
        try
        {
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "AskToTurnOnAutoDelete" });
            var items = await _autoDelete.GetItemsAsync();
            var question = new AutoDeleteConfirmViewModel(Loc.T("StorageSettings.TurnOnAutoDelete"), AutoDeleteText.ForSettings(Settings, items.Count));
            var counting = question.CountAsync(() => _autoDelete.PreviewAsync());
            var yes = await AutoDeleteConfirmViewModel.Ask(question);
            await counting;
            if (yes)
            {
                Settings.AutoDeleteEnabled = true;
                _logger.LogInformation("Auto-delete turned on after confirmation: OlderThanDays={Days}, OnlyWatched={OnlyWatched}, KeepFavorites={KeepFavorites}, Items={Items}, Now={Now}",
                    Settings.AutoDeleteOlderThanDays, Settings.AutoDeleteOnlyWatched, Settings.AutoDeleteKeepFavorites, items.Count, question.CountText);
            }
            else
            {
                _logger.LogInformation("Auto-delete left off: the question was cancelled");
            }

            ShowSwitchAgain();
            return yes;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Asking to turn on auto-delete failed");
            StatusText = Loc.F("StorageSettings.AutoDeleteWasNotTurned", ex.Message);
            ShowSwitchAgain();
            return false;
        }
        finally
        {
            _isAsking = false;
        }
    }

    /// <summary>
    /// Makes the switch show the saved value again. A binding skips a change to the value it last read, which is the
    /// case after a click it refused, so it is shown the other value first.
    /// </summary>
    private void ShowSwitchAgain()
    {
        _shownSwitch = !Settings.AutoDeleteEnabled;
        OnPropertyChanged(nameof(AutoDeleteSwitch));
        _shownSwitch = null;
        OnPropertyChanged(nameof(AutoDeleteSwitch));
    }

    private void Watch(AppSettings settings)
    {
        if (ReferenceEquals(_watched, settings))
            return;
        if (_watched != null)
            _watched.PropertyChanged -= OnSettingsChanged;
        _watched = settings;
        settings.PropertyChanged += OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSettings.AutoDeleteEnabled) or null)
            OnPropertyChanged(nameof(AutoDeleteSwitch));
    }

    /// <summary>What Preview found, per channel, playlist and library folder.</summary>
    public ObservableCollection<ShownLabel> PreviewGroups { get; } = new();

    public ObservableCollection<DriveUsage> Drives { get; } = new();

    [ObservableProperty]
    private string _drivesText = Loc.T("StorageSettings.DrivesAreReadWhenThis");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTotals))]
    private StorageTotals? _totals;

    public bool HasTotals => Totals != null;

    public ObservableCollection<AutoDeleteCandidate> Candidates { get; } = new();

    public bool HasCandidates => Candidates.Count > 0;

    [ObservableProperty]
    private string? _previewText;

    /// <summary>Delete now was pressed and waits for Confirm or Cancel.</summary>
    [ObservableProperty]
    private bool _isConfirmingDelete;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(AnalyzeCommand), nameof(PreviewDeleteCommand), nameof(DeleteNowCommand), nameof(ConfirmDeleteCommand))]
    private bool _isBusy;

    public bool IsNotBusy => !IsBusy;

    /// <summary>What the last action did, or what went wrong. Shown with the log buttons.</summary>
    [ObservableProperty]
    private string? _statusText;

    /// <summary>Reads the drives the first time the Settings page is shown, never at startup.</summary>
    public void EnsureDrivesLoaded()
    {
        if (_drivesLoaded)
            return;
        _drivesLoaded = true;
        _ = RefreshDrivesAsync();
    }

    /// <summary>Refreshes drives after a database switch (or resets to reload when Settings is opened next).</summary>
    internal Task ReloadDatabaseAsync()
    {
        var wasLoaded = _drivesLoaded;
        _drivesLoaded = false;
        Drives.Clear();
        DrivesText = Loc.T("StorageSettings.DrivesAreReadWhenThis");
        return wasLoaded ? RefreshDrivesAsync() : Task.CompletedTask;
    }

    [RelayCommand]
    private async Task RefreshDrivesAsync()
    {
        _drivesLoaded = true;
        DrivesText = Loc.T("StorageSettings.ReadingDrives");
        try
        {
            var drives = await _overview.GetDrivesAsync(Settings.DownloadFolder);
            Drives.Clear();
            foreach (var drive in drives)
                Drives.Add(drive);
            DrivesText = drives.Count == 0 ? Loc.T("StorageSettings.NoDownloadFoldersFound")
                : Loc.F(drives.Count == 1 ? "StorageSettings.OneDriveUsed" : "StorageSettings.DrivesUsed", drives.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Reading the drives failed");
            DrivesText = Loc.T("StorageSettings.CouldNotReadTheDrives2");
            StatusText = Loc.F("StorageSettings.CouldNotReadTheDrives", ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task AnalyzeAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "AnalyzeStorage" });
        IsBusy = true;
        try
        {
            Totals = await _overview.AnalyzeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Storage analysis failed");
            StatusText = Loc.F("StorageSettings.AnalyzeFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task PreviewDeleteAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "PreviewAutoDelete" });
        IsBusy = true;
        try
        {
            var candidates = await _autoDelete.PreviewAsync();
            Candidates.Clear();
            foreach (var candidate in candidates)
                Candidates.Add(candidate);
            PreviewGroups.Clear();
            foreach (var group in AutoDeleteGroup.Of(candidates))
                PreviewGroups.Add(group.Text);
            var items = candidates.Count == 0 ? await _autoDelete.GetItemsAsync() : [];
            PreviewText = candidates.Count > 0
                ? Loc.Together(
                    Loc.F(candidates.Count == 1 ? "StorageSettings.OneVideoWouldBeDeleted" : "StorageSettings.VideosWouldBeDeleted",
                        candidates.Count, DiskSpace.Format(candidates.Sum(c => c.Bytes))),
                    Settings.AutoDeleteEnabled ? null : Loc.T("StorageSettings.AutoDeleteIsOffSo"))
                : items.Count == 0
                    ? Loc.T("StorageSettings.NothingToDeleteNoChannel")
                    : Loc.T("StorageSettings.NothingToDeleteWithThese");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Auto-delete preview failed");
            StatusText = Loc.F("StorageSettings.PreviewFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task DeleteNowAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "DeleteNow" });
        if (!Settings.AutoDeleteEnabled)
        {
            StatusText = Loc.T("StorageSettings.AutoDeleteIsOffTurn");
            _logger.LogInformation("Delete now refused: auto-delete is off");
            return;
        }

        await PreviewDeleteAsync();
        IsConfirmingDelete = Candidates.Count > 0;
    }

    [RelayCommand]
    private void CancelDelete()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "CancelDeleteNow" });
        IsConfirmingDelete = false;
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task ConfirmDeleteAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ConfirmDeleteNow" });
        IsConfirmingDelete = false;
        IsBusy = true;
        try
        {
            var result = await AutoDeleteRunner.RecordAsync(_autoDelete, _history);
            StatusText = result.Report;
            Candidates.Clear();
            PreviewGroups.Clear();
            PreviewText = null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Delete now failed");
            StatusText = Loc.F("StorageSettings.DeleteNowFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
