using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace MakeItOffline.UI.Tests.Helpers;

/// <summary>Tooltips the app's styles give to every button.</summary>
public class ButtonTooltipTests
{
    [AvaloniaFact]
    public void DisabledButtonsAndNumberArrows_HaveATooltip()
    {
        var number = new NumericUpDown();
        Control[] buttons = [new Button { IsEnabled = false }, new ToggleButton { IsEnabled = false }, new SplitButton { IsEnabled = false }];
        Assert.All(buttons, b => { ToolTip.SetTip(b, "What it does"); ToolTip.SetShowDelay(b, 0); b.Height = 30; });
        var panel = new StackPanel();
        panel.Children.Add(number);
        panel.Children.AddRange(buttons);
        var window = new Window { Content = panel, Width = 400, Height = 300 };
        window.Show();
        try
        {
            Assert.All(buttons, b =>
            {
                // Away first: the tooltip of the button before can cover this one
                window.MouseMove(new Point(390, 290));
                window.MouseMove(b.TranslatePoint(new Point(b.Bounds.Width / 2, 15), window)!.Value);
                Assert.True(ToolTip.GetIsOpen(b), b.GetType().Name);
            });
            var arrows = number.GetVisualDescendants().OfType<RepeatButton>().ToDictionary(b => b.Name!, ToolTip.GetTip);
            Assert.Equal("Increase", arrows["PART_IncreaseButton"]);
            Assert.Equal("Decrease", arrows["PART_DecreaseButton"]);
        }
        finally
        {
            window.Close();
        }
    }
}
