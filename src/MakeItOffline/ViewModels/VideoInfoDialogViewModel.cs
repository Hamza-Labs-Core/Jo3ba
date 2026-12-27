using MakeItOffline.Avalonia.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;

namespace MakeItOffline.Avalonia.ViewModels;

public partial class VideoInfoDialogViewModel : ShownObject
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

    /// <summary>Saves edits to the description, marks and file. Null when the video cannot be edited here.</summary>
    public VideoPropertiesService? Properties
    {
        get => _properties;
        init
        {
            _properties = value;
            ResetEdits();
        }
    }

    private readonly VideoPropertiesService? _properties;

    /// <summary>Picks the video's new file; set by the dialog, which owns the file picker.</summary>
    public Func<Task<string?>>? PickFile { get; set; }

    public bool CanEdit => _properties != null;

    /// <summary>True once something was saved, so the library reloads its page.</summary>
    public bool Changed { get; private set; }

    [ObservableProperty]
    private string _editDescription = string.Empty;

    [ObservableProperty]
    private bool _editFavorite;

    [ObservableProperty]
    private bool _editNew;

    [ObservableProperty]
    private bool _editWatchLater;

    [ObservableProperty]
    private bool _editBookmarked;

    [ObservableProperty]
    private bool _editWatched;

    /// <summary>What the last save, file change or clear did, or why it did not.</summary>
    [ObservableProperty]
    private string? _editMessage;

    public bool HasEditMessage => !string.IsNullOrEmpty(EditMessage);

    partial void OnEditMessageChanged(string? value) => OnPropertyChanged(nameof(HasEditMessage));

    /// <summary>The error and warnings kept from the last download, or a note that there are none.</summary>
    public string ErrorsAndWarnings => Video.ErrorsAndWarningsText ?? Loc.T("VideoInfo.NoErrorsOrWarnings");

    public bool HasErrorsOrWarnings => Video.HasErrorsOrWarnings;

    private void ResetEdits()
    {
        EditDescription = Video.Description ?? string.Empty;
        EditFavorite = Video.IsFavorite;
        EditNew = Video.IsNew;
        EditWatchLater = Video.IsWatchLater;
        EditBookmarked = Video.IsBookmarked;
        EditWatched = Video.IsWatched;
    }

    [RelayCommand]
    private async Task SaveProperties()
    {
        if (_properties == null)
            return;

        var edit = new VideoPropertiesEdit(EditDescription, EditFavorite, EditNew, EditWatchLater, EditBookmarked, EditWatched);
        try
        {
            var saved = await _properties.SaveAsync(Video.Id, edit);
            if (saved == null)
            {
                EditMessage = Loc.T("VideoInfo.VideoIsGone");
                return;
            }

            Video.Description = saved.Description;
            Video.IsFavorite = saved.IsFavorite;
            Video.FavoriteChangedAt = saved.FavoriteChangedAt;
            Video.IsNew = saved.IsNew;
            Video.IsWatchLater = saved.IsWatchLater;
            Video.IsBookmarked = saved.IsBookmarked;
            Video.IsWatched = saved.IsWatched;
            Changed = true;
            EditMessage = Loc.T("VideoInfo.PropertiesSaved");
            OnPropertyChanged(string.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save video properties: VideoId={VideoId}", Video.Id);
            EditMessage = Loc.F("VideoInfo.CouldNotSave", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ChangeFile()
    {
        if (_properties == null || PickFile == null)
            return;

        var path = await PickFile();
        if (string.IsNullOrEmpty(path))
            return;

        try
        {
            var change = await _properties.SetFileAsync(Video.Id, path);
            if (change.Video is not { } saved)
            {
                EditMessage = Loc.Shown(change.Problem);
                return;
            }

            Video.FilePath = saved.FilePath;
            Video.FileSizeBytes = saved.FileSizeBytes;
            Video.Status = saved.Status;
            Video.DownloadedAt = saved.DownloadedAt;
            Video.FileRemovedAt = null;
            Video.IsMissing = false;
            Video.MissingDetectedAt = null;
            Video.MissingReason = null;
            Video.ErrorMessage = null;
            Changed = true;
            EditMessage = Loc.T("VideoInfo.FileChanged");
            OnPropertyChanged(string.Empty);
            await LoadFilesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to change the video's file: VideoId={VideoId}", Video.Id);
            EditMessage = Loc.F("VideoInfo.CouldNotSave", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ClearErrorsAndWarnings()
    {
        if (_properties == null || !Video.HasErrorsOrWarnings)
            return;

        try
        {
            await _properties.ClearErrorsAndWarningsAsync(Video.Id);
            Video.ErrorMessage = null;
            Video.WarningMessage = null;
            Changed = true;
            EditMessage = Loc.T("VideoInfo.ErrorsAndWarningsCleared");
            OnPropertyChanged(string.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to clear errors and warnings: VideoId={VideoId}", Video.Id);
            EditMessage = Loc.F("VideoInfo.CouldNotSave", ex.Message);
        }
    }

    // Computed properties for display
    public string Title => Video.Title;
    public string TitleOnSite => Video.TitleOnSiteText ?? string.Empty;
    public bool HasTitleOnSite => Video.IsRenamed;
    public string OtherTitle => Video.OtherTitleText ?? string.Empty;
    public bool HasOtherTitle => Video.OtherTitleText != null;
    public string VideoId => DuplicateDetectionService.ExtractId(Video.Url) ?? string.Empty;
    public bool HasVideoId => VideoId.Length > 0;
    public string Url => Video.Url ?? string.Empty;
    public string Description => Video.Description ?? Loc.T("VideoInfoDialog.NoDescriptionAvailable");
    public string Uploader => Video.Uploader ?? Loc.T("Common.Unknown");
    public string ChannelName => Video.Channel?.DisplayName ?? Video.Uploader ?? Loc.T("Common.Unknown");
    public string Status => Loc.Name(Video.Status);
    /// <summary>"Upcoming · starts Tue 18:00", "● Live" or "Was live".</summary>
    public string? LiveStatus => Video.LiveBadge;
    public bool HasLiveStatus => Video.LiveBadge != null;
    public string FilePath => Video.FilePath ?? Loc.T("Duplicates.NotDownloaded");
    public string ThumbnailPath => Video.ThumbnailFilePath ?? Video.ThumbnailUrl ?? string.Empty;

    public string Duration => Video.Duration.HasValue
        ? Video.Duration.Value.ToString(@"hh\:mm\:ss")
        : Loc.T("Common.Unknown");

    public string FileSize => (Video.FileSizeBytes ?? _sizeOnDisk) is { } size
        ? FormatFileSize(size)
        : Loc.T("Common.Unknown");

    public string Format => Video.Format ?? Loc.T("Common.Unknown");
    public string Quality => Video.Quality ?? Loc.T("Common.Unknown");

    /// <summary>The upload date, or "≈" and the date its place in the channel's list suggests.</summary>
    public string UploadDate => Video.UploadDate is { } date
        ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
        : Video.ListedDate is { } listed
            ? "≈ " + listed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : Loc.T("Common.Unknown");

    public string DownloadedAt => Video.DownloadedAt.HasValue
        ? Video.DownloadedAt.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        : Loc.T(HasFilePath ? "Common.Unknown" : "Duplicates.NotDownloaded");

    public string ViewCount => Video.ViewCount.HasValue
        ? Video.ViewCount.Value.ToString("N0")
        : Loc.T("Common.Unknown");

    public string LikeCount => Video.LikeCount.HasValue
        ? Video.LikeCount.Value.ToString("N0")
        : Loc.T("Common.Unknown");

    public bool HasFilePath => !string.IsNullOrEmpty(Video.FilePath);

    /// <summary>
    /// The dubbed audio tracks and subtitles saved as files with the video, in every language (they move, are renamed
    /// and are deleted with it). Empty until <see cref="LoadFilesAsync"/> has read its folder.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAudioAndSubtitleFiles))]
    private IReadOnlyList<LanguageFileRow> _audioAndSubtitleFiles = [];

    public bool HasAudioAndSubtitleFiles => AudioAndSubtitleFiles.Count > 0;

    /// <summary>Reads the video's other files off the window's thread: its folder can be large, or on a slow or sleeping drive.</summary>
    public async Task LoadFilesAsync()
    {
        var path = Video.FilePath;
        var (files, size) = await Task.Run(() => (ReadAudioAndSubtitleFiles(path, Video), SizeOf(path)));
        // The video can have been given another file meanwhile, which is read on its own
        if (path != Video.FilePath)
            return;
        AudioAndSubtitleFiles = files;
        _sizeOnDisk = size;
        OnPropertyChanged(nameof(FileSize));
    }

    /// <summary>Fills in details the library does not have. Null when that cannot be done here.</summary>
    public IMetadataRefreshService? MetadataRefresh { get; init; }

    /// <summary>That missing details are being read, or why the site did not give them; null when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetailsMessage))]
    private string? _detailsMessage;

    public bool HasDetailsMessage => !string.IsNullOrEmpty(DetailsMessage);

    [ObservableProperty]
    private bool _isReadingDetails;

    /// <summary>
    /// Reads what the library does not know about the video (only a download reads everything) from its files, else from
    /// the site, and shows it. A description being typed stays.
    /// </summary>
    public async Task FillMissingDetailsAsync()
    {
        if (MetadataRefresh is not { } refresh || Video.Id == 0)
            return;

        IsReadingDetails = true;
        DetailsMessage = Loc.T("VideoInfo.ReadingDetails");
        try
        {
            var result = await Task.Run(() => refresh.FillMissingAsync(Video.Id));
            if (result.Video is { } filled)
                Show(filled);
            DetailsMessage = result.Problem == null ? null : Loc.F("VideoInfo.DetailsNotRead", result.Problem);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fill in missing details: VideoId={VideoId}", Video.Id);
            DetailsMessage = Loc.F("VideoInfo.DetailsNotRead", ex.Message);
        }
        finally
        {
            IsReadingDetails = false;
        }
    }

    private void Show(Video filled)
    {
        if (string.IsNullOrEmpty(Video.Description) && !string.IsNullOrEmpty(filled.Description))
        {
            Video.Description = filled.Description;
            if (EditDescription.Length == 0)
                EditDescription = filled.Description;
        }

        Video.Uploader = filled.Uploader;
        (Video.UploadDate, Video.UploadDateFromFile) = (filled.UploadDate, filled.UploadDateFromFile);
        Video.Duration = filled.Duration;
        Video.ViewCount = filled.ViewCount;
        Video.LikeCount = filled.LikeCount;
        Video.AgeLimit = filled.AgeLimit;
        Video.Format = filled.Format;
        Video.Quality = filled.Quality;
        Video.FileSizeBytes = filled.FileSizeBytes;
        Video.ThumbnailUrl = filled.ThumbnailUrl;
        Video.OtherTitle = filled.OtherTitle;
        Changed = true;
        OnPropertyChanged(string.Empty);
    }

    /// <summary>The file's size on disk: files that were not downloaded by Jo3ba can have none in the library.</summary>
    private long? _sizeOnDisk;

    private static long? SizeOf(string? path)
    {
        try
        {
            return !string.IsNullOrEmpty(path) && new FileInfo(path) is { Exists: true } file ? file.Length : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<LanguageFileRow> ReadAudioAndSubtitleFiles(string? videoPath, Video? video = null)
    {
        if (string.IsNullOrEmpty(videoPath) || !SafeFileExists(videoPath))
            return [];
        try
        {
            return Data.LanguageFiles.Of(videoPath, video == null
                    ? Data.MisplacedVideoMover.CompanionFiles(videoPath) : Data.MisplacedVideoMover.CompanionFiles(video))
                .Select(entry => new LanguageFileRow(
                    Loc.T(entry.IsSubtitles ? "VideoInfo.Subtitles" : "VideoInfo.DubbedAudio"),
                    entry.Language == "und"
                        ? Loc.T("VideoInfo.LanguageNotGiven")
                        : PlayerTrackLabels.Language(entry.Language) ?? entry.Language,
                    Path.GetFileName(entry.Path),
                    entry.Path))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            LoggerService.ForContext<VideoInfoDialogViewModel>().LogWarning(
                "Could not list the audio tracks and subtitles of {Path}: {Error}", videoPath, ex.Message);
            return [];
        }
    }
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
                    SystemShell.StartWith("open", "-R", Video.FilePath!);
                }
                else if (folderExists)
                {
                    SystemShell.StartWith("open", folder!);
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

/// <summary>One dubbed audio track or subtitle file of a video, as its details list it.</summary>
public sealed record LanguageFileRow(string Kind, string Language, string FileName, string Path) : ShownRecord;
