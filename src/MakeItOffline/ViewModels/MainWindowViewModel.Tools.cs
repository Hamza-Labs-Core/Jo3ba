using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// Settings -> Tools &amp; updates commands for downloader binary presets, FFmpeg version check / install and the Streamlink install.
/// Kept in a dedicated partial file to keep external-tool management modular.
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>Common downloader executable presets (yt-dlp, youtube-dl, forks).</summary>
    public IReadOnlyList<string> DownloaderPresets => FFmpegInstallerService.DownloaderPresets;

    /// <summary>Overrideable in unit tests so FFmpeg checks/installs never hit the network or host tools.</summary>
    internal FFmpegInstallerService? FFmpegInstaller { get; set; }

    [ObservableProperty]
    private string _installedFFmpegVersion = Loc.T("Duplicates.NotChecked");

    [ObservableProperty]
    private string _ffmpegStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FFmpegActionWorked), nameof(FFmpegActionFailed))]
    private bool? _ffmpegActionSucceeded;

    public bool FFmpegActionWorked => FfmpegActionSucceeded == true;
    public bool FFmpegActionFailed => FfmpegActionSucceeded == false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFFmpegNotBusy), nameof(FFmpegInstallButtonText))]
    [NotifyCanExecuteChangedFor(nameof(InstallFFmpegCommand))]
    [NotifyCanExecuteChangedFor(nameof(CheckFFmpegVersionCommand))]
    private bool _isInstallingFFmpeg;

    public bool IsFFmpegNotBusy => !IsInstallingFFmpeg;
    public string FFmpegInstallButtonText => IsInstallingFFmpeg ? Loc.T("MainWindow.Installing") : Loc.T("MainWindow.InstallUpdateFFmpeg");

    /// <summary>Switches the configured downloader binary to one of the known presets.</summary>
    [RelayCommand]
    private async Task SelectDownloaderPresetAsync(string? preset)
    {
        if (string.IsNullOrWhiteSpace(preset))
            return;

        Settings.YtDlpPath = preset.Trim();
        _logger.LogInformation("Selected downloader preset: {Downloader}", Settings.YtDlpPath);
        await _settingsService.SaveSettingsAsync(Settings);
    }

    /// <summary>Checks the configured FFmpeg binary by running <c>ffmpeg -version</c>.</summary>
    [RelayCommand(CanExecute = nameof(IsFFmpegNotBusy))]
    private async Task CheckFFmpegVersionAsync()
    {
        var installer = FFmpegInstaller ?? new FFmpegInstallerService(logger: _logger);
        try
        {
            IsInstallingFFmpeg = true;
            FfmpegActionSucceeded = null;
            FfmpegStatusText = Loc.T("MainWindow.CheckingFFmpeg");

            var version = await installer.GetInstalledVersionAsync(Settings.FFmpegPath);
            if (!string.IsNullOrWhiteSpace(version))
            {
                InstalledFFmpegVersion = version;
                FfmpegStatusText = Loc.F("MainWindow.FFmpegIsReady", version);
                FfmpegActionSucceeded = true;
            }
            else
            {
                InstalledFFmpegVersion = Loc.T("MainWindow.NotFound");
                FfmpegStatusText = Loc.T("MainWindow.FFmpegWasNotFoundAt");
                FfmpegActionSucceeded = false;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking FFmpeg version");
            FfmpegStatusText = Loc.F("MainWindow.CouldNotCheckFFmpeg", ex.Message);
            FfmpegActionSucceeded = false;
        }
        finally
        {
            IsInstallingFFmpeg = false;
        }
    }

    /// <summary>Downloads and installs the latest official static FFmpeg build into the app's tools folder.</summary>
    [RelayCommand(CanExecute = nameof(IsFFmpegNotBusy))]
    private async Task InstallFFmpegAsync()
    {
        var installer = FFmpegInstaller ?? new FFmpegInstallerService(logger: _logger);
        try
        {
            IsInstallingFFmpeg = true;
            FfmpegActionSucceeded = null;
            FfmpegStatusText = Loc.T("MainWindow.DownloadingFFmpeg");
            _logger.LogInformation("User started FFmpeg install/update from Settings");

            var progress = new Progress<string>(status => FfmpegStatusText = Loc.Shown(status));
            var result = await installer.InstallOrUpdateAsync(progress: progress);

            FfmpegStatusText = Loc.Shown(result.Message);
            FfmpegActionSucceeded = result.Success;

            if (result.Success && !string.IsNullOrWhiteSpace(result.ExecutablePath))
            {
                Settings.FFmpegPath = result.ExecutablePath;
                if (!string.IsNullOrWhiteSpace(result.Version))
                    InstalledFFmpegVersion = result.Version;
                await _settingsService.SaveSettingsAsync(Settings);
                _notificationService?.ShowSuccess(Loc.T("MainWindow.FFmpegInstalled"), result.Message);
            }
            else if (!result.Success)
            {
                _notificationService?.ShowError(Loc.T("MainWindow.FFmpegInstallFailed"), result.Message);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error installing FFmpeg");
            FfmpegStatusText = Loc.F("MainWindow.FFmpegInstallationFailed", ex.Message);
            FfmpegActionSucceeded = false;
        }
        finally
        {
            IsInstallingFFmpeg = false;
        }
    }

    // ===== Streamlink (DL61) =====

    /// <summary>Overrideable in unit tests so installing never reaches the network.</summary>
    internal Func<Task<StreamlinkInstallResult>> InstallStreamlinkProgram { get; set; } =
        () => new StreamlinkInstallerService().InstallOrUpdateAsync();

    /// <summary>Streamlink publishes programs for Windows only; elsewhere the page says how to install it.</summary>
    public bool CanInstallStreamlink { get; } = OperatingSystem.IsWindows();

    [ObservableProperty]
    private string _streamlinkStatusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StreamlinkInstallWorked), nameof(StreamlinkInstallFailed))]
    private bool? _streamlinkInstallSucceeded;

    public bool StreamlinkInstallWorked => StreamlinkInstallSucceeded == true;
    public bool StreamlinkInstallFailed => StreamlinkInstallSucceeded == false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StreamlinkInstallButtonText))]
    private bool _isInstallingStreamlink;

    public string StreamlinkInstallButtonText =>
        IsInstallingStreamlink ? Loc.T("MainWindow.Installing") : Loc.T("Settings.Tools.InstallOrUpdateStreamlink");

    /// <summary>Installs Streamlink into the app's tools folder and uses it as the "streamlink" external downloader.</summary>
    [RelayCommand]
    private async Task InstallStreamlinkAsync()
    {
        IsInstallingStreamlink = true;
        StreamlinkInstallSucceeded = null;
        StreamlinkStatusText = Loc.T("Settings.Tools.StreamlinkDownloading");
        _logger.LogInformation("User started the Streamlink install from Settings");
        try
        {
            var result = await InstallStreamlinkProgram();
            if (result is { Success: true, ExecutablePath: { } program })
            {
                SettingsScreen.UseStreamlink(program);
                await _settingsService.SaveSettingsAsync(Settings);
            }

            StreamlinkStatusText = Loc.Shown(result.Message);
            StreamlinkInstallSucceeded = result.Success;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error installing Streamlink");
            StreamlinkStatusText = Loc.F("Settings.Tools.StreamlinkInstallFailed", ex.Message);
            StreamlinkInstallSucceeded = false;
        }
        finally
        {
            IsInstallingStreamlink = false;
        }
    }
}
