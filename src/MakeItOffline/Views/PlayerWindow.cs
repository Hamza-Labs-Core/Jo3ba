using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform;
using MakeItOffline.Avalonia.Views.Controls;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.Views;

/// <summary>
/// Opens a video or playback queue in the app's player window, from the Library or the download queue.
/// </summary>
public static class PlayerWindow
{
    private static bool _isOpen;

    /// <summary>Shows the player for <paramref name="video"/> and waits until it is closed. Ignored while one is open.</summary>
    public static Task ShowAsync(Window owner, Video video) =>
        ShowQueueAsync(owner, [video], startIndex: 0, shuffle: false);

    /// <summary>Shows the player for a continuous/shuffled playback queue and waits until closed.</summary>
    public static async Task ShowQueueAsync(Window owner, IReadOnlyList<Video> videos, int startIndex = 0, bool shuffle = false)
    {
        if (_isOpen || videos.Count == 0 || App.ServiceProvider is not { } services)
            return;

        var clampedStart = Math.Clamp(startIndex, 0, videos.Count - 1);
        _isOpen = true;
        try
        {
            // Open the window at once; the player engine's first load can take a minute (no plugin cache yet,
            // or Rosetta on Intel Macs), and the window should not wait for it
            var window = CreateWindow(videos[clampedStart].Title, out var surface);
            var startup = Task.CompletedTask;
            var stop = Task.CompletedTask;
            VideoPlayerViewModel? player = null;
            VideoPlayerView? view = null;
            PropertyChangedEventHandler? titleSync = null;
            window.Closing += (_, _) =>
            {
                if (player != null)
                {
                    if (titleSync != null)
                        player.PropertyChanged -= titleSync;
                    stop = player.StopAndSaveAsync();
                }
                view?.DetachPlayer();
            };

            using var scope = services.CreateScope();
            var closed = ShowIndependently(window, owner);
            try
            {
                await VideoPlayerService.WarmUpAsync(services.GetService<ILoggerService>());
                if (closed.IsCompleted)
                    return;

                player = ActivatorUtilities.CreateInstance<VideoPlayerViewModel>(scope.ServiceProvider);
                titleSync = (_, args) =>
                {
                    if (args.PropertyName == nameof(VideoPlayerViewModel.VideoTitle) && !string.IsNullOrEmpty(player.VideoTitle))
                        window.Title = player.VideoTitle;
                };
                player.PropertyChanged += titleSync;
                view = new VideoPlayerView { DataContext = player };
                var loading = player;
                // Play only once the video surface is in the window; otherwise LibVLC opens its own window
                view.Loaded += (_, _) => startup = videos.Count > 1 || shuffle
                    ? loading.LoadQueueAsync(videos, clampedStart, shuffle, autoplay: true)
                    : loading.LoadVideoAsync(videos[clampedStart], autoplay: true);
                surface.Content = view;
                await closed;
            }
            finally
            {
                if (!closed.IsCompleted)
                    window.Close();
                try
                {
                    await Task.WhenAll(startup, stop);
                }
                finally
                {
                    player?.Dispose();
                }
            }
        }
        finally
        {
            _isOpen = false;
        }
    }

    internal static Window CreateWindow(string title, out ContentControl surface)
    {
        using var icon = AssetLoader.Open(new Uri("avares://MakeItOffline.Avalonia/Assets/Brand/jo3ba.ico"));
        var window = new Window
        {
            Title = title,
            Icon = new WindowIcon(icon),
            Width = 1000,
            Height = 700,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        WindowTitleBar.Configure(window);
        surface = new ContentControl
        {
            HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = global::Avalonia.Layout.VerticalAlignment.Stretch,
            Content = new TextBlock
            {
                Text = Loc.T("Player.LoadingVideoPlayer"),
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center
            }
        };
        var layout = new DockPanel();
        if (window.ExtendClientAreaToDecorationsHint)
        {
            var titleBar = new WindowTitleBar();
            DockPanel.SetDock(titleBar, Dock.Top);
            layout.Children.Add(titleBar);
        }
        layout.Children.Add(surface);
        window.Content = layout;
        return window;
    }

    // Keep the library interactive and let it come in front of the player. Callers
    // still wait for playback to finish before refreshing their page.
    internal static Task ShowIndependently(Window window, Window launcher)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void ClosePlayer(object? sender, EventArgs e) => window.Close();
        window.Closed += (_, _) =>
        {
            launcher.Closed -= ClosePlayer;
            closed.TrySetResult();
        };
        window.Show();
        if (!closed.Task.IsCompleted)
            launcher.Closed += ClosePlayer;
        return closed.Task;
    }
}
