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
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// Settings → Library &amp; storage → Your settings: export the settings to a file, and import one after showing
/// what it changes. The settings as they were are backed up first.
/// </summary>
public partial class SettingsViewModel
{
    /// <summary>Where an import keeps the settings as they were; replaced in tests.</summary>
    internal Func<string> SettingsBackupFolder { get; set; } =
        () => Path.Combine(AppPaths.RoamingRoot, "Make-It-Offline", "settings-backups");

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
        : $"Change {preview.Changes.Count} setting{(preview.Changes.Count == 1 ? "" : "s")}" +
          (preview.AppVersion != null ? $" from a file made by Jo3ba {preview.AppVersion}" : "") +
          "? Your current settings are backed up first.";

    /// <summary>Each change, then each setting the import leaves as it is.</summary>
    public IReadOnlyList<string> SettingsImportLines => PendingSettingsImport is not { } preview
        ? []
        : preview.Changes.Select(c => $"{c.Name}: {c.OldValue} → {c.NewValue}")
            .Concat(preview.Skipped.Select(s => $"{s.Name}: {s.Reason}"))
            .ToList();

    [RelayCommand]
    private async Task ExportSettingsAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ExportSettings" });
        if (global::Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            return;

        var path = await FilePickers.PickSaveFileAsync(owner, new FilePickerSaveOptions
        {
            Title = "Export settings",
            SuggestedFileName = $"jo3ba-settings-{DateTime.Now:yyyy-MM-dd}.json",
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType("Jo3ba settings (JSON)") { Patterns = ["*.json"] },
                new FilePickerFileType("All files") { Patterns = ["*.*"] }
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
            SettingsTransferStatus = $"Settings exported to {path}. Passwords, keys and VPN servers were left out.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Settings export to {Path} failed", path);
            SettingsTransferStatus = $"Could not export the settings to {path}: {ex.Message}";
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
            Title = "Import settings",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Jo3ba settings (JSON)") { Patterns = ["*.json"] },
                new FilePickerFileType("All files") { Patterns = ["*.*"] }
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
                SettingsTransferStatus = "Nothing to change: your settings already match this file." + Notes(preview);
                return;
            }

            SettingsTransferStatus = null;
            PendingSettingsImport = preview;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Settings file not imported: {Path}: {Error}", path, ex.Message);
            SettingsTransferStatus = $"Could not import {path}: {ex.Message}";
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
            SettingsTransferStatus = $"Nothing was changed: the current settings could not be backed up: {ex.Message}";
            return;
        }

        try
        {
            SettingsPortabilityService.Apply(Settings, preview);
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
        {
            _logger.LogError(ex, "Settings import failed");
            SettingsTransferStatus = $"Could not import the settings: {ex.Message}";
            return;
        }

        AfterReset(null);
        await SaveNowAsync();
        SettingsTransferStatus =
            $"Imported {preview.Changes.Count} setting{(preview.Changes.Count == 1 ? "" : "s")}. " +
            $"The old settings are in {backup}. Restart Jo3ba so every screen uses them." + Notes(preview);
    }

    private static string Notes(SettingsImportPreview preview)
    {
        var notes = string.Empty;
        if (preview.Skipped.Count > 0)
            notes += $" {preview.Skipped.Count} kept as they are: {string.Join("; ", preview.Skipped.Select(s => $"{s.Name} ({s.Reason})"))}.";
        if (preview.Unknown.Count > 0)
            notes += $" Ignored, not known to this version: {string.Join(", ", preview.Unknown)}.";
        return notes;
    }
}
