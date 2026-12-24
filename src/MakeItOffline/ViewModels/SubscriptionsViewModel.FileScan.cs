using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Serilog.Extensions.Logging;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// "Scan" of a channel or playlist and "Scan all": finds videos of the library that are already on disk, in the
/// folders they are saved in, and marks them downloaded, so a check does not offer them again. Files that match no
/// video are added as new ones.
/// </summary>
public partial class SubscriptionsViewModel
{
    /// <summary>True while a scan runs; one at a time.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanScanFiles))]
    [NotifyCanExecuteChangedFor(nameof(ScanChannelFilesCommand), nameof(ScanPlaylistFilesCommand), nameof(ScanAllFilesCommand), nameof(CancelScanFilesCommand))]
    private bool _isScanningFiles;

    private CancellationTokenSource? _scanFilesCts;

    /// <summary>What the running scan is doing.</summary>
    [ObservableProperty]
    private string _scanFilesProgress = string.Empty;

    /// <summary>What the last scan found; shown until closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScanFilesResult))]
    private string _scanFilesResult = string.Empty;

    /// <summary>True when the last scan failed.</summary>
    [ObservableProperty]
    private bool _scanFilesFailed;

    public bool CanScanFiles => !IsScanningFiles;
    public bool HasScanFilesResult => !string.IsNullOrEmpty(ScanFilesResult);

