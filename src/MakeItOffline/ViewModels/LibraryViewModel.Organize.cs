using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Common;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Organising the Library: tags, collections, dragging videos and folders onto library folders, and channels in
/// library folders. None of this moves files on disk.
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>How many tags the Tags section shows before "Show all".</summary>
    public const int TopTagCount = 20;

    private readonly IFolderRepository _folderRepository;
    private readonly ITagRepository _tagRepository;
    private readonly ICollectionRepository _collectionRepository;

    // ---------------------------------------------------------------- Tags

    /// <summary>Only videos with this tag. Combines with every other filter.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilteredBySource))]
    [NotifyPropertyChangedFor(nameof(SourceName))]
    private TagViewModel? _selectedTagFilter;

    /// <summary>Whether the Tags section of the sidebar is open. Closed at first, to keep the sidebar calm.</summary>
    [ObservableProperty]
    private bool _isTagsSectionOpen;

    /// <summary>Show every tag instead of the most used ones.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAllTagsLabel))]
    private bool _showAllTags;

    public string ShowAllTagsLabel => ShowAllTags ? Loc.T("Library.ShowFewer") : Loc.F("Library.ShowAllTags", AllTags.Count);

    /// <summary>Whether there are more tags than the section shows.</summary>
    public bool HasMoreTags => AllTags.Count > TopTagCount && string.IsNullOrWhiteSpace(TagSearchQuery);

    public bool HasTags => AllTags.Count > 0;

    /// <summary>The tags of one video, or of the selected videos, while the tag editor is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTagEditorOpen))]
    private TagSelectionViewModel? _tagEditor;

    public bool IsTagEditorOpen => TagEditor != null;

    [ObservableProperty]
    private string _tagEditorTitle = string.Empty;

    /// <summary>The Manage tags dialog, while it is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTagManagerOpen))]
    private TagManagerViewModel? _tagManager;

    public bool IsTagManagerOpen => TagManager != null;

    partial void OnSelectedTagFilterChanged(TagViewModel? value)
    {
        if (_filters != null)
            _filters.HasTag = value != null;
        if (_isChangingSource)
            return;

        _logger.LogInformation("Library tag filter: {TagId} {Name}", value?.Id.ToString() ?? "none", value?.Name ?? "(none)");
        _ = LoadPageAsync(1);
    }

    partial void OnShowAllTagsChanged(bool value) => FilterTags();

    /// <summary>Loads the tags with how many videos have each, the most used first.</summary>
    public async Task LoadTagsAsync()
    {
        try
        {
            var tags = await _tagRepository.GetAllAsync();
            var counts = await _tagRepository.GetUsageCountsAsync();
            var chosen = SelectedTagFilter?.Id;

            var models = tags
                .Select(t => new TagViewModel(t) { VideoCount = counts.GetValueOrDefault(t.Id) })
                .OrderByDescending(t => t.VideoCount)
                .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            AllTags = new ObservableCollection<TagViewModel>(models);

            // The same tag is a new object now; a deleted one is no longer a filter
            ChangeSource(() => SelectedTagFilter = chosen is { } id ? AllTags.FirstOrDefault(t => t.Id == id) : null);
            if (chosen != null && SelectedTagFilter == null)
                await LoadPageAsync(1);

            OnPropertyChanged(nameof(HasTags));
            OnPropertyChanged(nameof(HasMoreTags));
            OnPropertyChanged(nameof(ShowAllTagsLabel));
            _logger.LogInformation("Loaded {Count} tags for the sidebar", AllTags.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading tags");
        }
    }

    /// <summary>Shows only the videos with this tag (a chip in a row, or the Tags section).</summary>
    [RelayCommand]
    private void FilterByTag(object? tag)
    {
        var id = tag switch
        {
            Tag t => t.Id,
            TagViewModel t => t.Id,
            _ => (int?)null
        };
        if (id == null)
            return;

        IsTagsSectionOpen = true;
        SelectedTagFilter = AllTags.FirstOrDefault(t => t.Id == id);
    }

    [RelayCommand]
    private void ClearTagFilter() => SelectedTagFilter = null;

    /// <summary>Opens the tag editor for one video (from its menu), or for the selected videos (from the toolbar).</summary>
    [RelayCommand]
    private async Task EditTagsAsync(Video? video)
    {
        var ids = video != null ? [video.Id] : SelectedVideos.Select(v => v.Id).ToList();
        if (ids.Count == 0)
        {
            _logger.LogInformation("Tags: no video chosen");
            return;
        }

        var editor = new TagSelectionViewModel(_tagRepository, _videoRepository) { SaveImmediately = true };
        if (ids.Count == 1)
            await editor.InitializeForVideoAsync(ids[0]);
        else
            await editor.InitializeForVideosAsync(ids);

        TagEditorTitle = ids.Count == 1
            ? Loc.F("Library.TagsOf", video?.Title ?? SelectedVideos[0].Title)
            : Loc.F("Library.TagsOfVideosATag", ids.Count);
        TagEditor = editor;
        _logger.LogInformation("Tag editor opened for {Count} videos", ids.Count);
    }

    [RelayCommand]
    private async Task CloseTagEditorAsync()
    {
        if (TagEditor == null)
            return;

        TagEditor = null;
        _logger.LogInformation("Tag editor closed");
        await LoadTagsAsync();
        await LoadPageAsync(CurrentPage);
    }

    /// <summary>Opens the Manage tags dialog: rename, recolour and delete tags.</summary>
    [RelayCommand]
    private async Task ManageTagsAsync()
    {
        var manager = new TagManagerViewModel(_tagRepository);
        await manager.InitializeAsync();
        manager.TagsChanged += async (_, _) =>
        {
            await LoadTagsAsync();
            await LoadPageAsync(CurrentPage);
        };
        TagManager = manager;
        _logger.LogInformation("Opened the tag manager with {Count} tags", manager.Tags.Count);
    }

    [RelayCommand]
    private void CloseTagManager()
    {
        TagManager = null;
        _logger.LogInformation("Tag manager closed");
    }

    // ---------------------------------------------------------------- Collections

    /// <summary>Hand-picked lists of videos from any channel. A video can be in many collections.</summary>
    public ObservableCollection<CollectionViewModel> Collections { get; } = new();

    public bool HasCollections => Collections.Count > 0;

    /// <summary>The collection whose videos are shown. Like a channel, playlist or library folder, it replaces them.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilteredBySource))]
    [NotifyPropertyChangedFor(nameof(SourceName))]
    [NotifyPropertyChangedFor(nameof(IsViewingCollection))]
    private CollectionViewModel? _selectedCollection;

    public bool IsViewingCollection => SelectedCollection != null;

    [ObservableProperty]
    private bool _isCollectionsSectionOpen;

    /// <summary>The name, description and colour of a collection being made or renamed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCollectionEditorOpen))]
    [NotifyPropertyChangedFor(nameof(CollectionEditorTitle))]
    [NotifyPropertyChangedFor(nameof(CollectionEditorColor))]
    private CollectionViewModel? _collectionEditor;

    private int? _editingCollectionId;

    public bool IsCollectionEditorOpen => CollectionEditor != null;

    public string CollectionEditorTitle => _editingCollectionId == null ? Loc.T("Library.NewCollection") : Loc.T("Library.RenameCollection");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCollectionEditorError))]
    private string? _collectionEditorError;

    public bool HasCollectionEditorError => !string.IsNullOrEmpty(CollectionEditorError);

    public IReadOnlyList<TagColor> CollectionColors => TagManagerViewModel.Colors;

    /// <summary>The colour of the collection being edited.</summary>
    public TagColor? CollectionEditorColor
    {
        get => CollectionColors.FirstOrDefault(c => string.Equals(c.Hex, CollectionEditor?.Color, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (CollectionEditor != null && value != null)
            {
                CollectionEditor.Color = value.Hex;
                OnPropertyChanged();
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeleteCollectionConfirmOpen))]
    private CollectionViewModel? _collectionPendingDelete;

    public bool IsDeleteCollectionConfirmOpen => CollectionPendingDelete != null;

    /// <summary>The videos being added to a collection, while the collection picker is open.</summary>
    private IReadOnlyList<int> _videosToCollect = [];

    [ObservableProperty]
    private bool _isCollectionPickerOpen;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmAddToCollectionCommand))]
    private CollectionViewModel? _pickedCollection;

    [ObservableProperty]
    private string _collectionPickerTitle = string.Empty;

    partial void OnSelectedCollectionChanged(CollectionViewModel? value)
    {
        if (_isChangingSource)
            return;

        if (value != null)
        {
            ChangeSource(() =>
            {
                PlaylistFilter = null;
                SelectedChannel = null;
                SelectedLibraryFolder = null;
                if (FolderTreeViewModel != null)
                {
                    FolderTreeViewModel.SelectedFolder = null;
                    FolderTreeViewModel.SelectedNode = null;
                }
            });
        }

        _logger.LogInformation("Showing collection {CollectionId} {Name}", value?.Id.ToString() ?? "none", value?.Name ?? "(none)");
        _ = LoadPageAsync(1);
    }

    /// <summary>Loads the collections with how many videos each holds.</summary>
    public async Task LoadCollectionsAsync()
    {
        try
        {
            var collections = await _collectionRepository.GetAllAsync();
            var counts = await _collectionRepository.GetVideoCountsAsync();
            var chosen = SelectedCollection?.Id;

            Collections.Clear();
            foreach (var collection in collections)
            {
                Collections.Add(new CollectionViewModel(collection) { VideoCount = counts.GetValueOrDefault(collection.Id) });
            }

            var again = chosen is { } id ? Collections.FirstOrDefault(c => c.Id == id) : null;
            ChangeSource(() => SelectedCollection = again);
            if (chosen != null && again == null)
                await LoadPageAsync(1);

            OnPropertyChanged(nameof(HasCollections));
            _logger.LogInformation("Loaded {Count} collections for the sidebar", Collections.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading collections");
        }
    }

    [RelayCommand]
    private void NewCollection()
    {
        _editingCollectionId = null;
        CollectionEditorError = null;
        CollectionEditor = new CollectionViewModel(new Collection { Name = string.Empty, Color = CollectionColors[5].Hex });
        _logger.LogInformation("Opening the new collection dialog");
    }

    [RelayCommand]
    private void RenameCollection(CollectionViewModel? collection)
    {
        collection ??= SelectedCollection;
        if (collection == null)
            return;

        _editingCollectionId = collection.Id;
        CollectionEditorError = null;
        CollectionEditor = new CollectionViewModel(new Collection
        {
            Id = collection.Id,
            Name = collection.Name,
            Description = collection.Description,
            Color = collection.Color
        });
        _logger.LogInformation("Opening the rename dialog of collection {CollectionId} {Name}", collection.Id, collection.Name);
    }

    [RelayCommand]
    private void CancelCollectionEditor()
    {
        CollectionEditor = null;
        CollectionEditorError = null;
        _logger.LogInformation("Collection dialog cancelled");
    }

    /// <summary>Saves the collection dialog. It stays open, with the reason, when the name is refused.</summary>
    [RelayCommand]
    private async Task SaveCollectionEditorAsync()
    {
        var editor = CollectionEditor;
        if (editor == null)
            return;

        var name = editor.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            CollectionEditorError = Loc.T("Library.GiveTheCollectionAName");
            return;
        }

        if (name.Length > 200)
        {
            CollectionEditorError = Loc.T("Library.TheNameCanBeAt");
            return;
        }

        try
        {
            if (await _collectionRepository.NameExistsAsync(name, _editingCollectionId))
            {
                CollectionEditorError = Loc.F("Library.ThereIsAlreadyACollection", name);
                return;
            }

            int savedId;
            if (_editingCollectionId is { } id)
            {
                await _collectionRepository.UpdateAsync(new Collection { Id = id, Name = name, Description = editor.Description, Color = editor.Color });
                savedId = id;
                _logger.LogInformation("Collection {CollectionId} renamed to {Name}", id, name);
            }
            else
            {
                savedId = (await _collectionRepository.CreateAsync(name, editor.Description, editor.Color)).Id;
                _logger.LogInformation("Collection {CollectionId} {Name} made", savedId, name);
            }

            CollectionEditor = null;
            IsCollectionsSectionOpen = true;
            await LoadCollectionsAsync();

            // Made from the picker: it is the one to add to
            if (IsCollectionPickerOpen)
                PickedCollection = Collections.FirstOrDefault(c => c.Id == savedId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving collection {Name}", name);
            CollectionEditorError = Loc.F("Library.CouldNotSaveTheCollection", ex.Message);
        }
    }

    /// <summary>Ask before deleting a collection, unless Settings → General says not to.</summary>
    [RelayCommand]
    private async Task RequestDeleteCollectionAsync(CollectionViewModel? collection)
    {
        CollectionPendingDelete = collection ?? SelectedCollection;
        if (CollectionPendingDelete != null && _settings?.ConfirmBeforeDeleteTagOrCollection == false)
        {
            _logger.LogInformation("Deleting collection {CollectionId} without asking (confirmation turned off)", CollectionPendingDelete.Id);
            await ConfirmDeleteCollectionAsync();
        }
    }

    [RelayCommand]
    private void CancelDeleteCollection() => CollectionPendingDelete = null;

    /// <summary>Deletes the collection. Its videos stay in the library.</summary>
    [RelayCommand]
    private async Task ConfirmDeleteCollectionAsync()
    {
        var collection = CollectionPendingDelete;
        CollectionPendingDelete = null;
        if (collection == null)
            return;

        try
        {
            await _collectionRepository.DeleteAsync(collection.Id);
            _logger.LogInformation("Collection {CollectionId} {Name} deleted; its {Count} videos are kept", collection.Id, collection.Name, collection.VideoCount);
            ShowResult(Loc.F("Library.DeletedTheCollectionItsVideos", collection.Name));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting collection {CollectionId}", collection.Id);
            ShowResult(Loc.F("Library.CouldNotDeleteTheCollection", collection.Name, ex.Message), isError: true);
        }

        await LoadCollectionsAsync();
    }

    /// <summary>Opens the collection picker for one video (from its menu), or for the selected videos (from the toolbar).</summary>
    [RelayCommand]
    private void RequestAddToCollection(Video? video)
    {
        var ids = video != null ? [video.Id] : SelectedVideos.Select(v => v.Id).ToList();
        if (ids.Count == 0)
        {
            _logger.LogInformation("Add to collection: no video chosen");
            return;
        }

        _videosToCollect = ids;
        PickedCollection = null;
        CollectionPickerTitle = ids.Count == 1
            ? Loc.F("Library.AddVideoTo", video?.Title ?? SelectedVideos[0].Title)
            : Loc.F("Library.AddVideosTo", ids.Count);
        IsCollectionPickerOpen = true;
        _logger.LogInformation("Choosing a collection for {Count} videos", ids.Count);
    }

    [RelayCommand(CanExecute = nameof(CanConfirmAddToCollection))]
    private async Task ConfirmAddToCollectionAsync()
    {
        var collection = PickedCollection;
        if (collection == null || _batchOperationService == null)
            return;

        IsCollectionPickerOpen = false;
        var ids = _videosToCollect;
        _videosToCollect = [];
        var fromSelection = ids.Count > 1 || SelectedVideos.Any(v => ids.Contains(v.Id));
        try
        {
            using var progress = new OperationProgress<BatchOperationProgress>(p =>
            {
                BatchOperationProgress = p.PercentageComplete;
                BatchOperationStatus = Loc.Text($"{p.Status} ({p.CompletedItems}/{p.TotalItems})");
            });
            var added = await _batchOperationService.AddToCollectionAsync(ids, collection.Id, progress);
            var already = ids.Count - added;
            ShowResult(Loc.Together(
                Loc.F("Library.AddedToTheCollection", CountVideos(added), collection.Name),
                already > 0 ? Loc.F("Library.AlreadyInIt", CountVideos(already)) : "."));
            if (fromSelection)
                SelectedVideos.Clear();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error adding {Count} videos to collection {CollectionId}", ids.Count, collection.Id);
            ShowResult(Loc.F("Library.CouldNotAddToThe", collection.Name, ex.Message), isError: true);
        }
        finally
        {
            BatchOperationStatus = null;
            BatchOperationProgress = 0;
        }

        await LoadCollectionsAsync();
        await LoadPageAsync(CurrentPage);
    }

    private bool CanConfirmAddToCollection() => PickedCollection != null;

    [RelayCommand]
    private void CancelAddToCollection()
    {
        IsCollectionPickerOpen = false;
        _videosToCollect = [];
        _logger.LogInformation("Add to collection cancelled");
    }

    /// <summary>Takes a video, or the selected videos, out of the collection being shown. They stay in the library.</summary>
    [RelayCommand]
    private async Task RemoveFromCollectionAsync(Video? video)
    {
        var collection = SelectedCollection;
        var ids = video != null ? [video.Id] : SelectedVideos.Select(v => v.Id).ToList();
        if (collection == null || ids.Count == 0 || _batchOperationService == null)
            return;

        try
        {
            var removed = await _batchOperationService.RemoveFromCollectionAsync(ids, collection.Id);
            ShowResult(Loc.F("Library.TookOutOfTheCollection", CountVideos(removed), collection.Name));
            if (video == null)
                SelectedVideos.Clear();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error removing {Count} videos from collection {CollectionId}", ids.Count, collection.Id);
            ShowResult(Loc.F("Library.CouldNotTakeTheVideos", ex.Message), isError: true);
        }

        await LoadCollectionsAsync();
        await LoadPageAsync(CurrentPage);
    }

    private static string CountVideos(int count) => count == 1 ? Loc.T("Library.T1Video") : Loc.F("Library.CountVideos", count);

    // ---------------------------------------------------------------- Dragging onto library folders

    /// <summary>What a drag would do, shown while dragging; null when nothing is dragged.</summary>
    [ObservableProperty]
    private string? _dragHint;

    /// <summary>
    /// The videos a drag that starts on <paramref name="video"/> carries: the selection when the video is part of it,
    /// else only that video.
    /// </summary>
    public IReadOnlyList<int> GetDraggedVideoIds(Video video) =>
        IsSelectionMode && SelectedVideos.Any(v => v.Id == video.Id)
            ? SelectedVideos.Select(v => v.Id).ToList()
            : [video.Id];

    /// <summary>What dragging these videos into another app gives it, from the choices in Settings (LI33).</summary>
    public VideoDragPayload BuildDragPayload(IReadOnlyList<int> videoIds)
    {
        var videos = Videos.Concat(SelectedVideos)
            .Where(v => videoIds.Contains(v.Id))
            .DistinctBy(v => v.Id)
            .ToList();
        var payload = VideoDragPayload.Build(videos, VideoDragOptions.From(CurrentSettings));
        _logger.LogInformation("Dragging {Count} videos out of Jo3ba: {Files} files, {Characters} characters of text",
            videos.Count, payload.Files.Count, payload.Text.Length);
        return payload;
    }

    /// <summary>Adds dragged videos to a library folder, as "Add to library folder" does. Files on disk are not moved.</summary>
    public async Task DropVideosOnLibraryFolderAsync(IReadOnlyList<int> videoIds, FolderViewModel folder)
    {
        _logger.LogInformation("{Count} videos dropped on library folder {FolderId} {Name}", videoIds.Count, folder.Id, folder.Name);
        if (videoIds.Count == 0)
            return;
        if (_settings?.ConfirmBeforeMoveVideos == true)
        {
            VideosPendingMove = new PendingVideoMove(videoIds, folder.Id, folder.Name, _settings.MoveFilesWithLibraryFolder);
            return;
        }

        await MoveDroppedVideosAsync(new PendingVideoMove(videoIds, folder.Id, folder.Name));
    }

    /// <summary>Videos dropped on a library folder, waiting for the answer to "Move them?" (Settings → General).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMoveVideosConfirmOpen))]
    private PendingVideoMove? _videosPendingMove;

    public bool IsMoveVideosConfirmOpen => VideosPendingMove != null;

    [RelayCommand]
    private void CancelMoveVideos() => VideosPendingMove = null;

    [RelayCommand]
    private async Task ConfirmMoveVideosAsync()
    {
        var move = VideosPendingMove;
        VideosPendingMove = null;
        if (move != null)
            await MoveDroppedVideosAsync(move);
    }

    private async Task MoveDroppedVideosAsync(PendingVideoMove move)
    {
        var fromSelection = move.VideoIds.Count > 1 || SelectedVideos.Any(v => move.VideoIds.Contains(v.Id));
        await FileInLibraryFolderAsync(move.VideoIds, move.FolderId, move.FolderName);
        if (fromSelection)
            SelectedVideos.Clear();
    }

    /// <summary>Nests a dragged library folder in another one; a folder dropped on its own subfolder is refused.</summary>
    public async Task DropFolderOnLibraryFolderAsync(FolderViewModel folder, FolderViewModel? target)
    {
        if (FolderTreeViewModel == null)
            return;

        var (message, refused) = await FolderTreeViewModel.NestFolderAsync(folder, target);
        ShowResult(message, isError: refused);
    }

    // ---------------------------------------------------------------- Channels and playlists in library folders

    /// <summary>The channel being put in a library folder, while the folder picker is open.</summary>
    private Channel? _channelToFile;

    /// <summary>Opens the library folder picker for a channel of the sidebar.</summary>
    [RelayCommand]
    private void RequestAddChannelToLibraryFolder(Channel? channel)
    {
        if (channel == null)
            return;

        _videosToFile = [];
        _channelToFile = channel;
        PickedLibraryFolder = null;
        LibraryFolderPickerTitle = Loc.F("Library.AddTheChannelTo", channel.DisplayName);
        IsLibraryFolderPickerOpen = true;
        _logger.LogInformation("Choosing a library folder for channel {ChannelId} {Name}", channel.Id, channel.Name);
    }

    /// <summary>Takes a channel out of its library folder. Its videos and files stay where they are.</summary>
    [RelayCommand]
    private Task RemoveChannelFromLibraryFolderAsync(Channel? channel) =>
        channel == null ? Task.CompletedTask : FileChannelAsync(channel, null, null);

    private async Task FileChannelAsync(Channel channel, int? folderId, string? folderName)
    {
        try
        {
            await _folderRepository.SetChannelLibraryFolderAsync(channel.Id, folderId);
            _logger.LogInformation("Channel {ChannelId} {Name} put in library folder {FolderId}", channel.Id, channel.Name, folderId?.ToString() ?? "none");
            ShowResult(folderId == null
                ? Loc.F("Library.TookTheChannelOutOf", channel.DisplayName)
                : Loc.F("Library.AddedTheChannelToLibrary", channel.DisplayName, folderName));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error putting channel {ChannelId} in library folder {FolderId}", channel.Id, folderId?.ToString() ?? "none");
            ShowResult(Loc.F("Library.CouldNotChangeTheLibrary2", channel.DisplayName, ex.Message), isError: true);
        }

        await ReloadLibraryFoldersAsync();
    }

    /// <summary>
    /// Loads channels, library folders and the page again, after channels or playlists changed library folder
    /// (here or in Subscriptions).
    /// </summary>
    public async Task ReloadLibraryFoldersAsync()
    {
        var chosen = SelectedChannel?.Id;
        await LoadChannelsAsync();
        if (chosen is { } id)
            ChangeSource(() => SelectedChannel = Channels.FirstOrDefault(c => c.Id == id));
        if (FolderTreeViewModel != null)
            await FolderTreeViewModel.LoadFoldersCommand.ExecuteAsync(null);
        await LoadPageAsync(CurrentPage);
    }

    private bool _keepTreeNode;

    /// <summary>A channel or playlist chosen inside a library folder shows its videos, like choosing it elsewhere.</summary>
    private async void OnLibraryFolderSourceChosen(object? sender, LibraryFolderSourceViewModel source)
    {
        _keepTreeNode = true;
        try
        {
            if (source.IsChannel)
            {
                var channel = Channels.FirstOrDefault(c => c.Id == source.Id);
                if (channel != null)
                    SelectedChannel = channel;
                return;
            }

            await using var context = await _contextFactory.CreateDbContextAsync();
            var playlist = await context.Playlists.AsNoTracking().FirstOrDefaultAsync(p => p.Id == source.Id);
            if (playlist == null)
                return;

            ChangeSource(() =>
            {
                SelectedChannel = null;
                ClearLibraryFolder();
                SelectedCollection = null;
                PlaylistFilter = playlist;
            });
            _logger.LogInformation("Showing playlist {PlaylistId} {Name} from its library folder", playlist.Id, playlist.Name);
            await LoadPageAsync(1);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error showing {Kind} {Id} from its library folder", source.KindName, source.Id);
        }
        finally
        {
            _keepTreeNode = false;
        }
    }
}
