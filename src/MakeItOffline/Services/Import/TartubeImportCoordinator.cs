using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Import;
using Microsoft.Extensions.Logging;
using Serilog;

namespace MakeItOffline.Avalonia.Services.Import;

/// <summary>
/// Coordinates Tartube import process, handling automatic conversion from pickle to JSON
/// This is the main entry point for Tartube imports - handles both .db (pickle) and .json files seamlessly
/// </summary>
public class TartubeImportCoordinator
{
    private readonly ITartubeImportService _importService;
    private readonly ILogger<TartubeImportCoordinator>? _logger;
    private readonly ISettingsService? _settingsService;

    public TartubeImportCoordinator(
        ITartubeImportService importService,
        ILogger<TartubeImportCoordinator>? logger = null,
        ISettingsService? settingsService = null)
    {
        _importService = importService;
        _logger = logger;
        _settingsService = settingsService;
    }

    /// <summary>
    /// Import from Tartube database or JSON export file
    /// Automatically detects file type and converts if needed
    /// </summary>
    /// <param name="filePath">Path to tartube.db or tartube_export.json</param>
    /// <param name="options">Import options</param>
    /// <param name="progress">Progress reporter</param>
    /// <returns>Import result with statistics</returns>
    public async Task<ImportResult<ImportStatistics>> ImportFromTartubeAsync(
        string filePath,
        ImportOptions options,
        IProgress<ImportProgress>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path cannot be empty", nameof(filePath));

        if (!File.Exists(filePath))
            throw new FileNotFoundException($"File not found: {filePath}", filePath);

        // Create import context for correlation tracking
        var context = new ImportContext(filePath);
        var stopwatch = Stopwatch.StartNew();

        string jsonPath = filePath;
        bool isTempFile = false;

        // Start logging with correlation ID
        using var logScope = _logger != null ? context.CreateLogScope(_logger) : null;

        _logger?.LogInformation(
            "Import started: Source={Source}, FileSize={FileSize}MB",
            Path.GetFileName(filePath),
            new FileInfo(filePath).Length / 1024.0 / 1024.0);

        try
        {
            // Step 1: Detect file type and convert if needed
            if (IsTartubePickleDatabase(filePath))
            {
                _logger?.LogInformation("Detected Tartube pickle database, converting to JSON");

                progress?.Report(new ImportProgress
                {
                    Phase = ImportPhase.Loading,
                    Current = 0,
                    Total = 1,
                    Message = "Converting Tartube database to readable format..."
                });

                jsonPath = await ConvertTartubeDbToJsonAsync(filePath);
                isTempFile = true;

                _logger?.LogInformation("Conversion complete, temporary JSON created at: {Path}", jsonPath);
            }
            else
            {
                _logger?.LogInformation("Detected JSON export file, importing directly");
            }

            // Step 2: Load JSON export
            progress?.Report(new ImportProgress
            {
                Phase = ImportPhase.Loading,
                Current = 0,
                Total = 1,
                Message = "Loading Tartube export data..."
            });

            var loadResult = await _importService.LoadExportAsync(jsonPath);
            if (!loadResult.Success)
            {
                _logger?.LogError("Failed to load Tartube export: {Error}", loadResult.ErrorMessage);
                return new ImportResult<ImportStatistics>
                {
                    Success = false,
                    ErrorMessage = loadResult.ErrorMessage
                };
            }

            // Step 3: Validate
            progress?.Report(new ImportProgress
            {
                Phase = ImportPhase.Validating,
                Current = 0,
                Total = 1,
                Message = "Validating import data..."
            });

            _logger?.LogInformation("Phase: Validation started");
            var validationResult = await _importService.ValidateAsync(loadResult.Data!);

            if (!validationResult.IsValid)
            {
                stopwatch.Stop();
                _logger?.LogError(
                    "Phase: Validation failed. Errors={ErrorCount}, Duration={Duration}ms",
                    validationResult.Errors.Count,
                    stopwatch.ElapsedMilliseconds);

                return new ImportResult<ImportStatistics>
                {
                    Success = false,
                    ErrorMessage = $"Validation failed: {string.Join(", ", validationResult.Errors)}",
                    Warnings = validationResult.Warnings
                };
            }

            if (validationResult.Warnings.Count > 0)
            {
                _logger?.LogWarning(
                    "Phase: Validation completed with warnings. Warnings={WarningCount}, Messages={Warnings}",
                    validationResult.Warnings.Count,
                    string.Join("; ", validationResult.Warnings));
            }
            else
            {
                _logger?.LogInformation("Phase: Validation completed successfully");
            }

            // Step 4: Import
            context.CurrentPhase = ImportPhase.Importing;
            _logger?.LogInformation(
                "Phase: Import started. Options: ImportVideos={ImportVideos}, ImportPlaylists={ImportPlaylists}, SkipDuplicates={SkipDuplicates}",
                options.ImportVideos,
                options.ImportPlaylists,
                options.SkipDuplicates);

            if (await LoadSettingsAsync() is { } settings)
            {
                options.DownloadFolder ??= DownloadService.AppDownloadFolder(settings);
                options.CustomDownloads = settings.CustomDownloads ?? [];
            }

            var importResult = await _importService.ImportAsync(loadResult.Data!, options, progress);

            stopwatch.Stop();

            // Log detailed import summary
            if (importResult.Success && importResult.Data != null)
            {
                var stats = importResult.Data;
                _logger?.LogInformation(
                    "Import completed successfully. " +
                    "Duration={Duration}s, " +
                    "Channels: {ImportedChannels} imported / {SkippedChannels} skipped / {FailedChannels} failed, " +
                    "Playlists: {ImportedPlaylists} imported / {SkippedPlaylists} skipped / {FailedPlaylists} failed, " +
                    "Videos: {ImportedVideos} imported / {SkippedVideos} skipped / {FailedVideos} failed, " +
                    "Files: {FilesFound} found / {FilesMissing} missing",
                    stopwatch.Elapsed.TotalSeconds,
                    stats.ImportedChannels, stats.SkippedChannels, stats.FailedChannels,
                    stats.ImportedPlaylists, stats.SkippedPlaylists, stats.FailedPlaylists,
                    stats.ImportedVideos, stats.SkippedVideos, stats.FailedVideos,
                    stats.FilesFound, stats.FilesMissing);
            }
            else if (!importResult.Success)
            {
                _logger?.LogError(
                    "Import failed. Duration={Duration}s, Error={Error}",
                    stopwatch.Elapsed.TotalSeconds,
                    importResult.ErrorMessage ?? "Unknown error");
            }

            if (importResult.Success)
            {
                await SyncDownloadFolderFromTartubeImportAsync(options.TartubeDownloadsPath);
                if (importResult.Data is { NewCustomDownloads.Count: > 0 } data)
                    await SaveCustomDownloadsAsync(data);
                if (importResult.Data is { NewArchiveEntries.Count: > 0 } archived)
                    await UseArchivesAsync(archived);
            }

            return importResult;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger?.LogError(
                ex,
                "Import failed with exception. Duration={Duration}s",
                stopwatch.Elapsed.TotalSeconds);
            throw;
        }
        finally
        {
            if (isTempFile)
                DeleteConverted(jsonPath);
        }
    }

