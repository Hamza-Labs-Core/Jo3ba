using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// A channel or playlist shown in the library folder tree, under the folder it is grouped in.
/// </summary>
public sealed class LibraryFolderSourceViewModel : ViewModelBase
{
    public LibraryFolderSourceViewModel(LibraryFolderSource source, FolderViewModel folder)
    {
        Source = source;
        Folder = folder;
    }

    public LibraryFolderSource Source { get; }

    /// <summary>The library folder it is in.</summary>
    public FolderViewModel Folder { get; }

    public int Id => Source.Id;

    public string Name => Source.Name;

    public bool IsChannel => Source.Kind == LibraryFolderSourceKind.Channel;

    /// <summary>The same channel or playlist as the sidebar lists it: its actions find the row by its ID.</summary>
    public LibrarySidebarItem Entry => IsChannel
        ? new LibrarySidebarItem(new Channel { Id = Id, Name = Name, Url = string.Empty })
        : new LibrarySidebarItem(new Playlist { Id = Id, Name = Name, Url = string.Empty });

    /// <summary>"Channel" or "Playlist", for the tooltip and the result text.</summary>
    public string KindName => IsChannel ? Loc.T("ClipboardNotification.Channel") : Loc.T("ClipboardNotification.Playlist");

    /// <summary>A channel or playlist has nothing inside it in the tree; kept for the tree's item style.</summary>
    public bool IsExpanded { get; set; }

    public string ToolTip => $"{KindName} \"{Name}\": all of its videos are in this library folder, also ones downloaded later.";
}
