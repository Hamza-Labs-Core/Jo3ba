using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels.Settings;
using MakeItOffline.Avalonia.Views.Settings;
using MakeItOffline.Avalonia.Views.Settings.Sections;

namespace MakeItOffline.UI.Tests.Views;

public class SettingsRowActionTests
{
    [AvaloniaTheory]
    [InlineData(520)]
    [InlineData(740)]
    public void SettingsRows_ShouldFitTheirLabelsAndKeepTheScrollbarClear(int width)
    {
        var profiles = new ItemsControl
        {
            ItemTemplate = new DownloadProfilesPanel().FindControl<ItemsControl>("ProfilesList")!.ItemTemplate,
            ItemsSource = new[] { new DownloadProfileRow(new DownloadProfile { Name = "1080p", IsBuiltIn = true }, 0) }
        };
        var mirror = new MirrorInstanceRow(new MirrorInstance
        {
            Name = new string('M', 120),
            BaseUrl = "https://example.com"
        }, true);
        var mirrors = new ItemsControl
        {
            ItemTemplate = new MirrorsPanel().FindControl<ItemsControl>("MirrorInstancesList")!.ItemTemplate,
            ItemsSource = new[] { mirror }
        };
        var scroll = new NetworkSection().FindControl<ScrollViewer>("VpnRouteScroll")!;
        var card = (Border)scroll.Parent!;
        card.Child = null;
        scroll.Height = 160;
        ((ItemsControl)scroll.Content!).ItemsSource = Enumerable.Range(1, 8)
            .Select(i => new ManagedVpnRoute { Name = $"Proton {i}", IsRunning = true }).ToArray();
        var icon = new Button { Classes = { "RowAction" } };
        var window = new Window
        {
            Width = width,
            Height = 460,
            Content = new StackPanel { Children = { profiles, mirrors, scroll, icon } }
        };
        try
        {
            window.Show();
            window.UpdateLayout();
            CheckLabels(profiles, "Clone", "Edit", "Delete");
            CheckLabels(mirrors, "Test", "Remove");
            mirror.IsTesting = true;
            window.UpdateLayout();
            CheckLabels(mirrors, "Testing…", "Remove");
            var bar = scroll.GetVisualDescendants().OfType<ScrollBar>()
                .Single(b => b.Orientation == Orientation.Vertical && b.IsVisible);
            var remove = scroll.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "Remove");
            CheckButton(remove);
            remove.TranslatePoint(new Point(remove.Bounds.Width, 0), bar)!.Value.X.Should().BeLessThanOrEqualTo(0);
            icon.Bounds.Width.Should().Be(34);
        }
        finally
        {
            window.Close();
        }
    }

    private static void CheckLabels(Control row, params string[] labels)
    {
        var buttons = row.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Classes.Contains("RowAction") && b.Content is string).ToList();
        buttons.Select(b => b.Content).Should().Equal(labels);
        foreach (var button in buttons)
            CheckButton(button);
    }

    private static void CheckButton(Button button)
    {
        var text = new TextBlock
        {
            Text = (string)button.Content!,
            FontFamily = button.FontFamily,
            FontSize = button.FontSize,
            FontWeight = button.FontWeight
        };
        text.Measure(Size.Infinity);
        button.Bounds.Width.Should().BeGreaterThanOrEqualTo(text.DesiredSize.Width + button.Padding.Left + button.Padding.Right);
    }
}
