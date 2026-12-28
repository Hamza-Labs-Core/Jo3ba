using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace MakeItOffline.Avalonia.Views;

/// <summary>
/// Plays videos with the player chosen in Settings → General → Playback: the built-in player, the system's
/// default app or another program. Every Play, Play All and Shuffle goes through here.
/// </summary>
public static class VideoPlayback
{
    /// <summary>
    /// Plays <paramref name="videos"/> from <paramref name="startIndex"/>. The built-in player has the whole
    /// list for Next and Previous; another program gets only the video at <paramref name="startIndex"/>. With
    /// <paramref name="playAll"/> or <paramref name="shuffle"/> both play on through the list. The built-in player is waited for until it closes; another program is
    /// only started. A notice says when the video could not be played.
    /// </summary>
    public static async Task PlayAsync(Window owner, IReadOnlyList<Video> videos, int startIndex = 0, bool shuffle = false, bool playAll = false)
    {
        if (videos.Count == 0)
            return;

        var launcher = CreateLauncher();
        if (launcher == null || launcher.UsesBuiltInPlayer)
        {
            await PlayerWindow.ShowQueueAsync(owner, videos, startIndex, shuffle, playAll);
            return;
        }

        Report(await launcher.PlayAsync(videos, startIndex, shuffle, playAll));
    }

    /// <summary>Queue and Find Duplicates play a single video outside the library view.</summary>
    public static async Task PlayAsync(Window owner, Video video)
    {
        await PlayAsync(owner, [video]);
        if (video.Id > 0 && (owner.DataContext as MainWindowViewModel ?? owner.Owner?.DataContext as MainWindowViewModel) is { } main)
            await main.RefreshLibraryAfterPlaybackAsync();
    }

    /// <summary>
    /// Plays a file that is not in the library, such as a repaired download, in the player program when one is
    /// chosen. Returns false when no player program is chosen, so the caller opens the file its own way.
    /// </summary>
    public static bool TryPlayFileInPlayerProgram(string path)
    {
        if (CreateLauncher() is not { Choice: VideoPlayerChoice.External } launcher)
            return false;

        Report(launcher.OpenWithPlayerProgram([path]));
        return true;
    }

    private static VideoLauncher? CreateLauncher()
    {
        var services = App.ServiceProvider;
        return services?.GetService<AppSettings>() is { } settings
            ? new VideoLauncher(settings, services.GetRequiredService<IVideoStateService>(), services.GetService<ILoggerService>())
            : null;
    }

    private static void Report(string? error)
    {
        if (error != null)
            App.ServiceProvider?.GetService<INotificationService>()?.ShowError(VideoLauncher.ErrorTitle, error);
    }
}
