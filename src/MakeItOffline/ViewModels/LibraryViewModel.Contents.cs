using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// What a menu does with all videos of a row: their descriptions, taking a library folder's contents out of the library
/// (Tartube's Folder contents), and the details and export of a system view.
/// </summary>
public partial class LibraryViewModel
{
    // ===== Descriptions =====

    /// <summary>The Descriptions menu of a video, the selected videos, or a row that holds videos.</summary>
    [RelayCommand]
    private async Task DescriptionsAsync(DescriptionsRequest? request)
    {
        if (request != null && await DescriptionsOfAsync(request) is { } result)
            ShowResult(result.Message, result.IsError);
    }

    /// <summary>Update from saved files, for the selected videos.</summary>
    [RelayCommand]
    private Task UpdateSelectedDescriptionsAsync() => DescriptionsAsync(new DescriptionsRequest(null, Clear: false));

    /// <summary>Clear descriptions, for the selected videos.</summary>
    [RelayCommand]
    private Task ClearSelectedDescriptionsAsync() => DescriptionsAsync(new DescriptionsRequest(null, Clear: true));

    /// <summary>Reads or clears the descriptions, loads the page again, and says what happened; null when there are no videos.</summary>
    internal async Task<(string Message, bool IsError)?> DescriptionsOfAsync(DescriptionsRequest request)
    {
        LibraryFilter? scope = null;
        List<int>? ids = null;
        switch (request.Source)
        {
            case Video video:
                ids = [video.Id];
                break;
            case null:
                ids = SelectedVideos.Select(v => v.Id).ToList();
                break;
            default:
                scope = VideoRows.Of(request.Source, RecentSince())?.Scope;
                break;
        }

        if (scope == null && ids is not { Count: > 0 })
            return null;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", Logging.LogEvents.UserClick,
            new { Action = request.Clear ? "ClearDescriptions" : "UpdateDescriptions", Videos = ids?.Count, scope?.ChannelId, scope?.PlaylistId, scope?.LibraryFolderId });
        (string, bool) result;
        try
        {
            var details = new SavedDetailsMaintenance(_contextFactory);
            var done = await Task.Run(() => request.Clear
                ? details.ClearDescriptionsAsync(scope, ids)
                : details.UpdateDescriptionsAsync(scope, ids));
            result = (request.Clear ? Loc.F("Descriptions.Cleared", done.Videos) : Loc.F("Descriptions.Updated", done.Videos, done.Found), false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not change the descriptions");
            result = (Loc.F("Descriptions.Failed", ex.Message), true);
        }

        await LoadPageAsync(CurrentPage);
        return result;
    }

    // ===== The contents of a library folder =====

    /// <summary>The library folder the Empty folder question is about.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmptyFolderOpen), nameof(EmptyFolderName))]
    private FolderViewModel? _folderPendingEmpty;

    private LibraryFolderContents? _folderContents;

    public bool IsEmptyFolderOpen => FolderPendingEmpty != null;

    public string EmptyFolderName => FolderPendingEmpty?.Name ?? string.Empty;

    /// <summary>What emptying the folder takes out of the library.</summary>
    [ObservableProperty]
    private string _emptyFolderText = string.Empty;

    /// <summary>Remove its videos…: asks about the videos put in the folder itself.</summary>
    internal async Task RemoveFolderVideosAsync(FolderViewModel folder)
    {
        List<Video> videos;
        await using (var context = await _contextFactory.CreateDbContextAsync())
        {
            var query = await VideoRepository.QueryAsync(context, new LibraryFilter { LibraryFolderId = folder.Id, OnlyFolderVideos = true });
            videos = await query.AsNoTracking().OrderBy(v => v.Title).ToListAsync();
        }

        if (videos.Count == 0)
        {
            ShowResult(Loc.F("FolderTree.NoVideosOfItsOwn", folder.Name));
            return;
        }

        await RemoveOrAskAsync(videos);
        await RefreshFolderTreeAsync();
    }

    /// <summary>Empty folder…: asks what to do with everything in the folder.</summary>
    internal async Task RequestEmptyFolderAsync(FolderViewModel folder)
    {
        await using (var context = await _contextFactory.CreateDbContextAsync())
            _folderContents = await LibraryFolderContents.ReadAsync(context, folder.Id);
        if (_folderContents.IsEmpty)
        {
            ShowResult(Loc.F("FolderTree.AlreadyEmpty", folder.Name));
            return;
        }

        if (_settings?.ConfirmBeforeRemoveChannel == false)
        {
            await EmptyFolderAsync(folder, _settings.DeleteChannelFilesWithoutAsking);
            return;
        }

        EmptyFolderText = Loc.F("FolderTree.EmptyFolderText", _folderContents.Videos, _folderContents.Channels.Count,
            _folderContents.Playlists.Count, _folderContents.Subfolders.Count);
        FolderPendingEmpty = folder;
    }