    /// <summary>Adds the custom downloads the import made to Settings. A schedule that runs one names it by its id.</summary>
    private async Task SaveCustomDownloadsAsync(ImportStatistics stats)
    {
        try
        {
            if (_settingsService == null || await LoadSettingsAsync() is not { } settings)
                return;
            // A new list: the old one may be read right now
            settings.CustomDownloads = [.. settings.CustomDownloads ?? [], .. stats.NewCustomDownloads];
            await _settingsService.SaveSettingsAsync(settings);
            Log.Information("Tartube import added {Count} custom downloads to Settings", stats.NewCustomDownloads.Count);
        }
        catch (Exception ex)
        {
            stats.Errors.Add($"Failed to save the imported custom downloads: {ex.Message}");
            Log.Error(ex, "Failed to save the custom downloads of a Tartube import");
        }
    }

    /// <summary>
    /// Switches the download archive on and puts what Tartube downloaded in it. When each folder has its own archive, those
    /// of Tartube are used as they are.
    /// </summary>
    private async Task UseArchivesAsync(ImportStatistics stats)
    {
        try
        {
            if (_settingsService == null || await LoadSettingsAsync() is not { } settings)
                return;
            var download = settings.Download ??= new DownloadSettings();
            var wasUsed = download.UseDownloadArchive;
            var added = download.ArchivePlace == ArchivePlace.OneFile
                ? await Task.Run(() => DownloadArchive.Merge(download.DownloadArchiveLocation(), stats.NewArchiveEntries))
                : 0;
            if (!wasUsed)
            {
                download.UseDownloadArchive = true;
                await _settingsService.SaveSettingsAsync(settings);
            }

            stats.UsedArchiveEntries = wasUsed ? added : stats.NewArchiveEntries.Count;
            Log.Information("Tartube import added {Count} videos to the download archive, which was {State}", added, wasUsed ? "on" : "off");
        }
        catch (Exception ex)
        {
            stats.Errors.Add($"Failed to use Tartube's lists of downloaded videos: {ex.Message}");
            Log.Error(ex, "Failed to add Tartube's download archives to the one of Jo3ba");
        }
    }

