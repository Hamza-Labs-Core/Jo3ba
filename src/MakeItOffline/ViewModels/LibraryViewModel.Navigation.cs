using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>Tabs inside the inline Library Organizer drawer (replaces stacked sidebar accordions).</summary>
public enum LibraryOrganizerTab
{
    Folders,
    SavedSearches,
    Tags,
    Collections
}

/// <summary>
/// A single entry in the Library left sidebar: either a Channel or a standalone Playlist
/// (a playlist that is not already inside a channel/library).
/// </summary>
public sealed class LibrarySidebarItem : ShownItem
{
    public LibrarySidebarItem(Channel channel)
    {
        Channel = channel;
    }

    public LibrarySidebarItem(Playlist playlist)
    {
        Playlist = playlist;
    }

    public Channel? Channel { get; }
    public Playlist? Playlist { get; }

    public bool IsChannel => Channel != null;
    public bool IsPlaylist => Playlist != null;
    public bool IsSubscribed => Channel?.IsSubscribed ?? Playlist?.IsSubscribed ?? false;

    public string Name => Channel?.DisplayName ?? Playlist?.DisplayName ?? string.Empty;

    public int ChannelId => Channel?.Id ?? 0;

    public int PlaylistVideoCount => Playlist?.VideoCount ?? 0;
    public bool HasPlaylistVideoCount => IsPlaylist && PlaylistVideoCount > 0;
}

public partial class LibraryViewModel
{
    public LibrarySubscriptionActions? SubscriptionActions { get; private set; }

    internal void AttachSubscriptions(SubscriptionsViewModel subscriptions, Action openSubscriptions, Action? openLibrary = null)
    {
        SubscriptionActions = new LibrarySubscriptionActions(subscriptions, openSubscriptions, LoadChannelsAsync, RefreshCurrentPageAsync);
        subscriptions.LibraryActions = ActionsForSubscriptions(subscriptions, openLibrary ?? (() => { }));
        if (FolderTreeViewModel != null)
            FolderTreeViewModel.SubscriptionActions = SubscriptionActions;
        OnPropertyChanged(nameof(SubscriptionActions));
    }

    /// <summary>Standalone playlists (not inside a channel) shown alongside channels in the Libraries sidebar.</summary>
    public ObservableCollection<Playlist> StandalonePlaylists { get; } = new();

    /// <summary>Filtered list of Channels + standalone Playlists shown in the full-height Libraries sidebar.</summary>
    public ObservableCollection<LibrarySidebarItem> FilteredLibraries { get; } = new();

    private readonly List<LibrarySidebarItem> _allLibraries = new();
    private bool _isSyncingLibrarySelection;

    /// <summary>Search query at the top of the Libraries sidebar to filter channels &amp; standalone playlists.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLibrarySidebarSearchQuery))]
    private string _librarySidebarSearchQuery = string.Empty;

    public bool HasLibrarySidebarSearchQuery => !string.IsNullOrWhiteSpace(LibrarySidebarSearchQuery);

    public int TotalLibrariesCount => _allLibraries.Count;

    public bool HasNoMatchingLibraries => _allLibraries.Count > 0 && FilteredLibraries.Count == 0;

    /// <summary>The currently selected item in the Libraries sidebar list.</summary>
    [ObservableProperty]
    private LibrarySidebarItem? _selectedLibraryEntry;

    /// <summary>Whether the inline workspace Organizer drawer (Folders / Saved searches / Tags / Collections) is open.</summary>
    [ObservableProperty]
    private bool _isOrganizerOpen;

    /// <summary>The active tab inside the inline workspace Organizer drawer.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOrganizerFoldersActive))]
    [NotifyPropertyChangedFor(nameof(IsOrganizerSavedSearchesActive))]
    [NotifyPropertyChangedFor(nameof(IsOrganizerTagsActive))]
    [NotifyPropertyChangedFor(nameof(IsOrganizerCollectionsActive))]
    private LibraryOrganizerTab _activeOrganizerTab = LibraryOrganizerTab.Folders;

    public bool IsOrganizerFoldersActive => ActiveOrganizerTab == LibraryOrganizerTab.Folders;
    public bool IsOrganizerSavedSearchesActive => ActiveOrganizerTab == LibraryOrganizerTab.SavedSearches;
    public bool IsOrganizerTagsActive => ActiveOrganizerTab == LibraryOrganizerTab.Tags;
    public bool IsOrganizerCollectionsActive => ActiveOrganizerTab == LibraryOrganizerTab.Collections;

    partial void OnLibrarySidebarSearchQueryChanged(string value)
    {
        RebuildFilteredLibraries();
    }

