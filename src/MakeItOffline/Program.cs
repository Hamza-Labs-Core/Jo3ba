using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Headless;
using MakeItOffline.Avalonia.Models;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.Splunk;

namespace MakeItOffline.Avalonia;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // Ensure Python / yt-dlp child processes always emit UTF-8 (fixes non-ASCII filenames on Windows)
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PYTHONUTF8")))
        {
            Environment.SetEnvironmentVariable("PYTHONUTF8", "1");
        }

        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PYTHONIOENCODING")))
        {
            Environment.SetEnvironmentVariable("PYTHONIOENCODING", "utf-8");
        }

        // Handle self-update apply mode before starting Serilog/Avalonia so the updater does not lock app log files
        if (args.Length > 0 && args[0] == "--apply-update")
        {
            if (Services.AppUpdateApplyOptions.TryParse(args, out var applyOptions) && applyOptions != null)
            {
                // Held for the whole run: a Jo3ba started meanwhile changes nothing the previous version needs
                Services.UpdateHealth.BeginUpdaterRun(Services.AppPaths.LocalRoot);
                int exitCode;
                try
                {
                    exitCode = Services.AppUpdateApplier.ApplyAsync(applyOptions).GetAwaiter().GetResult();
                }
                finally
                {
                    Services.UpdateHealth.EndUpdaterRun();
                }

                Environment.Exit(exitCode);
            }
            Environment.Exit(2);
        }

        // After a restart (e.g. to restore a backup), the previous instance must have closed the database first.
        // Before Serilog, so the two instances never write the same log file at once.
        args = Services.AppRestart.WaitForPreviousInstance(args);

        // Started by the updater: it reports the update as done once this start is healthy
        args = Services.UpdateHealth.TakeArguments(args, out var updaterPid);

        // Rename the data folders of an install from before the rename to Jo3ba, or decide to keep using the old
        // ones, for the whole install. Before Serilog and anything else that opens a file in them.
        // Never while an update can still be rolled back: the previous version only knows the old folders.
        var dataFolders = Services.DataFolderRename.RunForCurrentUser(updaterPid);

        // The app from before the rename still uses the data, or the folders are half moved: starting now would use
        // folders another program writes to. Say what to do and stop, before a log file is opened in them.
        if (dataFolders.Blocked)
        {
            Services.StartupBlockedMessage.Show(dataFolders.BlockedMessage!, args.Contains("--headless"));
            Environment.Exit(3);
        }

        // Initialize Serilog BEFORE anything else
        ConfigureSerilog();
        var unexpectedErrors = new Services.GlobalExceptionHandler(Services.LoggerService.ForContext<Services.GlobalExceptionHandler>());
        unexpectedErrors.Register();
        Log.Information("Data folders: {Layout} ({Folder})", dataFolders.Layout, Services.AppPaths.LocalDataFolder);
        foreach (var (warning, text) in dataFolders.Steps)
        {
            Log.Write(warning ? LogEventLevel.Warning : LogEventLevel.Information, "Data folders: {Step}", text);
        }

        try
        {
            // Check for diagnostics mode
            if (args.Length > 0 && args[0] == "--diagnose")
            {
                RunDiagnostics(args).Wait();
                return;
            }

            // Check for file scan mode
            if (args.Length > 0 && args[0] == "--scan")
            {
                RunFileScanner(args).Wait();
                return;
            }

            var isHeadless = args.Contains("--headless");
            Log.Information("Starting Jo3ba application. Headless: {Headless}", isHeadless);
            (isHeadless ? BuildHeadlessApp() : BuildAvaloniaApp())
                .AfterSetup(_ => unexpectedErrors.WatchDispatcher(global::Avalonia.Threading.Dispatcher.UIThread))
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Application terminated unexpectedly");
        }
        finally
        {
            Services.DownloaderLog.Close();
            Log.CloseAndFlush();
        }
    }

    /// <summary>
    /// Run database diagnostics
    /// </summary>
    private static async System.Threading.Tasks.Task RunDiagnostics(string[] args)
    {
        Log.Information("Running database diagnostics...");
        Console.WriteLine("Jo3ba Database Diagnostics\n");

        var dbContext = new Data.MakeItOfflineDbContext();
        var diagnostics = new Tools.DatabaseDiagnostics(dbContext);

        await diagnostics.RunDiagnosticsAsync();

        // Check for --fix flag
        if (args.Length > 1 && args[1] == "--fix")
        {
            Console.WriteLine("\n\nApplying fixes...\n");
            await diagnostics.FixFileStatusesAsync(dryRun: false);
        }
        else
        {
            Console.WriteLine("\n\nTo apply fixes, run with: --diagnose --fix");
            await diagnostics.FixFileStatusesAsync(dryRun: true);
        }
    }

    /// <summary>
    /// Scan directory for video files and match them to database records
    /// Usage: --scan "C:\path\to\tartube\downloads" [--fix]
    /// </summary>
    private static async System.Threading.Tasks.Task RunFileScanner(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("Usage: Jo3ba --scan \"path\\to\\tartube\\downloads\" [--fix]");
            Console.WriteLine("\nScans the specified directory for video files and matches them to videos in the database.");
            Console.WriteLine("Use --fix flag to actually update the database (without it, runs in dry-run mode).");
            return;
        }

        string downloadsPath = args[1];
        bool applyFix = args.Length > 2 && args[2] == "--fix";

        Log.Information("Running file scanner on: {DownloadsPath}", downloadsPath);
        Console.WriteLine("Jo3ba File Scanner\n");

        var dbContext = new Data.MakeItOfflineDbContext();
        var diagnostics = new Tools.DatabaseDiagnostics(dbContext);

        await diagnostics.ScanAndMatchFilesAsync(downloadsPath, dryRun: !applyFix);

        if (!applyFix)
        {
            Console.WriteLine($"\n\nTo apply changes, run with: --scan \"{downloadsPath}\" --fix");
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>();

        // On Linux, use GTK file picker instead of DBus for better GVFS network location support
        if (OperatingSystem.IsLinux())
        {
            builder = builder
                .UsePlatformDetect() // Let Avalonia detect platform (X11/Wayland)
                .With(new X11PlatformOptions
                {
                    UseDBusFilePicker = false // Use GTK file picker for better network mount visibility
                });
        }
        else
        {
            builder = builder.UsePlatformDetect();
        }

        return builder
            .WithInterFont()
            .LogToTrace();
    }

    /// <summary>
    /// The complete application without visible windows, to be controlled by the command line.
    /// </summary>
    private static AppBuilder BuildHeadlessApp()
    {
        Services.SystemShell.IsSuppressed = true;

        return AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .LogToTrace();
    }

    /// <summary>
    /// Configure Serilog with file, console, and optionally Splunk sinks
    /// </summary>
    private const string FileTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] [{ThreadId}] {Message:lj}{NewLine}{Exception}";

    private static void ConfigureSerilog()
    {
        var logPath = GetLogPath();
        var logLevel = GetLogLevel();
        var splunkSettings = LoadSplunkSettings();

        var loggerConfig = new LoggerConfiguration()
            // The terminal "Library changes" shows what was done whatever Log detail says; the logs keep to it
            .MinimumLevel.Is(logLevel > LogEventLevel.Information ? LogEventLevel.Information : logLevel)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
            .MinimumLevel.Override("System", LogEventLevel.Warning)
            .Enrich.WithThreadId()
            .Enrich.WithMachineName()
            .Enrich.WithEnvironmentName()
            .Enrich.WithProperty("Application", "Jo3ba")
            .Enrich.WithProperty("Version", typeof(Program).Assembly.GetName().Version?.ToString() ?? "unknown")
            // File logging (always enabled)
            .WriteTo.File(
                path: Path.Combine(logPath, "jo3ba-.log"),
                restrictedToMinimumLevel: logLevel,
                rollingInterval: RollingInterval.Day,
                fileSizeLimitBytes: 10_485_760, // 10MB
                retainedFileCountLimit: 30,
                rollOnFileSizeLimit: true,
                shared: false, // Don't share log files (better performance)
                flushToDiskInterval: TimeSpan.FromSeconds(1),
                outputTemplate: FileTemplate
            )
            // The app log: the same events without addresses, titles, names or paths, so it can be shared
            .WriteTo.Sink(new Services.AppHealthLog(logPath, FileTemplate), restrictedToMinimumLevel: logLevel)
            // What was done to files and the library, for the Queue's terminal
            .WriteTo.Sink(new Services.LibraryChangesLog(line => Services.TerminalService.Instance.WriteLibraryChange(line)));

        // Console logging - useful when running from terminal
        // Even for WinExe apps, output goes to attached console if run from terminal
        loggerConfig = loggerConfig.WriteTo.Console(
            outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}",
            restrictedToMinimumLevel: logLevel > LogEventLevel.Warning ? logLevel : LogEventLevel.Warning // Only warnings and errors to console
        );

        // Splunk logging (if enabled and configured)
        if (splunkSettings?.Enabled == true && splunkSettings.IsValid())
        {
            try
            {
                var splunkMinLevel = ParseLogLevel(splunkSettings.MinimumLevel);

                loggerConfig = loggerConfig.WriteTo.EventCollector(
                    splunkHost: splunkSettings.Host,
                    eventCollectorToken: splunkSettings.Token,
                    index: splunkSettings.Index,
                    source: splunkSettings.Source,
                    sourceType: splunkSettings.SourceType,
                    restrictedToMinimumLevel: splunkMinLevel > logLevel ? splunkMinLevel : logLevel,
                    batchSizeLimit: splunkSettings.BatchSizeLimit,
                    batchIntervalInSeconds: splunkSettings.BatchIntervalSeconds,
                    messageHandler: splunkSettings.SkipCertificateValidation
                        ? new System.Net.Http.HttpClientHandler
                        {
                            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
                        }
                        : null
                );

                Log.Logger = loggerConfig.CreateLogger();
                Log.Information("Serilog configured with Splunk sink. Host: {SplunkHost}, Index: {SplunkIndex}",
                    splunkSettings.Host, splunkSettings.Index);
            }
            catch (Exception ex)
            {
                // If Splunk configuration fails, continue with file/console logging only
                Log.Logger = loggerConfig.CreateLogger();
                Log.Warning(ex, "Failed to configure Splunk logging. Continuing with file/console logging only.");
            }
        }
        else
        {
            Log.Logger = loggerConfig.CreateLogger();
            if (splunkSettings?.Enabled == true)
            {
                Log.Warning("Splunk logging is enabled but configuration is invalid. Using file/console logging only.");
            }
        }

        Log.Information("Serilog configured successfully. Log path: {LogPath}, Splunk enabled: {SplunkEnabled}",
            logPath, splunkSettings?.Enabled ?? false);
    }

    /// <summary>
    /// Get the log directory path (creates if doesn't exist)
    /// </summary>
    private static string GetLogPath()
    {
        var logPath = Services.AppLog.Folder;
        System.IO.Directory.CreateDirectory(logPath);
        return logPath;
    }

    /// <summary>
    /// How much to log: MAKEITOFFLINE_LOG_LEVEL when set, otherwise Settings → Advanced → Log detail
    /// </summary>
    private static LogEventLevel GetLogLevel()
    {
        var saved = Services.StartupSettings.Read(Services.StartupSettings.SettingsPath);
        return ParseLogLevel(Services.StartupSettings.LogLevel(
            Environment.GetEnvironmentVariable(Services.StartupSettings.LogLevelVariable), saved));
    }

    /// <summary>
    /// Parse log level string to LogEventLevel
    /// </summary>
    private static LogEventLevel ParseLogLevel(string logLevel)
    {
        return logLevel?.ToUpperInvariant() switch
        {
            "DEBUG" => LogEventLevel.Debug,
            "VERBOSE" => LogEventLevel.Verbose,
            "INFORMATION" => LogEventLevel.Information,
            "WARNING" => LogEventLevel.Warning,
            "ERROR" => LogEventLevel.Error,
            "FATAL" => LogEventLevel.Fatal,
            _ => LogEventLevel.Information
        };
    }

    /// <summary>
    /// Splunk as set in Settings → Advanced, or in the older appsettings.json, or in environment variables
    /// </summary>
    private static SplunkSettings? LoadSplunkSettings()
    {
        try
        {
            var saved = Services.StartupSettings.Read(Services.StartupSettings.SettingsPath);
            var legacy = Services.StartupSettings.Read(Services.StartupSettings.LegacySettingsPath);
            if (saved?.Splunk is not { Enabled: true } && legacy == null)
            {
                // Environment variables as fallback
                return Services.StartupSettings.SplunkFromEnvironment(Environment.GetEnvironmentVariable);
            }

            return Services.StartupSettings.Splunk(saved, legacy);
        }
        catch (Exception ex)
        {
            // If settings loading fails, log and continue without Splunk
            Console.WriteLine($"Warning: Failed to load Splunk settings: {ex.Message}");
            return null;
        }
    }
}
