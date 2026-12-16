using MakeItOffline.Avalonia.Services;
using System;
using System.IO;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;

namespace MakeItOffline.Avalonia.ViewModels;

public partial class VideoInfoDialogViewModel : ObservableObject
{
    private readonly IMirrorService? _mirrorService;
    private readonly ILoggerService _logger = LoggerService.ForContext<VideoInfoDialogViewModel>();

    [ObservableProperty]
    private Video _video;

    public event EventHandler? CloseRequested;

    public VideoInfoDialogViewModel(Video video, IMirrorService? mirrorService = null)
    {
        _video = video;
        _mirrorService = mirrorService ?? App.ServiceProvider?.GetService(typeof(IMirrorService)) as IMirrorService;
    }

    /// <summary>The video's tags, edited in place (each change is saved at once). Null when tags cannot be edited here.</summary>
    public TagSelectionViewModel? Tags { get; init; }

    public bool HasTags => Tags != null;

    // Computed properties for display
    public string Title => Video.Title;
    public string TitleOnSite => Video.TitleOnSiteText ?? string.Empty;
    public bool HasTitleOnSite => Video.IsRenamed;
    public string Url => Video.Url ?? string.Empty;
    public string Description => Video.Description ?? Loc.T("VideoInfoDialog.NoDescriptionAvailable");
    public string Uploader => Video.Uploader ?? "Unknown";
    public string ChannelName => Video.Channel?.DisplayName ?? Video.Uploader ?? "Unknown";
    public string Status => Video.Status.ToString();
    /// <summary>"Upcoming · starts Tue 18:00", "● Live" or "Was live".</summary>
    public string? LiveStatus => Video.LiveBadge;
    public bool HasLiveStatus => Video.LiveBadge != null;
    public string FilePath => Video.FilePath ?? Loc.T("Duplicates.NotDownloaded");
    public string ThumbnailPath => Video.ThumbnailFilePath ?? Video.ThumbnailUrl ?? string.Empty;

    public string Duration => Video.Duration.HasValue
        ? Video.Duration.Value.ToString(@"hh\:mm\:ss")
        : "Unknown";

    public string FileSize => Video.FileSizeBytes.HasValue
        ? FormatFileSize(Video.FileSizeBytes.Value)
        : "Unknown";

    public string Format => Video.Format ?? "Unknown";
    public string Quality => Video.Quality ?? "Unknown";

    public string UploadDate => Video.UploadDate.HasValue
        ? Video.UploadDate.Value.ToString("yyyy-MM-dd")
        : "Unknown";

    public string DownloadedAt => Video.DownloadedAt.HasValue
        ? Video.DownloadedAt.Value.ToString("yyyy-MM-dd HH:mm")
        : Loc.T("Duplicates.NotDownloaded");

    public string ViewCount => Video.ViewCount.HasValue
        ? Video.ViewCount.Value.ToString("N0")
        : "Unknown";

    public string LikeCount => Video.LikeCount.HasValue
        ? Video.LikeCount.Value.ToString("N0")
        : "Unknown";

    public bool HasFilePath => !string.IsNullOrEmpty(Video.FilePath);
    public bool FileExists => !string.IsNullOrEmpty(Video.FilePath) && SafeFileExists(Video.FilePath);
    public bool HasUrl => !string.IsNullOrEmpty(Video.Url);
    public string? MirrorUrl => string.IsNullOrEmpty(Video.Url) ? null : _mirrorService?.TryGetMirrorUrl(Video.Url);
    public bool HasMirrorUrl => !string.IsNullOrEmpty(MirrorUrl);
    public bool HasThumbnail => !string.IsNullOrEmpty(Video.ThumbnailFilePath) || !string.IsNullOrEmpty(Video.ThumbnailUrl);
    public bool IsFavorite => Video.IsFavorite;

    /// <summary>
    /// Safely check if file exists, handling Unicode paths and exceptions
    /// </summary>
    private static bool SafeFileExists(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        try
        {
            return File.Exists(path);
        }
        catch
        {
            return false;
        }
    }

    [RelayCommand]
    private void OpenUrl()
    {
        if (!string.IsNullOrEmpty(Video.Url))
        {
            var targetUrl = _mirrorService?.ResolveBrowserUrl(Video.Url) ?? Video.Url;
            if (!Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                _logger.LogWarning("Rejected invalid video URL in VideoInfoDialog: {Url}", targetUrl);
                return;
            }

            try
            {
                _logger.LogInformation("Opening video URL from VideoInfoDialog: {Url}", uri.AbsoluteUri);
                SystemShell.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to open video URL from VideoInfoDialog: {Url}", uri.AbsoluteUri);
            }
        }
    }

    [RelayCommand]
    private void OpenInMirror()
    {
        var mirrorUrl = MirrorUrl;
        if (string.IsNullOrEmpty(mirrorUrl))
            return;
        if (!Uri.TryCreate(mirrorUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            _logger.LogWarning("Rejected invalid mirror URL in VideoInfoDialog: {Url}", mirrorUrl);
            return;
        }

        try
        {
            _logger.LogInformation("Opening video via mirror from VideoInfoDialog: {Url}", uri.AbsoluteUri);
            SystemShell.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open mirror URL from VideoInfoDialog: {Url}", uri.AbsoluteUri);
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (string.IsNullOrEmpty(Video.FilePath))
            return;

        try
        {
            var folder = Path.GetDirectoryName(Video.FilePath);
            if (string.IsNullOrEmpty(folder))
                return;

            // Check if file exists - if so, select it; otherwise just open the folder
            var fileExists = SafeFileExists(Video.FilePath);
            var folderExists = SafeDirectoryExists(folder);

            if (OperatingSystem.IsWindows())
            {
                if (fileExists)
                {
                    // Select the file in explorer
                    SystemShell.Start("explorer.exe", $"/select,\"{Video.FilePath}\"");
                }
                else if (folderExists)
                {
                    // Just open the folder
                    SystemShell.Start("explorer.exe", $"\"{folder}\"");
                }
            }
            else if (OperatingSystem.IsMacOS())
            {
                if (fileExists)
                {
                    SystemShell.Start("open", $"-R \"{Video.FilePath}\"");
                }
                else if (folderExists)
                {
                    SystemShell.Start("open", $"\"{folder}\"");
                }
            }
            else
            {
                // Linux - just open folder
                if (folderExists)
                {
                    SystemShell.Start(new ProcessStartInfo
                    {
                        FileName = folder,
                        UseShellExecute = true
                    });
                }
            }
        }
        catch { }
    }

    /// <summary>
    /// Safely check if directory exists, handling Unicode paths and exceptions
    /// </summary>
    private static bool SafeDirectoryExists(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        try
        {
            return Directory.Exists(path);
        }
        catch
        {
            return false;
        }
    }

    [RelayCommand]
    private async System.Threading.Tasks.Task CopyUrl()
    {
        if (!string.IsNullOrEmpty(Video.Url))
        {
            try
            {
                if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                {
                    var clipboard = desktop.MainWindow?.Clipboard;
                    if (clipboard != null)
                    {
                        await clipboard.SetTextAsync(Video.Url);
                    }
                }
            }
            catch { }
        }
    }

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private static string FormatFileSize(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        double len = bytes;
        int order = 0;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len /= 1024;
        }
        return $"{len:0.##} {sizes[order]}";
    }
}
