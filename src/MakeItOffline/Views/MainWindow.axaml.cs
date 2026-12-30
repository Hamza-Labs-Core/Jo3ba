using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.Views;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel? _viewModel;

    private bool _quitting;

    private async void BrowseSaveFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm &&
            await FilePickers.PickFolderAsync(this, new FolderPickerOpenOptions { Title = Loc.T("Main.SaveTo") }) is { } folder)
            vm.SaveFolder = folder;
    }

    public MainWindow()
    {
        InitializeComponent();
        Controls.WindowTitleBar.Configure(this);
        MainToolbar.SizeChanged += (_, e) => MainToolbar.Classes.Set("compact", e.NewSize.Width < 700);
        Loaded += OnWindowLoaded;
        Activated += (_, _) =>
        {
            UpdateForeground();
            _ = App.ServiceProvider?.GetService<IClipboardMonitorService>()?.CheckOnFocusAsync();
        };
        Deactivated += (_, _) => UpdateForeground();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DragEnterEvent, OnWindowDragOver);
        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnWindowDragLeave);
        AddHandler(DragDrop.DropEvent, OnWindowDrop);
    }

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        var viewModel = DataContext as MainWindowViewModel ?? _viewModel;
        var (urls, files) = ReadDrop(e.DataTransfer);
        if (urls.Count > 0 || files.Count > 0)
        {
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
            if (viewModel != null)
            {
                viewModel.IsFileDrag = urls.Count == 0;
                viewModel.IsUrlDragOver = true;
            }

            MarkDropTarget(DropZoneUnder(e.Source));
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
            if (viewModel != null)
                viewModel.IsUrlDragOver = false;
        }
    }

    private void OnWindowDragLeave(object? sender, DragEventArgs e)
    {
        var viewModel = DataContext as MainWindowViewModel ?? _viewModel;
        if (viewModel != null)
            viewModel.IsUrlDragOver = false;
        MarkDropTarget(null);
    }

    private Border? _dropTarget;

    /// <summary>The drop zone tile the pointer is over, or null.</summary>
    private static Border? DropZoneUnder(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("DropZone"));

    /// <summary>Lights up the drop zone the links would be dropped on.</summary>
    private void MarkDropTarget(Border? zone)
    {
        if (ReferenceEquals(zone, _dropTarget))
            return;
        _dropTarget?.Classes.Remove("DropTarget");
        _dropTarget = zone;
        _dropTarget?.Classes.Add("DropTarget");
    }

    private void OnWindowDrop(object? sender, DragEventArgs e)
    {
        var viewModel = DataContext as MainWindowViewModel ?? _viewModel;
        if (viewModel != null)
            viewModel.IsUrlDragOver = false;

        MarkDropTarget(null);
        var (urls, files) = ReadDrop(e.DataTransfer);
        if ((urls.Count == 0 && files.Count == 0) || viewModel == null)
            return;

        e.Handled = true;
        _ = viewModel.HandleDroppedFilesAsync(files);
        if (urls.Count == 0)
            return;

        // On a drop zone: queued at once with its profile and folder
        if (DropZoneUnder(e.Source)?.DataContext is DropZoneRow zone)
        {
            _ = viewModel.DropOnZoneAsync(urls, zone.Id);
            return;
        }

        viewModel.HandleDroppedUrls(urls);
        FocusAddDownloadInput();
    }

    /// <summary>
    /// The links and the video or audio files of a drop. Text that comes with such files only describes them (a video
    /// dragged out of a library, Jo3ba's own too), so its links are not downloads to add.
    /// </summary>
    private static (IReadOnlyList<string> Urls, IReadOnlyList<string> Files) ReadDrop(IDataTransfer data)
    {
        var text = data.TryGetText();
        var storageItems = data.TryGetFiles();
        var files = storageItems?
            .Select(item => item.TryGetLocalPath())
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => p!)
            .ToList();
        var media = UrlDropParser.MediaFiles(files);
        return (UrlDropParser.ExtractAll(media.Count > 0 ? null : text, files), media);
    }

    private void FocusAddDownloadInput()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var urlBox = this.FindControl<TextBox>("AddDownloadUrlBox");
            if (urlBox is { IsEffectivelyVisible: true })
            {
                urlBox.Focus();
                urlBox.SelectAll();
            }
        }, DispatcherPriority.Input);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var viewModel = DataContext as MainWindowViewModel ?? _viewModel;
        if (viewModel == null)
            return;

        var isTextInput = e.Source is TextBox or ComboBox;
        var action = AppShortcutRouter.Resolve(e.Key, e.KeyModifiers, isTextInput);
        if (action == AppShortcutAction.None)
            return;

        switch (action)
        {
            case AppShortcutAction.FocusSearch:
                FocusSearchBox(viewModel);
                e.Handled = true;
                break;

            case AppShortcutAction.OpenAddDownload:
                if (viewModel.IsSettingsOverlayVisible)
                    _ = viewModel.CloseSettingsOverlayCommand.ExecuteAsync(null);
                viewModel.ShowAddDownloadDialogCommand.Execute(null);
                FocusAddDownloadInput();
                e.Handled = true;
                break;

            case AppShortcutAction.NavigateLibrary:
                if (viewModel.IsSettingsOverlayVisible)
                    _ = viewModel.CloseSettingsOverlayCommand.ExecuteAsync(null);
                if (!viewModel.IsLibraryActive)
                    viewModel.NavigateToLibraryCommand.Execute(null);
                e.Handled = true;
                break;

            case AppShortcutAction.NavigateQueue:
                if (viewModel.IsSettingsOverlayVisible)
                    _ = viewModel.CloseSettingsOverlayCommand.ExecuteAsync(null);
                if (!viewModel.IsQueueActive)
                    viewModel.NavigateToQueueCommand.Execute(null);
                e.Handled = true;
                break;

            case AppShortcutAction.NavigateSubscriptions:
                if (viewModel.IsSettingsOverlayVisible)
                    _ = viewModel.CloseSettingsOverlayCommand.ExecuteAsync(null);
                if (!viewModel.IsSubscriptionsActive)
                    viewModel.NavigateToSubscriptionsCommand.Execute(null);
                e.Handled = true;
                break;

            case AppShortcutAction.ToggleSettings:
                if (viewModel.IsSettingsOverlayVisible)
                    _ = viewModel.CloseSettingsOverlayCommand.ExecuteAsync(null);
                else
                    viewModel.NavigateToSettingsCommand.Execute(null);
                e.Handled = true;
                break;

            case AppShortcutAction.RefreshCurrentView:
                viewModel.RefreshActiveView();
                e.Handled = true;
                break;

            case AppShortcutAction.ShowShortcutsHelp:
                if (viewModel.IsShortcutsHelpOpen)
                    viewModel.CloseShortcutsHelpCommand.Execute(null);
                else
                    viewModel.OpenShortcutsHelpCommand.Execute(null);
                e.Handled = true;
                break;

            case AppShortcutAction.DismissOverlay:
                if (viewModel.IsShortcutsHelpOpen)
                {
                    viewModel.CloseShortcutsHelpCommand.Execute(null);
                    e.Handled = true;
                }
                else if (viewModel.IsHelpOpen)
                {
                    viewModel.CloseHelpCommand.Execute(null);
                    e.Handled = true;
                }
                else if (viewModel.IsAddDownloadDialogOpen)
                {
                    viewModel.CloseAddDownloadDialogCommand.Execute(null);
                    e.Handled = true;
                }
                else if (viewModel.IsSettingsOverlayVisible)
                {
                    _ = viewModel.CloseSettingsOverlayCommand.ExecuteAsync(null);
                    e.Handled = true;
                }
                break;
        }
    }

    private void FocusSearchBox(MainWindowViewModel viewModel)
    {
        if (viewModel.IsSettingsOverlayVisible)
            _ = viewModel.CloseSettingsOverlayCommand.ExecuteAsync(null);

        var searchBox = this.FindControl<TextBox>("GlobalSearchBox");
        if (searchBox is { IsEffectivelyVisible: true })
        {
            searchBox.Focus();
            searchBox.SelectAll();
            return;
        }

        // In Archival Deck and Studio layouts, GlobalSearchBox is hidden; jump to Library's SearchBox instead.
        if (!viewModel.IsLibraryActive)
            viewModel.NavigateToLibraryCommand.Execute(null);

        Dispatcher.UIThread.Post(() =>
        {
            var librarySearch = this.GetVisualDescendants()
                .OfType<TextBox>()
                .FirstOrDefault(t => t.Name == "SearchBox" && t.IsEffectivelyVisible);
            if (librarySearch != null)
            {
                librarySearch.Focus();
                librarySearch.SelectAll();
            }
        }, DispatcherPriority.Input);
    }

    /// <summary>Whether the window is shown and focused; read from any thread by the OS notifications.</summary>
    public static bool IsInForeground => _isInForeground;

    private static volatile bool _isInForeground;

    private static TrayViewModel? Tray => App.ServiceProvider?.GetService<TrayViewModel>();

    /// <summary>Closing the window keeps the app running in the tray (for the command line's 'close').</summary>
    public bool ClosesToTray => !_quitting && Tray?.ShouldHideOnClose == true;

    private void UpdateForeground() =>
        _isInForeground = IsVisible && IsActive && WindowState != WindowState.Minimized;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == IsVisibleProperty)
            UpdateForeground();
        if (change.Property == WindowStateProperty && WindowState == WindowState.Minimized && Tray?.ShouldHideOnMinimize == true)
        {
            Serilog.Log.Information("Window minimised to the tray");
            Hide();
            ShowTrayNoticeOnce();
        }
    }

    /// <summary>
    /// The user closing the window (not the app quitting) hides it to the tray when Close to tray is on and there is
    /// a tray; quitting (tray menu, File → Exit, the system shutting down) always closes it.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (e.CloseReason == WindowCloseReason.WindowClosing && ClosesToTray)
        {
            e.Cancel = true;
            Serilog.Log.Information("Window closed to the tray; the app keeps running");
            Hide();
            ShowTrayNoticeOnce();
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.DetachDatabaseProfileEvents();
        base.OnClosed(e);
    }

    /// <summary>The first time the window goes to the tray, a notice says the app is still running there.</summary>
    private static void ShowTrayNoticeOnce()
    {
        var settingsService = App.ServiceProvider?.GetService<SettingsService>();
        if (settingsService == null || settingsService.Settings.Window.TrayNoticeShown)
            return;
        settingsService.Settings.Window.TrayNoticeShown = true;
        settingsService.SaveSettings();
        var notice = new AppNotification
        {
            Type = NotificationType.Info,
            Title = Loc.T("Main.StillRunningInTheTray"),
            Message = Loc.T("Main.Jo3baKeepsDownloadingClickIts"),
            AutoDismissSeconds = 15
        };
        App.ServiceProvider?.GetService<INotificationService>()?.Show(notice);
        App.ServiceProvider?.GetService<Services.DesktopNotifications.DesktopNotificationGate>()?.ShowNow(
            new Services.DesktopNotifications.DesktopNotification(Services.DesktopNotifications.AppEvent.DownloadFinished, notice.Title, notice.Message));
    }

    // Constructor for DI
    public MainWindow(MainWindowViewModel viewModel) : this()
    {
        _viewModel = viewModel;
        DataContext = viewModel;
    }

    private void OnWindowLoaded(object? sender, RoutedEventArgs e)
    {
        // Initialize clipboard monitoring if ViewModel is available
        if (_viewModel != null && App.ServiceProvider != null)
        {
            var clipboardService = App.ServiceProvider.GetService<IClipboardMonitorService>();
            var queueManager = App.ServiceProvider.GetService<IDownloadQueueManager>();
            var subscriptionService = App.ServiceProvider.GetService<ISubscriptionService>();
            var notificationLogger = App.ServiceProvider.GetService<ILogger<ClipboardNotificationViewModel>>();

            if (clipboardService != null && queueManager != null && subscriptionService != null && notificationLogger != null)
            {
                _viewModel.InitializeClipboardMonitoring(clipboardService, queueManager, subscriptionService, notificationLogger);
            }
        }
    }

    private async void ImportFromTartube_Click(object? sender, RoutedEventArgs e) => await ShowImportWizardAsync();

    /// <summary>The Tartube import wizard, from File → Import from Tartube or the welcome screen.</summary>
    public async System.Threading.Tasks.Task ShowImportWizardAsync()
    {
        // Resolve ImportWizardViewModel from DI container
        var importViewModel = App.ServiceProvider?.GetRequiredService<ImportWizardViewModel>();

        var importWizard = new ImportWizardView
        {
            DataContext = importViewModel
        };

        // Store reference and connect background service (if MainWindowViewModel is available)
        if (_viewModel != null && importViewModel != null)
        {
            _viewModel.SetImportWizardWindow(importWizard);
            importViewModel.SetBackgroundImportService(_viewModel.GetBackgroundImportService());
        }

        await importWizard.ShowDialog(this);
    }

    private void Exit_Click(object? sender, RoutedEventArgs e)
    {
        // File → Exit quits, also with Close to tray on
        _quitting = true;
        Close();
    }

    private async void About_Click(object? sender, RoutedEventArgs e)
    {
        var updateService = App.ServiceProvider?.GetService<IUpdateService>();
        var settings = App.ServiceProvider?.GetService<Models.AppSettings>();

        // The About window checks for and installs updates with the same state as Settings → Tools & updates
        var aboutViewModel = new AboutDialogViewModel(updateService, settings) { Updates = DataContext as MainWindowViewModel };
        var aboutDialog = new AboutDialog(aboutViewModel);

        await aboutDialog.ShowDialog(this);
    }
}
