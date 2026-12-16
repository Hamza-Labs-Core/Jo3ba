using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Restore from backup: pick a backup or any database file, check it, confirm, then the app restarts to put it in place.
/// </summary>
public partial class RestoreBackupViewModel : ViewModelBase
{
    private readonly IBackupService _backups;
    private readonly Func<Task> _restart;
    private readonly ILoggerService _logger;
    private int _checkNumber;

    public RestoreBackupViewModel(IBackupService backups, Func<Task> restart)
    {
        _backups = backups;
        _restart = restart;
        _logger = LoggerService.ForContext<RestoreBackupViewModel>();
    }

    public ObservableCollection<BackupInfo> Backups { get; } = new();

    public bool HasNoBackups => Backups.Count == 0;

    public string BackupsFolder => _backups.BackupsFolder;

    [ObservableProperty]
    private BackupInfo? _selectedBackup;

    /// <summary>The file that would be restored: the selected backup or a picked file.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfirmText))]
    private string? _chosenPath;

    /// <summary>What the check found, or what went wrong. Shown with the log buttons.</summary>
    [ObservableProperty]
    private string _checkText = Loc.T("RestoreBackup.PickABackupToCheck");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    private bool _canRestore;

    /// <summary>The confirmation is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChoosing))]
    private bool _isConfirming;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmRestoreCommand))]
    private bool _isWorking;

    public bool IsChoosing => !IsConfirming;

    public string ConfirmText =>
        Loc.T("RestoreBackup.ThisReplacesTheWholeLibrary") +
        $"{Path.GetFileName(ChosenPath)}. Changes made since that backup are lost. The current library is backed up " +
        "first, and the app restarts to finish.";

    /// <summary>Asks the window to close.</summary>
    public event Action? CloseRequested;

    /// <summary>Lists the backups, newest first.</summary>
    public void Load()
    {
        Backups.Clear();
        foreach (var backup in _backups.ListBackups())
        {
            Backups.Add(backup);
        }

        OnPropertyChanged(nameof(HasNoBackups));
        _logger.LogInformation("Restore dialog lists {Count} backups from {Folder}", Backups.Count, _backups.BackupsFolder);
    }

    partial void OnSelectedBackupChanged(BackupInfo? value)
    {
        if (value != null)
        {
            _ = UseFileAsync(value.Path);
        }
    }

    /// <summary>Checks a file and offers to restore it when it can be.</summary>
    public async Task UseFileAsync(string path)
    {
        var number = ++_checkNumber;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "CheckBackup", Path = path });
        ChosenPath = path;
        CanRestore = false;
        IsConfirming = false;
        CheckText = Loc.F("RestoreBackup.Checking", Path.GetFileName(path));

        var check = await _backups.CheckAsync(path);
        if (number != _checkNumber)
        {
            return;
        }

        CanRestore = check.IsValid;
        CheckText = check.IsValid
            ? $"{Path.GetFileName(path)} is sound: {check.Message}."
            : $"{Path.GetFileName(path)} cannot be restored. {check.Message}";
    }

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private void Restore()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "Restore", Path = ChosenPath });
        IsConfirming = true;
    }

    [RelayCommand(CanExecute = nameof(IsNotWorking))]
    private async Task ConfirmRestoreAsync()
    {
        if (ChosenPath == null)
        {
            return;
        }

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ConfirmRestore", Path = ChosenPath });
        IsWorking = true;
        try
        {
            var staged = await _backups.StageRestoreAsync(ChosenPath);
            CheckText = staged.Message;
            if (!staged.Success)
            {
                CanRestore = false;
                IsConfirming = false;
                return;
            }

            CloseRequested?.Invoke();
            await _restart();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Restore from {Path} failed", ChosenPath);
            CheckText = Loc.F("RestoreBackup.TheRestoreFailed", ex.Message);
            IsConfirming = false;
        }
        finally
        {
            IsWorking = false;
        }
    }

    private bool IsNotWorking() => !IsWorking;

    [RelayCommand]
    private void Back()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "RestoreBack" });
        IsConfirming = false;
    }

    [RelayCommand]
    private void Close()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "CloseRestoreDialog" });
        CloseRequested?.Invoke();
    }
}
