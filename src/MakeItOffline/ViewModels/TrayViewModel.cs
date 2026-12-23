using System;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>What the tray menu does to the app's window and screens; the app's window in the app, a fake in tests.</summary>
public interface ITrayHost
{
    bool IsWindowVisible { get; }

    /// <summary>Shows and focuses the window, on a screen ("Queue", "Subscriptions") when given.</summary>
    void ShowWindow(string? screen = null);

    void HideWindow();

    /// <summary>Shows the window with the Add Download dialog open.</summary>
    void ShowAddDownload();

    /// <summary>Checks every subscription, each as its own operation, like Check All in Subscriptions.</summary>
    Task CheckAllSubscriptionsAsync();

    /// <summary>Checks every subscription, then queues every video of them that is not downloaded yet.</summary>
    Task DownloadAllSubscriptionsAsync();

    /// <summary>Stops the check of the subscriptions that is running, if any.</summary>
    void StopChecks();

    /// <summary>Quits the app the normal way (downloads stopped, then closed).</summary>
    void Quit();
}

/// <summary>
/// The tray icon: its tooltip ("3 downloading, 12 queued") and its menu. Also decides whether minimising or closing
/// the window keeps the app running in the tray, which only happens when there is a tray to come back from.
/// </summary>
public partial class TrayViewModel : ViewModelBase
{
    private readonly IDownloadQueueManager _queue;
    private readonly AppSettings _settings;
    private readonly ITrayHost _host;
    private readonly ILoggerService _logger;

    private readonly Services.DesktopNotifications.DesktopNotificationGate? _desktop;
    private readonly IDbContextFactory<MakeItOfflineDbContext>? _contextFactory;

    public TrayViewModel(IDownloadQueueManager queue, AppSettings settings, ITrayHost host,
        Services.DesktopNotifications.DesktopNotificationGate? desktop = null,
        IDbContextFactory<MakeItOfflineDbContext>? contextFactory = null)
    {
        _desktop = desktop;
        _contextFactory = contextFactory;
        _queue = queue;
        _settings = settings;
        _host = host;
        _logger = LoggerService.ForContext<TrayViewModel>();
        _queue.QueueItems.CollectionChanged += OnQueueChanged;
        foreach (var item in _queue.QueueItems)
            item.PropertyChanged += OnItemChanged;
        UpdateToolTip();
    }

    /// <summary>
    /// Whether there is a tray to hide the window to: the icon was created, or (with external programs suppressed,
    /// in tests) it would have been. Without one the window is never hidden.
    /// </summary>
    public static bool IsTrayAvailable { get; set; }

    [ObservableProperty]
    private string _toolTipText = "Jo3ba";

    /// <summary>The last OS notification (with external programs suppressed, the one that would have been shown).</summary>
    public string LastNotification => _desktop?.LastNotified is { } last ? $"{last.Title}: {last.Body}" : Loc.T("Tray.None");

    /// <summary>How many OS notifications have been shown since the app started.</summary>
    public int NotificationCount => _desktop?.SentCount ?? 0;

    /// <summary>Closing the window hides it to the tray (Close to tray on, and a tray to come back from).</summary>
    public bool ShouldHideOnClose => IsTrayAvailable && _settings.Window.ShowTrayIcon && _settings.Window.CloseToTray;

    /// <summary>Minimising the window hides it to the tray.</summary>
    public bool ShouldHideOnMinimize => IsTrayAvailable && _settings.Window.ShowTrayIcon && _settings.Window.MinimizeToTray;

    /// <summary>"Jo3ba — 3 downloading, 12 queued", or "no downloads".</summary>
    public static string DescribeQueue(int downloading, int queued)
    {
        if (downloading == 0 && queued == 0)
            return Loc.T("Tray.Jo3baNoDownloads");
        return Loc.F("Tray.Jo3baDownloadingQueued", downloading, queued);
    }

