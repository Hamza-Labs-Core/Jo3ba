using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>Tidy files… in the menu of a channel, playlist or library folder: the Tidy files window for it alone (LI24).</summary>
public partial class LibraryViewModel
{
    [RelayCommand]
    private Task TidySidebarItemAsync(LibrarySidebarItem? item) => item switch
    {
        { Channel: { } channel } => OpenTidyAsync(new TidyScope(TidyScopeKind.Channel, channel.Id, item.Name)),
        { Playlist: { } playlist } => OpenTidyAsync(new TidyScope(TidyScopeKind.Playlist, playlist.Id, item.Name)),
        _ => Task.CompletedTask
    };
}
