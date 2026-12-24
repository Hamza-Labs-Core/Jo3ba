using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The Details window of a playlist or a library folder, as Tartube's properties window: what it holds, its numbers,
/// its download history and the errors and warnings of its last checks. Opened from the playlist's or folder's menu.
/// </summary>
public partial class ContainerDetailsViewModel : ViewModelBase
{
    private readonly Func<ContainerDetailsService> _readDetails;
    private readonly Func<IDownloadHistoryService?> _readHistory;
    private readonly ILoggerService _logger;

    public ContainerDetailsViewModel(Func<ContainerDetailsService>? details = null, Func<IDownloadHistoryService?>? history = null)
    {
        _readDetails = details ?? (() => ContainerDetailsService.Default);
        _readHistory = history ?? (() => App.ServiceProvider?.GetService<IDownloadHistoryService>());
        _logger = LoggerService.ForContext<ContainerDetailsViewModel>();
    }

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private bool _isLoading;

    /// <summary>What was read; null until then.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(KindText), nameof(IsPlaylist), nameof(IsFolder), nameof(HasHistory), nameof(ContentsText),
        nameof(Statistics), nameof(HasProblems), nameof(ProblemsText), nameof(Url), nameof(DownloadFolder), nameof(HasDownloadFolder))]
    private ContainerDetails? _details;

    /// <summary>Why it could not be read, when it could not.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _error;

    public bool HasError => !string.IsNullOrEmpty(Error);

    /// <summary>Its download history, read when its tab is first shown.</summary>
    [ObservableProperty]
    private DownloadHistoryViewModel? _history;

    /// <summary>Its newest videos in the library.</summary>
    public ObservableCollection<Video> RecentVideos { get; } = new();

    public string Title => Details switch
    {
        null => string.Empty,
        { Kind: ContainerKind.Folder } folder => folder.Path ?? folder.Name,
        // Named by the app, unlike the others
        { Kind: ContainerKind.View } view => Loc.Again(view.Name) ?? view.Name,
        { } playlist => playlist.Name
    };

    public string KindText => Loc.T(Details?.Kind switch
    {
        ContainerKind.Folder => "ContainerDetails.LibraryFolder",
        ContainerKind.View => "ContainerDetails.View",
        _ => "ContainerDetails.Playlist"
    });

    /// <summary>A system view has no download history of its own.</summary>
    public bool HasHistory => Details is { Kind: not ContainerKind.View };

    public bool IsPlaylist => Details?.Kind == ContainerKind.Playlist;

    public bool IsFolder => Details?.Kind == ContainerKind.Folder;

    public string? Url => Details?.Url;

    public string? DownloadFolder => Details?.DownloadFolder;

    public bool HasDownloadFolder => !string.IsNullOrWhiteSpace(Details?.DownloadFolder);

    /// <summary>For a library folder: "2 subfolders, 3 channels, 1 playlist".</summary>
    public string ContentsText => Details is { Kind: ContainerKind.Folder } folder
        ? Loc.F("ContainerDetails.Contents", folder.Subfolders, folder.Channels, folder.Playlists)
        : string.Empty;

    public ChannelStatistics? Statistics => Details?.Statistics;

    public bool HasProblems => Details?.Problems.Count > 0;

    /// <summary>Each error or warning on its own lines, with whose it is.</summary>
    public string ProblemsText => Details == null ? string.Empty
        : string.Join(Environment.NewLine + Environment.NewLine, Details.Problems.Select(p => p.ToString()));

    /// <summary>Opens the Details of a playlist.</summary>
    public Task OpenPlaylistAsync(int playlistId) =>
        OpenAsync("Playlist", playlistId, () => _readDetails().GetPlaylistAsync(playlistId));

    /// <summary>Opens the Details of a library folder, its subfolders included.</summary>
    public Task OpenFolderAsync(int folderId) =>
        OpenAsync("LibraryFolder", folderId, () => _readDetails().GetFolderAsync(folderId));

    /// <summary>Opens the Details of a system view.</summary>
    public Task OpenViewAsync(string name, LibraryFilter filter) =>
        OpenAsync("View", 0, () => _readDetails().GetViewAsync(name, filter));

    private async Task OpenAsync(string kind, int id, Func<Task<ContainerDetails?>> read)
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ShowDetails", Kind = kind, Id = id });
        Details = null;
        History = null;
        Error = null;
        RecentVideos.Clear();
        IsOpen = true;
        IsLoading = true;
        try
        {
            var details = await read();
            if (details == null)
            {
                Error = Loc.T("ContainerDetails.NoLongerExists");
                return;
            }

            Details = details;
            foreach (var video in details.RecentVideos)
                RecentVideos.Add(video);
            History = HasHistory && _readHistory() is { } history ? new DownloadHistoryViewModel(history,
                details.Kind == ContainerKind.Playlist ? HistoryScope.Playlist(details.Id) : HistoryScope.LibraryFolder(details.Id)) : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the details of {Kind} {Id}", kind, id);
            Error = Loc.F("ContainerDetails.CouldNotRead", ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private void CloseDetails()
    {
        _logger.LogInformation("Closing the details of {Kind} {Id}", Details?.Kind.ToString() ?? "(none)", Details?.Id ?? 0);
        IsOpen = false;
        Details = null;
        History = null;
        RecentVideos.Clear();
    }
}
