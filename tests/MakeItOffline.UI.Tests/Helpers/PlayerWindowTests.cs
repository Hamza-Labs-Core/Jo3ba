using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace MakeItOffline.UI.Tests.Helpers;

public class PlayerWindowTests
{
    [AvaloniaFact]
    public async Task LibraryAcceptsClicksWhilePlayerIsOpen()
    {
        var clicks = 0;
        var button = new Button { Content = "Library", Width = 100, Height = 40 };
        button.Click += (_, _) => clicks++;
        var library = new Window { Content = button, Width = 100, Height = 40 };
        var player = new Window();
        library.Show();
        try
        {
            var closed = PlayerWindow.ShowIndependently(player, library);
            player.Owner.Should().BeNull();
            library.Activate();
            library.MouseDown(new Point(20, 20), MouseButton.Left);
            library.MouseUp(new Point(20, 20), MouseButton.Left);
            clicks.Should().Be(1);
            player.IsVisible.Should().BeTrue();
            closed.IsCompleted.Should().BeFalse();

            player.Close();
            await closed.WaitAsync(TimeSpan.FromSeconds(2));
            library.IsVisible.Should().BeTrue();
        }
        finally
        {
            library.Close();
        }
    }

    [AvaloniaFact]
    public async Task ClosingLauncherAlsoClosesPlayer()
    {
        var library = new Window();
        var player = new Window();
        library.Show();
        var closed = PlayerWindow.ShowIndependently(player, library);
        library.Close();
        await closed.WaitAsync(TimeSpan.FromSeconds(2));
        player.IsVisible.Should().BeFalse();
    }

    /// <summary>
    /// The player's keys work wherever the focus is in its window: on macOS it went back to the window itself now and
    /// then after a click on the video or a change of fullscreen, and F, Esc or Space did nothing.
    /// </summary>
    [AvaloniaFact]
    public void PlayerKeys_WorkWhenNothingInThePlayerHasTheFocus()
    {
        using var vm = new VideoPlayerViewModel(Substitute.For<IVideoPlayerService>(),
            Substitute.For<IWatchHistoryRepository>(), NullLogger<VideoPlayerViewModel>.Instance);
        var window = new Window { Width = 1000, Height = 700, Content = new VideoPlayerView { DataContext = vm } };
        window.Show();
        try
        {
            window.FocusManager!.GetFocusedElement().Should().Match(focused => focused == null || focused == window,
                "the keys must come to the window itself, outside the player");

            window.KeyPress(Key.F, RawInputModifiers.None, PhysicalKey.F, "f");
            vm.IsFullscreen.Should().BeTrue();
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            vm.IsFullscreen.Should().BeFalse();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void PlayerKeys_WorkWhenThePlayerHasTheFocus_AndLeaveAButtonOutsideItAlone()
    {
        using var vm = new VideoPlayerViewModel(Substitute.For<IVideoPlayerService>(),
            Substitute.For<IWatchHistoryRepository>(), NullLogger<VideoPlayerViewModel>.Instance);
        var outside = new Button { Content = "Title bar" };
        var layout = new DockPanel();
        DockPanel.SetDock(outside, Dock.Top);
        layout.Children.Add(outside);
        layout.Children.Add(new VideoPlayerView { DataContext = vm });
        var window = new Window { Width = 1000, Height = 700, Content = layout };
        window.Show();
        try
        {
            outside.Focus().Should().BeTrue();
            window.KeyPress(Key.F, RawInputModifiers.None, PhysicalKey.F, "f");
            vm.IsFullscreen.Should().BeFalse();

            // The player itself has the focus after a click on the video
            window.FindDescendantOfType<VideoPlayerView>()!.Focus().Should().BeTrue();
            window.KeyPress(Key.F, RawInputModifiers.None, PhysicalKey.F, "f");
            vm.IsFullscreen.Should().BeTrue();
        }
        finally
        {
            window.Close();
        }
    }
}
