using System;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.Logging;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// The first-run setup of the two programs downloads need (ST7, Tartube's setup wizard): the welcome window says
/// whether yt-dlp and FFmpeg were found, and offers to look again, to choose the program, or to install it.
/// </summary>
public partial class WelcomeViewModel
{
    /// <summary>Asks a yt-dlp program for its version; null when it does not run. Tests give their own.</summary>
    internal Func<string?, Task<string?>> GetYtDlpVersion { get; set; } =
        path => new UpdateService(new AppSettings { YtDlpPath = path ?? string.Empty }).GetInstalledYtDlpVersionAsync();

    /// <summary>Asks an FFmpeg program for its version; null when it does not run.</summary>
    internal Func<string?, Task<string?>> GetFFmpegVersion { get; set; } =
        path => new FFmpegInstallerService().GetInstalledVersionAsync(path);

    internal Func<Task<YtDlpInstallResult>> InstallYtDlpProgram { get; set; } =
        () => new YtDlpInstallerService().InstallAsync();

    internal Func<Task<FFmpegInstallResult>> InstallFFmpegProgram { get; set; } =
        () => new FFmpegInstallerService().InstallOrUpdateAsync();

    /// <summary>Whether a file is there; the copy yt-dlp's installer left is used when nothing else runs.</summary>
    internal Func<string, bool> FileExists { get; set; } = File.Exists;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(YtDlpStatus))]
    private string? _ytDlpVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FFmpegStatus))]
    private string? _fFmpegVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(YtDlpStatus))]
    [NotifyPropertyChangedFor(nameof(FFmpegStatus))]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isCheckingTools;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isInstalling;

    [ObservableProperty]
    private string _toolsMessage = string.Empty;

    /// <summary>True while nothing is being looked for or installed.</summary>
    public bool IsIdle => !IsCheckingTools && !IsInstalling;

    public bool HasYtDlp => !string.IsNullOrWhiteSpace(YtDlpVersion);

    public bool HasFFmpeg => !string.IsNullOrWhiteSpace(FFmpegVersion);

    public string YtDlpStatus => IsCheckingTools && !HasYtDlp
        ? Loc.T("Welcome.LookingForPrograms")
        : HasYtDlp ? Loc.F("Welcome.YtDlpFound", YtDlpVersion!) : Loc.T("Welcome.YtDlpNotFound");

    public string FFmpegStatus => IsCheckingTools && !HasFFmpeg
        ? Loc.T("Welcome.LookingForPrograms")
        : HasFFmpeg ? Loc.F("Welcome.FFmpegFound", FFmpegVersion!) : Loc.T("Welcome.FFmpegNotFound");

    partial void OnYtDlpVersionChanged(string? value) => OnPropertyChanged(nameof(HasYtDlp));

    partial void OnFFmpegVersionChanged(string? value) => OnPropertyChanged(nameof(HasFFmpeg));

    /// <summary>
    /// Looks for yt-dlp and FFmpeg: at the paths in Settings, or on the system's PATH when none is set. A yt-dlp
    /// the installer left in the tools folder is taken when the set one does not run.
    /// </summary>
    [RelayCommand]
    public async Task CheckToolsAsync()
    {
        IsCheckingTools = true;
        try
        {
            var settings = _settingsService.Settings;
            YtDlpVersion = await GetYtDlpVersion(Configured(settings.YtDlpPath));
            if (!HasYtDlp)
            {
                var installed = YtDlpInstallerService.InstalledProgramPath;
                if (FileExists(installed) && await GetYtDlpVersion(installed) is { Length: > 0 } version)
                {
                    _logger?.LogInformation("Welcome: using the yt-dlp installed earlier at {Path}", installed);
                    await SaveToolPathAsync(ytDlp: installed);
                    YtDlpVersion = version;
                }
            }

            FFmpegVersion = await GetFFmpegVersion(Configured(settings.FFmpegPath));
            _logger?.LogInformation("Welcome: yt-dlp {YtDlp}, FFmpeg {FFmpeg}",
                YtDlpVersion ?? "not found", FFmpegVersion ?? "not found");
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Welcome: could not look for yt-dlp and FFmpeg");
        }
        finally
        {
            IsCheckingTools = false;
        }
    }

    /// <summary>Uses the yt-dlp program the user chose, if it runs.</summary>
    public async Task UseYtDlpAsync(string path)
    {
        var version = await GetYtDlpVersion(path);
        if (string.IsNullOrWhiteSpace(version))
        {
            _logger?.LogWarning("Welcome: the chosen yt-dlp does not run: {Path}", path);
            ToolsMessage = Loc.F("Welcome.ProgramDoesNotRun", Path.GetFileName(path));
            return;
        }

        if (DownloaderChoice.Problem(path) is { } problem)
        {
            ToolsMessage = problem;
            return;
        }

        await SaveToolPathAsync(ytDlp: path);
        YtDlpVersion = version;
        ToolsMessage = Loc.F("Welcome.ProgramChosen", Path.GetFileName(path));
    }

    /// <summary>Uses the FFmpeg program the user chose, if it runs.</summary>
    public async Task UseFFmpegAsync(string path)
    {
        var version = await GetFFmpegVersion(path);
        if (string.IsNullOrWhiteSpace(version))
        {
            _logger?.LogWarning("Welcome: the chosen FFmpeg does not run: {Path}", path);
            ToolsMessage = Loc.F("Welcome.ProgramDoesNotRun", Path.GetFileName(path));
            return;
        }

        await SaveToolPathAsync(ffmpeg: path);
        FFmpegVersion = version;
        ToolsMessage = Loc.F("Welcome.ProgramChosen", Path.GetFileName(path));
    }

    [RelayCommand]
    private async Task InstallYtDlpAsync()
    {
        IsInstalling = true;
        ToolsMessage = Loc.T("Welcome.InstallingYtDlp");
        try
        {
            var result = await InstallYtDlpProgram();
            ToolsMessage = result.Message;
            if (result.Success && result.ExecutablePath != null)
            {
                await SaveToolPathAsync(ytDlp: result.ExecutablePath);
                YtDlpVersion = await GetYtDlpVersion(result.ExecutablePath);
            }
        }
        finally
        {
            IsInstalling = false;
        }
    }

    [RelayCommand]
    private async Task InstallFFmpegAsync()
    {
        IsInstalling = true;
        ToolsMessage = Loc.T("Welcome.InstallingFFmpeg");
        try
        {
            var result = await InstallFFmpegProgram();
            ToolsMessage = result.Success ? Loc.T("Welcome.FFmpegInstalled") : result.Message;
            if (result.Success && result.ExecutablePath != null)
            {
                await SaveToolPathAsync(ffmpeg: result.ExecutablePath);
                FFmpegVersion = result.Version ?? await GetFFmpegVersion(result.ExecutablePath);
            }
        }
        finally
        {
            IsInstalling = false;
        }
    }

    private static string? Configured(string? path) => string.IsNullOrWhiteSpace(path) ? null : path.Trim();

    private async Task SaveToolPathAsync(string? ytDlp = null, string? ffmpeg = null)
    {
        var settings = _settingsService.Settings;
        if (ytDlp != null)
            settings.YtDlpPath = ytDlp;
        if (ffmpeg != null)
            settings.FFmpegPath = ffmpeg;
        _logger?.LogInformation("Welcome: saved the program paths (yt-dlp {YtDlp}, FFmpeg {FFmpeg})",
            settings.YtDlpPath, settings.FFmpegPath);
        try
        {
            await _settingsService.SaveSettingsAsync(settings);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Welcome: could not save the program paths");
        }
    }
}
