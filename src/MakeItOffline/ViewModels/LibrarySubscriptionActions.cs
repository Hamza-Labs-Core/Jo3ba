using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>Routes a Libraries context menu to the matching row in the shared Subscriptions screen.</summary>
public sealed class LibrarySubscriptionActions
{
    /// <summary>The shared Subscriptions screen, whose channel details panel the Library shows in place.</summary>
    public SubscriptionsViewModel Subscriptions { get; }

    public IAsyncRelayCommand Check { get; }
    public IAsyncRelayCommand DownloadPending { get; }
    public IAsyncRelayCommand Scan { get; }
    public IAsyncRelayCommand Details { get; }
    public IAsyncRelayCommand OpenBrowser { get; }
    public IAsyncRelayCommand CheckAndDownload { get; }
    public IAsyncRelayCommand CopyUrl { get; }
    public IAsyncRelayCommand ToggleAutoDownload { get; }
    public IAsyncRelayCommand EditProfile { get; }
    public IAsyncRelayCommand EditFolder { get; }
    public IAsyncRelayCommand EditRoute { get; }
    public IAsyncRelayCommand EditUrls { get; }
    public IAsyncRelayCommand Schedule { get; }
    public IAsyncRelayCommand Subscribe { get; }
    public IAsyncRelayCommand Unsubscribe { get; }
    public IAsyncRelayCommand CustomDownload { get; }
    public IAsyncRelayCommand OpenMirror { get; }
    public IAsyncRelayCommand ToggleDontCheck { get; }
    public IAsyncRelayCommand ToggleDontDownload { get; }
    public IAsyncRelayCommand ToggleAlwaysSimulate { get; }
    public IAsyncRelayCommand ToggleDontAddVideos { get; }
    public IAsyncRelayCommand PlaylistRange { get; }
    public IAsyncRelayCommand LibraryFolder { get; }
    public IAsyncRelayCommand AutoDelete { get; }
    public IAsyncRelayCommand Convert { get; }
    public IAsyncRelayCommand AddSources { get; }
    public IAsyncRelayCommand RefreshMetadata { get; }
    public IAsyncRelayCommand MoveVideos { get; }
    public bool HasSchedules { get; }

    private readonly Action _openSubscriptions;

