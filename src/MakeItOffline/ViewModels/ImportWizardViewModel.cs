using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Common;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Services.Import;
using Microsoft.Extensions.Logging;
using Serilog.Extensions.Logging;
using ShownLabel = MakeItOffline.Avalonia.Models.ShownLabel;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for the Tartube Import Wizard
/// Uses TartubeImportCoordinator for seamless pickle/JSON import
/// </summary>
public partial class ImportWizardViewModel : ViewModelBase
{
    private readonly TartubeImportCoordinator _coordinator;
    private readonly ILogger<ImportWizardViewModel>? _logger;
    private BackgroundImportService? _backgroundImportService;

    // Event to request hiding the window
    public event EventHandler? RequestHideWindow;

    [ObservableProperty]
    private int _currentStep = 1;

    [ObservableProperty]
    private string _selectedFilePath = string.Empty;

    [ObservableProperty]
    private string _tartubeDownloadsPath = string.Empty;

    [ObservableProperty]
    private bool _skipDuplicates = true;

    [ObservableProperty]
    private bool _markChannelsAsSubscribed = true;

    [ObservableProperty]
    private bool _importPlaylists = true;

    [ObservableProperty]
    private bool _importVideos = true;

    /// <summary>Keep Tartube's favourite, bookmark, waiting (watch later), archive and new marks.</summary>
    [ObservableProperty]
    private bool _importUserMarks = true;

    /// <summary>Tartube folders become library folders, with their channels, playlists and videos in them.</summary>
    [ObservableProperty]
    private bool _importFolders = true;

    /// <summary>Tartube's scheduled downloads become schedules, switched off.</summary>
    [ObservableProperty]
    private bool _importSchedules = true;

    /// <summary>Tartube's download options become download profiles.</summary>
    [ObservableProperty]
    private bool _importProfiles = true;

    /// <summary>Tartube's custom downloads become custom downloads.</summary>
    [ObservableProperty]
    private bool _importCustomDownloads = true;

    /// <summary>What Tartube's download archives name is not downloaded again.</summary>
    [ObservableProperty]
    private bool _useArchives = true;

    [ObservableProperty]
    private ImportStatistics? _previewStatistics;

    [ObservableProperty]
    private ImportStatistics? _importResult;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string _progressMessage = string.Empty;

    [ObservableProperty]
    private bool _isImporting;

    [ObservableProperty]
    private bool _importComplete;

    [ObservableProperty]
    private bool _importSuccessful;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private List<ShownLabel> _warnings = new();

    [ObservableProperty]
    private List<ShownLabel> _errors = new();

    [ObservableProperty]
    private bool _isLoadingFile;

    [ObservableProperty]
    private bool _isLoadingPreview;

    // Step visibility
    public bool IsStep1 => CurrentStep == 1;
    public bool IsStep2 => CurrentStep == 2;
    public bool IsStep3 => CurrentStep == 3;
    public bool IsStep4 => CurrentStep == 4;

    // Navigation button visibility
    public bool CanGoBack => CurrentStep > 1 && !IsImporting && !ImportComplete;
    public bool CanGoNext => CurrentStep < 2 && !string.IsNullOrWhiteSpace(SelectedFilePath);
    public bool CanStartImport => CurrentStep == 2 && !IsImporting && PreviewStatistics != null;
    public bool CanClose => !IsImporting;

    public ImportWizardViewModel(
        TartubeImportCoordinator? coordinator = null,
        ILogger<ImportWizardViewModel>? logger = null)
    {
        // Initialize services
        if (coordinator == null)
        {
            // Fallback for design-time or testing
            var factory = new SimpleDbContextFactory();
            var channelRepository = new ChannelRepository(factory);
            var playlistRepository = new PlaylistRepository(factory);
            var videoRepository = new VideoRepository(factory);
            var mapper = new TartubeDataMapper();

            // Create logger using Serilog's static Log instance wrapped for Microsoft.Extensions.Logging
            var loggerFactory = new SerilogLoggerFactory(Serilog.Log.Logger, dispose: false);
            var importServiceLogger = loggerFactory.CreateLogger<TartubeImportService>();

            // TartubeImportService still uses DbContext directly (not concurrent)
            var dbContext = factory.CreateDbContext();
            var importService = new TartubeImportService(
                dbContext,
                channelRepository,
                playlistRepository,
                videoRepository,
                mapper,
                importServiceLogger);

            _coordinator = new TartubeImportCoordinator(importService);
        }
        else
        {
            _coordinator = coordinator;
        }

        // Create logger for ViewModel if not provided
        if (logger == null)
        {
            var loggerFactory = new SerilogLoggerFactory(Serilog.Log.Logger, dispose: false);
            _logger = loggerFactory.CreateLogger<ImportWizardViewModel>();
        }
        else
        {
            _logger = logger;
        }

        // Set default Tartube downloads path based on OS
        TartubeDownloadsPath = GetDefaultTartubeDownloadsPath();
    }