    [RelayCommand]
    private void CancelEmptyFolder() => FolderPendingEmpty = null;

    [RelayCommand]
    private Task ConfirmEmptyFolderAsync() => EmptyPendingFolderAsync(deleteFiles: false);

    [RelayCommand]
    private Task ConfirmEmptyFolderAndFilesAsync() => EmptyPendingFolderAsync(deleteFiles: true);

    private Task EmptyPendingFolderAsync(bool deleteFiles)
    {
        var folder = FolderPendingEmpty;
        FolderPendingEmpty = null;
        return folder == null ? Task.CompletedTask : EmptyFolderAsync(folder, deleteFiles);
    }

    private async Task EmptyFolderAsync(FolderViewModel folder, bool deleteFiles)
    {
        if (_folderContents is not { } contents)
            return;

        _logger.LogInformation("Emptying library folder {FolderId}: {Channels} channels, {Playlists} playlists, {Subfolders} subfolders, {Videos} videos, DeleteFiles={DeleteFiles}",
            folder.Id, contents.Channels.Count, contents.Playlists.Count, contents.Subfolders.Count, contents.Videos, deleteFiles);
        ShowResult(Loc.F("FolderTree.Emptying", folder.Name));
        try
        {
            var removal = new LibraryRemoval(_contextFactory, _logger, RemovedVideoDownloads.LeaveAppQueueAsync);
            var remover = VideoRemover;
            var downloadFolder = DownloadService.AppDownloadFolder(CurrentSettings);
            var problems = await Task.Run(() => contents.RemoveAsync(_contextFactory, removal, remover, deleteFiles, downloadFolder));
            if (problems.Count == 0)
                ShowResult(Loc.F("FolderTree.Emptied", folder.Name));
            else
                ShowResult(Loc.F("Library.CouldNotRemoveTheVideos", string.Join("; ", problems.Take(3))), isError: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not empty library folder {FolderId}", folder.Id);
            ShowResult(Loc.F("Library.CouldNotRemoveTheVideos", ex.Message), isError: true);
        }

        if (SelectedChannel is { } channel && contents.Channels.Contains(channel.Id))
            SelectedChannel = null;
        if (PlaylistFilter is { } playlist && contents.Playlists.Contains(playlist.Id))
            PlaylistFilter = null;
        await LoadChannelsAsync();
        await RefreshFolderTreeAsync();
        await LoadPageAsync(1);
    }

    private Task RefreshFolderTreeAsync() => FolderTreeViewModel?.LoadFoldersCommand.ExecuteAsync(null) ?? Task.CompletedTask;

    // ===== System views =====

    /// <summary>Details… of a system view: its numbers and newest videos.</summary>
    [RelayCommand]
    private async Task ShowSystemViewDetailsAsync(SystemViewItem? view)
    {
        if (view != null && VideoRows.Of(view, RecentSince()) is { } row)
            await FolderDetails.OpenViewAsync(row.Name, row.Scope);
    }

    /// <summary>Export… of a system view: its videos, with their channels, in a file Import Data reads.</summary>
    [RelayCommand]
    private async Task ExportSystemViewAsync(SystemViewItem? view)
    {
        if (view == null || Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            return;

        var path = await FilePickers.PickSaveFileAsync(owner, new FilePickerSaveOptions
        {
            Title = Loc.F("SystemViewItem.ExportTitle", view.Name),
            SuggestedFileName = DefaultFolderExportFileName(view.Name),
            DefaultExtension = "json",
            FileTypeChoices =
            [
                new FilePickerFileType(Loc.T("LibraryFolderExport.FileType")) { Patterns = ["*.json"] },
                new FilePickerFileType(Loc.T("LibraryFolderExport.CsvFileType")) { Patterns = ["*.csv"] },
                new FilePickerFileType(Loc.T("LibraryFolderExport.TextFileType")) { Patterns = ["*.txt"] }
            ]
        });
        if (!string.IsNullOrEmpty(path) && App.ServiceProvider?.GetService<ILibraryExportService>() is { } export)
            await ExportSystemViewToAsync(export, view, path);
    }

    internal async Task ExportSystemViewToAsync(ILibraryExportService export, SystemViewItem view, string path)
    {
        if (VideoRows.Of(view, RecentSince()) is not { } row)
            return;

        ShowResult(Loc.F("LibraryFolderExport.Exporting", view.Name));
        List<string> urls;
        await using (var context = await _contextFactory.CreateDbContextAsync())
            urls = await (await VideoRepository.QueryAsync(context, row.Scope)).Select(v => v.Url).ToListAsync();
        var (success, message) = await DataTransferViewModel.ExportVideosAsync(export, urls, view.Name, path);
        ShowResult(message, isError: !success);
    }
}