    partial void OnSelectedLibraryEntryChanged(LibrarySidebarItem? value)
    {
        if (_isSyncingLibrarySelection || _isChangingSource)
            return;

        if (value == null)
            return;

        if (value.Channel is { } channel)
        {
            IsRepairSplitTabOpen = false;
            SelectedChannel = channel;
            return;
        }

        if (value.Playlist is { } playlist)
        {
            SelectSidebarPlaylist(playlist);
        }
    }

    private void SelectSidebarPlaylist(Playlist playlist)
    {
        IsRepairSplitTabOpen = false;
        ChangeSource(() =>
        {
            SelectedChannel = null;
            ClearLibraryFolder();
            PlaylistFilter = playlist;
        });

        _logger.LogInformation("Library playlist chosen from sidebar: {PlaylistId} {Name}", playlist.Id, playlist.Name);
        _ = LoadPageAsync(1);
    }

    private void RebuildAllLibraries()
    {
        _allLibraries.Clear();

        foreach (var channel in Channels.OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase))
            _allLibraries.Add(new LibrarySidebarItem(channel));

        foreach (var playlist in StandalonePlaylists.OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase))
            _allLibraries.Add(new LibrarySidebarItem(playlist));

        OnPropertyChanged(nameof(TotalLibrariesCount));
        RebuildFilteredLibraries();
    }

    private void RebuildFilteredLibraries()
    {
        var query = LibrarySidebarSearchQuery?.Trim();
        var matching = string.IsNullOrEmpty(query)
            ? _allLibraries
            : _allLibraries.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        _isSyncingLibrarySelection = true;
        try
        {
            FilteredLibraries.Clear();
            foreach (var item in matching)
                FilteredLibraries.Add(item);

            SyncSelectedLibraryEntryCore();
        }
        finally
        {
            _isSyncingLibrarySelection = false;
        }

        OnPropertyChanged(nameof(HasNoMatchingLibraries));
    }

    private void SyncSelectedLibraryEntry()
    {
        if (_isSyncingLibrarySelection)
            return;

        _ = LoadChannelPlaylistsAsync();
        _isSyncingLibrarySelection = true;
        try
        {
            SyncSelectedLibraryEntryCore();
        }
        finally
        {
            _isSyncingLibrarySelection = false;
        }
    }

    private void SyncSelectedLibraryEntryCore()
    {
        if (PlaylistFilter is { } playlist)
        {
            SelectedLibraryEntry = FilteredLibraries.FirstOrDefault(i => i.Playlist?.Id == playlist.Id);
            return;
        }

        if (SelectedChannel is { } channel)
        {
            SelectedLibraryEntry = FilteredLibraries.FirstOrDefault(i => i.Channel?.Id == channel.Id);
            return;
        }

        SelectedLibraryEntry = null;
    }

    [RelayCommand]
    private void ClearLibrarySidebarSearch()
    {
        LibrarySidebarSearchQuery = string.Empty;
    }

    [RelayCommand]
    private void SelectOrganizerTab(string? tabName)
    {
        if (string.IsNullOrWhiteSpace(tabName))
            return;

        if (Enum.TryParse<LibraryOrganizerTab>(tabName, ignoreCase: true, out var tab))
        {
            ActiveOrganizerTab = tab;
            IsOrganizerOpen = true;
            _logger.LogInformation("Library organizer tab selected: {Tab}", tab);
        }
    }

    [RelayCommand]
    private void CloseOrganizer()
    {
        IsOrganizerOpen = false;
        _logger.LogInformation("Library organizer panel closed");
    }

    private bool _isClosingOrganizer;

    partial void OnIsOrganizerOpenChanged(bool value)
    {
        if (!value)
        {
            _isClosingOrganizer = true;
            try
            {
                IsLibraryFoldersSectionOpen = false;
                IsSavedSearchesSectionOpen = false;
                IsTagsSectionOpen = false;
                IsCollectionsSectionOpen = false;
            }
            finally
            {
                _isClosingOrganizer = false;
            }
        }
    }

    partial void OnIsLibraryFoldersSectionOpenChanged(bool value)
    {
        if (_isClosingOrganizer)
            return;
        if (value)
        {
            ActiveOrganizerTab = LibraryOrganizerTab.Folders;
            IsOrganizerOpen = true;
        }
        else if (ActiveOrganizerTab == LibraryOrganizerTab.Folders)
        {
            IsOrganizerOpen = false;
        }
    }

    partial void OnIsSavedSearchesSectionOpenChanged(bool value)
    {
        if (_isClosingOrganizer)
            return;
        if (value)
        {
            ActiveOrganizerTab = LibraryOrganizerTab.SavedSearches;
            IsOrganizerOpen = true;
        }
        else if (ActiveOrganizerTab == LibraryOrganizerTab.SavedSearches)
        {
            IsOrganizerOpen = false;
        }
    }

    partial void OnIsTagsSectionOpenChanged(bool value)
    {
        if (_isClosingOrganizer)
            return;
        if (value)
        {
            ActiveOrganizerTab = LibraryOrganizerTab.Tags;
            IsOrganizerOpen = true;
        }
        else if (ActiveOrganizerTab == LibraryOrganizerTab.Tags)
        {
            IsOrganizerOpen = false;
        }
    }

    partial void OnIsCollectionsSectionOpenChanged(bool value)
    {
        if (_isClosingOrganizer)
            return;
        if (value)
        {
            ActiveOrganizerTab = LibraryOrganizerTab.Collections;
            IsOrganizerOpen = true;
        }
        else if (ActiveOrganizerTab == LibraryOrganizerTab.Collections)
        {
            IsOrganizerOpen = false;
        }
    }

    /// <summary>
    /// Resolves the true Library root folder on disk using the same logic as Subscriptions:
    /// the parent folder most channel/playlist folders live in (outside the app's own folder),
    /// else Tartube's data folder, else the app's download folder.
    /// </summary>
    internal string ResolveLibraryFolder(string? tartubeFolderOverride = null)
    {
        var settings = _settings ?? App.ServiceProvider?.GetService<AppSettings>();
        var appFolder = DownloadService.AppDownloadFolder(settings);
        var tartubeFolder = tartubeFolderOverride ?? Services.Import.TartubeLocator.FindDataDirectory();

        var sourceFolders = Channels.Select(c => c.DownloadFolder)
            .Concat(StandalonePlaylists.Select(p => p.DownloadFolder));

        var resolved = SubscriptionsViewModel.LibraryFolder(sourceFolders, appFolder, tartubeFolder);
        if (!string.IsNullOrWhiteSpace(resolved) &&
            !string.Equals(resolved, appFolder, StringComparison.OrdinalIgnoreCase))
        {
            return resolved;
        }

        var fromHost = _getLibraryFolder?.Invoke();
        return !string.IsNullOrWhiteSpace(fromHost) ? fromHost : resolved;
    }

    /// <summary>Opens the on-disk download folder of a specific sidebar channel or playlist.</summary>
    [RelayCommand]
    private async Task OpenSidebarItemFolderAsync(LibrarySidebarItem? item)
    {
        if (item == null)
            return;

        var settings = _settings ?? App.ServiceProvider?.GetService<AppSettings>();
        var appFolder = DownloadService.AppDownloadFolder(settings);
        var tartubeFolder = Services.Import.TartubeLocator.FindDataDirectory();

        string? folder = null;
        if (item.Channel is { } channel)
        {
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
                new { Action = "OpenLibrarySidebarChannelFolder", ChannelId = channel.Id, ChannelName = channel.Name });
            folder = channel.DownloadFolder;
            if (string.IsNullOrWhiteSpace(folder))
            {
                folder = await new VideoRepository(_contextFactory).GetChannelFolderAsync(
                    channel.Id, appFolder, tartubeFolder);
                channel.DownloadFolder = folder;
            }
        }
        else if (item.Playlist is { } playlist)
        {
            _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
                new { Action = "OpenLibrarySidebarPlaylistFolder", PlaylistId = playlist.Id, PlaylistName = playlist.Name });
            folder = playlist.DownloadFolder;
            if (string.IsNullOrWhiteSpace(folder) && playlist.ChannelId is int channelId)
            {
                folder = await new VideoRepository(_contextFactory).GetChannelFolderAsync(
                    channelId, appFolder, tartubeFolder);
            }
        }

        OpenExistingFolderOnDisk(folder ?? ResolveLibraryFolder(), item.Name);
    }

    private void OpenExistingFolderOnDisk(string folder, string what)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return;

        var existing = SubscriptionsViewModel.ExistingFolder(folder);
        if (existing == null)
        {
            _logger.LogWarning("Folder of {What} is not available: {Folder}", what, folder);
            ActionResult = Loc.F("Library.IsNotAvailableDrive", folder);
            IsActionError = true;
            return;
        }

        try
        {
            SystemShell.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = existing,
                UseShellExecute = true
            });
            _logger.LogInformation("Opened folder of {What}: {Folder}", what, existing);
            if (!string.Equals(existing, folder, StringComparison.OrdinalIgnoreCase))
            {
                ActionResult = Loc.F("Library.DoesNotExistYetOpened", folder, existing);
                IsActionError = false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open folder of {What}: {Folder}", what, existing);
            ActionResult = Loc.F("Library.CouldNotOpen", existing, ex.Message);
            IsActionError = true;
        }
    }
}
