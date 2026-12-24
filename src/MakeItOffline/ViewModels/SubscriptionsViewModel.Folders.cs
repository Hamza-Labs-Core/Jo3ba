using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>The library folders on the Subscriptions screen: ticked for a run and saved in a check profile.</summary>
public partial class SubscriptionsViewModel
{
    private IReadOnlyList<Folder> _libraryFolders = [];

    /// <summary>Every library folder, each followed by its subfolders.</summary>
    [ObservableProperty]
    private ObservableCollection<SubscriptionFolderRow> _libraryFolderRows = [];

    public ObservableCollection<SubscriptionFolderRow> FilteredLibraryFolderRows { get; } = [];

    private async Task<IReadOnlyList<Folder>> ReadLibraryFoldersAsync() =>
        _folderRepository == null ? [] : (await _folderRepository.GetAllAsync() ?? []).ToList();

    partial void OnSelectedTabIndexChanged(int value) => _ = RefreshFoldersInUseAsync();

    /// <summary>
    /// Reads the folders again when they are on the screen or ticked: folders are made, and channels put into them, in
    /// the Library. The channels and playlists themselves are not read, which takes long in a large library.
    /// </summary>
    internal async Task RefreshFoldersInUseAsync()
    {
        if (_folderRepository == null || (SelectedTabIndex != FoldersTab && !LibraryFolderRows.Any(f => f.IsCheckedForRun)))
            return;
        try
        {
            var version = Volatile.Read(ref _rowsVersion);
            var (folders, sources) = await UiThread.QueryAsync("library folders of Subscriptions",
                async () => (await ReadLibraryFoldersAsync(), await _folderRepository.GetSourcesAsync()), IsOnUiThread);
            // Rows loaded meanwhile have their folders
            if (version != Volatile.Read(ref _rowsVersion))
                return;

            var folderOf = sources.ToDictionary(s => (s.Kind, s.Id), s => (int?)s.FolderId);
            foreach (var channel in Channels)
                channel.LibraryFolderId = folderOf.GetValueOrDefault((LibraryFolderSourceKind.Channel, channel.Id));
            foreach (var playlist in Playlists)
                playlist.LibraryFolderId = folderOf.GetValueOrDefault((LibraryFolderSourceKind.Playlist, playlist.Id));
            ReplaceFolderRows(folders);
            CountTicks();
            FilterFolderRows();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not read the library folders again");
        }
    }

    private void FilterFolderRows()
    {
        FilteredLibraryFolderRows.Clear();
        var query = SearchQuery?.Trim() ?? string.Empty;
        foreach (var folder in LibraryFolderRows.Where(f => f.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
            FilteredLibraryFolderRows.Add(folder);
    }

    /// <summary>Shows the library folders, and what is in each now; a ticked one stays ticked.</summary>
    private void ReplaceFolderRows(IReadOnlyList<Folder> folders)
    {
        _libraryFolders = folders;
        var ticked = TickedFolderIds().ToHashSet();
        foreach (var row in LibraryFolderRows)
            row.PropertyChanged -= FolderRowChanged;

        var known = folders.Select(f => f.Id).ToHashSet();
        var children = folders.ToLookup(f => f.ParentFolderId is { } parent && known.Contains(parent) ? parent : 0);
        var rows = new List<SubscriptionFolderRow>();
        var added = new HashSet<int>();
        AddBelow(0, 0);
        LibraryFolderRows = new(rows);

        void AddBelow(int parent, int depth)
        {
            foreach (var folder in children[parent].OrderBy(f => f.SortOrder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (!added.Add(folder.Id))
                    continue;
                var (channels, playlists) = InFolders([folder.Id]);
                var row = new SubscriptionFolderRow(folder.Id, folder.Name, depth, channels.Count, playlists.Count)
                {
                    IsCheckedForRun = ticked.Contains(folder.Id)
                };
                row.PropertyChanged += FolderRowChanged;
                rows.Add(row);
                AddBelow(folder.Id, depth + 1);
            }
        }
    }

    private void FolderRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_suppressSelectionEvents && e.PropertyName == nameof(SubscriptionFolderRow.IsCheckedForRun))
            CountTicks();
    }

    private List<int> TickedFolderIds() => LibraryFolderRows.Where(f => f.IsCheckedForRun).Select(f => f.Id).ToList();

    /// <summary>The subscribed channels and playlists in these library folders and their subfolders.</summary>
    private (List<Channel> Channels, List<Playlist> Playlists) InFolders(IReadOnlyCollection<int> folderIds)
    {
        if (folderIds.Count == 0)
            return ([], []);
        var inside = LibraryFolderTree.SubtreeIds(_libraryFolders.Select(f => (f.Id, f.ParentFolderId)).ToList(), folderIds);
        return (Channels.Where(c => c.LibraryFolderId is { } id && inside.Contains(id)).ToList(),
            Playlists.Where(p => p.LibraryFolderId is { } id && inside.Contains(id)).ToList());
    }

    /// <summary>What a run of the ticks covers: the ticked channels and playlists, and those in the ticked folders, each once.</summary>
    private (List<Channel> Channels, List<Playlist> Playlists) TickedForRun()
    {
        var (channels, playlists) = InFolders(TickedFolderIds());
        return (Channels.Where(c => c.IsCheckedForRun || channels.Contains(c)).ToList(),
            Playlists.Where(p => p.IsCheckedForRun || playlists.Contains(p)).ToList());
    }

    private Task RunTickedAsync(bool download)
    {
        if (SelectedCheckCount == 0)
            return Task.CompletedTask;

        var (channels, playlists) = TickedForRun();
        if (channels.Count + playlists.Count == 0)
        {
            var names = string.Join(", ", LibraryFolderRows.Where(f => f.IsCheckedForRun).Select(f => f.Name));
            _logger.LogInformation("Ticked folders have no channels or playlists: {Folders}", names);
            _ = ShowCheckStatusAsync(Loc.F("Subscriptions.FolderHasNothingToRun", names), 6000);
            return Task.CompletedTask;
        }

        return RunChecksAsync(channels, playlists, download: download);
    }
}
