using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Services;
using Serilog.Extensions.Logging;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for the File Scanner window
/// </summary>
public partial class FileScannerViewModel : ShownObject
{
    private readonly ILogger<FileScannerService> _scannerLogger;
    private readonly ILogger<FileScannerViewModel>? _logger;
    private CancellationTokenSource? _cancellationTokenSource;

    /// <summary>
    /// Event raised when a scan completes successfully with matches
    /// </summary>
    public event EventHandler? ScanCompletedSuccessfully;

    [ObservableProperty]
    private string _downloadsPath = string.Empty;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private bool _scanComplete;

    [ObservableProperty]
    private bool _scanSuccessful;

    [ObservableProperty]
    private string _statusMessage = Loc.T("FileScanner.ReadyToScan");

    [ObservableProperty]
    private int _progressPercent;

    [ObservableProperty]
    private int _processedItems;

    [ObservableProperty]
    private int _totalItems;

    [ObservableProperty]
    private string? _errorMessage;

    // Results
    [ObservableProperty]
    private int _totalVideosWithoutPaths;

    [ObservableProperty]
    private int _totalFilesFound;

    [ObservableProperty]
    private int _matchedVideos;

    /// <summary>Files that matched no video and were added as new ones.</summary>
    [ObservableProperty]
    private int _addedVideos;

    /// <summary>Files not added because each may be a video the library already has.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUncertainFiles), nameof(UncertainFilesText))]
    private IReadOnlyList<string> _uncertainFiles = [];

    public bool HasUncertainFiles => UncertainFiles.Count > 0;

    /// <summary>One path a line; the log has the rest of a long list.</summary>
    public string UncertainFilesText => string.Join('\n', UncertainFiles.Take(100)) + (UncertainFiles.Count > 100 ? "\n…" : string.Empty);

    /// <summary>Videos marked as not downloaded because their file is gone.</summary>
    [ObservableProperty]
    private int _markedNotDownloaded;

    /// <summary>How many clips were marked as missing because their file is gone; empty for none.</summary>
    [ObservableProperty]
    private string _clipsMarkedMissingText = string.Empty;

    /// <summary>Folders that could not be read, so that their videos stay as they are.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnreachedFolders), nameof(UnreachedFoldersText))]
    private IReadOnlyList<string> _unreachedFolders = [];

    public bool HasUnreachedFolders => UnreachedFolders.Count > 0;

    public string UnreachedFoldersText => string.Join('\n', UnreachedFolders.Take(100)) + (UnreachedFolders.Count > 100 ? "\n…" : string.Empty);

    [ObservableProperty]
    private string _duration = string.Empty;

    [ObservableProperty]
    private int _unmatchedVideos;

    [ObservableProperty]
    private int _matchedById;

    [ObservableProperty]
    private int _matchedByTitle;

    [ObservableProperty]
    private int _unfinishedFilesSkipped;

    [ObservableProperty]
    private double _matchPercentage;

    // Thumbnail scan results
    [ObservableProperty]
    private bool _isScanningThumbnails;

    [ObservableProperty]
    private bool _thumbnailScanComplete;

    [ObservableProperty]
    private bool _thumbnailScanSuccessful;

    [ObservableProperty]
    private int _totalThumbnailsFound;

    [ObservableProperty]
    private int _videosWithThumbnailsUpdated;

    [ObservableProperty]
    private int _videosWithoutThumbnails;

    [ObservableProperty]
    private string _thumbnailDuration = string.Empty;

    /// <summary>
    /// Recent match log messages (live feed during scanning)
    /// </summary>
    public ObservableCollection<ShownLabel> RecentMatches { get; } = new();

    public bool CanStartScan => !IsScanning && !string.IsNullOrWhiteSpace(DownloadsPath);
    public bool CanCancel => IsScanning;

    public FileScannerViewModel(ILogger<FileScannerViewModel>? logger = null)
    {
        // Create logger for FileScannerService (uses Microsoft.Extensions.Logging.ILogger)
        var loggerFactory = new SerilogLoggerFactory(Serilog.Log.Logger, dispose: false);
        _scannerLogger = loggerFactory.CreateLogger<FileScannerService>();
        _logger = logger;

        using var context = CreateContext();
        DownloadsPath = DefaultFolder(context);
    }

