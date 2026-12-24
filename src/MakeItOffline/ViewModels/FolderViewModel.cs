using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for a single folder in the folder tree
/// Represents a folder with its children and metadata
/// </summary>
public partial class FolderViewModel : ViewModelBase
{
    private readonly Folder _folder;

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string? _description;

    [ObservableProperty]
    private string? _color;

    [ObservableProperty]
    private string? _icon;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private int _videoCount;

    [ObservableProperty]
    private long _totalSize;

    [ObservableProperty]
    private ObservableCollection<FolderViewModel> _children = new();

    [ObservableProperty]
    private FolderViewModel? _parent;

    /// <summary>The channels and playlists grouped in this library folder.</summary>
    public ObservableCollection<LibraryFolderSourceViewModel> Sources { get; } = new();

    /// <summary>What the tree shows inside the folder: its subfolders, then its channels and playlists.</summary>
    public ObservableCollection<object> Items { get; } = new();

    private void RefreshItems()
    {
        Items.Clear();
        foreach (var child in Children)
        {
            Items.Add(child);
        }

        foreach (var source in Sources)
        {
            Items.Add(source);
        }
    }

    partial void OnChildrenChanged(ObservableCollection<FolderViewModel> value)
    {
        value.CollectionChanged += (_, _) => RefreshItems();
        RefreshItems();
    }

    /// <summary>Raised when the folder is opened or closed in the tree, so that it can be remembered.</summary>
    public event EventHandler? IsExpandedChanged;

    partial void OnIsExpandedChanged(bool value) => IsExpandedChanged?.Invoke(this, EventArgs.Empty);

    public int Id => _folder.Id;

    /// <summary>Whether auto-delete is on for this library folder (the tree shows an icon).</summary>
    public bool AutoDelete => _folder.AutoDelete;

    /// <summary>
    /// Favourite library folder: marked with the videos in it, and new videos a check finds in its channels and
    /// playlists are marked as favourites.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteMenuHeader))]
    private bool _isFavorite;

    /// <summary>"Mark as favourite", or "Remove from favourites" when it is one.</summary>
    public string FavoriteMenuHeader => Loc.T(IsFavorite ? "Common.RemoveFromFavourites" : "Common.MarkAsFavourite");

    /// <summary>Saves the folder in the database; tests give their own.</summary>
    internal Func<FavoriteContainers> Favorites { get; set; } = () => FavoriteContainers.Default;

    /// <summary>Raised when the folder's videos were marked as favourites, or not, with it.</summary>
    public event EventHandler? VideosMarked;

    /// <summary>"Mark as favourite" of the folder menu.</summary>
    [RelayCommand]
    private async Task ToggleFavoriteAsync()
    {
        var next = !IsFavorite;
        if (await Favorites().SetAsync(FavoriteContainerKind.Folder, Id, next))
        {
            IsFavorite = next;
            _folder.IsFavorite = next;
            VideosMarked?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>"Auto-delete…" of the folder menu.</summary>
    [RelayCommand]
    private Task AutoDeleteAsync() => AutoDeleteItemViewModel.OpenAsync(AutoDeleteItemKind.Folder, Id, Name);
    public int? ParentFolderId => _folder.ParentFolderId;

    /// <summary>The parent in the tree now, which may differ from the loaded <see cref="ParentFolderId"/> after a move.</summary>
    public int? ParentFolderIdNow => Parent?.Id;
    public int SortOrder => _folder.SortOrder;

    public FolderViewModel(Folder folder)
    {
        _folder = folder;
        _name = folder.Name;
        _description = folder.Description;
        _color = folder.Color;
        _icon = folder.Icon;
        _isExpanded = folder.IsExpanded;
        _isFavorite = folder.IsFavorite;
        Children.CollectionChanged += (_, _) => RefreshItems();
        Sources.CollectionChanged += (_, _) => RefreshItems();

        if (folder.ChildFolders != null && folder.ChildFolders.Count > 0)
        {
            foreach (var child in folder.ChildFolders.OrderBy(f => f.SortOrder).ThenBy(f => f.Name))
            {
                var childVm = new FolderViewModel(child)
                {
                    Parent = this
                };
                Children.Add(childVm);
            }
        }
    }

    /// <summary>
    /// Get the full path of the folder (e.g., "Music/Rock/Classic Rock")
    /// </summary>
    public string GetFullPath()
    {
        if (Parent == null)
            return Name;

        return $"{Parent.GetFullPath()}/{Name}";
    }

    /// <summary>
    /// Get the depth level (0 for root, 1 for first level, etc.)
    /// </summary>
    public int GetDepth()
    {
        if (Parent == null)
            return 0;

        return Parent.GetDepth() + 1;
    }

    /// <summary>
    /// Update folder data from model
    /// </summary>
    public void UpdateFromModel(Folder folder)
    {
        Name = folder.Name;
        Description = folder.Description;
        Color = folder.Color;
        Icon = folder.Icon;
        IsExpanded = folder.IsExpanded;
    }

    /// <summary>
    /// Convert ViewModel back to Model
    /// </summary>
    public Folder ToModel()
    {
        _folder.Name = Name;
        _folder.Description = Description;
        _folder.Color = Color;
        _folder.Icon = Icon;
        _folder.IsExpanded = IsExpanded;

        return _folder;
    }

    /// <summary>
    /// Add a child folder
    /// </summary>
    public void AddChild(FolderViewModel child)
    {
        child.Parent = this;
        Children.Add(child);

        var children = Children.OrderBy(f => f.SortOrder).ThenBy(f => f.Name).ToList();
        Children.Clear();
        foreach (var c in children)
        {
            Children.Add(c);
        }
    }

    /// <summary>
    /// Remove a child folder
    /// </summary>
    public void RemoveChild(FolderViewModel child)
    {
        child.Parent = null;
        Children.Remove(child);
    }

    /// <summary>
    /// Find a descendant folder by ID
    /// </summary>
    public FolderViewModel? FindDescendant(int folderId)
    {
        if (Id == folderId)
            return this;

        foreach (var child in Children)
        {
            var found = child.FindDescendant(folderId);
            if (found != null)
                return found;
        }

        return null;
    }

    /// <summary>
    /// Get all descendant folders (recursive)
    /// </summary>
    public List<FolderViewModel> GetAllDescendants()
    {
        var descendants = new List<FolderViewModel>();

        foreach (var child in Children)
        {
            descendants.Add(child);
            descendants.AddRange(child.GetAllDescendants());
        }

        return descendants;
    }

    /// <summary>
    /// Expand all parent folders up to the root
    /// </summary>
    public void ExpandToRoot()
    {
        IsExpanded = true;
        Parent?.ExpandToRoot();
    }

    /// <summary>
    /// Collapse this folder and all children recursively
    /// </summary>
    public void CollapseRecursively()
    {
        IsExpanded = false;
        foreach (var child in Children)
        {
            child.CollapseRecursively();
        }
    }

    /// <summary>
    /// Expand this folder and all children recursively
    /// </summary>
    public void ExpandRecursively()
    {
        IsExpanded = true;
        foreach (var child in Children)
        {
            child.ExpandRecursively();
        }
    }
}
