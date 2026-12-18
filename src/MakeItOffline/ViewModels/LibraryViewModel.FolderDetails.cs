using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A library folder's Details window and its "Schedule checks…", from the folder tree's menu.</summary>
public partial class LibraryViewModel
{
    /// <summary>The Details window of a library folder.</summary>
    public ContainerDetailsViewModel FolderDetails { get; } = new();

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
