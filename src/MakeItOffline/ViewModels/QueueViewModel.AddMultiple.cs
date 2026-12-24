using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Folder = MakeItOffline.Avalonia.Models.Data.Folder;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Add multiple URLs: into the library, or like Tartube's Classic Mode into a folder without a library entry, with the
/// addresses that were not added yet kept for the next time.
/// </summary>
public partial class QueueViewModel
{
    /// <summary>Saves the settings after the kept addresses changed; replaced in tests.</summary>
    internal Func<AppSettings, Task> SaveSettings { get; set; } = settings =>
        (App.ServiceProvider?.GetService(typeof(ISettingsService)) as ISettingsService)?.SaveSettingsAsync(settings) ?? Task.CompletedTask;

    /// <summary>Reads the library folders to choose from; replaced in tests.</summary>
    internal Func<Task<IReadOnlyCollection<Folder>>> ReadLibraryFolders { get; set; } = async () =>
        App.ServiceProvider?.GetService(typeof(IFolderRepository)) is IFolderRepository folders ? (await folders.GetAllAsync()).ToList() : [];

    /// <summary>How long typing may pause before the kept addresses are saved.</summary>
    internal TimeSpan PendingSaveDelay { get; set; } = TimeSpan.FromSeconds(1);

    private CancellationTokenSource? _pendingSave;

    [ObservableProperty]
    private string _multipleUrls = string.Empty;

    /// <summary>Download without a library entry, into <see cref="MultipleSaveFolder"/>.</summary>
    [ObservableProperty]
    private bool _multipleSkipLibrary;

    /// <summary>Only put the videos in the library with their details, listed as not downloaded (Tartube's Add videos).</summary>
    [ObservableProperty]
    private bool _multipleAddOnly;

    /// <summary>"No library folder", then every library folder.</summary>
    public ObservableCollection<LibraryFolderChoice> MultipleFolderChoices { get; } = [LibraryFolderChoice.None];

    /// <summary>The library folder the videos go in.</summary>
    [ObservableProperty]
    private LibraryFolderChoice? _multipleFolder = LibraryFolderChoice.None;

    [ObservableProperty]
    private string _multipleSaveFolder = string.Empty;

    /// <summary>Why the addresses could not be added; they stay in the dialog.</summary>
    [ObservableProperty]
    private string? _addMultipleError;

    /// <summary>Whether addresses that were not added stay in the dialog, also after a restart.</summary>
    public bool RememberPendingUrls
    {
        get => _settings?.Download?.RememberPendingUrls == true;
        set
        {
            if (_settings?.Download is not { } download || download.RememberPendingUrls == value)
                return;
            download.RememberPendingUrls = value;
            download.PendingUrls = value ? Pending(MultipleUrls) : null;
            OnPropertyChanged();
            _logger.LogInformation("Remember URLs that were not added: {On}", value);
            _ = SavePendingAsync(TimeSpan.Zero);
        }
    }

    private static string? Pending(string urls) => string.IsNullOrWhiteSpace(urls) ? null : urls;

    partial void OnMultipleUrlsChanged(string value)
    {
        if (_settings?.Download is not { RememberPendingUrls: true } download || download.PendingUrls == Pending(value))
            return;
        download.PendingUrls = Pending(value);
        _ = SavePendingAsync(PendingSaveDelay);
    }

