using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Views;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>A backup mode as the Settings list shows it.</summary>
public sealed record BackupModeOption(BackupMode Mode, string Label) : ShownRecord
{
    public override string ToString() => Label;
}

/// <summary>
/// The Backups part of Settings: the backup mode, how many to keep, Back up now, Open backups folder and Restore.
/// </summary>
public partial class BackupSettingsViewModel : ViewModelBase
{
    private readonly IBackupService _backups;
    private readonly Func<AppSettings> _getSettings;
    private readonly IDownloadQueueManager? _queue;
    private readonly ILoggerService _logger;

    public BackupSettingsViewModel(IBackupService backups, AppSettings settings, IDownloadQueueManager? queue = null)
        : this(backups, () => settings, queue)
    {
    }

    internal BackupSettingsViewModel(IBackupService backups, Func<AppSettings> getSettings, IDownloadQueueManager? queue = null)
    {
        _backups = backups;
        _getSettings = getSettings;
        _queue = queue;
        _logger = LoggerService.ForContext<BackupSettingsViewModel>();
        StatusText = Loc.Shown(backups.LastProblem);
        Refresh();
    }

    public IReadOnlyList<BackupModeOption> Modes => AllModes;

    public static IReadOnlyList<BackupModeOption> AllModes { get; } =
    [
        new(BackupMode.Off, Loc.T("Common.Off")),
        new(BackupMode.KeepOne, Loc.T("BackupSettings.KeepOne")),
        new(BackupMode.Daily, Loc.T("Common.Daily")),
        new(BackupMode.EveryStart, Loc.T("BackupSettings.EveryStart"))
    ];

    /// <summary>The settings the backup values are saved in.</summary>
    public AppSettings Settings => _getSettings();

    public BackupModeOption SelectedMode
    {
        get => AllModes.FirstOrDefault(m => m.Mode == Settings.Backup.Mode) ?? AllModes[1];
        set
        {
            if (value == null || value.Mode == Settings.Backup.Mode)
                return;
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
                new { Action = "SetBackupMode", From = Settings.Backup.Mode, To = value.Mode });
            Settings.Backup.Mode = value.Mode;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowKeepCount));
        }
    }

    /// <summary>The number to keep only matters when more than one backup is made.</summary>
    public bool ShowKeepCount => Settings.Backup.Mode is BackupMode.Daily or BackupMode.EveryStart;

    /// <summary>The last backup, how many there are and how much space they take.</summary>
    [ObservableProperty]
    private string _summaryText = string.Empty;

    /// <summary>What the last action did, or what went wrong. Shown with the log buttons.</summary>
    [ObservableProperty]
    private string? _statusText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    [NotifyCanExecuteChangedFor(nameof(BackUpNowCommand), nameof(RestoreFromBackupCommand))]
    private bool _isBusy;

    public bool IsNotBusy => !IsBusy;

    public string BackupsFolder => _backups.BackupsFolder;

    /// <summary>Starts the app again; replaced in tests.</summary>
    internal Func<Task>? RestartOverride { get; set; }

    /// <summary>Shows the restore dialog; replaced in tests.</summary>
    internal Func<RestoreBackupViewModel, Task>? ShowRestoreDialogOverride { get; set; }

    /// <summary>Reads the backups folder again, and the settings in case they were replaced.</summary>
    public void Refresh()
    {
        var backups = _backups.ListBackups();
        var size = BackupService.FormatSize(_backups.GetFolderSize());
        SummaryText = backups.Count == 0
            ? Loc.T("BackupSettings.NoBackupsYet")
            : backups.Count == 1
                ? Loc.F("BackupSettings.LastBackup1", backups[0].CreatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), size)
                : Loc.F("BackupSettings.LastBackupN", backups[0].CreatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), backups.Count, size);
        OnPropertyChanged(nameof(Settings));
        OnPropertyChanged(nameof(BackupsFolder));
        OnPropertyChanged(nameof(SelectedMode));
        OnPropertyChanged(nameof(ShowKeepCount));
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task BackUpNowAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "BackUpNow" });
        IsBusy = true;
        StatusText = Loc.T("BackupSettings.BackingUp");
        try
        {
            var result = await _backups.BackUpNowAsync();
            StatusText = result.Success ? result.Message : Loc.F("BackupSettings.MessageLogHasDetails", result.Message);
            _logger.LogInformation("Back up now finished: Success={Success}, {Message}", result.Success, result.Message);
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    [RelayCommand]
    private void OpenBackupsFolder()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "OpenBackupsFolder" });
        var folder = _backups.BackupsFolder;
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not create the backups folder {Folder}: {Error}", folder, ex.Message);
        }

        var existing = SubscriptionsViewModel.ExistingFolder(folder);
        if (existing == null)
        {
            StatusText = Loc.F("Common.IsNotAvailable", folder);
            _logger.LogWarning("Backups folder is not available: {Folder}", folder);
            return;
        }

        try
        {
            SystemShell.Start(new System.Diagnostics.ProcessStartInfo { FileName = existing, UseShellExecute = true });
            _logger.LogInformation("Opened the backups folder: {Folder}", existing);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not open the backups folder {Folder}", existing);
            StatusText = Loc.F("Library.CouldNotOpen", existing, ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(IsNotBusy))]
    private async Task RestoreFromBackupAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "OpenRestoreFromBackup" });
        var dialog = new RestoreBackupViewModel(_backups, RestartAsync);
        dialog.Load();

        if (ShowRestoreDialogOverride != null)
        {
            await ShowRestoreDialogOverride(dialog);
            return;
        }

        if (global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            await new RestoreBackupDialog(dialog).ShowDialog(owner);
        }

        Refresh();
    }

    /// <summary>Pauses the downloads and starts the app again, which then applies the staged restore.</summary>
    private async Task RestartAsync()
    {
        _logger.LogInformation("Restarting to apply the staged restore");
        if (_queue != null)
        {
            try
            {
                await _queue.PauseAllAsync();
                _logger.LogInformation("Downloads paused before the restart");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not pause the downloads before the restart");
            }
        }

        if (RestartOverride != null)
        {
            await RestartOverride();
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
                // TryShutdown runs the app's own closing (downloads stopped, command line control released),
                // which Shutdown skips
                && !AppRestart.Restart(() => desktop.TryShutdown(), out var error))
            {
                StatusText = Loc.F("BackupSettings.TheRestoreIsReadyBut", error);
            }
        });
    }
}