    /// <summary>Finds the channel's videos that are already in its folders.</summary>
    [RelayCommand(CanExecute = nameof(CanScanFiles))]
    private async Task ScanChannelFilesAsync(Channel? channel)
    {
        if (channel == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ScanChannelFiles", ChannelId = channel.Id, ChannelName = channel.Name });
        await ScanAsync(channel.Name, new FileScanScope(ChannelId: channel.Id), async db =>
            ScanFolders.ForChannel(channel, await VideoFilesAsync(db, v => v.ChannelId == channel.Id), AppDownloadFolder, CurrentLibraryRoot()));
    }

    /// <summary>Finds the playlist's videos that are already in its folders.</summary>
    [RelayCommand(CanExecute = nameof(CanScanFiles))]
    private async Task ScanPlaylistFilesAsync(Playlist? playlist)
    {
        if (playlist == null)
            return;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = "ScanPlaylistFiles", PlaylistId = playlist.Id, PlaylistName = playlist.Name });
        var channel = Channels.FirstOrDefault(c => c.Id == playlist.ChannelId);
        await ScanAsync(playlist.Name, new FileScanScope(PlaylistId: playlist.Id), async db =>
            ScanFolders.ForPlaylist(playlist, channel,
                await VideoFilesAsync(db, v => v.PlaylistVideos.Any(p => p.PlaylistId == playlist.Id)), AppDownloadFolder, CurrentLibraryRoot()));
    }

    /// <summary>Finds every video of the library that is already in a folder of a channel or playlist.</summary>
    [RelayCommand(CanExecute = nameof(CanScanFiles))]
    private async Task ScanAllFilesAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ScanAllFiles" });
        var folders = Channels.Select(c => c.DownloadFolder).Concat(Playlists.Select(p => p.DownloadFolder)).ToList();
        await ScanAsync(null, FileScanScope.All, _ => Task.FromResult(
            ScanFolders.ForAll(folders, AppDownloadFolder, Services.Import.TartubeLocator.FindDataDirectory())));
    }

    [RelayCommand]
    private void CloseScanFilesResult() => ScanFilesResult = string.Empty;

    [RelayCommand(CanExecute = nameof(IsScanningFiles))]
    private void CancelScanFiles()
    {
        if (!IsScanningFiles)
            return;

        ScanFilesProgress = Loc.T("FileScanner.CancellingScan");
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "CancelScanFiles" });
        try
        {
            _scanFilesCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already completed and disposed.
        }
    }

    private string? CurrentLibraryRoot() =>
        LibraryFolder(Channels.Select(c => c.DownloadFolder), AppDownloadFolder, Services.Import.TartubeLocator.FindDataDirectory());

    private static async Task<List<string>> VideoFilesAsync(MakeItOfflineDbContext db, System.Linq.Expressions.Expression<Func<Video, bool>> of) =>
        await db.Videos.AsNoTracking()
            .Where(of)
            .Where(v => v.FilePath != null && v.FilePath != "")
            .Select(v => v.FilePath!)
            .ToListAsync();

    /// <summary>Runs one scan in the background, showing its progress, then what it found.</summary>
    private async Task ScanAsync(string? name, FileScanScope scope, Func<MakeItOfflineDbContext, Task<IReadOnlyList<string>>> folders)
    {
        if (IsScanningFiles)
            return;

        _scanFilesCts?.Dispose();
        _scanFilesCts = new CancellationTokenSource();
        var ct = _scanFilesCts.Token;

        var libraryRoot = CurrentLibraryRoot();
        IsScanningFiles = true;
        ScanFilesFailed = false;
        ScanFilesResult = string.Empty;
        ScanFilesProgress = name == null ? Loc.T("Subscriptions.ScanningEveryFolderOfThe") : Loc.F("Subscriptions.ScanningTheFoldersOf", name);
        try
        {
            var result = await Task.Run(async () =>
            {
                await using var db = await DbFactory.CreateDbContextAsync(ct);
                var toScan = await folders(db);
                _logger.LogInformation("File scan of {What}: Folders={Count}", name ?? "everything", toScan.Count);
                var loggerFactory = new SerilogLoggerFactory(Serilog.Log.Logger, dispose: false);
                var scanner = new FileScannerService(db, loggerFactory.CreateLogger<FileScannerService>(), Models.FileMatchRule.From(_settings),
                    FileScannerService.LengthReader(_settings));
                var progress = new Progress<FileScanProgress>(p => PostToUi(() =>
                {
                    if (IsScanningFiles)
                        ScanFilesProgress = name == null ? p.Message : Loc.Together(name, ": ", p.Message);
                }));
                return await scanner.ScanAndMatchFilesAsync(toScan, scope, progress, ct, NewVideoFiles.From(_settings, libraryRoot));
            }, ct);

            ScanFilesFailed = !result.Success;
            ScanFilesResult = DescribeScan(name, result);
            _logger.LogInformation("File scan of {What} finished: Success={Success}, Matched={Matched}, Added={Added}, NotFound={NotFound}, NotDownloaded={Gone}",
                name ?? "everything", result.Success, result.MatchedVideos, result.AddedVideos, result.NotFound, result.MarkedNotDownloaded);
            if (result.HasChanges)
            {
                await LoadSubscriptionsAsync();
                await LoadStatsAsync();
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("File scan of {What} cancelled by user", name ?? "everything");
            ScanFilesFailed = false;
            ScanFilesResult = Loc.F("Subscriptions.ScanCancelled", name ?? Loc.T("Subscriptions.ScanAll"));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "File scan of {What} failed", name ?? "everything");
            ScanFilesFailed = true;
            ScanFilesResult = Loc.F("Subscriptions.TheScanFailed", ex.Message);
        }
        finally
        {
            _scanFilesCts?.Dispose();
            _scanFilesCts = null;
            IsScanningFiles = false;
            ScanFilesProgress = string.Empty;
        }
    }

    /// <summary>One or two sentences about a finished scan, for the result bar.</summary>
    internal static string DescribeScan(string? name, FileScanResult result)
    {
        var what = name ?? Loc.T("Subscriptions.ScanAll");
        if (!result.Success)
            return result.MissingFolders.Count > 0 && result.FoldersScanned.Count == 0
                ? Loc.F("Subscriptions.NoFoldersAreThere", what, Loc.Join(", ", result.MissingFolders.Take(3)))
                : Loc.F("Subscriptions.NameTheScanFailed", what, result.ErrorMessage);

        var parts = new List<string>();
        if (result.TotalVideosWithoutPaths == 0)
        {
            if (result.AddedVideos == 0)
                parts.Add(Loc.T("Subscriptions.EveryVideoAlreadyHasItsFile"));
        }
        else if (result.MatchedVideos == 0)
            parts.Add(Loc.F("Subscriptions.NoneOfTheVideosWithout", Loc.Text($"{result.TotalVideosWithoutPaths:N0}")));
        else
            parts.Add(Loc.F("Subscriptions.FoundOnDiskMarkedDownloaded", Loc.Text($"{result.MatchedVideos:N0}"),
                Loc.Text($"{result.NotFound:N0}")));
        if (result.MarkedNotDownloaded > 0)
            parts.Add(Loc.F("Subscriptions.MarkedNotDownloadedFileGone", result.MarkedNotDownloaded));
        if (result.ClipsMarkedMissing > 0)
            parts.Add(Loc.F("Subscriptions.ClipsMarkedMissing", result.ClipsMarkedMissing));
        if (result.AddedVideos > 0)
            parts.Add(Loc.F("Subscriptions.FilesAddedAsNewVideos", result.AddedVideos));
        if (result.UncertainFiles.Count > 0)
            parts.Add(Loc.F("Subscriptions.FilesNotAddedUncertain", result.UncertainFiles.Count,
                string.Join(", ", result.UncertainFiles.Take(3).Select(System.IO.Path.GetFileName)) + (result.UncertainFiles.Count > 3 ? ", …" : string.Empty)));
        if (result.ThumbnailsMatched > 0)
            parts.Add(Loc.F("Subscriptions.ThumbnailsAdded", Loc.Text($"{result.ThumbnailsMatched:N0}")));
        if (result.UnfinishedFilesSkipped > 0)
            parts.Add(Loc.F("Subscriptions.UnfinishedDownloadsSkipped", Loc.Text($"{result.UnfinishedFilesSkipped:N0}")));

        var text = Loc.Together(what, ": ", Loc.Join("; ", parts), ".");
        // A channel's scan also tries folders where it may have been saved; only Scan all's folders are all real ones
        var missing = result.MissingFolders.Except(result.UnreachedFolders).ToList();
        if (name == null && missing.Count > 0)
            text = Loc.Together(text, missing.Count == 1
                ? Loc.F("Subscriptions.NotThere", missing[0])
                : Loc.F("Subscriptions.FoldersAreNotThereE", missing.Count, missing[0]));
        if (result.UnreachedFolders.Count > 0)
            text = Loc.Together(text, Loc.F("Subscriptions.FoldersNotScanned", result.VideosUnreached,
                string.Join(", ", result.UnreachedFolders.Take(3)) + (result.UnreachedFolders.Count > 3 ? ", …" : string.Empty)));
        return text;
    }
}
