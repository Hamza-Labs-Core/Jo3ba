using System;
using System.Diagnostics;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// ViewModel for the About dialog
/// </summary>
public partial class AboutDialogViewModel : ViewModelBase
{
    private readonly IUpdateService? _updateService;
    private readonly AppSettings? _settings;

    /// <summary>
    /// Event raised when the dialog should close
    /// </summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Application name
    /// </summary>
    public string AppName => "Jo3ba";

    /// <summary>
    /// Application version
    /// </summary>
    [ObservableProperty]
    private string _appVersion = "0.1.0";

    /// <summary>
    /// yt-dlp version
    /// </summary>
    [ObservableProperty]
    private string _ytDlpVersion = "Unknown";

    /// <summary>
    /// .NET runtime version
    /// </summary>
    public string DotNetVersion => Environment.Version.ToString();

    /// <summary>
    /// Avalonia version
    /// </summary>
    public string AvaloniaVersion => typeof(global::Avalonia.Application).Assembly.GetName().Version?.ToString(3) ?? "11.3.7";

    /// <summary>
    /// Copyright text
    /// </summary>
    public string Copyright => $"© {DateTime.Now.Year} Jo3ba Contributors";

    /// <summary>
    /// Project description
    /// </summary>
    public string Description => "A modern video downloading and management application. Download videos from YouTube and 1000+ other sites for offline viewing.";

    /// <summary>
    /// License text
    /// </summary>
    public string License => "MIT License";

    /// <summary>
    /// GitHub repository URL
    /// </summary>
    public string GitHubUrl => "https://github.com/Hamza-Labs-Core/Make-It-Offline";

    public AboutDialogViewModel()
    {
        // Design-time constructor
    }

    public AboutDialogViewModel(IUpdateService? updateService, AppSettings? settings)
    {
        _updateService = updateService;
        _settings = settings;

        LoadVersionInfo();
    }

    private void LoadVersionInfo()
    {
        // Get app version
        if (_updateService != null)
        {
            AppVersion = _updateService.GetAppVersion();
        }
        else
        {
            try
            {
                var version = Assembly.GetExecutingAssembly().GetName().Version;
                AppVersion = version?.ToString() ?? "0.1.0";
            }
            catch
            {
                AppVersion = "0.1.0";
            }
        }

        // Get yt-dlp version from settings
        if (_settings?.Update?.InstalledYtDlpVersion != null)
        {
            YtDlpVersion = _settings.Update.InstalledYtDlpVersion;
        }
    }

    [RelayCommand]
    private void OpenGitHub()
    {
        try
        {
            SystemShell.Start(new ProcessStartInfo
            {
                FileName = GitHubUrl,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore errors opening browser
        }
    }

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }
}