    private async Task<AppSettings?> LoadSettingsAsync() => _settingsService switch
    {
        null => null,
        SettingsService service => service.Settings,
        _ => await _settingsService.LoadSettingsAsync()
    };

    /// <summary>
    /// Synchronizes AppSettings.DownloadFolder to the imported Tartube downloads folder so future downloads
    /// land in the same library directory without requiring manual reconfiguration.
    /// </summary>
    private async Task SyncDownloadFolderFromTartubeImportAsync(string? tartubeDownloadsPath)
    {
        if (_settingsService == null ||
            string.IsNullOrWhiteSpace(tartubeDownloadsPath) ||
            !Directory.Exists(tartubeDownloadsPath))
        {
            return;
        }

        try
        {
            var settings = await LoadSettingsAsync() ?? new AppSettings();

            var previousFolder = settings.DownloadFolder;
            settings.DownloadFolder = tartubeDownloadsPath;
            await _settingsService.SaveSettingsAsync(settings);

            Log.Information(
                "Tartube import updated DownloadFolder from {PreviousDownloadFolder} to {DownloadFolder}",
                previousFolder,
                tartubeDownloadsPath);
        }
        catch (Exception ex)
        {
            Log.Warning(
                ex,
                "Failed to update DownloadFolder after Tartube import to {DownloadFolder}",
                tartubeDownloadsPath);
        }
    }

