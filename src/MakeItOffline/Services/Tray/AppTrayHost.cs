using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MakeItOffline.Avalonia.ViewModels;
using Serilog;

namespace MakeItOffline.Avalonia.Services.Tray;

/// <summary>The tray menu's actions on the app's main window.</summary>
public sealed class AppTrayHost : ITrayHost
{
    private static IClassicDesktopStyleApplicationLifetime? Desktop =>
        global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;

    private static Window? MainWindow => Desktop?.MainWindow;

    public bool IsWindowVisible => MainWindow is { IsVisible: true, WindowState: not WindowState.Minimized };

    public void ShowWindow(string? screen = null) => OnUi(() =>
    {
        if (MainWindow is not { } window)
            return;
        window.Show();
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
        if (screen != null && window.DataContext is MainWindowViewModel viewModel)
            viewModel.ShowScreen(screen);
        Log.Information("Window shown from the tray{Screen}", screen == null ? "" : $" on {screen}");
    });

    public void HideWindow() => OnUi(() =>
    {
        MainWindow?.Hide();
        Log.Information("Window hidden to the tray");
    });

    public void ShowAddDownload() => OnUi(() =>
    {
        ShowWindow();
        if (MainWindow?.DataContext is MainWindowViewModel viewModel)
            viewModel.ShowAddDownloadDialogCommand.Execute(null);
    });

    public Task CheckAllSubscriptionsAsync() =>
        MainWindow?.DataContext is MainWindowViewModel viewModel ? viewModel.CheckAllSubscriptionsAsync() : Task.CompletedTask;

    public Task DownloadAllSubscriptionsAsync() =>
        MainWindow?.DataContext is MainWindowViewModel viewModel ? viewModel.DownloadAllSubscriptionsAsync() : Task.CompletedTask;

    public void StopChecks() => OnUi(() => (MainWindow?.DataContext as MainWindowViewModel)?.StopSubscriptionChecks());

    public void Quit() => OnUi(() =>
    {
        Log.Information("Quit from the tray");
        Desktop?.TryShutdown();
    });

    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }
}
