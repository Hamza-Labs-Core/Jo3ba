using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core;
using Avalonia.Data.Core.Plugins;
using System;
using System.Linq;
using System.Net.Http;
using Avalonia.Markup.Xaml;
using MakeItOffline.Avalonia.Automation;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Avalonia.Services.Proton;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;

namespace MakeItOffline.Avalonia;

public partial class App : Application
{
    public static ServiceProvider? ServiceProvider { get; private set; }

    private AutomationServer? _automationServer;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Behaviors.CopyMenu.Register();
        Behaviors.NumberBoxFormat.Register();
        Behaviors.ClosedWindowRelease.Register();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Behaviors.LanguageLayout.Register(desktop);
            // Avoid duplicate validations from both Avalonia and the CommunityToolkit.
            // More info: https://docs.avaloniaui.net/docs/guides/development-guides/data-validation#manage-validationplugins
            DisableAvaloniaDataAnnotationValidation();

            // Configure DI container
            ServiceProvider = ConfigureServices();
            // The windows load web pictures through the proxy of Settings too
            SettingsProxyHandler.UseForWindows(WebPictureHandler(ServiceProvider, followRedirects: true));
            var localization = ServiceProvider.GetRequiredService<ILocalizationService>();
            Resources.MergedDictionaries.Add(localization.Resources);
            Loc.Use(localization);

            // Load saved theme before showing any windows
            LoadSavedTheme();

            // Show splash screen and initialize app
            ShowSplashAndInitializeAsync(desktop);

            // Register shutdown handler for graceful cleanup
            desktop.ShutdownRequested += OnShutdownRequested;

