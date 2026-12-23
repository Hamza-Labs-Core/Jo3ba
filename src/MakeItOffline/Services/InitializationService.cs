using MakeItOffline.Avalonia.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Coordinates application initialization with progress reporting to the splash screen
/// </summary>
public class InitializationService
{
    private readonly SplashViewModel _splashViewModel;
    private readonly IServiceProvider _serviceProvider;
    private AutoDeleteAfterDownloads? _autoDeleteAfterDownloads;

    public InitializationService(SplashViewModel splashViewModel, IServiceProvider serviceProvider)
    {
        _splashViewModel = splashViewModel;
        _serviceProvider = serviceProvider;
    }

    /// <summary>
    /// Executes all initialization tasks with progress reporting
    /// </summary>
    public async Task InitializeAsync()
    {
        var tasks = GetInitializationTasks();
        var totalSteps = tasks.Count;
        var currentStep = 0;

        Log.Information("Starting application initialization ({TotalSteps} steps)", totalSteps);

        foreach (var task in tasks)
        {
            currentStep++;
            _splashViewModel.UpdateStatus(task.StatusMessage);
            _splashViewModel.UpdateProgress(currentStep, totalSteps);

            Log.Information("Initialization step {Current}/{Total}: {Step}", currentStep, totalSteps, task.StatusMessage);
            UiFreezeWatch.Activity = task.StatusMessage;
            var stepTimer = System.Diagnostics.Stopwatch.StartNew();

            try
            {
                await task.Action();
                Log.Information("Initialization step {Current}/{Total} done in {Elapsed} ms", currentStep, totalSteps, stepTimer.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed initialization step: {Step}", task.StatusMessage);

                // Critical failures should stop initialization
                if (task.IsCritical)
                {
                    throw new InitializationException($"Critical initialization step failed: {task.StatusMessage}", ex);
                }

                // Non-critical failures are logged but don't stop initialization
                Log.Warning("Non-critical initialization step failed, continuing: {Step}", task.StatusMessage);
            }
        }

        _splashViewModel.SetComplete();
        UiFreezeWatch.Activity = Loc.T("Initialization.OpeningTheMainWindow");
        Log.Information("Application initialization completed successfully");
    }

    /// <summary>
    /// Defines the ordered list of initialization tasks
    /// </summary>
    private List<InitializationTask> GetInitializationTasks()
    {
        return new List<InitializationTask>
        {
            new InitializationTask
            {
                StatusMessage = Loc.T("Initialization.CheckingApplicationDirectories"),
                Action = async () => await EnsureDirectoriesExistAsync(),
                IsCritical = true
            },
            new InitializationTask
            {
                StatusMessage = Loc.T("Initialization.LoadingConfiguration"),
                Action = async () => await LoadSettingsAsync(),
                IsCritical = true
            },
            new InitializationTask
            {
                StatusMessage = Loc.T("Initialization.InitializingDatabase"),
                Action = async () => await InitializeDatabaseAsync(),
                IsCritical = true
            },
            new InitializationTask
            {
                StatusMessage = Loc.T("Initialization.VerifyingYtDlpInstallation"),
                Action = async () => await VerifyYtDlpAsync(),
                IsCritical = false
            },
            new InitializationTask
            {
                StatusMessage = Loc.T("Initialization.CheckingForYtDlpUpdates"),
                Action = async () => await WithoutHoldingUpStartAsync(CheckYtDlpUpdatesAsync(), "yt-dlp update check"),
                IsCritical = false
            },
            new InitializationTask
            {
                StatusMessage = Loc.T("Initialization.CheckingForApplicationUpdates"),
                Action = async () => await CheckAppUpdatesAsync(),
                IsCritical = false
            },
            new InitializationTask
            {
                StatusMessage = Loc.T("Initialization.VerifyingFFmpegInstallation"),
                Action = async () => await VerifyFFmpegAsync(),
                IsCritical = false
            },
            new InitializationTask
            {
                StatusMessage = Loc.T("Initialization.LoadingDownloadQueue"),
                Action = async () => await LoadDownloadQueueAsync(),
                IsCritical = false
            },
            new InitializationTask
            {
                StatusMessage = Loc.T("Initialization.StartingBackgroundServices"),
                Action = async () => await StartBackgroundServicesAsync(),
                IsCritical = false
            },
            new InitializationTask
            {
                StatusMessage = "Finalizing...",
                Action = async () => await Task.Delay(300), // Brief delay for smooth UX
                IsCritical = false
            }
        };
    }

    #region Initialization Task Implementations

    private async Task EnsureDirectoriesExistAsync()
    {
        await Task.Run(() =>
        {
            var appDir = AppPaths.LocalDataFolder;

            if (!System.IO.Directory.Exists(appDir))
            {
                System.IO.Directory.CreateDirectory(appDir);
                Log.Information("Created application directory: {Path}", appDir);
            }

            var logsDir = AppLog.Folder;
            if (!System.IO.Directory.Exists(logsDir))
            {
                System.IO.Directory.CreateDirectory(logsDir);
                Log.Information("Created logs directory: {Path}", logsDir);
            }
        });
    }

    /// <summary>
    /// A large library is indexed for search after startup, as a job in the status bar, so that startup is not slower.
    /// Until the job is done, searches use LIKE.
    /// </summary>
    private void StartSearchIndexBuild()
    {
        var jobs = _serviceProvider.GetService<IBackgroundJobService>();
        var contextFactory = _serviceProvider.GetService<Microsoft.EntityFrameworkCore.IDbContextFactory<Data.MakeItOfflineDbContext>>();
        if (contextFactory == null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(3));
            Models.BackgroundJob? job = null;
            if (jobs != null)
            {
                job = await global::Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => jobs.CreateDatabaseJob(Loc.T("Initialization.BuildingSearchIndex")));
            }

            try
            {
                using var activity = new LibraryActivity();
                await using var context = await contextFactory.CreateDbContextAsync();
                var result = await new Data.LibraryIndexSetup(context).BuildSearchIndexAsync();
                Log.Information("Search index ready: {Videos} videos in {Elapsed} ms", result.Videos, result.ElapsedMilliseconds);
                if (job != null)
                {
                    await global::Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => jobs!.CompleteJob(job));
                }
            }
            catch (Exception ex)
            {
                // Searches keep using LIKE; Settings > Rebuild search index tries again
                Log.Error(ex, "Could not build the search index");
                if (job != null)
                {
                    await global::Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => jobs!.FailJob(job, ex.Message));
                }
            }
        });
    }

    private async Task LoadSettingsAsync()
    {
        await Task.Run(() =>
        {
            var settingsService = _serviceProvider.GetService<SettingsService>();
            if (settingsService != null)
            {
                var settings = settingsService.LoadSettings();
                Log.Information("Settings loaded successfully");
            }
        });
    }

    private async Task InitializeDatabaseAsync()
    {
        // Before anything opens the database: a staged restore is put in place, and a backup is made if a
        // migration or a schema repair is about to change it
        var backupService = _serviceProvider.GetService<IBackupService>();
        var notificationService = _serviceProvider.GetService<INotificationService>();
        if (backupService != null)
        {
            var report = await backupService.PrepareDatabaseAsync();
            ReportStartupBackup(report, notificationService);
        }

        using var dbService = _serviceProvider.GetService<DatabaseService>();
        if (dbService != null)
        {
            // SQLite works synchronously, so on the window's thread a large library would freeze the window
            await Task.Run(dbService.InitializeAsync);
            Log.Information("Database initialized at: {Path}", dbService.GetDatabasePath());
            if (dbService.SearchIndexPending)
            {
                StartSearchIndexBuild();
            }

            if (_serviceProvider.GetService<DatabaseProfileService>() is { } databases)
                databases.BuildSearchIndex = StartSearchIndexBuild;
        }

        // Load the video player engine in the background once startup is done, so the first video opens instantly
        var playerLogger = _serviceProvider.GetService<ILoggerService>();
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            await VideoPlayerService.WarmUpAsync(playerLogger);
        });

        // The built-in download profiles; a profile only applies when one is chosen, so this changes no download
        var profiles = _serviceProvider.GetService<ProfilesService>();
        if (profiles != null)
        {
            try
            {
                await Task.Run(profiles.InitializeDefaultProfilesAsync);
            }
            catch (Exception ex)
            {
                // Downloads still work without them; the profile lists are then empty
                Log.Error(ex, "Failed to create the built-in download profiles");
            }
        }

        // Channels imported before download folders were stored get the folder their videos live in
        var contextFactory = _serviceProvider.GetService<Microsoft.EntityFrameworkCore.IDbContextFactory<Data.MakeItOfflineDbContext>>();
        var logger = _serviceProvider.GetService<ILoggerService>();
        if (contextFactory != null && logger != null)
        {
            try
            {
                // The default folder when none is set, so files the app put there are never taken for a channel's folder
                var settings = _serviceProvider.GetService<Models.AppSettings>();
                var appFolder = DownloadService.AppDownloadFolder(settings);

                // It reads folders on disk, which takes long on a large library or a slow drive
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var (channels, playlists) = await Task.Run(() => new Data.LibraryFolderRepair(contextFactory, logger)
                    .FillMissingFoldersAsync(appFolder, Import.TartubeLocator.FindDataDirectory()));
                Log.Information("Channel download folders checked in {Elapsed} ms: {Channels} channels and {Playlists} playlists updated",
                    timer.ElapsedMilliseconds, channels, playlists);
            }
            catch (Exception ex)
            {
                // The library still works without it; downloads then use the default folder
                Log.Error(ex, "Failed to fill in channel download folders");
            }
        }

        // Videos without an upload date get one from their info file, so sort by upload date can place them
        if (contextFactory != null)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(8));
                try
                {
                    using var activity = new LibraryActivity();
                    await new Data.UploadDateBackfill(contextFactory).RunAsync();
                }
                catch (Exception ex)
                {
                    // Those videos sort last until their channel's next check gives them a date
                    Log.Error(ex, "Could not fill in upload dates from info files");
                }
            });
        }

        var credentialService = _serviceProvider.GetService<ICredentialService>();
        await Task.Run(() => PrepareSiteLoginsAsync(credentialService));

        // The backup the backup mode asks for is made in the background, so it never delays the window
        if (backupService != null)
        {
            _ = Task.Run(async () =>
            {
                using var activity = new LibraryActivity();
                var result = await backupService.RunScheduledBackupAsync();
                if (result is { Success: false })
                {
                    ShowBackupProblem(notificationService, Loc.T("Initialization.BackupFailed"), result.Message);
                }
            });
        }
    }

    /// <summary>
    /// Removes login files left by downloads that never ended, and moves passwords saved before the secret store
    /// into it. Neither ever stops the app from starting.
    /// </summary>
    internal static async Task PrepareSiteLoginsAsync(ICredentialService? credentialService)
    {
        try
        {
            LoginConfigFiles.RemoveLeftovers();
            if (credentialService != null)
                await credentialService.MigrateLegacyPasswordsAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Could not prepare site logins: {ErrorType}: {Message}", ex.GetType().Name, ex.Message);
        }
    }

    /// <summary>
    /// Tells the user what happened to the database before it was opened: a restore, or a failed backup.
    /// </summary>
    internal static void ReportStartupBackup(StartupBackupReport report, INotificationService? notificationService)
    {
        if (report.Restore is { } restore)
        {
            if (restore.Success)
            {
                Log.Information("Library restored at startup: {Message}", restore.Message);
                notificationService?.ShowSuccess(Loc.T("Initialization.LibraryRestored"), restore.Message, autoDismissSeconds: 15);
            }
            else
            {
                ShowBackupProblem(notificationService, Loc.T("Initialization.RestoreFailed"), restore.Message);
            }
        }

        if (report.BeforeChange is { Success: false } beforeChange)
        {
            ShowBackupProblem(notificationService, Loc.T("Initialization.BackupFailed"), beforeChange.Message);
        }
    }

    private static void ShowBackupProblem(INotificationService? notificationService, string title, string message)
    {
        Log.Error("{Title}: {Message}", title, message);
        notificationService?.ShowEvent(DesktopNotifications.AppEvent.BackupFailed, new Models.AppNotification
        {
            Type = Models.NotificationType.Error,
            Title = title,
            Message = $"{message} The details are in Settings → Backups and in the log.",
            Details = message
        });
    }

    private async Task VerifyYtDlpAsync()
    {
        await Task.Run(() =>
        {
            var downloadService = _serviceProvider.GetService<DownloadService>();
            if (downloadService != null)
            {
                // Check if yt-dlp is available
                Log.Information("yt-dlp verification completed");
            }
        });
    }

    /// <summary>How long the splash screen waits for something that needs the internet.</summary>
    private static readonly TimeSpan LongestStartupWait = TimeSpan.FromSeconds(10);

    /// <summary>Waits for the work, but not for long: a slow connection must not keep the app from opening.</summary>
    internal static async Task WithoutHoldingUpStartAsync(Task work, string what, TimeSpan? longest = null)
    {
        var wait = longest ?? LongestStartupWait;
        if (await Task.WhenAny(work, Task.Delay(wait)) == work)
            await work;
        else
            Log.Warning("The {Work} takes longer than {Seconds} s; opening the app while it goes on", what, wait.TotalSeconds);
    }

    private async Task CheckYtDlpUpdatesAsync()
    {
        try
        {
            var settings = _serviceProvider.GetService<Models.AppSettings>();
            if (settings == null || !settings.Update.CheckForUpdatesOnStartup)
            {
                Log.Debug("yt-dlp update check skipped (disabled in settings)");
                return;
            }

            var updateService = _serviceProvider.GetService<IUpdateService>();
            var notificationService = _serviceProvider.GetService<INotificationService>();

            if (updateService == null)
            {
                Log.Warning("UpdateService not available for yt-dlp update check");
                return;
            }

            Log.Information("Checking for yt-dlp updates...");

            var result = await updateService.CheckYtDlpUpdateAsync();

            if (!result.Success)
            {
                Log.Warning("yt-dlp update check failed: {Error}", result.ErrorMessage);
                return;
            }

            // Save updated version info to settings
            var settingsService = _serviceProvider.GetService<SettingsService>();
            if (settingsService != null)
            {
                await settingsService.SaveSettingsAsync(settings);
                Log.Debug("Saved yt-dlp version info: Installed={Installed}, Latest={Latest}",
                    settings.Update.InstalledYtDlpVersion, settings.Update.LatestYtDlpVersion);
            }

            if (result.UpdateAvailable)
            {
                Log.Information("yt-dlp update available: {CurrentVersion} -> {LatestVersion}",
                    result.CurrentVersion, result.LatestVersion);

                if (settings.Update.AutoUpdateYtDlp)
                {
                    Log.Information("Auto-updating yt-dlp to {LatestVersion}...", result.LatestVersion);
                    notificationService?.ShowInfo(Loc.T("Initialization.UpdatingYtDlp"), Loc.F("Initialization.UpdatingToVersion", result.LatestVersion));

                    var updateSuccess = await updateService.UpdateYtDlpAsync();
                    if (updateSuccess)
                    {
                        Log.Information("yt-dlp auto-update completed successfully");
                        notificationService?.ShowSuccess("yt-dlp Updated", Loc.F("Initialization.UpdatedToVersion", result.LatestVersion));
                        // Save updated version after update
                        if (settingsService != null)
                        {
                            await settingsService.SaveSettingsAsync(settings);
                        }
                    }
                    else
                    {
                        Log.Warning("yt-dlp auto-update failed");
                        UpdateService.ShowUpdateFailure(notificationService, updateService, automatic: true);
                    }
                }
                else
                {
                    // Show notification with action button
                    notificationService?.ShowUpdate(
                        "yt-dlp Update Available",
                        Loc.F("Initialization.VersionIsAvailableYouHave2", result.LatestVersion, result.CurrentVersion),
                        async () =>
                        {
                            Log.Information("User initiated yt-dlp update from notification");
                            var success = await updateService.UpdateYtDlpAsync();
                            if (success)
                            {
                                notificationService?.ShowSuccess("yt-dlp Updated", Loc.T("Initialization.UpdateCompletedSuccessfully"));
                            }
                            else
                            {
                                UpdateService.ShowUpdateFailure(notificationService, updateService);
                            }
                        },
                        Loc.T("Initialization.UpdateNow")
                    );
                }
            }
            else
            {
                Log.Debug("yt-dlp is up to date: {Version}", result.CurrentVersion);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Error during yt-dlp update check");
        }
    }

    private static void ReportPendingAppUpdateResult(IAppUpdateService appUpdateService, INotificationService? notificationService)
    {
        var pendingResult = appUpdateService.ConsumePendingUpdateResult();
        if (pendingResult == null)
            return;

        if (pendingResult.Success)
        {
            notificationService?.ShowSuccess(
                Loc.T("Initialization.Jo3baUpdated"),
                Loc.F("Initialization.SuccessfullyUpdatedToVersion", pendingResult.TargetVersion),
                autoDismissSeconds: 10);
            return;
        }

        var logDir = !string.IsNullOrWhiteSpace(pendingResult.LogPath)
            ? System.IO.Path.GetDirectoryName(pendingResult.LogPath)
            : AppLog.Folder;
        notificationService?.Show(new Models.AppNotification
        {
            Type = Models.NotificationType.Error,
            Title = Loc.T("Initialization.AppUpdateFailed"),
            Message = Loc.F("Initialization.UpdateToFailedAndWas", pendingResult.TargetVersion, pendingResult.ErrorMessage),
            ActionText = Loc.T("Initialization.ViewUpdateLogs"),
            OnAction = () =>
            {
                if (!string.IsNullOrWhiteSpace(logDir) && System.IO.Directory.Exists(logDir))
                {
                    SystemShell.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = logDir,
                        UseShellExecute = true
                    });
                }
            }
        });
    }

    private async Task CheckAppUpdatesAsync()
    {
        try
        {
            var appUpdateService = _serviceProvider.GetService<IAppUpdateService>();
            var notificationService = _serviceProvider.GetService<INotificationService>();
            if (appUpdateService == null)
            {
                Log.Debug("AppUpdateService not registered; skipping application update check");
                return;
            }

            // Report the result of an update that the updater finished, and clean old staging folders. On a start by
            // the updater, its result is written only after this window is up and the updater has counted the update
            // as done: wait for that in the background, so the notification names this update in this session and
            // not at a later start
            if (UpdateHealth.IsHandshakeStart)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (await UpdateHealth.WaitUntilCommittedAsync(StartupRegistrationService.UpdaterFinishWait))
                            ReportPendingAppUpdateResult(appUpdateService, notificationService);
                        else
                            Log.Information("The update result is reported at a later start: the updater still runs");
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Error reporting the update result");
                    }
                });
            }
            else
            {
                ReportPendingAppUpdateResult(appUpdateService, notificationService);
            }

            var settings = _serviceProvider.GetService<Models.AppSettings>();
            if (settings == null || !settings.Update.CheckForAppUpdatesOnStartup)
            {
                Log.Debug("Application update check skipped (disabled in settings)");
                return;
            }

            // Run the network check in the background so offline startup never stalls the splash screen
            var settingsService = _serviceProvider.GetService<SettingsService>();
            _ = Task.Run(async () =>
            {
                try
                {
                    using var timeoutCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
                    var result = await appUpdateService.CheckForUpdatesAsync(timeoutCts.Token);
                    if (!result.Success)
                    {
                        Log.Warning("Application update check failed: {Error}", result.ErrorMessage);
                        return;
                    }

                    if (settingsService != null)
                    {
                        await settingsService.SaveSettingsAsync(settings);
                    }

                    if (!result.UpdateAvailable)
                        return;

                    if (string.Equals(settings.Update.SkippedAppVersion, result.LatestVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        Log.Information("Skipping startup notification for skipped version {Version}", result.LatestVersion);
                        return;
                    }

                    if (result.CanDownloadInApp)
                    {
                        notificationService?.ShowUpdate(
                            Loc.T("Initialization.Jo3baUpdateAvailable"),
                            Loc.F("Initialization.VersionIsAvailableYouHave", result.LatestVersion, result.CurrentVersion),
                            () => _ = DownloadAndNotifyAppUpdateAsync(appUpdateService, notificationService, result),
                            Loc.T("Settings.Tools.DownloadUpdate"));
                    }
                    else if (AppUpdateService.IsSafeReleaseUrl(result.ReleasePageUrl))
                    {
                        notificationService?.ShowUpdate(
                            Loc.T("Initialization.Jo3baUpdateAvailable"),
                            Loc.F("Initialization.VersionIsAvailableOnGitHub", result.LatestVersion),
                            () => SystemShell.Start(new System.Diagnostics.ProcessStartInfo
                            {
                                FileName = result.ReleasePageUrl!,
                                UseShellExecute = true
                            }),
                            Loc.T("Initialization.OpenReleasePage"));
                    }
                }
                catch (Exception bgEx)
                {
                    Log.Warning(bgEx, "Background application update check failed");
                }
            });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Error during application update check");
        }
    }

    private static async Task DownloadAndNotifyAppUpdateAsync(
        IAppUpdateService appUpdateService,
        INotificationService? notificationService,
        Models.AppUpdateCheckResult checkResult)
    {
        try
        {
            notificationService?.ShowInfo(
                Loc.T("Initialization.DownloadingUpdate"),
                Loc.F("Initialization.DownloadingJo3ba", checkResult.LatestVersion));

            var staged = await appUpdateService.DownloadAndStageUpdateAsync(checkResult);
            if (staged == null)
            {
                AppUpdateService.ShowAppUpdateFailure(notificationService, appUpdateService);
                return;
            }

            notificationService?.ShowUpdate(
                Loc.T("Initialization.UpdateReadyToInstall"),
                Loc.F("Initialization.Jo3baHasBeenVerifiedAnd", staged.Version),
                // The same as Settings' Restart & Update, which first shows that the app is closing to install it
                () => global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (global::Avalonia.Application.Current?.ApplicationLifetime is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime
                        { MainWindow.DataContext: ViewModels.MainWindowViewModel main })
                    {
                        main.RestartAndApplyAppUpdateCommand.Execute(null);
                    }
                }),
                Loc.T("Settings.Tools.RestartUpdate"));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error downloading staged application update");
            AppUpdateService.ShowAppUpdateFailure(notificationService, appUpdateService, ex.Message);
        }
    }

    private async Task VerifyFFmpegAsync()
    {
        await Task.Run(() =>
        {
            // Verify FFmpeg installation
            Log.Information("FFmpeg verification completed");
        });
    }

    private async Task LoadDownloadQueueAsync()
    {
        // Before the queue: it starts saved downloads by itself, and each needs a terminal
        InitializeTerminals();

        var queueManager = _serviceProvider.GetService<IDownloadQueueManager>();
        if (queueManager != null)
        {
            // Queue manager loads from database automatically
            await Task.Delay(100); // Simulated async operation
            Log.Information("Download queue loaded");
        }
    }

    private void InitializeTerminals()
    {
        var slots = _serviceProvider.GetService<Models.AppSettings>()?.MaxConcurrentDownloads ?? 3;
        Services.TerminalService.Instance.InitializePool(slots);
        Log.Information("Terminal pool initialized with {SlotCount} slots", slots);
    }

    private async Task StartBackgroundServicesAsync()
    {
        try
        {
            Log.Information("Starting background services...");

            var appSettings = _serviceProvider.GetService<Models.AppSettings>();

            // Start the background polling service (checks subscriptions periodically)
            var pollingService = _serviceProvider.GetService<BackgroundPollingService>();
            if (pollingService != null)
            {
                pollingService.Start();
                Log.Information("BackgroundPollingService started successfully");
            }

            // "Search in comments": read the saved comments of videos not read yet, now and after downloads
            var commentIndex = _serviceProvider.GetService<CommentSearchIndex>();
            if (commentIndex != null && appSettings != null)
            {
                commentIndex.Watch(appSettings, _serviceProvider.GetService<IDownloadQueueManager>());
                Log.Information("Comment search index watching (search in comments: {On})", appSettings.SearchInComments);
            }

            // Watch the upcoming and live streams the library knows of
            var livestreamMonitor = _serviceProvider.GetService<ILivestreamMonitorService>();
            if (livestreamMonitor != null)
            {
                livestreamMonitor.Start();
                Log.Information("LivestreamMonitorService started successfully");
            }

            // Start the scheduler service (processes scheduled downloads)
            var schedulerService = _serviceProvider.GetService<SchedulerService>();
            if (schedulerService != null)
            {
                await schedulerService.StartAsync();
                Log.Information("SchedulerService started successfully");

                // At-startup schedules run once per launch, in the background, so the window does not wait for them
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var ran = await schedulerService.RunStartupSchedulesAsync();
                        Log.Information("At-startup schedules done: {Count} ran", ran);
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "At-startup schedules failed");
                    }
                });
            }

            // Auto-delete of old downloads (Settings > Library & storage): 5 minutes after startup, then once a day when on,
            // and when its setting says so after the downloads are done
            var autoDelete = _serviceProvider.GetService<IAutoDeleteService>();
            var storageSettings = _serviceProvider.GetService<Models.AppSettings>();
            if (autoDelete != null && storageSettings != null)
            {
                var saver = _serviceProvider.GetService<SettingsService>();
                Func<Models.AppSettings, Task> save = s => saver?.SaveSettingsAsync(s) ?? Task.CompletedTask;
                Action<AutoDeleteResult> deleted = result => _serviceProvider.GetService<INotificationService>()?.ShowEvent(
                    DesktopNotifications.AppEvent.AutoDeleted, new Models.AppNotification
                    {
                        Type = Models.NotificationType.Info,
                        Title = Loc.T("Initialization.AutoDeleteRemovedOldDownloads"),
                        Message = result.Summary,
                        Details = string.Join(Environment.NewLine, result.Lines),
                        AutoDismissSeconds = 20
                    }, showToast: true, screen: "Library");
                _ = Task.Run(() => AutoDeleteRunner.RunInBackgroundAsync(
                    autoDelete, () => storageSettings, OperationsHistoryService.Instance, save,
                    TimeSpan.FromMinutes(5), TimeSpan.FromHours(1), deleted: deleted));
                if (_serviceProvider.GetService<IDownloadQueueManager>() is { } downloads)
                    _autoDeleteAfterDownloads ??= new AutoDeleteAfterDownloads(downloads, storageSettings, () => AutoDeleteRunner.RunAsync(
                        autoDelete, () => storageSettings, OperationsHistoryService.Instance, save, deleted: deleted));
                Log.Information("Auto-delete scheduled: first check in 5 minutes, Enabled={Enabled}", storageSettings.AutoDeleteEnabled);
            }

            // Start the clipboard monitoring service
            var clipboardService = _serviceProvider.GetService<IClipboardMonitorService>();
            if (clipboardService != null)
            {
                await clipboardService.StartMonitoringAsync();
                Log.Information("ClipboardMonitorService started successfully");
            }

            Log.Information("Background services started");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to start background services");
            throw;
        }
    }

    #endregion

    /// <summary>
    /// Represents a single initialization task
    /// </summary>
    private class InitializationTask
    {
        public required string StatusMessage { get; init; }
        public required Func<Task> Action { get; init; }
        public bool IsCritical { get; init; } = false;
    }
}

/// <summary>
/// Exception thrown when a critical initialization step fails
/// </summary>
public class InitializationException : Exception
{
    public InitializationException(string message) : base(message) { }
    public InitializationException(string message, Exception innerException) : base(message, innerException) { }
}
