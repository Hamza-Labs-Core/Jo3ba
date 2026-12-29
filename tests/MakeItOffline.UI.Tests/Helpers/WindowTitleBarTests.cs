using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.Avalonia.Views.Controls;
using Microsoft.Extensions.Logging.Abstractions;

namespace MakeItOffline.UI.Tests.Helpers;

public class WindowTitleBarTests
{
    [AvaloniaFact]
    public void CaptionButtons_ChangeWindowStateAndRespectCancelledClose()
    {
        var bar = new WindowTitleBar();
        var window = new Window { ExtendClientAreaToDecorationsHint = true, Content = bar, Width = 800, Height = 300 };
        window.Show();
        try
        {
            Click(window, Button(bar, "Maximize window"));
            Assert.Equal(WindowState.Maximized, window.WindowState);
            Click(window, Button(bar, "Restore window"));
            Assert.Equal(WindowState.Normal, window.WindowState);
            Click(window, Button(bar, "Minimize window"));
            Assert.Equal(WindowState.Minimized, window.WindowState);
            window.WindowState = WindowState.Normal;

            var closing = false;
            void Cancel(object? sender, WindowClosingEventArgs args)
            {
                closing = true;
                args.Cancel = true;
            }
            window.Closing += Cancel;
            Click(window, Button(bar, "Close window"));
            Assert.True(closing);
            Assert.True(window.IsVisible);
            window.Closing -= Cancel;
            Click(window, Button(bar, "Close window"));
            Assert.False(window.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [Theory]
    [InlineData(0, 0, Win32Properties.Win32HitTestValue.TopLeft)]
    [InlineData(7, 400, Win32Properties.Win32HitTestValue.Left)]
    [InlineData(8, 7, Win32Properties.Win32HitTestValue.Top)]
    [InlineData(992, 7, Win32Properties.Win32HitTestValue.TopRight)]
    [InlineData(992, 8, Win32Properties.Win32HitTestValue.Right)]
    [InlineData(999, 799, Win32Properties.Win32HitTestValue.BottomRight)]
    [InlineData(991, 792, Win32Properties.Win32HitTestValue.Bottom)]
    [InlineData(7, 792, Win32Properties.Win32HitTestValue.BottomLeft)]
    [InlineData(8, 8, Win32Properties.Win32HitTestValue.Nowhere)]
    [InlineData(-3, 400, Win32Properties.Win32HitTestValue.Nowhere)]
    public void ResizeBand_UsesPhysicalPixels(int x, int y, Win32Properties.Win32HitTestValue expected)
    {
        foreach (var scale in new[] { 1.0, 1.25, 2.0 })
            Assert.Equal(expected, WindowTitleBar.ResizeEdge(new Point(x / scale, y / scale),
                new Size(1000 / scale, 800 / scale), 8 / scale));
    }

    [Theory]
    [InlineData(1, 7, 8)]
    [InlineData(1.5, 10, 11)]
    [InlineData(2, 16, 16)]
    public void MaximizedPadding_AccountsForTheWholeFrame(double scale, int reported, int actual)
    {
        var work = new PixelRect(-1920, 40, 1920, 1040);
        var client = new PixelRect(work.X - actual, work.Y - actual, work.Width + 2 * actual, work.Height + 2 * actual);
        var padding = WindowTitleBar.MaximizedPadding(new Thickness(reported / scale), client, work, scale);
        Assert.Equal(new Thickness(actual / scale), padding);
    }

    [Theory]
    [InlineData(0xA0, 9, false, nameof(WindowTitleBar.MaximizeButtonAction.Track))]
    [InlineData(0xA0, 9, true, nameof(WindowTitleBar.MaximizeButtonAction.Track))]
    [InlineData(0xA0, 2, true, nameof(WindowTitleBar.MaximizeButtonAction.Leave))]
    [InlineData(0xA0, 12, true, nameof(WindowTitleBar.MaximizeButtonAction.Leave))]
    [InlineData(0xA0, 2, false, nameof(WindowTitleBar.MaximizeButtonAction.None))]
    [InlineData(0x2A2, 0, true, nameof(WindowTitleBar.MaximizeButtonAction.Leave))]
    [InlineData(0x2A2, 0, false, nameof(WindowTitleBar.MaximizeButtonAction.None))]
    [InlineData(0xA3, 9, false, nameof(WindowTitleBar.MaximizeButtonAction.Press))]
    [InlineData(0xA3, 2, false, nameof(WindowTitleBar.MaximizeButtonAction.None))]
    [InlineData(0xA1, 9, true, nameof(WindowTitleBar.MaximizeButtonAction.None))]
    [InlineData(0xA2, 9, true, nameof(WindowTitleBar.MaximizeButtonAction.None))]
    [InlineData(0x200, 1, true, nameof(WindowTitleBar.MaximizeButtonAction.None))]
    public void MaximizeButton_NonClientMessages(int message, int hitTest, bool hovering, string expected)
    {
        // WM_NCLBUTTONDOWN/UP (0xA1/0xA2) are left to Avalonia, which forwards them to the button.
        Assert.Equal(expected, WindowTitleBar.MaximizeButtonMessage((uint)message, hitTest, hovering).ToString());
    }

    [AvaloniaFact]
    public void RightToLeft_PutsCloseAtTheLeftEdge()
    {
        var bar = new WindowTitleBar { FlowDirection = FlowDirection.RightToLeft };
        var window = new Window { ExtendClientAreaToDecorationsHint = true, Content = bar, Width = 800, Height = 50 };
        window.Show();
        try
        {
            using var frame = window.CaptureRenderedFrame();
            var close = Center(window, Button(bar, "Close window"));
            var maximize = Center(window, Button(bar, "Maximize window"));
            var minimize = Center(window, Button(bar, "Minimize window"));
            Assert.InRange(close.X, 0, 46);
            Assert.True(close.X < maximize.X && maximize.X < minimize.X);
            // Snap Layouts follows the button wherever the flipped bar puts it.
            Assert.Equal(Win32Properties.Win32HitTestValue.MaxButton, HitTest(window, maximize));
            Assert.Equal(Win32Properties.Win32HitTestValue.Client, HitTest(window, minimize));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void NativeDecorations_LeaveOnlyTheToolbarInTheRow()
    {
        var search = new TextBox();
        var bar = new WindowTitleBar { Toolbar = search };
        var window = new Window { Content = bar, Title = "Native title", Width = 800, Height = 50 };
        window.Show();
        try
        {
            using var frame = window.CaptureRenderedFrame();
            Assert.DoesNotContain(bar.GetVisualDescendants().OfType<TextBlock>(),
                t => t.IsEffectivelyVisible && t.Text == window.Title);
            Assert.DoesNotContain(bar.GetVisualDescendants().OfType<Button>(),
                b => b.IsEffectivelyVisible && b.Classes.Contains("Caption"));
            Assert.True(search.Bounds.Width > window.Bounds.Width - 40);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void TitleBar_RendersAndTracksEveryTheme()
    {
        var themes = new ThemeService(new SettingsService(), NullLogger<ThemeService>.Instance);
        var bar = new WindowTitleBar();
        var window = new Window { ExtendClientAreaToDecorationsHint = true, Content = bar, Title = "Make-It-Offline", Width = 800, Height = 50 };
        window.Show();
        try
        {
            foreach (var theme in themes.AvailableThemes)
            {
                themes.SetTheme(theme.Id);
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                var background = bar.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("TitlebarChrome"));
                var title = bar.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == window.Title);
                Assert.Equal(window.FindResource("TitlebarBackgroundColor"), ((ISolidColorBrush)background.Background!).Color);
                Assert.Equal(window.FindResource("TextPrimaryColor"), ((ISolidColorBrush)title.Foreground!).Color);
                Assert.NotNull(bar.GetVisualDescendants().OfType<Image>().Single().Source);
                Assert.True(Button(bar, "Close window").IsEffectivelyVisible);
            }
        }
        finally
        {
            themes.SetTheme("ClassicDark");
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Player_FollowsTitleAndReclaimsTheRowOnlyInFullscreen()
    {
        var window = PlayerWindow.CreateWindow("First", out var surface);
        window.Show();
        try
        {
            Assert.NotNull(window.Icon);
            Assert.Equal(OperatingSystem.IsWindows(), window.ExtendClientAreaToDecorationsHint);
            if (!OperatingSystem.IsWindows())
            {
                Assert.Empty(window.GetVisualDescendants().OfType<WindowTitleBar>());
                return;
            }

            var bar = window.GetVisualDescendants().OfType<WindowTitleBar>().Single();
            using var frame = window.CaptureRenderedFrame();
            Assert.Equal(Win32Properties.Win32HitTestValue.Caption, HitTest(window, new Point(50, 25)));
            Assert.Equal(Win32Properties.Win32HitTestValue.MaxButton, HitTest(window, Center(window, Button(bar, "Maximize window"))));
            Assert.Equal(Win32Properties.Win32HitTestValue.Client, HitTest(window, Center(window, surface)));
            window.Title = "Second";
            Assert.Contains(bar.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Second");
            window.WindowState = WindowState.Maximized;
            Assert.True(bar.IsVisible);
            window.WindowState = WindowState.FullScreen;
            Assert.False(bar.IsVisible);
            window.UpdateLayout();
            Assert.Equal(0, surface.Bounds.Y);
            window.WindowState = WindowState.Maximized;
            Assert.True(bar.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(800, 0)]
    [InlineData(800, 1)]
    [InlineData(800, 2)]
    [InlineData(1360, 0)]
    [InlineData(1360, 1)]
    [InlineData(1360, 2)]
    public void MainToolbar_HitTestsReachSearchAndActions(int width, int layout)
    {
        var window = new MainWindow { Width = width, Title = "Make-It-Offline" };
        // Supply commands and select the visible layout without starting library or download services.
        var toolbar = window.FindControl<Grid>("MainToolbar")!;
        toolbar.IsEnabled = true;
        foreach (var button in toolbar.GetVisualDescendants().OfType<Button>())
        {
            button.Command = new CommunityToolkit.Mvvm.Input.RelayCommand(() => { });
            button.IsEnabled = true;
        }
        var layouts = window.FindControl<Grid>("ToolbarLayouts")!.Children;
        for (var index = 0; index < layouts.Count; index++)
            layouts[index].IsVisible = index == layout;

        window.Show();
        try
        {
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            Assert.Equal(OperatingSystem.IsWindows(), window.ExtendClientAreaToDecorationsHint);
            Assert.Equal(SystemDecorations.Full, window.SystemDecorations);
            var bar = window.GetVisualDescendants().OfType<WindowTitleBar>().Single();
            // With no view model the overlays default to visible. The caption must stay reachable.
            if (OperatingSystem.IsWindows())
            {
                AssertHit(window, Button(bar, "Close window"));
                AssertHit(window, Button(bar, "Minimize window"));
                Assert.Equal(Win32Properties.Win32HitTestValue.MaxButton,
                    HitTest(window, Center(window, Button(bar, "Maximize window"))));
                Assert.Equal(Win32Properties.Win32HitTestValue.Caption, HitTest(window, new Point(50, 25)));
            }
            else
            {
                Assert.DoesNotContain(bar.GetVisualDescendants().OfType<Button>(),
                    b => b.Classes.Contains("Caption") && b.IsEffectivelyVisible);
            }

            foreach (var action in new[] { "Settings", "More options", "Add Download", "Import from Tartube" })
                AssertHit(window, Button(bar, action));
            if (layout == 0)
            {
                var search = window.FindControl<TextBox>("GlobalSearchBox")!;
                AssertHit(window, search);
                Click(window, search);
                Assert.True(search.IsKeyboardFocusWithin);
            }
            else
            {
                AssertHit(window, Button(bar, "Queue"));
                AssertHit(window, Button(bar, "Subscriptions"));
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static Button Button(Control bar, string name) => bar.GetVisualDescendants().OfType<Button>()
        .Single(b => b.IsEffectivelyVisible && AutomationProperties.GetName(b) == name);

    private static Point Center(Window window, Control target) =>
        target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;

    private static void AssertHit(Window window, Control target)
    {
        var hit = Hit(window, Center(window, target));
        Assert.Contains(target, hit.GetSelfAndVisualAncestors());
        Assert.Equal(Win32Properties.Win32HitTestValue.Client, Win32Properties.GetNonClientHitTestResult(hit));
    }

    private static Win32Properties.Win32HitTestValue HitTest(Window window, Point point) =>
        Win32Properties.GetNonClientHitTestResult(Hit(window, point));

    /// <summary>What is at the point. Nothing is before the window's first frame is drawn, which a busy computer delays.</summary>
    private static Visual Hit(Window window, Point point)
    {
        for (var frame = 0; frame < 10 && window.InputHitTest(point) == null; frame++)
            window.CaptureRenderedFrame()?.Dispose();
        return Assert.IsAssignableFrom<Visual>(window.InputHitTest(point));
    }

    private static void Click(Window window, Control target)
    {
        var point = Center(window, target);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }
}