    /// <summary>
    /// Detect if file is a Tartube pickle database
    /// </summary>
    private bool IsTartubePickleDatabase(string filePath)
    {
        // Check file extension first (fast path)
        if (filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return false;

        if (filePath.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
            return true;

        // Check file content by reading magic bytes (pickle protocol markers)
        try
        {
            using var fs = File.OpenRead(filePath);
            var header = new byte[2];
            if (fs.Read(header, 0, 2) < 2)
                return false;

            // Pickle files start with 0x80 followed by protocol version (0x00-0x05)
            // See: https://docs.python.org/3/library/pickle.html#data-stream-format
            return header[0] == 0x80 && header[1] >= 0x00 && header[1] <= 0x05;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to detect file type for: {Path}", filePath);
            return false;
        }
    }

    /// <summary>
    /// Convert Tartube pickle database to JSON using the Python converter script
    /// </summary>
    private async Task<string> ConvertTartubeDbToJsonAsync(string dbPath)
    {
        // Deleted again when it has been read
        var appDataPath = Path.Combine(AppPaths.LocalDataFolder, "imports");

        // Ensure directory exists
        Directory.CreateDirectory(appDataPath);

        // Use timestamp in filename for easy identification
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var dbFileName = Path.GetFileNameWithoutExtension(dbPath);
        var tempJsonPath = Path.Combine(
            appDataPath,
            $"tartube_import_{dbFileName}_{timestamp}.json"
        );

        // Find the Python converter script
        var pythonScript = FindConverterScript();
        if (pythonScript == null)
        {
            throw new FileNotFoundException(
                "Tartube converter script (convert_tartube_db.py) not found. " +
                "Please reinstall the application or ensure the tools directory is present."
            );
        }

        // Find Python executable
        string pythonCommand = await FindPythonCommandAsync();

        // Run the converter. An output path ending in .json makes it write the single nested file read below.
        var startInfo = new ProcessStartInfo
        {
            FileName = pythonCommand,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8
        };
        startInfo.ArgumentList.Add(pythonScript);
        startInfo.ArgumentList.Add(dbPath);
        startInfo.ArgumentList.Add(tempJsonPath);
        // The output is read as UTF-8: without this, Python on Windows writes the legacy code page to a pipe
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        using var process = new Process { StartInfo = startInfo };

        _logger?.LogInformation("Converting Tartube database: {DbPath}", dbPath);
        _logger?.LogDebug("Running: {Command} {Script} {DbPath} {OutputPath}", pythonCommand, pythonScript, dbPath, tempJsonPath);

        process.Start();

        // Read both streams at once, so a converter that fills one pipe while the other is read cannot hang
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        using var timeout = new System.Threading.CancellationTokenSource(ConversionTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            DeleteConverted(tempJsonPath);
            _logger?.LogError("The Tartube converter did not finish within {Minutes} minutes; ended it", ConversionTimeout.TotalMinutes);
            throw new TimeoutException($"Reading the Tartube database took longer than {ConversionTimeout.TotalMinutes:0} minutes and was stopped. " +
                                       "Export JSON from Tartube instead: File > Database preferences > Dump database to JSON");
        }

        var output = await outputTask;
        var error = await errorTask;

        if (process.ExitCode != 0)
        {
            _logger?.LogError("Python converter failed with exit code {ExitCode}: {Error}", process.ExitCode, error);
            DeleteConverted(tempJsonPath);
            throw new Exception(
                $"Failed to convert Tartube database. Make sure Python 3.6+ is installed.\n\n" +
                $"Error: {error}\n\n" +
                $"You can also export JSON directly from Tartube:\n" +
                $"File > Database preferences > Dump database to JSON"
            );
        }

        if (!File.Exists(tempJsonPath))
        {
            _logger?.LogError("Converter exited without writing {Path}. Output: {Output}", tempJsonPath, output);
            throw new Exception(
                "Conversion completed but output file not found. " +
                "The converter may have failed silently."
            );
        }

        _logger?.LogInformation("Successfully converted Tartube database to JSON: {Path}", tempJsonPath);
        _logger?.LogDebug("Converter output: {Output}", output);

        return tempJsonPath;
    }

    // Only a converter that hangs takes this long
    private static readonly TimeSpan ConversionTimeout = TimeSpan.FromMinutes(30);

    /// <summary>The converted copy holds the whole library: it goes once it was read. Never fails.</summary>
    private void DeleteConverted(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning("Could not delete the converted Tartube file {Path}: {Error}", path, ex.Message);
        }
    }

    /// <summary>
    /// Find the convert_tartube_db.py script in the application directory
    /// </summary>
    private string? FindConverterScript()
    {
        var baseDirectory = AppDomain.CurrentDomain.BaseDirectory;

        // Try tools/convert_tartube_db.py
        var scriptPath = Path.Combine(baseDirectory, "tools", "convert_tartube_db.py");
        if (File.Exists(scriptPath))
            return scriptPath;

        // Try ../tools/convert_tartube_db.py (for development builds)
        scriptPath = Path.Combine(baseDirectory, "..", "tools", "convert_tartube_db.py");
        if (File.Exists(scriptPath))
            return Path.GetFullPath(scriptPath);

        // Try ../../tools/convert_tartube_db.py (for nested debug builds)
        scriptPath = Path.Combine(baseDirectory, "..", "..", "tools", "convert_tartube_db.py");
        if (File.Exists(scriptPath))
            return Path.GetFullPath(scriptPath);

        _logger?.LogError("Converter script not found in any expected location");
        return null;
    }

    /// <summary>
    /// Find Python executable (python3 or python)
    /// </summary>
    private async Task<string> FindPythonCommandAsync()
    {
        // Try python3 first (Linux/Mac standard, newer Windows installs)
        if (await IsPythonAvailableAsync("python3"))
        {
            _logger?.LogDebug("Using python3 command");
            return "python3";
        }

        // Try python (Windows standard, older installs)
        if (await IsPythonAvailableAsync("python"))
        {
            _logger?.LogDebug("Using python command");
            return "python";
        }

        _logger?.LogError("Python not found in PATH");
        throw new Exception(
            "Python is not installed or not in PATH.\n\n" +
            "Python 3.6+ is required to import Tartube databases.\n" +
            "Please install Python from python.org and restart the application.\n\n" +
            "Alternatively, you can export JSON directly from Tartube:\n" +
            "File > Database preferences > Dump database to JSON"
        );
    }

    /// <summary>
    /// Check if a Python command is available
    /// </summary>
    private async Task<bool> IsPythonAvailableAsync(string command)
    {
        try
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = command,
                    Arguments = "--version",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    StandardErrorEncoding = System.Text.Encoding.UTF8
                }
            };