            // Log application start
            Log.Information("Application initialized successfully. Showing splash screen.");
        }

        else
        {
            // Headless hosts load views without the desktop service provider.
            Resources.MergedDictionaries.Add(new LocalizationService(new Models.AppSettings(), new LoggerService()).Resources);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async void ShowSplashAndInitializeAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            // Create and show splash screen
            var splashViewModel = new SplashViewModel();
            var splashWindow = new SplashWindow(splashViewModel);

            // Show splash window
            splashWindow.Show();
            UiFreezeWatch.Start();

            // Notifications that are sent while starting are shown once the main window is open
            var notificationHostViewModel = ServiceProvider!.GetService<NotificationHostViewModel>();

            // Create initialization service and run initialization
            var initService = new InitializationService(splashViewModel, ServiceProvider!);
            await initService.InitializeAsync();

            // Create main window
            var services = ServiceProvider!;
            var mainWindow = services.GetRequiredService<MainWindow>();
            desktop.MainWindow = mainWindow;

            if (mainWindow.DataContext is MainWindowViewModel mainViewModel)
            {
                mainViewModel.InitializeLocalization(services.GetRequiredService<ILocalizationService>());
                mainViewModel.InitializeThemeService(services.GetRequiredService<IThemeService>());

                // Initialize notification host
                if (notificationHostViewModel != null)
                {
                    mainViewModel.NotificationHostViewModel = notificationHostViewModel;
                }
            }

            // Transition from splash to main window
            await splashWindow.TransitionToMainWindowAsync(mainWindow);
            StartTrayAndAlerts();
            UiFreezeWatch.Activity = "Running";

            // The window is up: an update that started this Jo3ba is done
            UpdateHealth.ReportHealthy();

            // The login entry names the program that runs now (Jo3ba, after the rename) and no older one; once that is
            // checked, the program from before the rename is removed from the install folder. On a start by the
            // updater, this waits until the update is done, then does it in this session, so the next login starts
            // Jo3ba and not the old program
            var startWithSystem = mainWindow.DataContext is MainWindowViewModel { Settings.Window.StartWithSystem: true };
            _ = System.Threading.Tasks.Task.Run(() => StartupRegistrationService.CompleteRenameAsync(startWithSystem));

            // From now on the command line can control the windows
            var driver = new UiDriver(desktop, ServiceProvider!);
            _automationServer = new AutomationServer(AutomationChannel.GetName(AppPaths.LocalRoot), driver.ExecuteAsync);
            _automationServer.Start();

            // Check if we should show welcome screen (first run)
            await CheckAndShowWelcomeScreenAsync();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Fatal error during application initialization");

            // Show error and exit
            var errorViewModel = new ViewModels.ErrorDialogViewModel(
                Loc.T("ErrorDialog.InitializationFailed"),
                Loc.T("ErrorDialog.TheApplicationFailedToInitialize"),
                Loc.T("ErrorDialog.CopyTheLogOrOpen"),
                ex.ToString());

            var errorDialog = new Views.ErrorDialog(errorViewModel);
            if (desktop.MainWindow is { IsVisible: true } owner)
            {
                await errorDialog.ShowDialog(owner);
            }
            else
            {
                // It failed before the main window was open: a dialog without an owner would throw and show nothing
                var closed = new System.Threading.Tasks.TaskCompletionSource();
                errorDialog.Closed += (_, _) => closed.TrySetResult();
                errorDialog.Show();
                await closed.Task;
            }

            Environment.Exit(1);
        }
    }

    private Services.Tray.TrayIconController? _trayIcon;

    /// <summary>
    /// The tray icon (when Settings → Window says so), and notifications for finished and failed downloads and new
    /// videos. A click on an OS notification shows the window on its screen.
    /// </summary>
    private void StartTrayAndAlerts()
    {
        try
        {
            var services = ServiceProvider!;
            services.GetRequiredService<DownloadAlerts>();
            services.GetRequiredService<QuitWhenDone>();
            var host = services.GetRequiredService<ITrayHost>();
            services.GetRequiredService<Services.DesktopNotifications.DesktopNotificationGate>().Activated += screen => host.ShowWindow(screen);
            _trayIcon = new Services.Tray.TrayIconController(this, services.GetRequiredService<TrayViewModel>(),
                services.GetRequiredService<Models.AppSettings>());
        }
        catch (Exception ex)
        {
            // The app works without them
            Log.Error(ex, "Could not start the tray icon and notifications");
        }
    }

    private async System.Threading.Tasks.Task CheckAndShowWelcomeScreenAsync()
    {
        try
        {
            var settingsService = ServiceProvider?.GetService<SettingsService>();
            if (settingsService == null) return;

            var settings = settingsService.LoadSettings();

            // Show welcome screen if this is the first run
            if (!settings.HasShownWelcomeScreen)
            {
                Log.Information("First run detected, showing welcome screen");

                var logger = ServiceProvider?.GetService<ILogger<WelcomeViewModel>>();
                var welcomeViewModel = new WelcomeViewModel(settingsService, logger);
                var welcomeWindow = new WelcomeWindow(welcomeViewModel);

                // Handle welcome completed event
                welcomeViewModel.WelcomeCompleted += async (sender, args) =>
                {
                    welcomeWindow.Close();
                    try
                    {
                        var mainWindow = (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow as MainWindow;
                        if (args.ShowSetupWizard && mainWindow?.DataContext is ViewModels.MainWindowViewModel mainViewModel)
                        {
                            Log.Information("Welcome screen: opening Settings at Downloads to choose where downloads go");
                            mainViewModel.OpenSettingsAt(Models.SettingsSection.Downloads);
                        }

                        if (args.ImportTartubeData && mainWindow != null)
                        {
                            Log.Information("Welcome screen: opening the Tartube import");
                            await mainWindow.ShowImportWizardAsync();
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "Could not open what the welcome screen asked for");
                    }
                };

                welcomeWindow.Show();
                // Says whether yt-dlp and FFmpeg were found, and offers to install them when not (ST7)
                _ = welcomeViewModel.CheckToolsAsync();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error showing welcome screen");
        }
    }

    private static SettingsProxyHandler WebPictureHandler(IServiceProvider services, bool followRedirects) => new(
        () => services.GetRequiredService<Models.AppSettings>(),
        () => services.GetRequiredService<DownloadService>().ProxyRotator,
        proxy => SettingsProxyHandler.CreateHandler(proxy, followRedirects));

    private ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Configure logging
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddSerilog(Log.Logger, dispose: false);
        });

        // Load and register AppSettings (synchronous to avoid deadlock on startup)
        // The service and its settings object are shared, so that saved changes reach every service right away
        var settingsService = new SettingsService();
        services.AddSingleton(settingsService);
        services.AddSingleton<ISettingsService>(settingsService);
        services.AddSingleton(settingsService.Settings);
        services.AddSingleton<ILocalizationService, LocalizationService>();

        // Register DbContext Factory for thread-safe database access
        // Each repository creates its own short-lived DbContext per operation
        services.AddSingleton(sp => new DatabaseProfileService(AppPaths.DatabaseRegistryPath,
            AppPaths.DefaultDatabasePath, sp.GetRequiredService<ILoggerService>(),
            getSettings: () => sp.GetRequiredService<Models.AppSettings>(),
            saveSettings: settings => sp.GetRequiredService<ISettingsService>().SaveSettingsAsync(settings)));
        services.AddSingleton<IDatabaseProfileService>(sp => sp.GetRequiredService<DatabaseProfileService>());
        services.AddSingleton<IDbContextFactory<MakeItOfflineDbContext>>(sp => sp.GetRequiredService<DatabaseProfileService>());

        // Import services that inject a context directly also need a fresh context after a switch.
        services.AddTransient(sp => sp.GetRequiredService<IDbContextFactory<MakeItOfflineDbContext>>().CreateDbContext());

        // Register Repositories as Singleton (they use DbContextFactory internally)
        services.AddSingleton<IChannelRepository, ChannelRepository>();
        services.AddSingleton<IPlaylistRepository, PlaylistRepository>();
        services.AddSingleton<IVideoRepository, VideoRepository>();
        services.AddSingleton<IDownloadQueueRepository, DownloadQueueRepository>();
        services.AddSingleton<IScheduledDownloadRepository, ScheduledDownloadRepository>();
        services.AddSingleton<IDownloadRuleRepository, DownloadRuleRepository>();
        services.AddSingleton<IFolderRepository, FolderRepository>();
        services.AddSingleton<ITagRepository, TagRepository>();
        services.AddSingleton<SavedSearchService>(sp => new SavedSearchService(sp.GetRequiredService<IDbContextFactory<MakeItOfflineDbContext>>()));
        services.AddSingleton<IProfileRepository, ProfileRepository>();
        services.AddSingleton<ProfilesService>();
        services.AddSingleton<ISiteCredentialRepository, SiteCredentialRepository>();
        services.AddSingleton<ICollectionRepository, CollectionRepository>();
        services.AddScoped<IWatchHistoryRepository, WatchHistoryRepository>();
        services.AddSingleton<IVideoStateService, VideoStateService>();

        // Register Import Services
        services.AddTransient<TartubeDataMapper>();
        services.AddTransient<ITartubeImportService, TartubeImportService>();
        services.AddTransient<TartubeImportCoordinator>();

        // Register other services
        services.AddSingleton<ILoggerService, LoggerService>();
        services.AddTransient<DatabaseService>();
        services.AddSingleton<IBackupService>(sp => new BackupService(
            sp.GetRequiredService<Models.AppSettings>(), sp.GetRequiredService<ILoggerService>()));
        // Export Data / Import Data: one format with channel folders, extra addresses, library folders, rules and
        // schedules; never site logins
        services.AddSingleton<ILibraryExportService>(sp => new LibraryExportService(
            sp.GetRequiredService<IVideoRepository>(),
            sp.GetRequiredService<IChannelRepository>(),
            sp.GetRequiredService<IPlaylistRepository>(),
            sp.GetRequiredService<ITagRepository>(),
            sp.GetRequiredService<ICollectionRepository>(),
            sp.GetRequiredService<IProfileRepository>(),
            sp.GetRequiredService<Models.AppSettings>(),
            sp.GetRequiredService<ILoggerService>(),
            sp.GetRequiredService<IDbContextFactory<MakeItOfflineDbContext>>()));
        services.AddSingleton<IVpnServerRepository, VpnServerRepository>();
        services.AddSingleton<IVpnGatewayManager, VpnGatewayManager>();
        services.AddSingleton<IProtonVpnExportService, ProtonVpnExportService>();
        // Site logins (passwords in the OS secret store). DownloadService is built explicitly so that the login
        // service, the VPN manager, mirrors and the profiles all reach it.
        services.AddSingleton<IMirrorService>(sp => new MirrorService(
            sp.GetRequiredService<Models.AppSettings>(), sp.GetRequiredService<ILoggerService>()));
        services.AddSingleton<ICredentialService>(sp => new CredentialService(
            sp.GetRequiredService<ISiteCredentialRepository>(), sp.GetRequiredService<ILoggerService>()));
        services.AddSingleton(sp => new DownloadService(
            sp.GetRequiredService<Models.AppSettings>(),
            sp.GetRequiredService<IVideoRepository>(),
            sp.GetRequiredService<ILoggerService>(),
            sp.GetRequiredService<ICredentialService>(),
            sp.GetRequiredService<IVpnGatewayManager>(),
            sp.GetRequiredService<IProfileRepository>(),
            sp.GetRequiredService<IMirrorService>())
        {
            CutService = sp.GetRequiredService<IVideoCutService>(),
            OldCopies = new RedownloadKeeper(sp.GetRequiredService<IDbContextFactory<MakeItOfflineDbContext>>(),
                sp.GetRequiredService<IVideoRepository>(), sp.GetRequiredService<ILoggerService>(),
                () => DownloadService.AppDownloadFolder(sp.GetRequiredService<Models.AppSettings>()))
        });
        services.AddSingleton<IThemeService, ThemeService>();

        // The library's Temporary folder (Tartube: Temporary Videos), emptied when the app closes
        services.AddSingleton(sp => new TemporaryVideos(
            sp.GetRequiredService<IDbContextFactory<MakeItOfflineDbContext>>(),
            sp.GetRequiredService<ILoggerService>(),
            () => DownloadService.AppDownloadFolder(sp.GetRequiredService<Models.AppSettings>()),
            removeRow: id => sp.GetRequiredService<IVideoRepository>().DeleteAsync(id)));

        // Duplicate warnings in Add Download: the library (by address and video ID), the queue and channel addresses
        services.AddSingleton<IHashService, HashService>();
        services.AddSingleton(sp => new LibraryDuplicateFinder(
            sp.GetRequiredService<IDbContextFactory<MakeItOfflineDbContext>>(), sp.GetRequiredService<IHashService>(), sp.GetRequiredService<ILoggerService>(),
            RemovedVideoDownloads.LeaveAppQueueAsync,
            downloadFolder: () => DownloadService.AppDownloadFolder(sp.GetRequiredService<Models.AppSettings>())));
        services.AddSingleton<ISplitMediaTool>(sp => new FfmpegSplitMediaTool(sp.GetRequiredService<ILoggerService>()));
        services.AddSingleton<IHoverPreviewFrameExtractor>(sp => new FfmpegHoverPreviewFrameExtractor(
            sp.GetRequiredService<ISplitMediaTool>(),
            sp.GetRequiredService<ILoggerService>()));
        services.AddSingleton<IHoverPreviewService>(sp => new HoverPreviewService(
            sp.GetRequiredService<Models.AppSettings>(),
            sp.GetRequiredService<IHoverPreviewFrameExtractor>(),
            sp.GetRequiredService<ILoggerService>()));
        services.AddSingleton(sp => new SplitDownloadRepairService(
            sp.GetRequiredService<IDbContextFactory<MakeItOfflineDbContext>>(),
            sp.GetRequiredService<Models.AppSettings>(),
            sp.GetRequiredService<ILoggerService>(),
            sp.GetRequiredService<ISplitMediaTool>())
        {
            IsConverted = async file => (await sp.GetRequiredService<IConversionQueueService>().GetQueueStatusAsync()).Any(job =>
                job.Status is Models.ConversionStatus.Queued or Models.ConversionStatus.Converting && AppPaths.SameStoredPath(job.InputPath, file))
        });
        services.AddSingleton<IConversionService>(sp => new ConversionService(
            sp.GetRequiredService<Models.AppSettings>(),
            sp.GetRequiredService<IVideoRepository>(),
            sp.GetRequiredService<ILoggerService>()));
        services.AddSingleton<IConversionQueueService, ConversionQueueService>();
        services.AddSingleton<IDuplicateDetectionService>(sp => new DuplicateDetectionService(
            sp.GetRequiredService<IVideoRepository>(),
            sp.GetRequiredService<IHashService>(),
            sp.GetRequiredService<ILoggerService>(),
            sp.GetRequiredService<IDownloadQueueManager>(),
            sp.GetRequiredService<IChannelRepository>()));
        services.AddSingleton<IDownloadThrottleService, DownloadThrottleService>();
        services.AddSingleton<IBatchImportService, BatchImportService>();
        services.AddSingleton<IStorageService, StorageService>();
        services.AddSingleton<IAutoDeleteService>(sp => new AutoDeleteService(
            sp.GetRequiredService<IDbContextFactory<MakeItOfflineDbContext>>(), () => sp.GetRequiredService<Models.AppSettings>()));

        // Register queue manager and subscription service with interfaces
        services.AddSingleton<IChannelAvatarService>(sp =>
            new ChannelAvatarService(new HttpClient(WebPictureHandler(sp, followRedirects: false)) { Timeout = TimeSpan.FromSeconds(20) },
                getVpnGateways: () => sp.GetRequiredService<Models.AppSettings>().VpnGateways));
        services.AddSingleton(sp =>
        {
            var queue = ActivatorUtilities.CreateInstance<DownloadQueueManager>(sp);
            DownloadSessionTracker.Current = queue.Sessions;
            return queue;
        });
        services.AddSingleton<IDownloadQueueManager>(sp => sp.GetRequiredService<DownloadQueueManager>());
        services.AddSingleton(sp =>
        {
            var subscriptions = ActivatorUtilities.CreateInstance<SubscriptionService>(sp);
            subscriptions.ProxyRotator = sp.GetRequiredService<DownloadService>().ProxyRotator;
            subscriptions.Leftovers = sp.GetRequiredService<SplitDownloadRepairService>();
            subscriptions.RemoveEndedDownload = async url =>
            {
                var queue = sp.GetRequiredService<DownloadQueueManager>();
                await queue.QueueLoaded;
                await queue.RemoveEndedAsync(url);
            };
            return subscriptions;
        });
        services.AddSingleton<ISubscriptionService>(sp => sp.GetRequiredService<SubscriptionService>());

        // Register clipboard monitoring service
        services.AddSingleton<Models.ClipboardMonitorSettings>(sp =>
        {
            var settings = sp.GetRequiredService<Models.AppSettings>();
            return settings.ClipboardMonitor ?? new Models.ClipboardMonitorSettings();
        });
        services.AddSingleton<IClipboardMonitorService, ClipboardMonitorService>();

        // Register background/scheduler services
        services.AddSingleton<BackgroundPollingService>();
        services.AddSingleton<AutoDownloadService>();
        services.AddSingleton<ILivestreamRecorder, LivestreamRecorder>();
        services.AddSingleton<ILivestreamAlarm, LivestreamAlarm>();
        services.AddSingleton<LivestreamBrowser>();
        services.AddSingleton<ILivestreamMonitorService, LivestreamMonitorService>();
        services.AddSingleton<IDownloadHistoryService, DownloadHistoryService>();
        services.AddSingleton<IMetadataRefreshService, MetadataRefreshService>();
        services.AddSingleton<CommentSearchIndex>();
        services.AddSingleton(sp => new LibraryTidyService(sp.GetRequiredService<IDbContextFactory<MakeItOfflineDbContext>>(),
            sp.GetRequiredService<Models.AppSettings>()));
        services.AddSingleton<IVideoCommentsService>(sp => new VideoCommentsService(sp.GetRequiredService<IVideoRepository>(),
            sp.GetRequiredService<DownloadService>(), sp.GetRequiredService<Models.AppSettings>())
        {
            SearchIndex = sp.GetRequiredService<CommentSearchIndex>()
        });
        services.AddSingleton<IVideoCutService>(sp => new VideoCutService(sp.GetRequiredService<IDbContextFactory<MakeItOfflineDbContext>>(),
            sp.GetRequiredService<Models.AppSettings>(), sp.GetRequiredService<ISplitMediaTool>()));
        services.AddSingleton<IDownloadRuleService, DownloadRuleService>();
        services.AddSingleton<IChannelCheckRunner>(sp => new ChannelCheckRunner(sp.GetRequiredService<ISubscriptionService>(),
            sp.GetService<IDownloadRuleService>(), sp.GetService<IDownloadQueueManager>(), sp.GetService<Models.AppSettings>()));
        services.AddSingleton<SchedulerService>();
        services.AddSingleton<BackgroundJobService>();

        // Register notification and update services. One place raises a notification: an in-app toast and, when
        // Settings → Notifications allow it, an OS notification.
        services.AddSingleton(sp => new Services.DesktopNotifications.DesktopNotificationGate(
            () => sp.GetRequiredService<Models.AppSettings>(), Services.DesktopNotifications.DesktopNotifiers.CreateDefault())
        {
            IsInForeground = () => MainWindow.IsInForeground
        });
        services.AddSingleton<INotificationService>(sp => new NotificationService(sp.GetRequiredService<Services.DesktopNotifications.DesktopNotificationGate>()));
        services.AddSingleton<DownloadAlerts>();
        // Quits the app when the downloads are done, when Settings → Downloads or a schedule says so
        services.AddSingleton(sp => new QuitWhenDone(sp.GetRequiredService<IDownloadQueueManager>(),
            sp.GetRequiredService<Models.AppSettings>(), sp.GetService<INotificationService>()));

        // The tray icon and its menu
        services.AddSingleton<ITrayHost, Services.Tray.AppTrayHost>();
        services.AddSingleton<TrayViewModel>();
        services.AddSingleton<IUpdateService, UpdateService>();
        services.AddSingleton<IAppUpdateService, AppUpdateService>();
        services.AddSingleton<IProxyTestService, ProxyTestService>();
        services.AddScoped<IVideoPlayerService, VideoPlayerService>();
        services.AddSingleton<NotificationHostViewModel>();

        // Register ViewModels
        services.AddTransient<MainWindowViewModel>();
        services.AddTransient<ScheduledDownloadViewModel>();
        services.AddTransient<DownloadRulesViewModel>();
        services.AddTransient<ImportWizardViewModel>();
        services.AddTransient<ClipboardNotificationViewModel>();

        // Register Views
        services.AddTransient<MainWindow>();

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Handle application shutdown - cleanup resources and stop background services
    /// </summary>
    private void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        try
        {
            Log.Information("Application shutdown requested, cleaning up resources...");

            _automationServer?.Dispose();
            _automationServer = null;
            _trayIcon?.Dispose();
            _trayIcon = null;

            // yt-dlp is a program of its own and would go on. This waits, because nothing runs after the windows are closed.
            var queueManager = ServiceProvider?.GetService<IDownloadQueueManager>();
            if (queueManager != null)
            {
                System.Threading.Tasks.Task.Run(queueManager.ShutdownAsync).Wait(TimeSpan.FromSeconds(5));
                Log.Information("Downloads stopped");
            }

            // After the downloads stopped, so no download is still writing into the Temporary folder
            EmptyTemporaryFolder();

            // Stop background services gracefully
            var pollingService = ServiceProvider?.GetService<BackgroundPollingService>();
            if (pollingService != null)
            {
                pollingService.Stop();
                Log.Information("BackgroundPollingService stopped");
            }

            ServiceProvider?.GetService<ILivestreamMonitorService>()?.Stop();

            var schedulerService = ServiceProvider?.GetService<SchedulerService>();
            if (schedulerService != null)
            {
                // Waited for here: after an await the app would go on closing, and leave the VPN tunnels running. A
                // schedule in the middle of a long check is not waited for.
                var stopped = System.Threading.Tasks.Task.Run(() => schedulerService.StopAsync()).Wait(TimeSpan.FromSeconds(2));
                Log.Information(stopped ? "SchedulerService stopped" : "SchedulerService is still running a schedule; closing anyway");
            }

            var clipboardService = ServiceProvider?.GetService<IClipboardMonitorService>();
            if (clipboardService != null)
            {
                clipboardService.StopMonitoring();
                Log.Information("ClipboardMonitorService stopped");
            }

            // Files that got their new name need the library to follow
            if (!Data.LibraryFileMoves.Finish(TimeSpan.FromSeconds(10)))
                Log.Warning("Files are still being renamed; closing anyway");

            // Dispose service provider
            ServiceProvider?.Dispose();
            ServiceProvider = null;

            Log.Information("Application shutdown completed successfully");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error during application shutdown");
        }
    }

    /// <summary>
    /// Empties the library's Temporary folder (Settings → Library &amp; storage, on by default). Waits at most 30 seconds:
    /// what is left is emptied the next time the app closes.
    /// </summary>
    private static void EmptyTemporaryFolder()
    {
        try
        {
            var settings = ServiceProvider?.GetService<Models.AppSettings>();
            var temporary = ServiceProvider?.GetService<TemporaryVideos>();
            if (settings == null || temporary == null)
                return;
            if (!settings.EmptyTemporaryOnExit)
            {
                Log.Information("The Temporary folder is kept: emptying it when Jo3ba closes is off in Settings");
                if (temporary.ShouldOpenOnExit(settings))
                    FolderOpener.Open(temporary.Folder);
                return;
            }

            var emptying = System.Threading.Tasks.Task.Run(() => temporary.EmptyAsync());
            if (!emptying.Wait(TimeSpan.FromSeconds(30)))
                Log.Warning("Emptying the Temporary folder took longer than 30 seconds; the rest goes next time");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not empty the Temporary folder");
        }
    }

    private void LoadSavedTheme()
    {
        try
        {
            var themeService = ServiceProvider?.GetService<IThemeService>();
            var settingsService = ServiceProvider?.GetService<SettingsService>();

            if (themeService != null && settingsService != null)
            {
                var savedTheme = settingsService.Settings.Theme;
                if (!string.IsNullOrWhiteSpace(savedTheme))
                {
                    Log.Information("Loading saved theme: {ThemeName}", savedTheme);
                    themeService.SetTheme(savedTheme);
                }
                else
                {
                    Log.Information("No saved theme found, using default (ClassicDark)");
                    themeService.SetTheme("ClassicDark");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to load saved theme, falling back to default");
        }
    }

    private void DisableAvaloniaDataAnnotationValidation()
    {
        // Get an array of plugins to remove
        var dataValidationPluginsToRemove =
            BindingPlugins.DataValidators.OfType<DataAnnotationsValidationPlugin>().ToArray();

        // remove each entry found
        foreach (var plugin in dataValidationPluginsToRemove)
        {
            BindingPlugins.DataValidators.Remove(plugin);
        }
    }
}
