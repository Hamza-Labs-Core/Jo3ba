using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Channels;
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
    private delegate Task SelectInPlayer(string title, Func<VideoPlayerViewModel, Task> load);
    private static SelectInPlayer? _selectInPlayer;

    /// <summary>Plays the selection in the existing player or opens one, then waits until it closes.</summary>
    public static Task ShowAsync(Window owner, Video video) =>
        ShowQueueAsync(owner, [video], startIndex: 0, shuffle: false);

    /// <summary>Shows the player for a playback queue and waits until closed. Play All and Shuffle play on through it.</summary>
    public static async Task ShowQueueAsync(Window owner, IReadOnlyList<Video> videos, int startIndex = 0, bool shuffle = false, bool playAll = false)
    {
        if (videos.Count == 0)
            return;

        var clampedStart = Math.Clamp(startIndex, 0, videos.Count - 1);
        await ShowPlayerAsync(owner, videos[clampedStart].Title, player => videos.Count > 1 || shuffle
            ? player.LoadQueueAsync(videos, clampedStart, shuffle, autoplay: true, playAll)
            : player.LoadVideoAsync(videos[clampedStart], autoplay: true));
    }

    /// <summary>Plays the videos that are ready, and each of <paramref name="later"/> after them when it comes.</summary>
    public static Task ShowGrowingAsync(Window owner, IReadOnlyList<Video> ready, ChannelReader<Video> later) =>
        ShowPlayerAsync(owner, ready[0].Title, player => player.LoadGrowingQueueAsync(ready, later));

    public static Task ShowOnlineAsync(Window owner, Video video) =>
        ShowPlayerAsync(owner, video.Title, player => player.LoadOnlineAsync(video));

    /// <summary>"Download and watch": plays the video from the web while it downloads.</summary>
    public static Task ShowStreamAsync(Window owner, Video video, Uri stream) =>
        ShowPlayerAsync(owner, video.Title, player => player.LoadStreamAsync(video, stream, autoplay: true));

    /// <summary>Whether the player window is open (one at a time).</summary>
    public static bool IsOpen => _selectInPlayer != null;

    private static async Task ShowPlayerAsync(Window owner, string title, Func<VideoPlayerViewModel, Task> start)
    {
        if (_selectInPlayer is { } select)
        {
            await select(title, start);
            return;
        }
        if (App.ServiceProvider is not { } services)
            return;

        // Every caller waits for the same session, including its final progress save.
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SelectInPlayer? switchVideo = null;
        try
        {
            // Open the window at once; the player engine's first load can take a minute (no plugin cache yet,
            // or Rosetta on Intel Macs), and the window should not wait for it
            var window = CreateWindow(title, out var surface);
            var startup = Task.CompletedTask;
            var stop = Task.CompletedTask;
            VideoPlayerViewModel? player = null;
            VideoPlayerView? view = null;
            PropertyChangedEventHandler? titleSync = null;
            var ready = false;
            switchVideo = (nextTitle, next) =>
            {
                window.Title = nextTitle;
                if (window.WindowState == WindowState.Minimized)
                    window.WindowState = WindowState.Normal;
                window.Activate();
                // A selection during engine warm-up replaces the initial selection.
                if (ready && player != null)
                    startup = player.SelectVideoAsync(next);
                else
                    start = next;
                return finished.Task;
            };
            _selectInPlayer = switchVideo;
            window.Closing += (_, _) =>
            {
                _selectInPlayer = null;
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
                view.Loaded += (_, _) =>
                {
                    if (ready || closed.IsCompleted)
                        return;
                    ready = true;
                    startup = loading.SelectVideoAsync(start);
                };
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
            if (_selectInPlayer == switchVideo)
                _selectInPlayer = null;
            finished.TrySetResult();
        }
    }

    internal static Window CreateWindow(string title, out ContentControl surface)
    {
        using var icon = AssetLoader.Open(new Uri("avares://Jo3ba/Assets/Brand/jo3ba.ico"));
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
