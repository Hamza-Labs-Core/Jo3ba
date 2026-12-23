using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Common;
using MakeItOffline.Avalonia.Models.Import;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Service for managing background import operations independently of UI windows
/// Allows import to continue while UI is hidden or closed
/// </summary>
public partial class BackgroundImportService : ShownObject
{
    private readonly TartubeImportCoordinator _coordinator;
    private readonly ILogger<BackgroundImportService>? _logger;
    private CancellationTokenSource? _cancellationTokenSource;

    [ObservableProperty]
    private bool _isImporting;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string _progressMessage = string.Empty;

    [ObservableProperty]
    private ImportStatistics? _currentStatistics;

    [ObservableProperty]
    private ImportStatistics? _importResult;

    [ObservableProperty]
    private bool _importSuccessful;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    // Event to notify when import completes
    public event EventHandler<ImportCompletedEventArgs>? ImportCompleted;

    public BackgroundImportService(
        TartubeImportCoordinator coordinator,
        ILogger<BackgroundImportService>? logger = null)
    {
        _coordinator = coordinator;
        _logger = logger;
    }

    /// <summary>
    /// Start import operation in background
    /// </summary>
    public async Task<ImportResult<ImportStatistics>> StartImportAsync(
        string filePath,
        ImportOptions options,
        IProgress<ImportProgress>? uiProgress = null)
    {
        if (IsImporting)
        {
            _logger?.LogWarning("Import already in progress");
            return new ImportResult<ImportStatistics>
            {
                Success = false,
                ErrorMessage = "Import already in progress"
            };
        }

        try
        {
            IsImporting = true;
            ProgressPercent = 0;
            ProgressMessage = "Starting import...";
            ErrorMessage = string.Empty;
            ImportSuccessful = false;
            _cancellationTokenSource = new CancellationTokenSource();

            _logger?.LogInformation("Starting background import for: {FilePath}", filePath);

            // Create composite progress reporter (both UI and internal state)
            using var progress = new OperationProgress<ImportProgress>(p =>
            {
                ProgressPercent = p.PercentComplete;
                ProgressMessage = p.Message ?? GetPhaseMessage(p.Phase);

                // Also report to UI-specific progress if provided
                uiProgress?.Report(p);

                _logger?.LogDebug(
                    "Import progress: {Phase} - {Percent}% - {Message}",
                    p.Phase,
                    p.PercentComplete,
                    p.Message);
            });

            // Execute import
            var result = await _coordinator.ImportFromTartubeAsync(
                filePath,
                options,
                progress);

            // Update results
            ImportSuccessful = result.Success;
            ImportResult = result.Data;
            ErrorMessage = result.ErrorMessage ?? string.Empty;

            if (ImportSuccessful && ImportResult != null)
            {
                ProgressMessage = $"Import complete! {ImportResult.TotalImported} items imported.";
                _logger?.LogInformation(
                    "Background import completed: {Channels} channels, {Playlists} playlists, {Videos} videos",
                    ImportResult.ImportedChannels,
                    ImportResult.ImportedPlaylists,
                    ImportResult.ImportedVideos);
            }
            else
            {
                ProgressMessage = "Import failed.";
                _logger?.LogError("Background import failed: {Error}", ErrorMessage);
            }

            // Raise completion event
            ImportCompleted?.Invoke(this, new ImportCompletedEventArgs(result));

            return result;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Import failed: {ex.Message}";
            ProgressMessage = "Import failed.";
            _logger?.LogError(ex, "Background import exception");
            ImportSuccessful = false;

            var failureResult = new ImportResult<ImportStatistics>
            {
                Success = false,
                ErrorMessage = ErrorMessage
            };
            ImportCompleted?.Invoke(this, new ImportCompletedEventArgs(failureResult));

            return failureResult;
        }
        finally
        {
            IsImporting = false;
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
        }
    }

    /// <summary>
    /// Cancel the current import operation
    /// </summary>
    public void CancelImport()
    {
        if (_cancellationTokenSource != null && !_cancellationTokenSource.IsCancellationRequested)
        {
            _logger?.LogInformation("Cancelling background import");
            _cancellationTokenSource.Cancel();
            ProgressMessage = "Import cancelled.";
        }
    }

    /// <summary>
    /// Reset service state (for starting new import)
    /// </summary>
    public void Reset()
    {
        IsImporting = false;
        ProgressPercent = 0;
        ProgressMessage = string.Empty;
        CurrentStatistics = null;
        ImportResult = null;
        ImportSuccessful = false;
        ErrorMessage = string.Empty;
        _cancellationTokenSource?.Dispose();
        _cancellationTokenSource = null;
    }

    private static string GetPhaseMessage(ImportPhase phase)
    {
        return phase switch
        {
            ImportPhase.Loading => "Loading Tartube data...",
            ImportPhase.Validating => "Validating import data...",
            ImportPhase.ImportingChannels => "Importing channels...",
            ImportPhase.ImportingPlaylists => "Importing playlists...",
            ImportPhase.ImportingVideos => "Importing videos...",
            ImportPhase.CreatingRelationships => "Creating relationships...",
            ImportPhase.Complete => "Import complete!",
            _ => "Processing..."
        };
    }
}

/// <summary>
/// Event args for import completion
/// </summary>
public class ImportCompletedEventArgs : EventArgs
{
    public ImportResult<ImportStatistics> Result { get; }

    public ImportCompletedEventArgs(ImportResult<ImportStatistics> result)
    {
        Result = result;
    }
}
