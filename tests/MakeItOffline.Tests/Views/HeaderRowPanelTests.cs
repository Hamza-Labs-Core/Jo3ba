using System.Linq;
using Avalonia;
using Avalonia.Controls;
using FluentAssertions;
using MakeItOffline.Avalonia.Views.Controls;
using Xunit;

namespace MakeItOffline.Tests.Views;

/// <summary>The library's header, search and page bars never draw their parts over each other.</summary>
public sealed class HeaderRowPanelTests
{
    private static Border[] Arrange(double width, bool fillFirst, out double height, params double[] parts)
    {
        var children = parts.Select(w => new Border { Width = w, Height = 20 }).ToArray();
        if (fillFirst)
            children[0] = new Border { MinWidth = parts[0], Height = 20 };
        var panel = new HeaderRowPanel { Spacing = 10, FillFirst = fillFirst };
        panel.Children.AddRange(children);
        panel.Measure(new Size(width, double.PositiveInfinity));
        height = panel.DesiredSize.Height;
        panel.Arrange(new Rect(0, 0, width, height));

        foreach (var a in children)
            foreach (var b in children.Where(b => b != a))
                a.Bounds.Intersects(b.Bounds).Should().BeFalse();
        return children;
    }

    [Theory]
    [InlineData(400, 20)]
    [InlineData(310, 20)]
    [InlineData(309, 50)] // 100 + 10 + 200 does not fit
    [InlineData(150, 50)]
    public void TwoParts_ShareARow_OnlyWhenTheyFit(double width, double expected)
    {
        var parts = Arrange(width, false, out var height, 100, 200);

        height.Should().Be(expected);
        if (expected == 20)
            parts[1].Bounds.Right.Should().Be(width);
    }

    [Theory]
    [InlineData(500, 20)]
    [InlineData(250, 50)] // the third part goes below
    [InlineData(120, 80)]
    public void ThreeParts_FlowOverRows(double width, double expected)
    {
        var parts = Arrange(width, false, out var height, 100, 100, 100);

        height.Should().Be(expected);
        if (expected == 20)
            parts.Select(p => p.Bounds.X).Should().Equal(0, 200, 400);
    }

    [Theory]
    [InlineData(500, 20, 280)]
    [InlineData(300, 50, 190)]
    [InlineData(150, 80, 150)]
    public void FirstPart_CanFillItsRow(double width, double expected, double firstWidth)
    {
        var parts = Arrange(width, true, out var height, 100, 100, 100);

        height.Should().Be(expected);
        parts[0].Bounds.Width.Should().Be(firstWidth);
    }
}
