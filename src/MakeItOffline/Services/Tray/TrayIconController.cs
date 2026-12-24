using System;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.ViewModels;
using Serilog;

namespace MakeItOffline.Avalonia.Services.Tray;

/// <summary>
/// Puts the tray icon (menu bar on macOS) in place while Settings → Window says so, with its menu bound to the
/// <see cref="TrayViewModel"/>. With external programs suppressed (tests) no icon is made, but the tray counts as
/// there, so closing to the tray can be tested. On Linux the icon needs a StatusNotifierItem host; without one there
/// is no tray, and the window is never hidden.
/// </summary>
public sealed class TrayIconController : IDisposable
{
    private readonly global::Avalonia.Application _app;
    private readonly TrayViewModel _viewModel;
    private readonly WindowSettings _settings;
    private TrayIcon? _icon;

    public TrayIconController(global::Avalonia.Application app, TrayViewModel viewModel, AppSettings settings)
    {
        _app = app;
        _viewModel = viewModel;
        _settings = settings.Window;
        _settings.PropertyChanged += OnSettingChanged;
        _viewModel.PropertyChanged += OnViewModelChanged;
        Update();
    }

    /// <summary>Whether a tray exists to put an icon in. Asked once.</summary>
    internal static Lazy<bool> HasTray { get; } = new(DetectTray);

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WindowSettings.ShowTrayIcon))
            Update();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TrayViewModel.ToolTipText) && _icon != null)
            _icon.ToolTipText = _viewModel.ToolTipText;
    }

    private void Update()
    {
        if (!_settings.ShowTrayIcon)
        {
            Remove();
            TrayViewModel.IsTrayAvailable = false;
            Log.Information("Tray icon off");
            return;
        }

        if (SystemShell.IsSuppressed)
        {
            TrayViewModel.IsTrayAvailable = true;
            Log.Information("Tray icon not shown (external programs suppressed); the tray counts as there");
            return;
        }

        if (!HasTray.Value)
        {
            TrayViewModel.IsTrayAvailable = false;
            Log.Warning("No system tray found: the window is never hidden to the tray");
            return;
        }

        if (_icon != null)
            return;
        try
        {
            _icon = Create();
            TrayIcon.SetIcons(_app, [_icon]);
            TrayViewModel.IsTrayAvailable = true;
            Log.Information("Tray icon shown");
        }
        catch (Exception ex)
        {
            _icon = null;
            TrayViewModel.IsTrayAvailable = false;
            Log.Warning("The tray icon could not be shown: {ErrorType}: {Message}", ex.GetType().Name, ex.Message);
        }
    }

    private TrayIcon Create()
    {
        var menu = new NativeMenu();
        void Add(string key, System.Windows.Input.ICommand command)
        {
            var item = new NativeMenuItem { Command = command };
            ShownText.Follow(item, () => item.Header = Loc.T(key));
            menu.Items.Add(item);
        }

        Add("TrayIconController.ShowHideWindow", _viewModel.ShowHideWindowCommand);
        Add("TrayIconController.AddDownload", _viewModel.AddDownloadCommand);
        menu.Items.Add(new NativeMenuItemSeparator());
        Add("Queue.PauseAll", _viewModel.PauseAllCommand);
        Add("Queue.ResumeAll", _viewModel.ResumeAllCommand);
        Add("TrayIconController.CheckAllSubscriptions", _viewModel.CheckAllSubscriptionsCommand);
        Add("TrayIconController.DownloadAll", _viewModel.DownloadAllCommand);
        Add("TrayIconController.Stop", _viewModel.StopCommand);
        Add("TrayIconController.OpenDownloadsFolder", _viewModel.OpenDownloadsFolderCommand);
        menu.Items.Add(new NativeMenuItemSeparator());
        Add("TrayIconController.Quit", _viewModel.QuitCommand);

        using var stream = AssetLoader.Open(new Uri("avares://Jo3ba/Assets/Brand/jo3ba.ico"));
        return new TrayIcon
        {
            Icon = new WindowIcon(stream),
            ToolTipText = _viewModel.ToolTipText,
            Menu = menu,
            Command = _viewModel.ShowWindowCommand,
            IsVisible = true
        };
    }

    private void Remove()
    {
        if (_icon == null)
            return;
        TrayIcon.SetIcons(_app, []);
        _icon.Dispose();
        _icon = null;
    }

    /// <summary>
    /// Windows and macOS always have one. Linux needs a StatusNotifierItem host (KDE, or GNOME with the
    /// AppIndicator extension), asked on the session bus.
    /// </summary>
    private static bool DetectTray()
    {
        if (!OperatingSystem.IsLinux())
            return true;
        try
        {
            var startInfo = new ProcessStartInfo("dbus-send")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var argument in new[]
                     {
                         "--session", "--print-reply", "--dest=org.freedesktop.DBus", "/org/freedesktop/DBus",
                         "org.freedesktop.DBus.NameHasOwner", "string:org.kde.StatusNotifierWatcher"
                     })
                startInfo.ArgumentList.Add(argument);
            using var process = Process.Start(startInfo);
            if (process == null || !process.WaitForExit(3000))
                return false;
            return process.StandardOutput.ReadToEnd().Contains("boolean true", StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            Log.Information("Could not ask for a StatusNotifierItem host: {Message}", ex.Message);
            return false;
        }
    }

    public void Dispose()
    {
        _settings.PropertyChanged -= OnSettingChanged;
        _viewModel.PropertyChanged -= OnViewModelChanged;
        Remove();
    }
}
