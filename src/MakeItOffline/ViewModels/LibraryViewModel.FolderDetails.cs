using System.Threading.Tasks;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A library folder's Details window and its "Schedule checks…", from the folder tree's menu.</summary>
public partial class LibraryViewModel
{
    private ContainerDetailsViewModel? _folderDetails;

    /// <summary>The Details window of a library folder or a system view.</summary>
    public ContainerDetailsViewModel FolderDetails => _folderDetails ??= new(() => new ContainerDetailsService(_contextFactory));

    internal async Task ShowLibraryFolderDetailsAsync(FolderViewModel folder)
    {
        // One details window at a time
        if (SubscriptionActions?.Subscriptions.PlaylistDetails is { IsOpen: true } playlist)
            playlist.IsOpen = false;

        _logger.LogInformation("Showing the details of library folder {FolderId}", folder.Id);
        await FolderDetails.OpenFolderAsync(folder.Id);
    }

    internal async Task ScheduleLibraryFolderAsync(FolderViewModel folder)
    {
        if (SubscriptionActions is not { } actions)
        {
            _logger.LogWarning("Library folder {FolderId} not scheduled: the Subscriptions screen is not ready", folder.Id);
            return;
        }

        await actions.ScheduleFolderAsync(folder.Id, folder.GetFullPath());
    }
}
