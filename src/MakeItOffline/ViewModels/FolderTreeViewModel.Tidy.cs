using System;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

public partial class FolderTreeViewModel
{
    /// <summary>Raised by Tidy files… in the menu of a library folder, or of a channel or playlist in it; the Library opens the window.</summary>
    public event Action<TidyScope>? TidyRequested;

    [RelayCommand]
    private void Tidy(object? row)
    {
        switch (row)
        {
            case FolderViewModel folder:
                TidyRequested?.Invoke(new TidyScope(TidyScopeKind.Folder, folder.Id, folder.Name));
                break;
            case LibraryFolderSourceViewModel source:
                TidyRequested?.Invoke(new TidyScope(source.IsChannel ? TidyScopeKind.Channel : TidyScopeKind.Playlist, source.Id, source.Name));
                break;
        }
    }
}
