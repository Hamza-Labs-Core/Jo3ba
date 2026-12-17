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
/// The comments of a video from its menu: "Comments…" shows the saved ones, "Get comments" fetches them first.
/// </summary>
public partial class LibraryViewModel
{
    private IVideoCommentsService? _commentsService;

    /// <summary>Reads and fetches comments; the app's by default.</summary>
    internal IVideoCommentsService? CommentsService
    {
        get => _commentsService ??= App.ServiceProvider?.GetService<IVideoCommentsService>();
        set => _commentsService = value;
    }

    /// <summary>Shows the comments window; a modal window over the main one by default.</summary>
    internal Func<VideoCommentsViewModel, Task>? ShowCommentsWindow { get; set; }

    [RelayCommand]
    private Task ShowCommentsAsync(Video? video) => OpenCommentsAsync(video ?? SelectedVideo, fetch: false);

    [RelayCommand]
    private Task GetCommentsAsync(Video? video) => OpenCommentsAsync(video ?? SelectedVideo, fetch: true);

    private async Task OpenCommentsAsync(Video? video, bool fetch)
    {
        if (video == null)
            return;

        var service = CommentsService;
        if (service == null)
        {
            _logger.LogError("Comments are not available: no comments service");
            return;
        }

        try
        {
            _logger.LogInformation("Opening the comments of video {VideoId} ({Url}), Fetch={Fetch}", video.Id, video.Url, fetch);
            var viewModel = new VideoCommentsViewModel(video, service);
            var shown = (ShowCommentsWindow ?? ShowCommentsDialogAsync)(viewModel);
            await viewModel.LoadAsync();
            if (fetch && viewModel.GetCommentsCommand.CanExecute(null))
                await viewModel.GetCommentsCommand.ExecuteAsync(null);
            await shown;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not show the comments of video {VideoId}", video.Id);
            ShowResult(Loc.F("Comments.CouldNotRead", ex.Message), isError: true);
        }
    }

    private static async Task ShowCommentsDialogAsync(VideoCommentsViewModel viewModel)
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            await new VideoCommentsDialog(viewModel).ShowDialog(owner);
    }
}
