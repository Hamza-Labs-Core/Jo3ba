using System;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

public partial class LibraryViewModel
{
    private Action<string>? _navigateToShellSection;
    private Func<string>? _getLibraryFolder;
    private bool _hasInitializedLayout;

    /// <summary>Raised after a library page finishes loading so the view can reset scroll to top.</summary>
    public event EventHandler? PageLoaded;

    internal void NotifyPageLoaded() => PageLoaded?.Invoke(this, EventArgs.Empty);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCinemaVaultLayout))]
    [NotifyPropertyChangedFor(nameof(IsArchivalDeckLayout))]
    [NotifyPropertyChangedFor(nameof(IsStudioLayout))]
    [NotifyPropertyChangedFor(nameof(ShowUnifiedRailNav))]
    [NotifyPropertyChangedFor(nameof(ShowFeaturedBanner))]
    [NotifyPropertyChangedFor(nameof(ShowDockedQuickBar))]
    [NotifyPropertyChangedFor(nameof(ShowInspectorPanel))]
    [NotifyPropertyChangedFor(nameof(CardWidth))]
    [NotifyPropertyChangedFor(nameof(CardHeight))]
    private UiLayoutMode _uiLayout = UiLayoutMode.CinemaVault;

    public bool IsCinemaVaultLayout => UiLayout == UiLayoutMode.CinemaVault;
    public bool IsArchivalDeckLayout => UiLayout == UiLayoutMode.ArchivalDeck;
    public bool IsStudioLayout => UiLayout == UiLayoutMode.Studio;

    /// <summary>Direction C (Studio) uses wider 3-column cards; Directions A and B use tighter 4-column cards.</summary>
    public double CardWidth => IsStudioLayout ? 286 : 234;
    public double CardHeight => IsStudioLayout ? 242 : 216;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInspectorPanel))]
    private bool _isInspectorOpen = true;

    public Video? InspectorVideo => SelectedVideo;

    public bool HasInspectorVideo => InspectorVideo != null;

    public bool ShowInspectorPanel => IsInspectorOpen;

    public Video? FeaturedVideo => Videos.FirstOrDefault(v => v.IsPartlyWatched) ?? Videos.FirstOrDefault();

    public bool HasFeaturedVideo => FeaturedVideo != null;

    /// <summary>Direction A shows the Featured / Continue Watching cinema banner above the library when unfiltered and not in batch selection mode.</summary>
    public bool ShowFeaturedBanner => IsCinemaVaultLayout
                                      && HasFeaturedVideo
                                      && !IsFilteredBySource
                                      && !IsSelectionMode
                                      && string.IsNullOrWhiteSpace(SearchQuery);

    /// <summary>Direction B docks quick library actions at the bottom of the library pane.</summary>
    public bool ShowDockedQuickBar => IsArchivalDeckLayout;

    public bool IsGridViewMode => CurrentViewMode == ViewMode.Gallery;
    public bool IsListViewMode => CurrentViewMode == ViewMode.List;

    public string ActiveHeadingTitle =>
        SelectedChannel?.DisplayName
        ?? SourceName
        ?? SystemViews.FirstOrDefault(v => v.IsSelected)?.Name
        ?? Loc.T("Library.All");

    public string FeaturedEyebrow =>
        FeaturedVideo?.IsPartlyWatched == true ? Loc.T("Library.CONTINUEWATCHING") : Loc.T("Library.FEATUREDINVAULT");

    public string FeaturedCtaLabel =>
        FeaturedVideo?.IsPartlyWatched == true ? Loc.T("Library.ResumeOffline") : Loc.T("Action.PlayOffline");

    public string LibrarySummaryText =>
        TotalCount == 1 ? Loc.T("Library.T1LocalVideoReadyOffline") : $"{TotalCount:N0} Local Videos · Ready Offline";

    /// <summary>True when hosted in MainWindow under Cinema Vault (A), embedding primary nav at the top of the left sidebar.</summary>
    public bool ShowUnifiedRailNav => IsCinemaVaultLayout && _navigateToShellSection != null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShellActiveQueueCount))]
    private int _shellActiveQueueCount;

    public bool HasShellActiveQueueCount => ShellActiveQueueCount > 0;

    [ObservableProperty]
    private int _shellSubscriptionsCount;

    public void AttachShellNavigation(Action<string> navigateToSection, Func<string> getLibraryFolder)
    {
        _navigateToShellSection = navigateToSection;
        _getLibraryFolder = getLibraryFolder;
        OnPropertyChanged(nameof(ShowUnifiedRailNav));
    }

    public void UpdateShellBadges(int activeQueueCount, int subscriptionsCount)
    {
        ShellActiveQueueCount = activeQueueCount;
        ShellSubscriptionsCount = subscriptionsCount;
    }

    public void SetUiLayout(UiLayoutMode mode)
    {
        var layoutChanged = !_hasInitializedLayout || UiLayout != mode;
        _hasInitializedLayout = true;
        UiLayout = mode;
        if (layoutChanged)
        {
            // Cinema Vault (A) and Three-Pane Studio (C) open with the inspector visible;
            // Archival Deck (B) maximizes the 4-column grid until a video is inspected.
            // Preserve the user's open/closed choice when re-applying the same layout.
            IsInspectorOpen = mode != UiLayoutMode.ArchivalDeck;
        }
        NotifyUiRedesignStateChanged();
    }

    internal void NotifyUiRedesignStateChanged()
    {
        OnPropertyChanged(nameof(InspectorVideo));
        OnPropertyChanged(nameof(HasInspectorVideo));
        OnPropertyChanged(nameof(ShowInspectorPanel));
        OnPropertyChanged(nameof(FeaturedVideo));
        OnPropertyChanged(nameof(HasFeaturedVideo));
        OnPropertyChanged(nameof(ShowFeaturedBanner));
        OnPropertyChanged(nameof(FeaturedEyebrow));
        OnPropertyChanged(nameof(FeaturedCtaLabel));
        OnPropertyChanged(nameof(LibrarySummaryText));
        OnPropertyChanged(nameof(ActiveHeadingTitle));
        OnPropertyChanged(nameof(IsGridViewMode));
        OnPropertyChanged(nameof(IsListViewMode));
    }

    partial void OnCurrentViewModeChanged(ViewMode value)
    {
        OnPropertyChanged(nameof(IsGridViewMode));
        OnPropertyChanged(nameof(IsListViewMode));
    }

    partial void OnTotalCountChanged(int value)
    {
        OnPropertyChanged(nameof(LibrarySummaryText));
        NotifyContinuousScrollStateChanged();
    }

    [RelayCommand]
    private void NavigateToShellSection(string? section)
    {
        if (!string.IsNullOrWhiteSpace(section))
            _navigateToShellSection?.Invoke(section);
    }

    [RelayCommand]
    private void SetGridViewMode()
    {
        if (CurrentViewMode != ViewMode.Gallery)
        {
            CurrentViewMode = ViewMode.Gallery;
            _logger.LogInformation("Library view mode switched to Gallery");
        }
    }

    [RelayCommand]
    private void SetListViewMode()
    {
        if (CurrentViewMode != ViewMode.List)
        {
            CurrentViewMode = ViewMode.List;
            _logger.LogInformation("Library view mode switched to List");
        }
    }

    [RelayCommand]
    private void ToggleInspector()
    {
        IsInspectorOpen = !IsInspectorOpen;
        _logger.LogInformation("Library inspector visibility changed: {IsOpen}", IsInspectorOpen);
    }

    [RelayCommand]
    private void SelectVideoForInspector(Video? video)
    {
        if (video == null)
            return;

        SelectedVideo = video;
        IsInspectorOpen = true;
    }

    [RelayCommand]
    private void OpenLibraryFolder()
    {
        var folder = ResolveLibraryFolder();
        OpenExistingFolderOnDisk(folder, "Library");
    }
}
