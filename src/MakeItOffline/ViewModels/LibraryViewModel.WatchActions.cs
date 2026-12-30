using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>A mirror in the Open on menu, with the video it is for (null: the selected videos).</summary>
public sealed record MirrorTarget(MirrorInstance Mirror, Video? Video);

/// <summary>"Download and watch" of several videos.</summary>
/// <param name="Chosen">All of them, in the order they were selected.</param>
/// <param name="Ready">Those with a file now.</param>
/// <param name="Later">Those whose download has ended since, as they come; complete when all have ended.</param>
public sealed record WatchList(IReadOnlyList<Video> Chosen, IReadOnlyList<Video> Ready, ChannelReader<Video> Later);

/// <summary>
/// Watching and converting one video (its menu) or the selected ones (the toolbar): on the website, on a mirror, in the
/// player, or once downloaded (Tartube: the Watch, Download and watch and Process with FFmpeg menus).
/// </summary>
public partial class LibraryViewModel
{
    /// <summary>How many pages or folders one click opens at most, so that a big selection cannot flood the desktop.</summary>
    internal const int MaxOpened = 20;

    /// <summary>The mirrors a video can be opened on, from Settings.</summary>
    public IReadOnlyList<MirrorInstance> Mirrors => _mirrorService?.GetMirrors() ?? [];

    [RelayCommand]
    private Task OpenInBrowserAsync(Video? video) => OpenPagesAsync(
        PageVideos(video), v => _mirrorService?.ResolveBrowserUrl(v.Url) ?? v.Url, Loc.T("Library.NoPageToOpen"));

    [RelayCommand]
    private Task OpenInMirrorAsync(Video? video) => OpenPagesAsync(
        PageVideos(video), v => _mirrorService?.TryGetMirrorUrl(v.Url), Loc.T("Library.NoMirrorPage"));

    /// <summary>Open on: one of the mirrors of Settings, whichever is the active one.</summary>
    [RelayCommand]
    private Task OpenOnMirrorAsync(MirrorTarget? target) => target == null
        ? Task.CompletedTask
        : OpenPagesAsync(PageVideos(target.Video), v => _mirrorService?.TryGetMirrorUrl(v.Url, target.Mirror), Loc.T("Library.NoMirrorPage"));

    /// <summary>The video of a menu; else the selected ones, or outside select mode the current one.</summary>
    private IReadOnlyList<Video> PageVideos(Video? video) =>
        video != null ? [video] : IsSelectionMode ? SelectedVideos.ToList() : SelectedVideo is { } current ? [current] : [];

