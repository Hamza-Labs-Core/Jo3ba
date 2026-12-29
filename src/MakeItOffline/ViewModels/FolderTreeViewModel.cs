using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for managing the entire folder tree
/// Handles folder hierarchy display and operations
/// </summary>
public partial class FolderTreeViewModel : ViewModelBase
{
    private readonly IFolderRepository _folderRepository;
    private readonly ILoggerService _logger;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolders))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private ObservableCollection<FolderViewModel> _rootFolders = new();

    /// <summary>
    /// Whether any folders exist in the tree
    /// </summary>
    public bool HasFolders => RootFolders.Count > 0;

    partial void OnRootFoldersChanged(ObservableCollection<FolderViewModel> value) => WatchFolders(value);

    private void WatchFolders(ObservableCollection<FolderViewModel> value)
    {
        value.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasFolders));
            OnPropertyChanged(nameof(IsEmpty));
        };
    }

    /// <summary>
    /// Whether the folder tree is empty (no folders)
    /// </summary>
    public bool IsEmpty => RootFolders.Count == 0 && !IsLoading;

    [ObservableProperty]
    private FolderViewModel? _selectedFolder;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private ObservableCollection<FolderViewModel> _searchResults = new();

    [ObservableProperty]
    private bool _showSearchResults;

    public FolderTreeViewModel() : this(null)
    {
    }

    public FolderTreeViewModel(IFolderRepository? folderRepository)
    {
        _logger = LoggerService.ForContext<FolderTreeViewModel>();
        _folderRepository = folderRepository ?? throw new ArgumentNullException(nameof(folderRepository));

        WatchFolders(RootFolders);
        _ = LoadFoldersAsync();
    }

    /// <summary>
    /// Raised when the user chooses a library folder, or none.
    /// </summary>
    public event EventHandler<FolderViewModel?>? SelectedFolderChanged;

    /// <summary>The name dialog of a library folder being made or renamed, while it is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolderEditorOpen))]
    [NotifyPropertyChangedFor(nameof(FolderEditorTitle))]
    private FolderManagerViewModel? _folderEditor;

    public bool IsFolderEditorOpen => FolderEditor != null;

    public string FolderEditorTitle => FolderEditor?.IsEditMode == true ? Loc.T("FolderTree.RenameLibraryFolder") : Loc.T("FolderTree.NewLibraryFolder");

    /// <summary>The library folder the user asked to delete, while the question is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeleteFolderConfirmOpen))]
    [NotifyPropertyChangedFor(nameof(CanMoveVideosToParent))]
    [NotifyPropertyChangedFor(nameof(MoveVideosToParentLabel))]
    private FolderViewModel? _folderPendingDelete;

    public bool IsDeleteFolderConfirmOpen => FolderPendingDelete != null;

    /// <summary>Whether the folder being deleted has a parent its videos can go to.</summary>
    public bool CanMoveVideosToParent => FolderPendingDelete?.Parent != null;

    public string MoveVideosToParentLabel => FolderPendingDelete?.Parent is { } parent
        ? Loc.F("FolderTree.PutItsVideosIn", parent.Name)
        : string.Empty;

    /// <summary>When deleting a subfolder: put its videos in the parent folder, else leave them in no library folder.</summary>
    [ObservableProperty]
    private bool _moveVideosToParent = true;

    /// <summary>Why the last delete failed, shown in the delete question.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDeleteError))]
    private string? _deleteError;

    public bool HasDeleteError => !string.IsNullOrEmpty(DeleteError);

    private bool _isReloading;

    /// <summary>Loads one at a time, so that two loads never fill the tree twice.</summary>
    private readonly System.Threading.SemaphoreSlim _loadLock = new(1, 1);

    /// <summary>
    /// Load the folder tree from database
    /// </summary>
    [RelayCommand]
    private async Task LoadFoldersAsync()
    {
        await _loadLock.WaitAsync();
        IsLoading = true;
        var selectedId = SelectedFolder?.Id;
        _isReloading = true;

        try
        {
            var folders = await _folderRepository.GetFolderTreeAsync();
            var shown = WithoutHidden(folders, out var hidden);

            RootFolders.Clear();

            foreach (var folder in shown)
            {
                var folderVm = new FolderViewModel(folder);
                RootFolders.Add(folderVm);
            }

            HiddenFolderCount = hidden;

            foreach (var folder in GetAllFolders())
            {
                folder.IsExpandedChanged += OnFolderExpandedChanged;
                folder.VideosMarked += (_, _) => ContentChanged?.Invoke(this, EventArgs.Empty);
            }

            await LoadSourcesAsync();
            await RefreshCountsAsync();

            SelectedFolder = selectedId is { } id ? FindFolder(id) : null;
            _logger.LogInformation("Loaded {Count} root library folders ({Total} in all, {Hidden} hidden)",
                RootFolders.Count, GetAllFolders().Count, hidden);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading folder tree");
        }
        finally
        {
            _isReloading = false;
            IsLoading = false;
            _loadLock.Release();
        }

        // The chosen folder is a new object now (renamed, say), or was deleted meanwhile
        if (selectedId != null)
        {
            SelectedFolderChanged?.Invoke(this, SelectedFolder);
        }
    }

    /// <summary>How many library folders are hidden (their subfolders are hidden with them, and not counted).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHiddenFolders), nameof(ShowHiddenFoldersLabel))]
    private int _hiddenFolderCount;

    public bool HasHiddenFolders => HiddenFolderCount > 0;

    /// <summary>"Show hidden folders (2)".</summary>
    public string ShowHiddenFoldersLabel => Loc.F("FolderTree.ShowHiddenFolders", HiddenFolderCount);

    /// <summary>
    /// The folders the tree shows: a hidden folder is left out with everything inside it, as in Tartube.
    /// <paramref name="hidden"/> counts the hidden folders that would otherwise be shown.
    /// </summary>
    internal static List<Folder> WithoutHidden(IEnumerable<Folder> folders, out int hidden)
    {
        var count = 0;

        List<Folder> Keep(IEnumerable<Folder> level)
        {
            var kept = new List<Folder>();
            foreach (var folder in level)
            {
                if (folder.IsHidden)
                {
                    count++;
                    continue;
                }

                if (folder.ChildFolders is { Count: > 0 } children)
                {
                    var keptChildren = Keep(children);
                    children.Clear();
                    foreach (var child in keptChildren)
                        children.Add(child);
                }

                kept.Add(folder);
            }

            return kept;
        }

        var result = Keep(folders);
        hidden = count;
        return result;
    }

    /// <summary>"Hide folder" of the folder menu: takes it and its subfolders out of the tree. Its videos stay in the library.</summary>
    [RelayCommand]
    private async Task HideFolderAsync(FolderViewModel? folder)
    {
        folder ??= SelectedFolder;
        if (folder == null)
            return;

        try
        {
            await _folderRepository.SetHiddenAsync(folder.Id, true);
            _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
                new { Action = "HideLibraryFolder", FolderId = folder.Id });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error hiding library folder {FolderId}", folder.Id);
            return;
        }

        // A hidden folder cannot stay chosen: the videos list goes back to all videos
        var chosen = SelectedFolder;
        if (chosen != null && (chosen.Id == folder.Id || folder.FindDescendant(chosen.Id) != null))
            SelectedFolder = null;

        await LoadFoldersAsync();
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>"Show hidden folders": every hidden library folder is shown again, as in Tartube.</summary>
    [RelayCommand]
    private async Task ShowHiddenFoldersAsync()
    {
        try
        {
            var shown = await _folderRepository.ShowAllHiddenAsync();
            _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
                new { Action = "ShowHiddenLibraryFolders", Count = shown });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error showing hidden library folders");
            return;
        }

        await LoadFoldersAsync();
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised by Details… in a library folder's menu; the Library shows its Details window.</summary>
    public event EventHandler<FolderViewModel>? DetailsRequested;

    [RelayCommand]
    private void ShowFolderDetails(FolderViewModel? folder)
    {
        folder ??= SelectedFolder;
        if (folder == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
            new { Action = "ShowLibraryFolderDetails", FolderId = folder.Id });
        DetailsRequested?.Invoke(this, folder);
    }

    /// <summary>Raised by Custom download… in a library folder's menu; the main window opens its chooser.</summary>
    public event EventHandler<FolderViewModel>? CustomDownloadRequested;

    /// <summary>Runs a custom download on the channels and playlists of the folder and its subfolders.</summary>
    [RelayCommand]
    private void CustomDownloadFolder(FolderViewModel? folder)
    {
        folder ??= SelectedFolder;
        if (folder == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
            new { Action = "CustomDownloadLibraryFolder", FolderId = folder.Id });
        CustomDownloadRequested?.Invoke(this, folder);
    }

    /// <summary>The actions of a channel or playlist inside a library folder; null until Subscriptions is attached.</summary>
    [ObservableProperty]
    private LibrarySubscriptionActions? _subscriptionActions;

    public LibraryDownloadOptionsViewModel? DownloadOptions { get; init; }

    /// <summary>Raised by Check for new videos, Check and download, and Download pending videos in a library folder's menu.</summary>
    public event Action<FolderViewModel, LibraryFolderRun>? RunRequested;

    /// <summary>Raised by Mark all videos as, in the menu of a library folder or of a channel or playlist in it.</summary>
    public event Action<VideoMarkRequest>? MarkAllRequested;

    /// <summary>Checks the channels and playlists of the folder and its subfolders for new videos.</summary>
    [RelayCommand]
    private void CheckFolder(FolderViewModel? folder)
    {
        if ((folder ?? SelectedFolder) is { } chosen)
            RunRequested?.Invoke(chosen, LibraryFolderRun.Check);
    }

    /// <summary>Queues the videos not downloaded yet of the folder and its subfolders.</summary>
    [RelayCommand]
    private void DownloadFolder(FolderViewModel? folder)
    {
        if ((folder ?? SelectedFolder) is { } chosen)
            RunRequested?.Invoke(chosen, LibraryFolderRun.DownloadPending);
    }

    /// <summary>Checks the folder and its subfolders first, then queues everything in them that is not downloaded yet.</summary>
    [RelayCommand]
    private void CheckAndDownloadFolder(FolderViewModel? folder)
    {
        if ((folder ?? SelectedFolder) is { } chosen)
            RunRequested?.Invoke(chosen, LibraryFolderRun.CheckAndDownload);
    }

    [RelayCommand]
    private void MarkAll(VideoMarkRequest? request)
    {
        if (request != null)
            MarkAllRequested?.Invoke(request);
    }

    /// <summary>Raised by the Descriptions menu of a library folder, or of a channel or playlist in one.</summary>
    public event Action<DescriptionsRequest>? DescriptionsRequested;

    [RelayCommand]
    private void Descriptions(DescriptionsRequest? request)
    {
        if (request != null)
            DescriptionsRequested?.Invoke(request);
    }

    /// <summary>Raised by Empty folder…; the Library asks and does it.</summary>
    public event Action<FolderViewModel>? EmptyRequested;

    /// <summary>Raised by Remove the folder's own videos…; the Library asks and does it.</summary>
    public event Action<FolderViewModel>? RemoveVideosRequested;

    [RelayCommand]
    private void EmptyFolder(FolderViewModel? folder)
    {
        if ((folder ?? SelectedFolder) is { } chosen)
            EmptyRequested?.Invoke(chosen);
    }

    [RelayCommand]
    private void RemoveFolderVideos(FolderViewModel? folder)
    {
        if ((folder ?? SelectedFolder) is { } chosen)
            RemoveVideosRequested?.Invoke(chosen);
    }

    /// <summary>Raised by Schedule checks… in a library folder's menu; the Library opens a new schedule for it.</summary>
    public event EventHandler<FolderViewModel>? ScheduleRequested;

    [RelayCommand]
    private void ScheduleFolder(FolderViewModel? folder)
    {
        folder ??= SelectedFolder;
        if (folder == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
            new { Action = "ScheduleLibraryFolder", FolderId = folder.Id });
        ScheduleRequested?.Invoke(this, folder);
    }

    /// <summary>Puts the channels and playlists of each library folder under it in the tree.</summary>
    private async Task LoadSourcesAsync()
    {
        var sources = await _folderRepository.GetSourcesAsync();
        foreach (var source in sources)
        {
            if (FindFolder(source.FolderId) is { } folder)
            {
                folder.Sources.Add(new LibraryFolderSourceViewModel(source, folder));
            }
        }

        _logger.LogDebug("Library folders hold {Count} channels and playlists", sources.Count);
    }

    /// <summary>
    /// Counts the videos of every library folder, its subfolders included, and the videos of the channels and
    /// playlists in them. A video found more than one way is counted once.
    /// </summary>
    public async Task RefreshCountsAsync()
    {
        try
        {
            var direct = await _folderRepository.GetDirectVideoIdsAsync();

            HashSet<int> Count(FolderViewModel folder)
            {
                var ids = direct.TryGetValue(folder.Id, out var own) ? new HashSet<int>(own) : new HashSet<int>();
                foreach (var child in folder.Children)
                {
                    ids.UnionWith(Count(child));
                }

                folder.VideoCount = ids.Count;
                return ids;
            }

            var all = RootFolders.Sum(f => Count(f).Count);
            _logger.LogDebug("Counted {Count} videos in library folders", all);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error counting the videos of library folders");
        }
    }

    private async void OnFolderExpandedChanged(object? sender, EventArgs e)
    {
        if (_isReloading || sender is not FolderViewModel folder)
            return;

        try
        {
            await _folderRepository.SetExpandedAsync(folder.Id, folder.IsExpanded);
            _logger.LogDebug("Library folder {FolderId} {State}", folder.Id, folder.IsExpanded ? "opened" : "closed");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving whether library folder {FolderId} is open", folder.Id);
        }
    }

    /// <summary>
    /// Open the name dialog for a new library folder, inside <paramref name="parentFolderId"/> when given.
    /// </summary>
    [RelayCommand]
    private async Task CreateFolderAsync(int? parentFolderId = null)
    {
        _logger.LogInformation("Opening the new library folder dialog (parent {ParentId})", parentFolderId?.ToString() ?? "none");
        var editor = new FolderManagerViewModel(_folderRepository);
        await editor.InitializeForCreateAsync(parentFolderId);
        FolderEditor = editor;
    }

    /// <summary>
    /// Open the name dialog with the folder's current name.
    /// </summary>
    [RelayCommand]
    private async Task RenameFolderAsync(FolderViewModel? folder = null)
    {
        folder ??= SelectedFolder;
        if (folder == null)
            return;

        _logger.LogInformation("Opening the rename dialog of library folder {FolderId} {Name}", folder.Id, folder.Name);
        var editor = new FolderManagerViewModel(_folderRepository);
        await editor.InitializeForEditAsync(folder.Id);
        FolderEditor = editor;
    }

    /// <summary>
    /// Save the name dialog. It stays open, with the reason, when the name is refused.
    /// </summary>
    [RelayCommand]
    private async Task SaveFolderEditorAsync()
    {
        var editor = FolderEditor;
        if (editor == null)
            return;

        if (!await editor.SaveAsync())
        {
            _logger.LogInformation("Library folder name refused: {Reason}", editor.ValidationMessage);
            return;
        }

        FolderEditor = null;
        await LoadFoldersAsync();

        if (editor.SavedFolderId is { } id && FindFolder(id) is { } saved)
        {
            saved.Parent?.ExpandToRoot();
            SelectedFolder = saved;
        }
    }

    [RelayCommand]
    private Task CancelFolderEditorAsync()
    {
        FolderEditor = null;
        _logger.LogInformation("Library folder dialog cancelled");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Ask before deleting a library folder. Videos and files are never deleted.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeleteFolder))]
    private Task RequestDeleteFolderAsync(FolderViewModel? folder = null)
    {
        folder ??= SelectedFolder;
        if (folder == null)
            return Task.CompletedTask;

        DeleteError = null;
        MoveVideosToParent = true;
        FolderPendingDelete = folder;
        _logger.LogInformation("Asking to delete library folder {FolderId} {Name}", folder.Id, folder.Name);
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void CancelDeleteFolder()
    {
        FolderPendingDelete = null;
        DeleteError = null;
    }

    /// <summary>
    /// Delete the library folder. Its subfolders move up; its videos go to the parent or to no library folder.
    /// </summary>
    [RelayCommand]
    private async Task ConfirmDeleteFolderAsync()
    {
        var folder = FolderPendingDelete;
        if (folder == null)
            return;

        var moveTo = MoveVideosToParent ? folder.Parent?.Id : null;
        try
        {
            await _folderRepository.DeleteAsync(folder.Id, moveTo, false);
            _logger.LogInformation("Deleted library folder {FolderId} {Name}; its videos went to {Target}",
                folder.Id, folder.Name, moveTo?.ToString() ?? "no library folder");
            FolderPendingDelete = null;

            // Its subfolders are kept, and move up
            await LoadFoldersAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting folder: {FolderId}", folder.Id);
            DeleteError = Loc.F("FolderTree.CouldNotDeleteTheLibrary", folder.Name, ex.Message);
        }
    }

    private bool CanDeleteFolder(FolderViewModel? folder) => (folder ?? SelectedFolder) != null;

    /// <summary>
    /// Move a folder to a new parent
    /// </summary>
    public async Task MoveFolderAsync(int folderId, int? newParentFolderId)
    {
        try
        {
            var folder = FindFolder(folderId);
            if (folder == null)
                return;

            await _folderRepository.MoveAsync(folderId, newParentFolderId);

            if (folder.Parent != null)
            {
                folder.Parent.RemoveChild(folder);
            }
            else
            {
                RootFolders.Remove(folder);
            }

            if (newParentFolderId.HasValue)
            {
                var newParent = FindFolder(newParentFolderId.Value);
                if (newParent != null)
                {
                    newParent.AddChild(folder);
                    newParent.IsExpanded = true;
                }
            }
            else
            {
                RootFolders.Add(folder);
            }

            _logger.LogInformation("Moved folder {FolderId} to parent {ParentId}", folderId, newParentFolderId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error moving folder: {FolderId}", folderId);
        }
    }

    /// <summary>
    /// Raised when the user chooses a channel or playlist inside a library folder, to show its videos.
    /// </summary>
    public event EventHandler<LibraryFolderSourceViewModel>? SourceChosen;

    /// <summary>Raised when what a library folder holds changed here (a channel or playlist was taken out, a folder moved or made a favourite).</summary>
    public event EventHandler? ContentChanged;

    /// <summary>Raised by Export folder… in a library folder's menu; the Library asks where and writes the file.</summary>
    public event EventHandler<FolderViewModel>? ExportRequested;

    /// <summary>Export folder…: the library folder on its own, in a file Import Data reads.</summary>
    [RelayCommand]
    private void ExportFolder(FolderViewModel? folder)
    {
        folder ??= SelectedFolder;
        if (folder == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
            new { Action = "ExportLibraryFolder", FolderId = folder.Id, folder.Name });
        ExportRequested?.Invoke(this, folder);
    }

    /// <summary>Raised by Download history… in a library folder's menu; the Library shows the folder's history graphs.</summary>
    public event EventHandler<FolderViewModel>? HistoryRequested;

    /// <summary>Download history…: the history graphs of the library folder, its subfolders and what is in them.</summary>
    [RelayCommand]
    private void ShowFolderHistory(FolderViewModel? folder)
    {
        folder ??= SelectedFolder;
        if (folder == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
            new { Action = "ShowLibraryFolderHistory", FolderId = folder.Id, folder.Name });
        HistoryRequested?.Invoke(this, folder);
    }

    /// <summary>Raised by Export… in the menu of a channel or playlist in the tree; the Library asks where and writes the file.</summary>
    public event EventHandler<LibraryFolderSourceViewModel>? ExportSourceRequested;

    /// <summary>Export…: the channel or playlist on its own, in a file Import Data reads.</summary>
    [RelayCommand]
    private void ExportSource(LibraryFolderSourceViewModel? source)
    {
        if (source == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
            new { Action = "ExportLibraryFolderSource", Kind = source.IsChannel ? "Channel" : "Playlist", source.Id, source.Name });
        ExportSourceRequested?.Invoke(this, source);
    }

    private bool _isSyncingNode;

    /// <summary>What is chosen in the tree: a library folder, or a channel or playlist inside one.</summary>
    [ObservableProperty]
    private object? _selectedNode;

    partial void OnSelectedNodeChanged(object? value)
    {
        if (_isSyncingNode)
            return;

        switch (value)
        {
            case FolderViewModel folder:
                SelectedFolder = folder;
                break;
            case LibraryFolderSourceViewModel source:
                _logger.LogInformation("{Kind} {Id} {Name} chosen in library folder {FolderId}",
                    source.KindName, source.Id, source.Name, source.Folder.Id);
                SourceChosen?.Invoke(this, source);
                break;
            case null:
                SelectedFolder = null;
                break;
        }
    }

    /// <summary>Takes a channel or playlist out of its library folder. Its videos and files stay where they are.</summary>
    [RelayCommand]
    private async Task RemoveSourceAsync(LibraryFolderSourceViewModel? source)
    {
        if (source == null)
            return;

        try
        {
            if (source.IsChannel)
                await _folderRepository.SetChannelLibraryFolderAsync(source.Id, null);
            else
                await _folderRepository.SetPlaylistLibraryFolderAsync(source.Id, null);
            _logger.LogInformation("{Kind} {Id} {Name} taken out of library folder {FolderId}",
                source.KindName, source.Id, source.Name, source.Folder.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error taking {Kind} {Id} out of library folder {FolderId}", source.KindName, source.Id, source.Folder.Id);
        }

        await LoadFoldersAsync();
        ContentChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Why <paramref name="folder"/> cannot be put inside <paramref name="target"/> (null: at the top), or null when it can.
    /// A folder cannot go inside itself or one of its own subfolders.
    /// </summary>
    public static string? WhyFolderCannotMove(FolderViewModel folder, FolderViewModel? target)
    {
        if (target == null)
            return null;

        if (target.Id == folder.Id)
            return Loc.F("FolderTree.CannotBePutInsideItself", folder.Name);

        for (var parent = target.Parent; parent != null; parent = parent.Parent)
        {
            if (parent.Id == folder.Id)
                return Loc.F("FolderTree.CannotBePutInsideItsOwn", folder.Name, target.Name);
        }

        return null;
    }

    /// <summary>
    /// Puts a library folder inside another (null: at the top), as when it is dragged onto it. Returns what happened,
    /// and whether it was refused. Nothing on disk is moved.
    /// </summary>
    public async Task<(string Message, bool Refused)> NestFolderAsync(FolderViewModel folder, FolderViewModel? target)
    {
        if (WhyFolderCannotMove(folder, target) is { } refusal)
        {
            _logger.LogInformation("Library folder {FolderId} not moved into {TargetId}: {Reason}",
                folder.Id, target?.Id.ToString() ?? "top", refusal);
            return (refusal, true);
        }

        if (folder.ParentFolderIdNow == target?.Id)
            return (Loc.F("FolderTree.IsAlreadyThere", folder.Name), false);

        try
        {
            if (target != null && await _folderRepository.NameExistsAsync(folder.Name, target.Id, folder.Id))
                return (Loc.F("FolderTree.AlreadyHasALibraryFolder", target.Name, folder.Name), true);

            await _folderRepository.MoveAsync(folder.Id, target?.Id);
            _logger.LogInformation("Library folder {FolderId} {Name} moved into {TargetId}", folder.Id, folder.Name, target?.Id.ToString() ?? "top");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error moving library folder {FolderId} into {TargetId}", folder.Id, target?.Id.ToString() ?? "top");
            return (Loc.F("FolderTree.CouldNotMove", folder.Name, ex.Message), true);
        }

        await LoadFoldersAsync();
        if (target != null && FindFolder(target.Id) is { } newParent)
            newParent.ExpandToRoot();
        ContentChanged?.Invoke(this, EventArgs.Empty);
        return (target == null
            ? Loc.F("FolderTree.MovedLibraryFolderToThe", folder.Name)
            : Loc.F("FolderTree.MovedLibraryFolderIntoFiles", folder.Name, target.Name), false);
    }

    /// <summary>
    /// Search folders by name
    /// </summary>
    [RelayCommand]
    private async Task SearchFoldersAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchQuery))
        {
            ShowSearchResults = false;
            SearchResults.Clear();
            return;
        }

        try
        {
            var results = await _folderRepository.SearchAsync(SearchQuery);

            SearchResults.Clear();

            foreach (var folder in results)
            {
                var folderVm = new FolderViewModel(folder);
                SearchResults.Add(folderVm);
            }

            ShowSearchResults = true;

            _logger.LogInformation("Search found {Count} folders matching '{Query}'", SearchResults.Count, SearchQuery);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error searching folders");
        }
    }

    /// <summary>
    /// Update folder statistics (video count and total size)
    /// </summary>
    [RelayCommand]
    private async Task UpdateFolderStatisticsAsync(FolderViewModel? folder = null)
    {
        folder ??= SelectedFolder;
        if (folder == null)
            return;

        try
        {
            var videoCount = await _folderRepository.GetVideoCountAsync(folder.Id, includeSubfolders: true);
            var totalSize = await _folderRepository.GetTotalSizeAsync(folder.Id, includeSubfolders: true);

            folder.VideoCount = videoCount;
            folder.TotalSize = totalSize;

            _logger.LogDebug("Updated statistics for folder {FolderId}: {Count} videos, {Size} bytes",
                folder.Id, videoCount, totalSize);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating folder statistics: {FolderId}", folder.Id);
        }
    }

    /// <summary>
    /// Expand a folder and all its parents
    /// </summary>
    [RelayCommand]
    private void ExpandToFolder(int folderId)
    {
        var folder = FindFolder(folderId);
        if (folder != null)
        {
            folder.ExpandToRoot();
            SelectedFolder = folder;
        }
    }

    /// <summary>
    /// Collapse all folders
    /// </summary>
    [RelayCommand]
    private void CollapseAll()
    {
        foreach (var folder in RootFolders)
        {
            folder.CollapseRecursively();
        }
    }

    /// <summary>
    /// Expand all folders
    /// </summary>
    [RelayCommand]
    private void ExpandAll()
    {
        foreach (var folder in RootFolders)
        {
            folder.ExpandRecursively();
        }
    }

    /// <summary>
    /// Save folder expansion states to database
    /// </summary>
    [RelayCommand]
    private async Task SaveExpansionStatesAsync()
    {
        try
        {
            var allFolders = GetAllFolders();

            foreach (var folderVm in allFolders)
            {
                await _folderRepository.SetExpandedAsync(folderVm.Id, folderVm.IsExpanded);
            }

            _logger.LogInformation("Saved expansion states for {Count} folders", allFolders.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving folder expansion states");
        }
    }

    /// <summary>
    /// Find a folder in the tree by ID
    /// </summary>
    public FolderViewModel? FindFolder(int folderId)
    {
        foreach (var rootFolder in RootFolders)
        {
            var found = rootFolder.FindDescendant(folderId);
            if (found != null)
                return found;
        }

        return null;
    }

    /// <summary>
    /// Get all folders in the tree (flattened)
    /// </summary>
    public List<FolderViewModel> GetAllFolders()
    {
        var allFolders = new List<FolderViewModel>();

        foreach (var rootFolder in RootFolders)
        {
            allFolders.Add(rootFolder);
            allFolders.AddRange(rootFolder.GetAllDescendants());
        }

        return allFolders;
    }

    partial void OnSelectedFolderChanged(FolderViewModel? value)
    {
        RequestDeleteFolderCommand.NotifyCanExecuteChanged();

        if (value != null || SelectedNode is FolderViewModel)
        {
            _isSyncingNode = true;
            SelectedNode = value;
            _isSyncingNode = false;
        }

        if (_isReloading)
            return;

        _logger.LogInformation("Library folder chosen: {FolderId} {Name}", value?.Id.ToString() ?? "none", value?.Name ?? "(none)");
        SelectedFolderChanged?.Invoke(this, value);
    }

    partial void OnSearchQueryChanged(string value)
    {
        _ = SearchFoldersAsync();
    }
}
