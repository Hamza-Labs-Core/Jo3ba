using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace MakeItOffline.UI.Tests.Helpers;

/// <summary>The right-click menu of text that can be selected, such as a terminal's output.</summary>
public class CopyMenuTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_AfterSelectAll_IsOnAndCopiesEverything(bool secondText)
    {
        var first = new SelectableTextBlock { Text = "first\nline", Height = 60 };
        var second = new SelectableTextBlock { Text = "second\nline", Height = 60 };
        var window = new Window { Content = new StackPanel { Children = { first, second } }, Width = 400, Height = 300 };
        window.Show();
        try
        {
            var text = secondText ? second : first;
            // The menu was open on the other one before
            RightClick(window, secondText ? first : second);
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

            window.MouseDown(At(window, text), MouseButton.Left);
            window.MouseUp(At(window, text), MouseButton.Left);
            window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
            RightClick(window, text);

            var menu = Assert.IsAssignableFrom<MenuFlyout>(text.ContextFlyout);
            Assert.True(menu.IsOpen);
            var copy = menu.Items.OfType<MenuItem>().First();
            Assert.True(copy.IsEffectivelyEnabled, $"Selected: {text.SelectedText}");
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(text.Text, await window.Clipboard!.TryGetTextAsync());
        }
        finally
        {
            window.Close();
        }
    }

    private static Point At(Window window, Visual control) => control.TranslatePoint(new Point(10, 10), window)!.Value;

    private static void RightClick(Window window, Visual control)
    {
        window.MouseDown(At(window, control), MouseButton.Right);
        window.MouseUp(At(window, control), MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
    }
}
