using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Search;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The Library's search: Relevance order while searching, the advanced filters panel and saved searches.
/// </summary>
public partial class LibraryViewModel
{
    private LibraryFiltersViewModel? _filters;
    private SavedSearchService? _savedSearchService;

    /// <summary>The sort chosen before a search switched to Relevance; it comes back when the search is cleared.</summary>
    private VideoSortBy? _sortBeforeSearch;

    /// <summary>The saved search being renamed in the name dialog; none when a new one is saved.</summary>
    private SavedSearch? _savedSearchToRename;

    /// <summary>The advanced filters panel above the list.</summary>
    public LibraryFiltersViewModel Filters => _filters ??= CreateFilters();

    /// <summary>Whether the search box has text: the sort list then offers Relevance.</summary>
    public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchQuery);

    /// <summary>Why part of the search was left out, such as a regex that is not valid; none when all of it is used.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchError))]
    private string? _searchError;

    public bool HasSearchError => !string.IsNullOrEmpty(SearchError);

    /// <summary>Shows why a regex in the search box cannot be used. The rest of the search still runs.</summary>
    private void UpdateSearchError(string? text)
    {
        var error = Services.Search.LibrarySearchQuery.Parse(text).PatternError;
        if (error != null && SearchError == null)
            _logger.LogInformation("Library search has a regex that cannot be used; the rest of the search runs");
        SearchError = error;
    }

    /// <summary>Says when the regex of the search just shown ran out of time, so that videos may be missing (SE3).</summary>
    private void UpdateSearchStopped(string? text)
    {
        if (Services.Search.LibrarySearchQuery.Parse(text).PatternError == null)
        {
            SearchError = _videoRepository.WasSearchStopped(text)
                ? Loc.F("Library.RegexSearchStopped", (int)VideoRepository.DefaultPatternScanLimit.TotalSeconds)
                : null;
        }
    }

    /// <summary>The saved searches in the sidebar: favourites first, then the most recently used.</summary>
    public ObservableCollection<SavedSearch> SavedSearches { get; } = new();

    public bool HasSavedSearches => SavedSearches.Count > 0;

    /// <summary>Whether the Saved searches organizer tab is open.</summary>
    [ObservableProperty]
    private bool _isSavedSearchesSectionOpen;

    /// <summary>Whether the dialog that asks for a saved search's name is shown.</summary>
    [ObservableProperty]
    private bool _isSavedSearchDialogOpen;

    [ObservableProperty]
    private string _savedSearchDialogTitle = Loc.T("Library.SaveSearch");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSavedSearchNameError))]
    private string? _savedSearchNameError;

    [ObservableProperty]
    private string _savedSearchName = string.Empty;

    public bool HasSavedSearchNameError => !string.IsNullOrEmpty(SavedSearchNameError);

    /// <summary>A saved search put back channel, Show and the other filters; the view shows them again.</summary>
    public event EventHandler? FiltersRestored;

    private SavedSearchService SavedSearchStore => _savedSearchService ??=
        App.ServiceProvider?.GetService<SavedSearchService>() ?? new SavedSearchService(_contextFactory);

    private LibraryFiltersViewModel CreateFilters()
    {
        var filters = new LibraryFiltersViewModel();
        filters.FiltersChanged += (_, _) => _ = LoadInitialDataAsync();
        filters.SaveRequested += (_, _) => RequestSaveSearch();
        filters.Cleared += (_, _) => ChangeSource(() => SelectedTagFilter = null);
        filters.HasTag = SelectedTagFilter != null;
        return filters;
    }

    /// <summary>
    /// A search switches the list to Relevance; clearing it brings back the sort chosen before, unless another was chosen
    /// during the search.
    /// </summary>
    private void UpdateSortForSearch(string text)
    {
        OnPropertyChanged(nameof(HasSearchText));
        var searching = !string.IsNullOrWhiteSpace(text);
        if (searching && _sortBeforeSearch == null && SelectedSort != VideoSortBy.Relevance)
        {
            _sortBeforeSearch = SelectedSort;
            SetSortQuietly(VideoSortBy.Relevance);
            _logger.LogDebug("Search started: sorting by relevance instead of {Sort}", _sortBeforeSearch);
        }
        else if (!searching && _sortBeforeSearch is { } previous)
        {
            _sortBeforeSearch = null;
            if (SelectedSort == VideoSortBy.Relevance)
                SetSortQuietly(previous);
            _logger.LogDebug("Search cleared: sorting by {Sort} again", SelectedSort);
        }
    }

    /// <summary>The Library opens with the sort it was last given.</summary>
    private void RestoreSort()
    {
        if (CurrentSettings is not { } settings)
            return;

        SetSortQuietly(LibrarySortOf(settings), settings.LibrarySortDescending);
    }

    private static VideoSortBy LibrarySortOf(AppSettings settings) =>
        Enum.IsDefined(settings.LibrarySort) && settings.LibrarySort is not (VideoSortBy.Relevance or VideoSortBy.PlaylistOrder)
            ? settings.LibrarySort
            : VideoSortBy.DateDownloaded;

    /// <summary>The sort of a playlist's videos: the one last chosen in a playlist, else the playlist's own order.</summary>
    private static (VideoSortBy Sort, bool Descending) PlaylistSortOf(AppSettings settings)
    {
        if (settings.PlaylistSort is { } chosen && Enum.IsDefined(chosen) && chosen != VideoSortBy.Relevance)
            return (chosen, settings.PlaylistSortDescending);
        return LibrarySortOf(settings) is var sort and (VideoSortBy.UploadDate or VideoSortBy.DatabaseOrder)
            ? (sort, settings.LibrarySortDescending)
            : (VideoSortBy.PlaylistOrder, false);
    }

    /// <summary>The sort of the videos outside playlists, kept here for a Library without settings.</summary>
    private (VideoSortBy Sort, bool Descending)? _sortOutsidePlaylists;

    /// <summary>
    /// Playlists have a sort of their own, since they have an order of their own: opening one switches to it, leaving it
    /// brings the Library's back. During a search the list stays sorted by relevance, and the sort waits for its end.
    /// </summary>
    private void SwitchSortForPlaylist()
    {
        var inPlaylist = PlaylistFilter != null;
        if (inPlaylist == _sortOutsidePlaylists.HasValue)
            return;

        var (sort, descending) = (VideoSortBy.PlaylistOrder, false);
        if (inPlaylist)
        {
            _sortOutsidePlaylists = (_sortBeforeSearch ?? SelectedSort, SortDescending);
            if (CurrentSettings is { } settings)
                (sort, descending) = PlaylistSortOf(settings);
        }
        else
        {
            (sort, descending) = _sortOutsidePlaylists!.Value;
            _sortOutsidePlaylists = null;
        }

        if (_sortBeforeSearch != null)
            (_sortBeforeSearch, sort) = (sort, SelectedSort == VideoSortBy.PlaylistOrder ? VideoSortBy.Relevance : SelectedSort);
        SetSortQuietly(sort, descending);
        _logger.LogDebug("Playlist shown: {InPlaylist}; sorted by {Sort}, descending: {Descending}", inPlaylist, sort, descending);
    }

    private void RememberSort()
    {
        // Relevance belongs to a search, not to the Library
        if (SelectedSort == VideoSortBy.Relevance || CurrentSettings is not { } settings)
            return;

        if (PlaylistFilter != null)
        {
            if (PlaylistSortOf(settings) == (SelectedSort, SortDescending))
                return;
            settings.PlaylistSort = SelectedSort;
            settings.PlaylistSortDescending = SortDescending;
            _ = SaveSettingsAsync(settings);
            return;
        }

        if ((settings.LibrarySort == SelectedSort && settings.LibrarySortDescending == SortDescending))
            return;

        settings.LibrarySort = SelectedSort;
        settings.LibrarySortDescending = SortDescending;
        _ = SaveSettingsAsync(settings);
    }

    /// <summary>Changes the sort without loading; the search that changed it loads the list.</summary>
    private void SetSortQuietly(VideoSortBy sort, bool? descending = null)
    {
        var was = _isChangingSort;
        _isChangingSort = true;
        try
        {
            SelectedSort = sort;
            SortDescending = descending ?? SortDescending;
        }
        finally
        {
            _isChangingSort = was;
        }
    }

    private async Task LoadSavedSearchesAsync()
    {
        var searches = await SavedSearchStore.LoadAsync();
        SavedSearches.Clear();
        foreach (var search in searches)
            SavedSearches.Add(search);
        OnPropertyChanged(nameof(HasSavedSearches));
    }

    /// <summary>Opens the name dialog for saving what the Library shows now.</summary>
    [RelayCommand]
    private void RequestSaveSearch()
    {
        _savedSearchToRename = null;
        SavedSearchDialogTitle = Loc.T("Library.SaveSearch");
        SavedSearchName = string.Empty;
        SavedSearchNameError = null;
        IsSavedSearchDialogOpen = true;
    }

    [RelayCommand]
    private void RequestRenameSavedSearch(SavedSearch? search)
    {
        if (search == null)
            return;

        _savedSearchToRename = search;
        SavedSearchDialogTitle = Loc.T("Library.RenameSavedSearch");
        SavedSearchName = search.Name ?? string.Empty;
        SavedSearchNameError = null;
        IsSavedSearchDialogOpen = true;
    }

    [RelayCommand]
    private void CancelSavedSearchName()
    {
        IsSavedSearchDialogOpen = false;
        _savedSearchToRename = null;
    }

    /// <summary>Saves the search under the name typed, or renames the saved search.</summary>
    [RelayCommand]
    private async Task ConfirmSavedSearchNameAsync()
    {
        var name = SavedSearchName.Trim();
        if (name.Length == 0)
        {
            SavedSearchNameError = Loc.T("Library.TypeAName");
            return;
        }

        var renaming = _savedSearchToRename;
        var sameName = renaming != null && string.Equals(renaming.Name, name, StringComparison.OrdinalIgnoreCase);
        if (!sameName && SavedSearchStore.Exists(name))
        {
            SavedSearchNameError = Loc.F("Library.ASavedSearchCalledAlready", name);
            return;
        }

        try
        {
            if (renaming != null)
            {
                await SavedSearchStore.RenameAsync(renaming.Id, name);
            }
            else
            {
                var filter = CurrentFilter;
                var saved = await SavedSearchStore.AddAsync(SavedLibrarySearch.Create(name, filter));
                _logger.LogInformation("Saved search {Id} {Name}: {Filter}", saved.Id, name, filter);
            }

            IsSavedSearchDialogOpen = false;
            _savedSearchToRename = null;
            IsSavedSearchesSectionOpen = true;
            await LoadSavedSearchesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save the search {Name}", name);
            SavedSearchNameError = Loc.F("Library.CouldNotSaveTheSearch", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ToggleSavedSearchFavoriteAsync(SavedSearch? search)
    {
        if (search == null)
            return;

        await SavedSearchStore.ToggleFavoriteAsync(search.Id);
        _logger.LogInformation("Saved search {Id} {Name} {State}", search.Id, search.Name ?? string.Empty, search.IsFavorite ? "unpinned" : "pinned");
        await LoadSavedSearchesAsync();
    }

    [RelayCommand]
    private async Task DeleteSavedSearchAsync(SavedSearch? search)
    {
        if (search == null)
            return;

        try
        {
            await SavedSearchStore.DeleteAsync(search.Id);
            await LoadSavedSearchesAsync();
        }
        catch (Exception ex)
        {
            ShowResult(Loc.F("Library.CouldNotDeleteTheSaved", search.Name, ex.Message), isError: true);
        }
    }

    /// <summary>
    /// Shows what a saved search found: its channel, playlist or library folder, Show, search text and advanced filters.
    /// Parts that no longer exist are left out, and the Library says so.
    /// </summary>
    [RelayCommand]
    private async Task ApplySavedSearchAsync(SavedSearch? search)
    {
        if (search == null)
            return;

        var filter = SavedLibrarySearch.ToFilter(search);
        _logger.LogInformation("Applying saved search {Id} {Name}: {Filter}", search.Id, search.Name ?? string.Empty, filter);

        var missing = new List<string>();
        await using (var context = await _contextFactory.CreateDbContextAsync())
        {
            var channel = filter.ChannelId is { } channelId
                ? await context.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == channelId)
                : null;
            if (filter.ChannelId != null && channel == null)
                missing.Add(Loc.T("SavedSearch.Channel"));

            var playlist = filter.PlaylistId is { } playlistId
                ? await context.Playlists.AsNoTracking().FirstOrDefaultAsync(p => p.Id == playlistId)
                : null;
            if (filter.PlaylistId != null && playlist == null)
                missing.Add(Loc.T("SavedSearch.Playlist"));

            var folder = filter.LibraryFolderId is { } folderId ? FolderTreeViewModel?.FindFolder(folderId) : null;
            if (filter.LibraryFolderId != null && folder == null)
                missing.Add(Loc.T("SavedSearch.LibraryFolder"));

            if (filter.TagId is { } tagId && !await context.Tags.AnyAsync(t => t.Id == tagId))
            {
                missing.Add(Loc.T("SavedSearch.Tag"));
                filter = filter with { TagId = null };
            }

            if (filter.CollectionId is { } collectionId && !await context.Collections.AnyAsync(c => c.Id == collectionId))
            {
                missing.Add(Loc.T("SavedSearch.Collection"));
                filter = filter with { CollectionId = null };
            }

            // The tag and collection are chosen in the Library, as if clicked in the sidebar; one not listed yet
            // (made since the sidebar loaded) stays in the filters until the next reset
            if (filter.TagId is { } savedTagId && AllTags.All(t => t.Id != savedTagId))
                await LoadTagsAsync();
            if (filter.CollectionId is { } savedCollectionId && Collections.All(c => c.Id != savedCollectionId))
                await LoadCollectionsAsync();
            var tag = filter.TagId is { } chosenTagId ? AllTags.FirstOrDefault(t => t.Id == chosenTagId) : null;
            var collection = filter.CollectionId is { } chosenCollectionId ? Collections.FirstOrDefault(c => c.Id == chosenCollectionId) : null;
            filter = filter with
            {
                TagId = tag == null ? filter.TagId : null,
                CollectionId = collection == null ? filter.CollectionId : null
            };

            ChangeSource(() =>
            {
                if (channel != null && !Channels.Any(c => c.Id == channel.Id))
                {
                    Channels.Add(channel);
                    RebuildAllLibraries();
                }
                SelectedChannel = channel == null ? null : Channels.First(c => c.Id == channel.Id);
                PlaylistFilter = playlist;
                SelectedLibraryFolder = folder;
                if (FolderTreeViewModel != null)
                    FolderTreeViewModel.SelectedFolder = folder;
                SelectedCollection = collection;
                SelectedTagFilter = tag;
            });
        }

        IncludeSubfolders = filter.IncludeSubfolders;
        IsFavoritesFilter = filter.FavoritesOnly;
        IsLivestreamsFilter = filter.LivestreamsOnly;
        IsArchivedFilter = filter.ArchivedOnly;
        IsDownloadedFilter = filter.Downloaded == true;
        IsNotDownloadedFilter = filter.Downloaded == false;
        StatusFilter = filter.Status;
        WatchFilter = filter.WatchState;
        SearchQuery = filter.SearchText ?? string.Empty;
        Filters.Load(filter);
        FiltersRestored?.Invoke(this, EventArgs.Empty);

        if (missing.Count > 0)
        {
            ShowResult(Loc.F("Library.SomePartsOfThisSearch", Loc.Join(", ", missing)), isError: false);
            _logger.LogWarning("Saved search {Id} refers to parts that no longer exist: {Missing}", search.Id, string.Join(", ", missing));
        }

        await SavedSearchStore.MarkAsUsedAsync(search.Id);
        await LoadInitialDataAsync();
    }
}
