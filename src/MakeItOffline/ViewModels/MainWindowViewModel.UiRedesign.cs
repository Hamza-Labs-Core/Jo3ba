using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

public partial class MainWindowViewModel
{
    private bool _isInitializingLayout;
    private bool _isSyncingGlobalSearch;

    /// <summary>All selectable UI layout presets: Cinema Vault (A), Archival Deck (B), and Three-Pane Studio (C).</summary>
    public IReadOnlyList<UiLayoutInfo> AvailableLayouts => UiLayoutInfo.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCinemaVaultLayout))]
    [NotifyPropertyChangedFor(nameof(IsArchivalDeckLayout))]
    [NotifyPropertyChangedFor(nameof(IsStudioLayout))]
    [NotifyPropertyChangedFor(nameof(UsesTopNavTabs))]
    [NotifyPropertyChangedFor(nameof(ShowMainLeftRail))]
    [NotifyPropertyChangedFor(nameof(ActiveLayoutLabel))]
    private UiLayoutInfo _selectedLayout = UiLayoutInfo.FromId("CinemaVault");

    public bool IsCinemaVaultLayout => SelectedLayout.Mode == UiLayoutMode.CinemaVault;
    public bool IsArchivalDeckLayout => SelectedLayout.Mode == UiLayoutMode.ArchivalDeck;
    public bool IsStudioLayout => SelectedLayout.Mode == UiLayoutMode.Studio;

    /// <summary>Directions B (Archival Deck) and C (Studio) place primary tabs in the top chrome bar.</summary>
    public bool UsesTopNavTabs => !IsCinemaVaultLayout;

    /// <summary>
    /// In Direction A (Cinema Vault), LibraryView hosts the unified left rail (Primary Nav + System Views + Channels),
    /// while Queue and Subscriptions display the matching left rail in MainWindow so navigation stays anchored.
    /// </summary>
    public bool ShowMainLeftRail => IsCinemaVaultLayout && !IsLibraryActive;

    public string ActiveLayoutLabel => SelectedLayout.ShortLabel;

    public string ActiveThemeDisplayName => SelectedTheme?.DisplayName ?? "Classic Dark";

    public string ActiveThemeAccentHex => SelectedTheme?.PreviewAccent ?? "#4CABFF";

    [ObservableProperty]
    private string _globalSearchQuery = string.Empty;

    public int ActiveQueueBadgeCount => (StatusBarViewModel?.DownloadingCount ?? 0) + (StatusBarViewModel?.QueuedDownloadsCount ?? 0);

    public bool HasActiveQueueBadge => ActiveQueueBadgeCount > 0;

    public int SubscriptionsBadgeCount => _subscriptionsViewModel?.Stats?.SubscribedChannels
                                          ?? _subscriptionsViewModel?.Channels.Count
                                          ?? 0;

    private void InitializeUiRedesignShell()
    {
        if (AvailableThemes.Count == 0)
        {
            foreach (var theme in ThemeService.DefaultThemes)
                AvailableThemes.Add(theme);
            SelectedTheme = AvailableThemes.FirstOrDefault(t => t.Id == (Settings?.Theme ?? "ClassicDark"))
                            ?? AvailableThemes[0];
        }

        ApplyLayoutFromSettings(save: false);

        _libraryViewModel.AttachShellNavigation(
            NavigateShellSection,
            () =>
            {
                var appFolder = DownloadService.AppDownloadFolder(Settings);
                var sourceFolders = _subscriptionsViewModel != null
                    ? _subscriptionsViewModel.Channels.Select(c => c.DownloadFolder)
                        .Concat(_subscriptionsViewModel.Playlists.Select(p => p.DownloadFolder))
                    : Enumerable.Empty<string?>();
                return SubscriptionsViewModel.LibraryFolder(
                    sourceFolders,
                    appFolder,
                    Services.Import.TartubeLocator.FindDataDirectory());
            });

        if (StatusBarViewModel != null)
            StatusBarViewModel.PropertyChanged += OnShellStatusBarChanged;

        if (_subscriptionsViewModel != null)
        {
            _libraryViewModel.AttachSubscriptions(_subscriptionsViewModel, NavigateToSubscriptions, NavigateToLibrary);
            _subscriptionsViewModel.PropertyChanged += OnShellSubscriptionsChanged;
            _subscriptionsViewModel.Channels.CollectionChanged += OnShellSubscriptionsCollectionChanged;
        }

        _libraryViewModel.PropertyChanged += OnLibrarySearchSyncChanged;
        SyncShellBadges();
    }

    private void ApplyLayoutFromSettings(bool save)
    {
        _isInitializingLayout = !save;
        try
        {
            SelectedLayout = UiLayoutInfo.FromId(Settings?.UiLayout);
            _libraryViewModel?.SetUiLayout(SelectedLayout.Mode);
        }
        finally
        {
            _isInitializingLayout = false;
        }
    }

    partial void OnSelectedLayoutChanged(UiLayoutInfo value)
    {
        if (value == null)
            return;

        _libraryViewModel?.SetUiLayout(value.Mode);

        if (_isInitializingLayout || Settings == null)
            return;

        if (!string.Equals(Settings.UiLayout, value.Id, StringComparison.Ordinal))
        {
            Settings.UiLayout = value.Id;
            try
            {
                _settingsService.SaveSettings();
                _logger.LogInformation("UI layout changed to: {Layout}", value.Id);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to persist UI layout: {Layout}", value.Id);
            }
        }
    }

    partial void OnGlobalSearchQueryChanged(string value)
    {
        if (_isSyncingGlobalSearch)
            return;

        _isSyncingGlobalSearch = true;
        try
        {
            if (IsSubscriptionsActive)
            {
                _subscriptionsViewModel.SearchQuery = value ?? string.Empty;
            }
            else
            {
                _libraryViewModel.SearchQuery = value ?? string.Empty;
                if (!IsLibraryActive && !string.IsNullOrWhiteSpace(value))
                {
                    NavigateToLibrary();
                }
            }
        }
        finally
        {
            _isSyncingGlobalSearch = false;
        }
    }

    partial void OnCurrentViewChanged(string value)
    {
        SyncGlobalSearchFromActiveView();
    }

    private void SyncGlobalSearchFromActiveView()
    {
        if (_isSyncingGlobalSearch)
            return;

        _isSyncingGlobalSearch = true;
        try
        {
            GlobalSearchQuery = IsSubscriptionsActive
                ? (_subscriptionsViewModel?.SearchQuery ?? string.Empty)
                : (_libraryViewModel?.SearchQuery ?? string.Empty);
        }
        finally
        {
            _isSyncingGlobalSearch = false;
        }
    }

    private void OnLibrarySearchSyncChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(LibraryViewModel.SearchQuery) || _isSyncingGlobalSearch || IsSubscriptionsActive)
            return;

        SyncGlobalSearchFromActiveView();
    }

    private void OnShellStatusBarChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StatusBarViewModel.DownloadingCount)
            or nameof(StatusBarViewModel.QueuedDownloadsCount)
            or nameof(StatusBarViewModel.TotalActiveJobs))
        {
            SyncShellBadges();
        }
    }

    private void OnShellSubscriptionsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SubscriptionsViewModel.Stats))
            SyncShellBadges();
        else if (e.PropertyName == nameof(SubscriptionsViewModel.SearchQuery) && IsSubscriptionsActive && !_isSyncingGlobalSearch)
            SyncGlobalSearchFromActiveView();
    }

    private void OnShellSubscriptionsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        SyncShellBadges();

    private void SyncShellBadges()
    {
        OnPropertyChanged(nameof(ActiveQueueBadgeCount));
        OnPropertyChanged(nameof(HasActiveQueueBadge));
        OnPropertyChanged(nameof(SubscriptionsBadgeCount));
        _libraryViewModel?.UpdateShellBadges(ActiveQueueBadgeCount, SubscriptionsBadgeCount);
    }

    private void NotifyThemeDisplayChanged()
    {
        OnPropertyChanged(nameof(ActiveThemeDisplayName));
        OnPropertyChanged(nameof(ActiveThemeAccentHex));
    }

    private void NavigateShellSection(string section)
    {
        switch (section)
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

    [RelayCommand]
    private void SelectTheme(ThemeInfo? theme)
    {
        if (theme == null)
            return;

        var changed = !Equals(SelectedTheme, theme);
        SelectedTheme = theme;
        if (Settings != null)
            Settings.Theme = theme.Id;
        if (!changed)
            NotifyThemeDisplayChanged();
        _logger.LogInformation("Quick theme switcher selected: {Theme}", theme.Id);
    }

    [RelayCommand]
    private void SelectLayout(UiLayoutInfo? layout)
    {
        if (layout == null)
            return;

        SelectedLayout = layout;
    }

    /// <summary>Stops background timers owned by the shell and child view models (for clean shutdown and headless tests).</summary>
    public void StopShellTimers()
    {
        _diskSpaceTimer?.Dispose();
        _pollingService?.Stop();
        _queueViewModel?.StopTimers();
    }
}