    internal LibrarySubscriptionActions(SubscriptionsViewModel vm, Action openSubscriptions,
        Func<Task> reloadSidebar, Func<Task> refreshPage)
    {
        Subscriptions = vm;
        _openSubscriptions = openSubscriptions;
        HasSchedules = vm.HasSchedules;
        Check = Route(vm.CheckChannelForVideosCommand, vm.CheckPlaylistForVideosCommand, reload: true, refresh: true);
        DownloadPending = Route(vm.DownloadPendingCommand, show: true);
        CheckAndDownload = Route(vm.CheckAndDownloadCommand, show: true, reload: true);
        Scan = Route(vm.ScanChannelFilesCommand, vm.ScanPlaylistFilesCommand, show: true, refresh: true);
        // The Library hosts the same details panel, so Details stays here and closing it returns here
        Details = Route(vm.ShowChannelDetailsCommand, vm.ShowPlaylistDetailsCommand);
        OpenBrowser = Route(vm.OpenChannelInBrowserCommand, vm.OpenPlaylistInBrowserCommand);
        CopyUrl = Route(vm.CopySubscriptionUrlCommand);
        ToggleAutoDownload = Route(vm.ToggleChannelAutoDownloadCommand, vm.TogglePlaylistAutoDownloadCommand, reload: true);
        EditProfile = Route(vm.EditProfileCommand, show: true);
        EditFolder = Route(vm.EditDownloadFolderCommand, show: true);
        EditRoute = Route(vm.EditVpnRouteCommand, show: true);
        EditUrls = Route(vm.EditChannelUrlsCommand, vm.EditPlaylistUrlCommand, show: true);
        Schedule = Route(vm.ScheduleChannelCommand, vm.SchedulePlaylistCommand, show: true);
        Subscribe = Route(vm.SubscribeLibraryItemCommand, show: true, reload: true);
        Unsubscribe = Route(vm.UnsubscribeChannelCommand, vm.UnsubscribePlaylistCommand, reload: true);
        CustomDownload = Route(vm.StartCustomDownloadCommand);
        OpenMirror = Route(vm.OpenChannelInMirrorCommand, vm.OpenPlaylistInMirrorCommand);
        ToggleDontCheck = Route(vm.ToggleChannelDontCheckCommand, vm.TogglePlaylistDontCheckCommand, reload: true);
        ToggleDontDownload = Route(vm.ToggleChannelDontDownloadCommand, vm.TogglePlaylistDontDownloadCommand, reload: true);
        ToggleAlwaysSimulate = Route(vm.ToggleChannelAlwaysSimulateCommand, vm.TogglePlaylistAlwaysSimulateCommand, reload: true);
        ToggleDontAddVideos = Route(vm.ToggleChannelDontAddVideosCommand, vm.TogglePlaylistDontAddVideosCommand, reload: true);
        PlaylistRange = Route(vm.EditPlaylistRangeCommand, show: true);
        LibraryFolder = Route(vm.ChooseChannelLibraryFolderCommand, vm.ChoosePlaylistLibraryFolderCommand, show: true);
        AutoDelete = Route(vm.AutoDeleteChannelCommand, vm.AutoDeletePlaylistCommand, reload: true);
        Convert = Route(vm.ConvertChannelToPlaylistCommand, vm.ConvertPlaylistToChannelCommand, show: true, reload: true, refresh: true);
        // Channels only: the playlist menus do not have these
        AddSources = Route(vm.ShowChannelSourcesCommand, show: true);
        RefreshMetadata = Route(vm.RefreshChannelMetadataCommand, show: true, refresh: true);
        MoveVideos = Route(vm.FindMisplacedChannelVideosCommand, show: true);

        IAsyncRelayCommand Route(ICommand command, ICommand? playlistCommand = null,
            bool show = false, bool reload = false, bool refresh = false) =>
            new AsyncRelayCommand<LibrarySidebarItem>(async item =>
            {
                if (item == null)
                    return;

                // Library rows are detached database copies. Editors and Unsubscribe must update
                // the actual subscription, even when a different library is selected or filtered.
                object row = item.Channel is { } channel
                    ? vm.Channels.FirstOrDefault(c => c.Id == channel.Id) ?? channel
                    : vm.Playlists.FirstOrDefault(p => p.Id == item.Playlist!.Id) ?? item.Playlist!;
                var target = item.IsPlaylist ? playlistCommand ?? command : command;
                if (!target.CanExecute(row))
                    return;

                if (show)
                {
                    vm.SelectedTabIndex = item.IsChannel ? SubscriptionsViewModel.ChannelsTab : SubscriptionsViewModel.PlaylistsTab;
                    openSubscriptions();
                }
                if (target is IAsyncRelayCommand asyncTarget)
                    await asyncTarget.ExecuteAsync(row);
                else
                    target.Execute(row);

                if (reload)
                    await reloadSidebar();
                if (refresh)
                    await refreshPage();
            });
    }

    /// <summary>"Schedule checks…" of a library folder: a new schedule for it, in the Schedules tab.</summary>
    public async Task ScheduleFolderAsync(int folderId, string folderName)
    {
        _openSubscriptions();
        await Subscriptions.ScheduleFolderAsync(folderId, folderName);
    }

    /// <summary>Checks a library folder, downloads its pending videos, or both; Subscriptions shows the progress.</summary>
    public async Task RunFolderAsync(int folderId, string folderName, LibraryFolderRun run)
    {
        _openSubscriptions();
        await Subscriptions.RunLibraryFolderAsync(folderId, folderName, run);
    }
}