    partial void OnCurrentStepChanged(int value)
    {
        OnPropertyChanged(nameof(IsStep1));
        OnPropertyChanged(nameof(IsStep2));
        OnPropertyChanged(nameof(IsStep3));
        OnPropertyChanged(nameof(IsStep4));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(CanStartImport));
    }

    partial void OnSelectedFilePathChanged(string value)
    {
        OnPropertyChanged(nameof(CanGoNext));
        if (DownloadsFolderOf(value) is { } folder)
        {
            TartubeDownloadsPath = folder;
            _logger?.LogInformation("Tartube's downloads are beside the chosen database, in {Folder}", folder);
        }
    }

    /// <summary>
    /// Where Tartube keeps the downloads of a database: the folder "downloads" beside tartube.db when there is one (from
    /// old versions), else the folder tartube.db is in. Null for a copy that is not in a data folder of Tartube, which
    /// is known by the folders Tartube makes in it.
    /// </summary>
    internal static string? DownloadsFolderOf(string databasePath)
    {
        if (!databasePath.EndsWith(".db", StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(databasePath) is not { Length: > 0 } data)
            return null;
        var old = Path.Combine(data, "downloads");
        if (Directory.Exists(old))
            return old;
        return new[] { ".backups", ".temp", "Unsorted Videos" }.Any(name => Directory.Exists(Path.Combine(data, name))) ? data : null;
    }

    partial void OnIsImportingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanStartImport));
        OnPropertyChanged(nameof(CanClose));
    }

    [RelayCommand]
    private async Task SelectFileAsync()
    {
        // This is called from the view when user selects a file
        await Task.CompletedTask;
    }

    public void SetSelectedFile(string filePath)
    {
        SelectedFilePath = filePath;
        ErrorMessage = string.Empty;
        _logger?.LogInformation("User selected file: {FilePath}", filePath);
    }

    [RelayCommand]
    private async Task AutoDetectAsync()
    {
        try
        {
            _logger?.LogInformation("Auto-detecting Tartube database");

            var detectedPath = _coordinator.AutoDetectTartubeDatabase();
            if (detectedPath != null)
            {
                SelectedFilePath = detectedPath;
                ErrorMessage = string.Empty;
                _logger?.LogInformation("Auto-detected Tartube database at: {Path}", detectedPath);
            }
            else
            {
                ErrorMessage = Loc.Together(
                    Loc.T("ImportWizard.NoTartubeDatabaseFoundIn"),
                    Loc.T("ImportWizard.CommonPathsChecked"),
                    "• ~/tartube-data/tartube.db\n",
                    "• ~/.tartube/tartube.db\n",
                    "• ~/Documents/tartube-data/tartube.db");
                _logger?.LogInformation("Auto-detection failed - no database found");
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.F("ImportWizard.ErrorDuringAutoDetection", ex.Message);
            _logger?.LogError(ex, "Auto-detection error");
        }

        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task GoBackAsync()
    {
        if (CurrentStep > 1)
        {
            CurrentStep--;
        }
        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task GoNextAsync()
    {
        if (CurrentStep == 1 && !string.IsNullOrWhiteSpace(SelectedFilePath))
        {
            // Moving from Step 1 (File Selection) to Step 2 (Preview)
            // Show loading indicator immediately by moving to Step 2 first
            CurrentStep++;
            IsLoadingPreview = true;

            // Then load preview data
            await LoadPreviewStatisticsAsync();

            // If preview failed, go back to step 1
            if (PreviewStatistics == null)
            {
                CurrentStep--;
            }
        }
        await Task.CompletedTask;
    }

    private async Task LoadPreviewStatisticsAsync()
    {
        try
        {
            // IsLoadingPreview is set by GoNextAsync() before calling this method
            ErrorMessage = string.Empty;
            ProgressMessage = Loc.T("ImportWizard.AnalyzingDatabaseStructure");

            _logger?.LogInformation("Loading preview for: {Path}", SelectedFilePath);

            // Update progress message for better UX
            await Task.Delay(100); // Allow UI to update
            ProgressMessage = Loc.T("ImportWizard.ConvertingDatabaseIfNeeded");

            var options = CreateImportOptions();
            var result = await _coordinator.GetPreviewAsync(SelectedFilePath, options);

            if (!result.Success || result.Data == null)
            {
                ErrorMessage = Loc.Shown(result.ErrorMessage) ?? Loc.T("ImportWizard.FailedToLoadPreview");
                _logger?.LogError("Preview failed: {Error}", ErrorMessage);
                PreviewStatistics = null;
                return;
            }

            ProgressMessage = Loc.T("ImportWizard.ValidatingData");
            await Task.Delay(50); // Allow UI to update

            PreviewStatistics = result.Data;
            Warnings = result.Warnings.ConvertAll(warning => new ShownLabel(Loc.Shown(warning)));
            OnPropertyChanged(nameof(CanStartImport));

            _logger?.LogInformation(
                "Preview loaded: {Channels} channels, {Playlists} playlists, {Videos} videos",
                PreviewStatistics.TotalChannels,
                PreviewStatistics.TotalPlaylists,
                PreviewStatistics.TotalVideos);
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.F("ImportWizard.ErrorLoadingPreview", ex.Message);
            _logger?.LogError(ex, "Preview error");
            PreviewStatistics = null;
        }
        finally
        {
            IsLoadingPreview = false;
            ProgressMessage = string.Empty;
        }
    }

    [RelayCommand]
    private async Task StartImportAsync()
    {
        if (IsImporting || PreviewStatistics == null)
            return;

        try
        {
            IsImporting = true;
            ImportComplete = false;
            ProgressPercent = 0;
            ProgressMessage = Loc.T("ImportWizard.StartingImport");
            CurrentStep = 3; // Move to progress step

            _logger?.LogInformation("Starting import for: {Path}", SelectedFilePath);

            // Create progress reporter for UI updates
            using var progress = new OperationProgress<ImportProgress>(p =>
            {
                ProgressPercent = p.PercentComplete;
                ProgressMessage = Loc.Shown(p.Message) ?? GetPhaseMessage(p.Phase);

                _logger?.LogDebug(
                    "Import progress: {Phase} - {Percent}% - {Message}",
                    p.Phase,
                    p.PercentComplete,
                    p.Message);
            });

            // Execute import using background service if available, otherwise use coordinator directly
            var options = CreateImportOptions();
            ImportResult<ImportStatistics> result;

            if (_backgroundImportService != null)
            {
                // Use background service (allows hiding window)
                _logger?.LogInformation("Using background import service");
                result = await _backgroundImportService.StartImportAsync(SelectedFilePath, options, progress);
            }
            else
            {
                // Fallback to direct coordinator (for testing/design-time)
                _logger?.LogInformation("Using direct coordinator import");
                result = await _coordinator.ImportFromTartubeAsync(SelectedFilePath, options, progress);
            }

            // Update results
            ImportSuccessful = result.Success;
            ImportResult = result.Data;
            ErrorMessage = Loc.Shown(result.ErrorMessage) ?? string.Empty;
            Warnings = result.Warnings.ConvertAll(warning => new ShownLabel(Loc.Shown(warning)));
            Errors = result.Data?.Errors.ConvertAll(error => new ShownLabel(Loc.Shown(error))) ?? [];

            if (ImportSuccessful && ImportResult != null)
            {
                _logger?.LogInformation(
                    "Import completed successfully: {Summary}; marked videos: {Marks}",
                    GetImportSummary(),
                    ImportResult.MarkedVideosSummary);
            }
            else
            {
                _logger?.LogError("Import failed: {Error}", ErrorMessage);
            }

            // Move to results step
            CurrentStep = 4;
            ImportComplete = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = Loc.F("ImportWizard.ImportFailed2", ex.Message);
            _logger?.LogError(ex, "Import exception");
            ImportSuccessful = false;
            CurrentStep = 4;
            ImportComplete = true;
        }
        finally
        {
            IsImporting = false;
        }
    }

    private ImportOptions CreateImportOptions()
    {
        return new ImportOptions
        {
            TartubeDownloadsPath = string.IsNullOrWhiteSpace(TartubeDownloadsPath) ? null : TartubeDownloadsPath,
            SkipDuplicates = SkipDuplicates,
            MarkChannelsAsSubscribed = MarkChannelsAsSubscribed,
            ImportPlaylists = ImportPlaylists,
            ImportVideos = ImportVideos,
            ImportUserMarks = ImportUserMarks,
            ImportFolders = ImportFolders,
            ImportSchedules = ImportSchedules,
            ImportProfiles = ImportProfiles,
            ImportCustomDownloads = ImportCustomDownloads,
            UseArchives = UseArchives
        };
    }

    private string GetPhaseMessage(ImportPhase phase)
    {
        return phase switch
        {
            ImportPhase.Loading => Loc.T("ImportWizard.LoadingTartubeData"),
            ImportPhase.Validating => Loc.T("ImportWizard.ValidatingImportData"),
            ImportPhase.ImportingChannels => Loc.T("ImportWizard.ImportingChannels"),
            ImportPhase.ImportingPlaylists => Loc.T("ImportWizard.ImportingPlaylists"),
            ImportPhase.ImportingVideos => Loc.T("ImportWizard.ImportingVideos"),
            ImportPhase.CreatingRelationships => Loc.T("ImportWizard.CreatingRelationships"),
            ImportPhase.Complete => Loc.T("ImportWizard.ImportComplete"),
            _ => Loc.T("ImportWizard.Processing")
        };
    }

    private string GetImportSummary()
    {
        if (ImportResult == null)
            return Loc.T("ImportWizard.NoResults");

        var customDestinations = ImportResult.TotalCustomDownloadFolders switch
        {
            1 => Loc.F("ImportWizard.OneCustomDownloadFolder", ImportResult.ExternalDownloadFolders, ImportResult.AlternativeDownloadFolders),
            > 1 => Loc.F("ImportWizard.CustomDownloadFolders", ImportResult.TotalCustomDownloadFolders,
                ImportResult.ExternalDownloadFolders, ImportResult.AlternativeDownloadFolders),
            _ => string.Empty
        };

        return Loc.Together(Loc.F("ImportWizard.ItemsImported", ImportResult.TotalImported),
            Loc.F("ImportWizard.Channels2", ImportResult.ImportedChannels),
            Loc.F("ImportWizard.SummaryPlaylists", ImportResult.ImportedPlaylists),
            Loc.F("ImportWizard.SummaryFolders", ImportResult.ImportedFolders),
            Loc.F("ImportWizard.SummaryVideos", ImportResult.ImportedVideos), customDestinations, ")");
    }

    private static string GetDefaultTartubeDownloadsPath()
    {
        var home = Services.AppPaths.HomeRoot;

        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(home, "tartube-data", "downloads");
        }
        else if (OperatingSystem.IsLinux())
        {
            return Path.Combine(home, "tartube-data", "downloads");
        }
        else if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(home, "tartube-data", "downloads");
        }

        return string.Empty;
    }

    [RelayCommand]
    private async Task CopyErrorAsync()
    {
        if (string.IsNullOrWhiteSpace(ErrorMessage))
            return;

        try
        {
            // Get clipboard from TopLevel (works across all Avalonia platforms)
            var topLevel = global::Avalonia.Application.Current?.ApplicationLifetime as global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
            var clipboard = topLevel?.MainWindow?.Clipboard;

            if (clipboard != null)
            {
                await clipboard.SetTextAsync(ErrorMessage);
                _logger?.LogInformation("Error message copied to clipboard ({Length} chars)", ErrorMessage.Length);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to copy error message to clipboard");
        }
    }

    /// <summary>
    /// Cleanup method called when the wizard is closed
    /// </summary>
    public void Close()
    {
        // Cleanup if needed (e.g., dispose coordinator, cancel operations)
        _logger?.LogInformation("Import wizard closed");
    }

    /// <summary>
    /// Set the background import service (called by MainWindow)
    /// </summary>
    public void SetBackgroundImportService(BackgroundImportService service)
    {
        _backgroundImportService = service;
        _logger?.LogInformation("Background import service connected to wizard");
    }

    /// <summary>
    /// Hide the import wizard window (import continues in background)
    /// </summary>
    [RelayCommand]
    private void HideWindow()
    {
        _logger?.LogInformation("Hiding import wizard window");
        RequestHideWindow?.Invoke(this, EventArgs.Empty);
    }
}