    /// <summary>
    /// Opens the videos' pages in the browser. As in Tartube, a video opened this way is no longer new and leaves Watch
    /// later.
    /// </summary>
    private async Task OpenPagesAsync(IReadOnlyList<Video> videos, Func<Video, string?> address, string nothingToOpen)
    {
        var pages = videos
            .Where(v => !string.IsNullOrWhiteSpace(v.Url))
            .Select(v => (Video: v, Page: Uri.TryCreate(address(v), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null))
            .Where(p => p.Page != null)
            .ToList();
        if (pages.Count == 0)
        {
            if (videos.Count > 0)
            {
                _logger.LogWarning("None of {Count} videos has a page to open", videos.Count);
                ShowResult(nothingToOpen, isError: true);
            }
            return;
        }

        var opened = new List<Video>();
        foreach (var (video, page) in pages.Take(MaxOpened))
        {
            try
            {
                SystemShell.Start(new ProcessStartInfo { FileName = page!.AbsoluteUri, UseShellExecute = true });
                _logger.LogInformation("Opened video in browser: {Url} (Original: {OriginalUrl})", page.AbsoluteUri, video.Url);
                opened.Add(video);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error opening video in browser: {VideoId}", video.Id);
                ShowResult(Loc.F("Library.CouldNotOpenPage", ex.Message), isError: true);
                break;
            }
        }

        if (opened.Count == MaxOpened && pages.Count > MaxOpened)
            ShowResult(Loc.F("Library.OpenedFirstPages", MaxOpened, pages.Count));

        await ClearWaitingMarksAsync(opened);
    }

    private async Task ClearWaitingMarksAsync(IReadOnlyCollection<Video> videos)
    {
        var fresh = videos.Where(v => v.Id > 0 && v.IsNew).Select(v => v.Id).ToList();
        var waiting = videos.Where(v => v.Id > 0 && v.IsWatchLater).Select(v => v.Id).ToList();
        if (fresh.Count == 0 && waiting.Count == 0)
            return;

        try
        {
            if (fresh.Count > 0)
                await _videoStateService.SetNewAsync(fresh, false);
            if (waiting.Count > 0)
                await _videoStateService.SetWatchLaterAsync(waiting, false);
        }
        catch (Exception ex)
        {
            // The page is open: a mark that could not be saved is no reason to say that it failed
            _logger.LogError(ex, "Could not clear the New and Watch later marks of {Count} opened videos", videos.Count);
            return;
        }

        await UpdateRowsAsync(fresh.Concat(waiting));
    }

    /// <summary>The selected videos with a file, in the order they were selected; says so when there are none.</summary>
    public IReadOnlyList<Video> SelectedForPlayback()
    {
        var videos = SelectedVideos.Where(v => !string.IsNullOrWhiteSpace(v.FilePath)).ToList();
        _logger.LogInformation("Playing the selection: {Playable} of {Count} videos have a file", videos.Count, SelectedVideos.Count);
        if (videos.Count == 0)
            ShowResult(Loc.T("Library.SelectionHasNoFiles"), isError: true);
        return videos;
    }

    /// <summary>
    /// Download and watch for the selected videos: queues those without a file and gives the ones that can be played now,
    /// in the order they were selected, and each of the others when its download ends. Null: nothing to play (the reason
    /// is shown). With <paramref name="temporary"/> they are downloaded into the Temporary folder.
    /// </summary>
    public async Task<WatchList?> DownloadAndWatchSelectedAsync(bool temporary = false, CancellationToken cancellationToken = default)
    {
        var chosen = SelectedVideos.ToList();
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "DownloadAndWatchSelected", chosen.Count, Temporary = temporary });
        if (chosen.Count == 0)
            return null;

        var ready = chosen.Where(HasFile).ToList();
        var missing = chosen.Where(v => !HasFile(v) && DownloadAndWatch.CanWatch(v) && !v.IsWaitingLivestream).ToList();
        var downloads = new List<(Video Video, Task<string?> File)>();
        if (missing.Count > 0)
        {
            if (WatchQueue() is not { } queue)
            {
                _logger.LogError("Download and watch: the download queue is not available");
                ShowResult(Loc.T("DownloadAndWatch.NoQueue"), isError: true);
                return null;
            }

            foreach (var video in missing)
            {
                try
                {
                    // One at a time: the queue's database work must not overlap
                    await queue.RemoveEndedAsync(video.Url);
                    if (temporary)
                        await AddTemporaryAsync(queue, video, Models.DownloadPriority.High);
                    else
                        await QueueByHandAsync(queue, video, Models.DownloadPriority.High);
                    downloads.Add((video, DownloadAndWatch.WaitForFileAsync(queue, video.Url, cancellationToken)));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Download and watch: could not queue video {VideoId}", video.Id);
                }
            }

            ShowResult(Loc.F("DownloadAndWatch.PlaysAsTheyAreReady", downloads.Count));
        }