    private async Task SavePendingAsync(TimeSpan delay)
    {
        _pendingSave?.Cancel();
        var save = _pendingSave = new CancellationTokenSource();
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, save.Token);
            if (_settings != null)
                await SaveSettings(_settings);
        }
        catch (OperationCanceledException)
        {
            // More was typed: a later save has it
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the URLs that were not added yet");
        }
    }

    private static List<string> Lines(string urls) =>
        urls.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    [RelayCommand]
    private void ShowAddMultipleDialog() => OpenAddMultiple([], skipLibrary: false);

    /// <summary>
    /// Opens the dialog with these addresses after the kept ones. <paramref name="skipLibrary"/> ticks the download
    /// outside the library.
    /// </summary>
    public void OpenAddMultiple(IReadOnlyList<string> urls, bool skipLibrary)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "OpenAddMultipleUrls", urls.Count, SkipLibrary = skipLibrary });
        // Dialog already open: what was typed stays
        var kept = IsAddMultipleDialogOpen ? MultipleUrls : RememberPendingUrls ? _settings?.Download?.PendingUrls ?? string.Empty : string.Empty;
        if (!IsAddMultipleDialogOpen)
        {
            ResetVpnRoute();
            MultipleSaveFolder = _settings == null ? string.Empty : DownloadService.AppDownloadFolder(_settings);
            MultipleSkipLibrary = skipLibrary;
            MultipleAddOnly = false;
            _ = LoadMultipleFoldersAsync();
        }
        else
        {
            MultipleSkipLibrary |= skipLibrary;
        }

        AddMultipleError = null;
        OnPropertyChanged(nameof(RememberPendingUrls));
        MultipleUrls = string.Join(Environment.NewLine, Lines(kept).Concat(urls).Distinct(StringComparer.Ordinal));
        IsAddMultipleDialogOpen = true;
    }

    private async Task LoadMultipleFoldersAsync()
    {
        MultipleFolderChoices.Clear();
        MultipleFolderChoices.Add(LibraryFolderChoice.None);
        MultipleFolder = MultipleFolderChoices[0];
        try
        {
            foreach (var choice in LibraryFolderChoice.From(await ReadLibraryFolders()).Skip(1))
                MultipleFolderChoices.Add(choice);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the library folders for Add multiple URLs");
        }
    }

    [RelayCommand]
    private void CloseAddMultipleDialog() => IsAddMultipleDialogOpen = false;

    [RelayCommand]
    private async Task AddMultipleAsync()
    {
        var urls = Lines(MultipleUrls);
        if (urls.Count == 0)
        {
            _logger.LogWarning("Attempted to add empty URLs");
            return;
        }

        AddMultipleError = null;
        var route = VpnRoutes.Selection(SelectedVpnRoute);
        try
        {
            if (!MultipleSkipLibrary && (MultipleAddOnly || MultipleFolder?.Id != null))
            {
                var present = await AddToFolderAsync(urls, route);
                if (present.Count > 0)
                {
                    MultipleUrls = string.Join(Environment.NewLine, present);
                    AddMultipleError = Loc.F("Queue.AlreadyThereStay", present.Count);
                    return;
                }
            }
            else if (!MultipleSkipLibrary)
            {
                await QueueBatchOnRouteAsync(urls, route);
            }
            else
            {
                var folder = string.IsNullOrWhiteSpace(MultipleSaveFolder) ? null : MultipleSaveFolder.Trim();
                if (folder != null && !System.IO.Path.IsPathFullyQualified(folder))
                {
                    AddMultipleError = Loc.T("Queue.FullFolderPath");
                    return;
                }

                foreach (var url in urls.ToList())
                {
                    await _queueManager.RemoveEndedAsync(url);
                    await _queueManager.AddToQueueAsync(url, DownloadPriority.Normal, route, null, null, true, folder);
                    // One that fails leaves only the rest in the dialog, so nothing is queued twice
                    urls.Remove(url);
                }
            }

            _logger.LogInformation("Added the URLs to the queue: SkipLibrary={SkipLibrary}", MultipleSkipLibrary);
            IsAddMultipleDialogOpen = false;
            MultipleUrls = string.Empty;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to add multiple URLs to queue");
            MultipleUrls = string.Join(Environment.NewLine, urls);
            AddMultipleError = Loc.F("AddDownload.CouldNotAdd", ex.Message);
        }
    }

    /// <summary>
    /// Queues each URL for the chosen library folder, to be downloaded or only added with its details, and takes it out of
    /// <paramref name="urls"/>. As in Tartube, a video that is already there is not added again: those are returned.
    /// </summary>
    private async Task<IReadOnlyList<string>> AddToFolderAsync(List<string> urls, string? route)
    {
        var choices = new DownloadChoices(CheckOnly: MultipleAddOnly) { LibraryFolderId = MultipleFolder?.Id };
        var there = MultipleAddOnly && _duplicateDetectionService != null ? await _duplicateDetectionService.FindPresentAsync(urls) : [];
        var present = urls.Where(there.Contains).ToList();
        foreach (var url in urls.Except(present).ToList())
        {
            await _queueManager.RemoveEndedAsync(url);
            await _queueManager.AddToQueueAsync(url, DownloadPriority.Normal, route, null, null, false, null, choices);
            urls.Remove(url);
        }

        _logger.LogInformation("Added URLs for a library folder: AddOnly={AddOnly}, Folder={Folder}, AlreadyThere={AlreadyThere}",
            MultipleAddOnly, MultipleFolder?.Id?.ToString() ?? "none", present.Count);
        return present;
    }

    /// <summary>Raised to open <see cref="OpenAddMultiple"/> with a download's address.</summary>
    [RelayCommand]
    private void DownloadOutside(DownloadItem? item)
    {
        if (!string.IsNullOrWhiteSpace(item?.Url))
            OpenAddMultiple([item.Url], skipLibrary: true);
    }
}