            process.Start();
            await process.WaitForExitAsync();

            if (process.ExitCode == 0)
            {
                var version = await process.StandardOutput.ReadToEndAsync();
                _logger?.LogDebug("{Command} version: {Version}", command, version.Trim());
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Failed to check for {Command}", command);
            return false;
        }
    }

    /// <summary>
    /// Auto-detect Tartube database in common locations
    /// </summary>
    /// <returns>Path to tartube.db if found, null otherwise</returns>
    public string? AutoDetectTartubeDatabase()
    {
        _logger?.LogInformation("Searching for Tartube database in common locations");

        // Common Tartube data locations
        var home = AppPaths.HomeRoot;
        var documents = AppPaths.DocumentsRoot;

        var possiblePaths = new[]
        {
            Path.Combine(home, "tartube-data", "tartube.db"),
            Path.Combine(home, ".tartube", "tartube.db"),
            Path.Combine(documents, "tartube-data", "tartube.db"),
            Path.Combine(documents, "Tartube", "tartube.db"),
            // Windows-specific paths
            Path.Combine(AppPaths.LocalRoot, "tartube", "tartube.db"),
            // Mac-specific paths
            Path.Combine(home, "Library", "Application Support", "tartube", "tartube.db"),
        };

        // The data folder Tartube's own settings point at comes first: it is the one Tartube really uses
        var dataDirectory = TartubeLocator.FindDataDirectory();
        var fromSettings = dataDirectory == null ? Array.Empty<string>() : [Path.Combine(dataDirectory, "tartube.db")];

        foreach (var path in fromSettings.Concat(possiblePaths))
        {
            if (File.Exists(path))
            {
                _logger?.LogInformation("Auto-detected Tartube database at: {Path}", path);
                return path;
            }
        }

        _logger?.LogInformation("No Tartube database found in common locations");
        return null;
    }

    /// <summary>
    /// Get preview statistics without importing
    /// </summary>
    public async Task<ImportResult<ImportStatistics>> GetPreviewAsync(
        string filePath,
        ImportOptions options)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path cannot be empty", nameof(filePath));

        if (!File.Exists(filePath))
            throw new FileNotFoundException($"File not found: {filePath}", filePath);

        string jsonPath = filePath;
        bool isTempFile = false;

        try
        {
            // Convert if needed
            if (IsTartubePickleDatabase(filePath))
            {
                _logger?.LogInformation("Converting database for preview");
                jsonPath = await ConvertTartubeDbToJsonAsync(filePath);
                isTempFile = true;
            }

            // Load and validate
            var loadResult = await _importService.LoadExportAsync(jsonPath);
            if (!loadResult.Success)
            {
                return new ImportResult<ImportStatistics>
                {
                    Success = false,
                    ErrorMessage = loadResult.ErrorMessage
                };
            }

            // Get statistics
            var stats = await _importService.GetStatisticsAsync(loadResult.Data!, options);

            return new ImportResult<ImportStatistics>
            {
                Success = true,
                Data = stats
            };
        }
        finally
        {
            if (isTempFile)
                DeleteConverted(jsonPath);
        }
    }
}
