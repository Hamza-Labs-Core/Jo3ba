using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using FluentAssertions;
using MakeItOffline.Avalonia.Views;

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
}
