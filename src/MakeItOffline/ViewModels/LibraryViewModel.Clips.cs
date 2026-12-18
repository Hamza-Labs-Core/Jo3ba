using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Views;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>
/// A video's timestamps, and cutting a downloaded video, from its menu: Timestamps…, Create clips… and Remove
/// slices… (Tartube: the Timestamps tab, Create video clips, Remove video slices).
/// </summary>
public partial class LibraryViewModel
{
    private IVideoCutService? _cutService;

    /// <summary>Saves timestamps and cuts videos; the app's by default.</summary>
    internal IVideoCutService? CutService
    {
        get => _cutService ??= App.ServiceProvider?.GetService<IVideoCutService>();
        set => _cutService = value;
    }

    /// <summary>Shows the Timestamps window; a modal window over the main one by default.</summary>
    internal Func<VideoTimestampsViewModel, Task>? ShowTimestampsWindow { get; set; }

    /// <summary>Shows the Create clips or Remove slices window; a modal window over the main one by default.</summary>
    internal Func<VideoCutViewModel, Task>? ShowCutWindow { get; set; }

    [RelayCommand]
    private async Task ShowTimestampsAsync(Video? video)
    {
        video ??= SelectedVideo;
        if (video == null || CutService is not { } service)
        {
            if (video != null)
                _logger.LogError("Timestamps are not available: no cutting service");
            return;
        }

        try
        {
            _logger.LogInformation("Opening the timestamps of video {VideoId}", video.Id);
            var viewModel = new VideoTimestampsViewModel(video, service);
            await (ShowTimestampsWindow ?? ShowTimestampsDialogAsync)(viewModel);
            if (viewModel.Saved)
                ShowResult(Loc.F("Timestamps.Saved", video.Title));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not show the timestamps of video {VideoId}", video.Id);
            ShowResult(Loc.F("Timestamps.CouldNotSave", ex.Message), isError: true);
        }
    }

    [RelayCommand]
    private Task CreateClipsAsync(Video? video) => OpenCutAsync(video ?? SelectedVideo, VideoCutMode.Clips);

    [RelayCommand]
    private Task RemoveSlicesAsync(Video? video) => OpenCutAsync(video ?? SelectedVideo, VideoCutMode.Slices);

    private async Task OpenCutAsync(Video? video, VideoCutMode mode)
    {
        if (video == null)
            return;
        if (CutService is not { } service)
        {
            _logger.LogError("Cutting videos is not available: no cutting service");
            return;
        }

        try
        {
            _logger.LogInformation("Opening {Mode} for video {VideoId} ({Path})", mode, video.Id, video.FilePath ?? "");
            var viewModel = new VideoCutViewModel(video, service, mode);
            await (ShowCutWindow ?? ShowCutDialogAsync)(viewModel);
            if (!viewModel.Changed)
                return;

            await RefreshCurrentPageAsync();
            await RefreshSystemViewCountsAsync();
            ShowResult(viewModel.StatusText);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not show {Mode} for video {VideoId}", mode, video.Id);
            ShowResult(ex.Message, isError: true);
        }
    }

    private static async Task ShowTimestampsDialogAsync(VideoTimestampsViewModel viewModel)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            await new VideoTimestampsDialog(viewModel).ShowDialog(owner);
    }

    private static async Task ShowCutDialogAsync(VideoCutViewModel viewModel)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            await new VideoCutDialog(viewModel).ShowDialog(owner);
    }
}
