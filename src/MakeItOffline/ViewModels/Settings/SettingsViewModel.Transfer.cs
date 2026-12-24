using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// Settings → Library &amp; storage → Your settings: export the settings to a file, and import one after showing
/// what it changes. The settings as they were are backed up first.
/// </summary>
public partial class SettingsViewModel
{
    /// <summary>
    /// Where an import keeps the settings as they were: in the data folder this install uses (never a folder by the
    /// name from before the rename, which would look like an old install at the next start); replaced in tests.
    /// </summary>
    internal Func<string> SettingsBackupFolder { get; set; } = DefaultSettingsBackupFolder;

    internal static string DefaultSettingsBackupFolder() => Path.Combine(AppPaths.RoamingDataFolder, "settings-backups");

    /// <summary>The version written into an exported file; replaced in tests.</summary>
    internal Func<string> CurrentAppVersion { get; set; } = AppUpdateService.GetInformationalAppVersion;

    /// <summary>What the last export or import did, or what went wrong.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSettingsTransferStatus))]
    private string? _settingsTransferStatus;

    public bool HasSettingsTransferStatus => !string.IsNullOrEmpty(SettingsTransferStatus);

    /// <summary>The import waiting to be confirmed, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingSettingsImport), nameof(SettingsImportQuestion), nameof(SettingsImportLines))]
    private SettingsImportPreview? _pendingSettingsImport;

    public bool IsConfirmingSettingsImport => PendingSettingsImport != null;

    public string SettingsImportQuestion => PendingSettingsImport is not { } preview
        ? string.Empty
        : (preview.Changes.Count, preview.AppVersion) switch
        {
            (1, null) => Loc.T("Settings.Transfer.ChangeOneSetting"),
            (1, var version) => Loc.F("Settings.Transfer.ChangeOneSettingFrom", version),
            (var count, null) => Loc.F("Settings.Transfer.ChangeSettings", count),
            (var count, var version) => Loc.F("Settings.Transfer.ChangeSettingsFrom", count, version)
        };

    /// <summary>Each change, then each setting the import leaves as it is.</summary>
    public IReadOnlyList<ShownLabel> SettingsImportLines => PendingSettingsImport is not { } preview
        ? []
        : preview.Changes.Select(c => Loc.Text($"{c.Name}: {c.OldValue} → {c.NewValue}"))
            .Concat(preview.Skipped.Select(s => Loc.Text($"{s.Name}: {s.Reason}")))
            .Select(line => new ShownLabel(line))
            .ToList();

    [RelayCommand]
    private async Task ExportSettingsAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ExportSettings" });
        if (global::Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            return;

        var path = await FilePickers.PickSaveFileAsync(owner, new FilePickerSaveOptions
        {
            Title = Loc.T("Settings.Transfer.Export"),
            SuggestedFileName = FormattableString.Invariant($"jo3ba-settings-{DateTime.Now:yyyy-MM-dd}.json"),
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType(Loc.T("Settings.Transfer.SettingsFileType")) { Patterns = ["*.json"] },
                new FilePickerFileType(Loc.T("SubscriptionImport.AllFiles")) { Patterns = ["*.*"] }
            ]
        });
        if (!string.IsNullOrEmpty(path))
            await ExportSettingsToAsync(path);
    }

    /// <summary>Writes the settings, without secrets, to <paramref name="path"/>.</summary>
    internal async Task ExportSettingsToAsync(string path)
    {
        try
        {
            await SettingsPortabilityService.ExportToFileAsync(Settings, path, CurrentAppVersion());
            SettingsTransferStatus = Loc.F("Settings.Transfer.ExportedTo", path);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Settings export to {Path} failed", path);
            SettingsTransferStatus = Loc.F("Settings.Transfer.CouldNotExportTo", path, ex.Message);
        }
    }

    [RelayCommand]
    private async Task ImportSettingsAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ImportSettings" });
        if (global::Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            return;

        var path = await FilePickers.PickFileAsync(owner, new FilePickerOpenOptions
        {
            Title = Loc.T("Settings.Transfer.Import"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("Settings.Transfer.SettingsFileType")) { Patterns = ["*.json"] },
                new FilePickerFileType(Loc.T("SubscriptionImport.AllFiles")) { Patterns = ["*.*"] }
            ]
        });
        if (!string.IsNullOrEmpty(path))
            await PreviewSettingsImportAsync(path);
    }

    /// <summary>Reads a settings file and shows what importing it would change, to be confirmed.</summary>
    internal async Task PreviewSettingsImportAsync(string path)
    {
        PendingSettingsImport = null;
        try
        {
            var preview = await SettingsPortabilityService.PreviewFileAsync(Settings, path);
            if (!preview.HasChanges)
            {
                SettingsTransferStatus = Loc.Together(Loc.T("Settings.Transfer.NothingToChange"), Notes(preview));
                return;
            }

            SettingsTransferStatus = null;
            PendingSettingsImport = preview;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Settings file not imported: {Path}: {Error}", path, ex.Message);
            SettingsTransferStatus = Loc.F("Settings.Transfer.CouldNotImportFile", path, ex.Message);
        }
    }

    [RelayCommand]
    private void CancelSettingsImport()
    {
        _logger.LogInformation("Settings import cancelled");
        PendingSettingsImport = null;
    }

    /// <summary>Backs up the settings, then applies the import waiting to be confirmed and saves.</summary>
    [RelayCommand]
    private async Task ConfirmSettingsImportAsync()
    {
        if (PendingSettingsImport is not { } preview)
            return;

        PendingSettingsImport = null;
        string backup;
        try
        {
            backup = await SettingsPortabilityService.BackUpAsync(Settings, SettingsBackupFolder());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Settings not imported: the backup failed");
            SettingsTransferStatus = Loc.F("Settings.Transfer.CouldNotBackUp", ex.Message);
            return;
        }

        try
        {
            SettingsPortabilityService.Apply(Settings, preview);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            _logger.LogError(ex, "Settings import failed");
            SettingsTransferStatus = Loc.F("Settings.Transfer.CouldNotImport", ex.Message);
            return;
        }

        AfterReset(null);
        await SaveNowAsync();
        SettingsTransferStatus =
            Loc.Together(preview.Changes.Count == 1
                ? Loc.F("Settings.Transfer.ImportedOneSetting", backup)
                : Loc.F("Settings.Transfer.ImportedSettings", preview.Changes.Count, backup), Notes(preview));
    }

    private static string Notes(SettingsImportPreview preview)
    {
        var notes = string.Empty;
        if (preview.Skipped.Count > 0)
            notes = Loc.Text($"{notes} {Loc.F("Settings.Transfer.KeptAsTheyAre", preview.Skipped.Count, Loc.Join("; ", preview.Skipped.Select(s => $"{s.Name} ({s.Reason})")))}");
        if (preview.Unknown.Count > 0)
            notes = Loc.Text($"{notes} {Loc.F("Settings.Transfer.IgnoredUnknown", Loc.Join(", ", preview.Unknown))}");
        return notes;
    }
}