    private static MakeItOfflineDbContext CreateContext()
    {
        var factory = App.ServiceProvider?.GetService(typeof(Microsoft.EntityFrameworkCore.IDbContextFactory<MakeItOfflineDbContext>))
            as Microsoft.EntityFrameworkCore.IDbContextFactory<MakeItOfflineDbContext>;
        return factory != null ? factory.CreateDbContext() : new MakeItOfflineDbContext();
    }

    [RelayCommand(CanExecute = nameof(CanStartScan))]
    private async Task StartScan()
    {
        _logger?.LogInformation("Starting combined file + thumbnail scan. Path: {Path}", DownloadsPath);

        IsScanning = true;
        ScanComplete = false;
        ScanSuccessful = false;
        ThumbnailScanComplete = false;
        ThumbnailScanSuccessful = false;
        ErrorMessage = null;
        ProgressPercent = 0;
        ProcessedItems = 0;
        TotalItems = 0;
        MatchedVideos = 0;
        AddedVideos = 0;
        UncertainFiles = [];
        UnmatchedVideos = 0;
        MatchedById = 0;
        MatchedByTitle = 0;
        UnfinishedFilesSkipped = 0;
        MatchPercentage = 0;
        TotalThumbnailsFound = 0;
        VideosWithThumbnailsUpdated = 0;
        RecentMatches.Clear();

        _cancellationTokenSource = new CancellationTokenSource();

        try
        {
            StatusMessage = Loc.T("FileScanner.ScanningForVideoFilesAnd");

            var progress = new Progress<FileScanProgress>(p =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    StatusMessage = Loc.Shown(p.Message);
                    ProgressPercent = p.ProgressPercent;
                    ProcessedItems = p.ProcessedItems;
                    TotalItems = p.TotalItems;

                    // Update real-time match log
                    if (!string.IsNullOrEmpty(p.LastMatchLog))
                    {
                        RecentMatches.Add(p.LastMatchLog);
                        // Keep only last 100 entries for detailed view
                        while (RecentMatches.Count > 100)
                        {
                            RecentMatches.RemoveAt(0);
                        }
                    }

                    // Show current directory being scanned (avoid duplicate directory entries)
                    if (!string.IsNullOrEmpty(p.CurrentDirectory))
                    {
                        var dirName = System.IO.Path.GetFileName(p.CurrentDirectory);
                        var lastEntry = RecentMatches.LastOrDefault();
                        var isDifferentDir = lastEntry == null || !lastEntry.Text.Contains(dirName ?? "");
                        if (!string.IsNullOrEmpty(dirName) && isDifferentDir)
                        {
                            RecentMatches.Add($"📁 {dirName}/");
                            while (RecentMatches.Count > 100)
                            {
                                RecentMatches.RemoveAt(0);
                            }
                        }
                    }

                    // Update match counts in real-time
                    if (p.MatchedCount > 0)
                    {
                        MatchedVideos = p.MatchedCount;
                    }
                    if (p.ThumbnailsFound > 0)
                    {
                        VideosWithThumbnailsUpdated = p.ThumbnailsFound;
                    }
                });
            });

            RecentMatches.Add(Loc.Text($"🔍 {Loc.T("FileScanner.ScanningForVideoFilesAnd")}"));

            FileScanResult result;
            try
            {
                result = await Task.Run(async () =>
                {
                    using var activity = new LibraryActivity();
                    await using var context = CreateContext();
                    var settings = App.ServiceProvider?.GetService(typeof(Models.AppSettings)) as Models.AppSettings;
                    var scannerService = new FileScannerService(context, _scannerLogger, Models.FileMatchRule.From(settings),
                        FileScannerService.LengthReader(settings));
                    return await scannerService.ScanAndMatchFilesAsync(
                        DownloadsPath,
                        progress,
                        _cancellationTokenSource.Token,
                        NewVideoFiles.From(settings, DefaultFolder(context)));
                });
            }
            catch (Exception ex)
            {
                RecentMatches.Add(Loc.Text($"❌ {Loc.T("FileScanner.ScanFailed2")}: {ex.Message}"));
                _logger?.LogError(ex, "Scan threw exception");
                throw;
            }

            RecentMatches.Add(Loc.Text($"✅ {Loc.F("FileScanner.ScanCompleteMatchedFilesAnd", result.MatchedVideos, result.ThumbnailsMatched, result.AddedVideos)}"));

            // Update UI with results
            ScanSuccessful = result.Success;
            ThumbnailScanSuccessful = result.Success;
            TotalVideosWithoutPaths = result.TotalVideosWithoutPaths;
            TotalFilesFound = result.TotalFilesFound;
            MatchedVideos = result.MatchedVideos;
            AddedVideos = result.AddedVideos;
            UncertainFiles = result.UncertainFiles;
            MarkedNotDownloaded = result.MarkedNotDownloaded;
            ClipsMarkedMissingText = result.ClipsMarkedMissing > 0 ? Loc.F("Subscriptions.ClipsMarkedMissing", result.ClipsMarkedMissing) : string.Empty;
            UnreachedFolders = result.UnreachedFolders;
            UnmatchedVideos = result.NotFound;
            MatchedById = result.MatchedById;
            MatchedByTitle = result.MatchedByTitle;
            UnfinishedFilesSkipped = result.UnfinishedFilesSkipped;
            Duration = result.Duration.TotalSeconds < 1 ? "< 1s" : result.Duration.ToString(@"mm\:ss");

            // Thumbnail results
            TotalThumbnailsFound = result.TotalThumbnailsFound;
            VideosWithThumbnailsUpdated = result.ThumbnailsMatched;
            VideosWithoutThumbnails = result.VideosWithMissingThumbnails - result.ThumbnailsMatched;
            if (VideosWithoutThumbnails < 0) VideosWithoutThumbnails = 0;

            // Calculate match percentage
            if (result.TotalVideosWithoutPaths > 0)
            {
                MatchPercentage = (double)result.MatchedVideos / result.TotalVideosWithoutPaths * 100;
            }

            if (!result.Success)
            {
                ErrorMessage = Loc.Shown(result.ErrorMessage);
                StatusMessage = Loc.T("FileScanner.ScanFailed2");
                _logger?.LogError("Scan failed: {Error}", result.ErrorMessage);
                // A stopped scan keeps what it saved
                if (result.HasChanges)
                    ScanCompletedSuccessfully?.Invoke(this, EventArgs.Empty);
                return;
            }

            _logger?.LogInformation(
                "Scan completed. Files: {Matched}/{Total} ({Percentage:F1}%), Added: {Added}, Thumbnails: {Thumbs}, Duration: {Duration}",
                result.MatchedVideos, result.TotalVideosWithoutPaths, MatchPercentage, result.AddedVideos, result.ThumbnailsMatched, result.Duration);

            ProgressPercent = 100;
            StatusMessage = Loc.F("FileScanner.ScanCompleteMatchedFilesAnd", MatchedVideos, VideosWithThumbnailsUpdated, AddedVideos);

            // Raise event to notify parent window that scan completed successfully
            if (result.HasChanges)
            {
                ScanCompletedSuccessfully?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            ScanSuccessful = false;
            ErrorMessage = Loc.Shown(ex.Message);
            StatusMessage = Loc.T("FileScanner.ScanFailedWithError");
            _logger?.LogError(ex, "Error during scan");
        }
        finally
        {
            OperationNotices.Raise(Loc.T("OperationNotices.Scan"), StatusMessage);
            IsScanning = false;
            ScanComplete = true;
            ThumbnailScanComplete = true;
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void CancelScan()
    {
        _logger?.LogInformation("Cancelling file scan");
        _cancellationTokenSource?.Cancel();
        StatusMessage = Loc.T("FileScanner.CancellingScan");
    }

    /// <summary>
    /// Cancels the scan if currently running. Called when window is closing.
    /// </summary>
    public void CancelScanIfRunning()
    {
        if (IsScanning)
        {
            CancelScan();
        }
    }

    partial void OnDownloadsPathChanged(string value)
    {
        StartScanCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsScanningChanged(bool value)
    {
        StartScanCommand.NotifyCanExecuteChanged();
        CancelScanCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// The folder to scan first: the library folder, where the channels' folders are (Tartube's data folder for an
    /// imported library), or the app's download folder when there is none.
    /// </summary>
    private string DefaultFolder(MakeItOfflineDbContext context)
    {
        try
        {
            var channelFolders = context.Channels.Select(c => c.DownloadFolder).ToList();
            var settings = App.ServiceProvider?.GetService(typeof(Models.AppSettings)) as Models.AppSettings;
            return SubscriptionsViewModel.LibraryFolder(channelFolders, DownloadService.AppDownloadFolder(settings),
                Services.Import.TartubeLocator.FindDataDirectory());
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not find the library folder to scan; starting with the app's download folder");
            return DownloadService.AppDownloadFolder(null);
        }
    }
}