    private void UpdateToolTip()
    {
        try
        {
            var items = _queue.QueueItems.ToList();
            ToolTipText = DescribeQueue(
                items.Count(i => i.Status == DownloadStatus.Downloading),
                items.Count(i => i.Status == DownloadStatus.Queued));
        }
        catch (InvalidOperationException)
        {
            // Changed while read; the next change updates it
        }
    }

    private void OnQueueChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var item in e.OldItems?.OfType<DownloadItem>() ?? [])
            item.PropertyChanged -= OnItemChanged;
        foreach (var item in e.NewItems?.OfType<DownloadItem>() ?? [])
            item.PropertyChanged += OnItemChanged;
        UpdateToolTip();
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DownloadItem.Status))
            UpdateToolTip();
    }

    /// <summary>Clicking the icon, or Show/Hide window in its menu.</summary>
    [RelayCommand]
    private void ShowHideWindow()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TrayShowHide", Visible = _host.IsWindowVisible });
        if (_host.IsWindowVisible)
            _host.HideWindow();
        else
            _host.ShowWindow();
    }

    [RelayCommand]
    private void ShowWindow()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TrayShowWindow" });
        _host.ShowWindow();
    }

    [RelayCommand]
    private void AddDownload()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TrayAddDownload" });
        _host.ShowAddDownload();
    }

    [RelayCommand]
    private async Task PauseAllAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TrayPauseAll" });
        await _queue.PauseAllAsync();
    }

    [RelayCommand]
    private async Task ResumeAllAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TrayResumeAll" });
        await _queue.ResumeAllAsync();
    }

    [RelayCommand]
    private async Task CheckAllSubscriptionsAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TrayCheckAllSubscriptions" });
        await _host.CheckAllSubscriptionsAsync();
    }

    /// <summary>Download all (Tartube's tray menu): downloads held by Stop or Pause all go on too.</summary>
    [RelayCommand]
    private async Task DownloadAllAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TrayDownloadAll" });
        await _queue.ResumeAllAsync();
        await _host.DownloadAllSubscriptionsAsync();
    }

    /// <summary>Stop (Tartube's Stop current operation): ends the running check and holds the downloads.</summary>
    [RelayCommand]
    private async Task StopAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TrayStop" });
        _host.StopChecks();
        await _queue.PauseAllAsync();
    }

    [RelayCommand]
    private void OpenDownloadsFolder()
    {
        var appFolder = DownloadService.AppDownloadFolder(_settings);
        var folder = ResolveLibraryOrDownloadFolder();
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TrayOpenDownloadsFolder", Folder = folder });
        try
        {
            string? target;
            if (string.Equals(folder, appFolder, StringComparison.OrdinalIgnoreCase))
            {
                Directory.CreateDirectory(folder);
                target = folder;
            }
            else
            {
                target = SubscriptionsViewModel.ExistingFolder(folder);
            }

            if (string.IsNullOrEmpty(target))
            {
                _logger.LogWarning("Downloads folder is not available: {Folder}", folder);
                return;
            }

            SystemShell.Start(new System.Diagnostics.ProcessStartInfo { FileName = target, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not open the downloads folder {Folder}", folder);
        }
    }

    internal string ResolveLibraryOrDownloadFolder(string? tartubeFolderOverride = null)
    {
        var appFolder = DownloadService.AppDownloadFolder(_settings);
        if (_contextFactory == null)
            return appFolder;

        try
        {
            using var context = _contextFactory.CreateDbContext();
            var folders = context.Channels.AsNoTracking().Select(c => c.DownloadFolder).ToList()
                .Concat(context.Playlists.AsNoTracking().Where(p => p.ChannelId == null).Select(p => p.DownloadFolder).ToList());
            var tartubeFolder = tartubeFolderOverride ?? Services.Import.TartubeLocator.FindDataDirectory();
            return SubscriptionsViewModel.LibraryFolder(folders, appFolder, tartubeFolder);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not resolve library folder from database, falling back to app download folder: {Message}", ex.Message);
            return appFolder;
        }
    }

    [RelayCommand]
    private void Quit()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TrayQuit" });
        _host.Quit();
    }
}