        SelectedVideos.Clear();
        var later = System.Threading.Channels.Channel.CreateUnbounded<Video>();
        _ = GiveWhenDownloadedAsync(later.Writer, downloads, ready.Count, chosen.Count);
        return new WatchList(chosen, ready, later.Reader);
    }

    private async Task GiveWhenDownloadedAsync(ChannelWriter<Video> later, IReadOnlyList<(Video Video, Task<string?> File)> downloads, int ready, int chosen)
    {
        var playable = ready;
        async Task GiveAsync(Video video, Task<string?> download)
        {
            if (await download is not { } file)
                return;
            video.FilePath = file;
            if (!HasFile(video))
                return;
            playable++;
            later.TryWrite(video);
        }

        try
        {
            await Task.WhenAll(downloads.Select(d => GiveAsync(d.Video, d.File)));
            _logger.LogInformation("Download and watch: {Ready} of {Count} selected videos can be played", playable, chosen);
            if (playable < chosen)
                ShowResult(Loc.F("DownloadAndWatch.SomeNotDownloaded", playable, chosen), isError: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Download and watch: could not wait for the selected videos");
        }
        finally
        {
            later.TryComplete();
        }
    }

    private static bool HasFile(Video video) => !string.IsNullOrWhiteSpace(video.FilePath) && File.Exists(video.FilePath);

    /// <summary>Opens the folders of the selected videos, each folder once.</summary>
    [RelayCommand]
    private void OpenSelectedFolders()
    {
        var folders = SelectedVideos
            .Select(v => string.IsNullOrWhiteSpace(v.FilePath) ? null : Path.GetDirectoryName(v.FilePath))
            .Where(f => !string.IsNullOrEmpty(f) && Directory.Exists(f))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToList();
        if (folders.Count == 0)
        {
            ShowResult(Loc.T("Library.SelectionHasNoFiles"), isError: true);
            return;
        }

        try
        {
            foreach (var folder in folders.Take(MaxOpened))
                SystemShell.Start(new ProcessStartInfo { FileName = folder!, UseShellExecute = true });
            _logger.LogInformation("Opened {Opened} of {Count} folders of the selection", Math.Min(folders.Count, MaxOpened), folders.Count);
            if (folders.Count > MaxOpened)
                ShowResult(Loc.F("Library.OpenedFirstFolders", MaxOpened, folders.Count));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not open the folders of the selection");
            ShowResult(Loc.F("Library.CouldNotOpenFolder", ex.Message), isError: true);
        }
    }

    /// <summary>Show yt-dlp command… of a video's menu.</summary>
    public VideoCommandViewModel VideoCommand { get; } = new(LoggerService.ForContext<VideoCommandViewModel>());

    [RelayCommand]
    private Task ShowVideoCommandAsync(Video? video) => video == null || string.IsNullOrWhiteSpace(video.Url)
        ? Task.CompletedTask
        : VideoCommand.OpenAsync(video);

    /// <summary>Show yt-dlp command… of a channel or playlist in the sidebar.</summary>
    [RelayCommand]
    private Task ShowSourceCommandAsync(LibrarySidebarItem? item) =>
        ((object?)item?.Channel ?? item?.Playlist) is { } source ? VideoCommand.OpenAsync(source) : Task.CompletedTask;

    /// <summary>Raised to download videos into a folder of their own, outside the library (the queue screen asks where).</summary>
    public event Action<IReadOnlyList<string>>? DownloadOutsideRequested;

    /// <summary>Download outside the library… for one video, or the selected ones (Tartube: Add to Classic Mode tab).</summary>
    [RelayCommand]
    private void DownloadOutside(Video? video)
    {
        var urls = ChosenVideos(video).Select(v => v.Url).Where(url => !string.IsNullOrWhiteSpace(url)).ToList();
        if (urls.Count > 0)
            DownloadOutsideRequested?.Invoke(urls);
    }

    /// <summary>Opens the FFmpeg conversion dialog for one video (its menu), or for the selected ones (the toolbar).</summary>
    [RelayCommand]
    private void OpenConvertVideo(Video? video)
    {
        var videos = ChosenVideos(video).Where(v => !string.IsNullOrWhiteSpace(v.FilePath)).ToList();
        if (video != null)
            ConvertDialog.Open(video);
        else if (videos.Count > 0)
            ConvertDialog.Open(videos);
        else
            ShowResult(Loc.T("Library.SelectionHasNoFiles"), isError: true);
    }
}
