using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// A bar of parts in one row: the first at the left, the last at the right and any others centred between them. When
/// they do not all fit, the parts flow over more rows from the left, so they are never drawn over each other.
/// </summary>
public sealed class HeaderRowPanel : Panel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<HeaderRowPanel, double>(nameof(Spacing));

    public static readonly StyledProperty<bool> FillFirstProperty =
        AvaloniaProperty.Register<HeaderRowPanel, bool>(nameof(FillFirst));

    private readonly List<List<Control>> _rows = [];

    static HeaderRowPanel() => AffectsMeasure<HeaderRowPanel>(SpacingProperty, FillFirstProperty);

    /// <summary>The least room between parts, and between rows.</summary>
    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>The first part takes the width its row has left, and at least its own MinWidth.</summary>
    public bool FillFirst
    {
        get => GetValue(FillFirstProperty);
        set => SetValue(FillFirstProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _rows.Clear();
        var used = 0d;
        foreach (var part in Children.Where(c => c.IsVisible))
        {
            part.Measure(Size.Infinity);
            var width = WidthOf(part);
            if (_rows.Count == 0 || used + Spacing + width > availableSize.Width)
            {
                _rows.Add([]);
                used = width;
            }
            else
            {
                used += Spacing + width;
            }

            _rows[^1].Add(part);
        }

        foreach (var row in _rows)
        {
            // A part that is alone and still too wide shortens or wraps itself
            if (Fills(row[0]) && double.IsFinite(availableSize.Width))
                row[0].Measure(new Size(availableSize.Width - WidthOfOthers(row), double.PositiveInfinity));
            else if (WidthOf(row[0]) > availableSize.Width)
                row[0].Measure(new Size(availableSize.Width, double.PositiveInfinity));
        }

        return new Size(
            _rows.Count == 0 ? 0 : Math.Min(availableSize.Width, _rows.Max(row => WidthOf(row[0]) + WidthOfOthers(row))),
            _rows.Sum(HeightOf) + Spacing * Math.Max(0, _rows.Count - 1));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var top = 0d;
        foreach (var row in _rows)
        {
            var height = HeightOf(row);
            var firstWidth = Fills(row[0]) ? finalSize.Width - WidthOfOthers(row) : Math.Min(WidthOf(row[0]), finalSize.Width);
            // One row spreads out: half of the spare width before each of three parts, all of it before the second of two
            var spare = _rows.Count > 1 || row.Count == 1
                ? 0
                : Math.Max(0, finalSize.Width - firstWidth - WidthOfOthers(row)) / (row.Count - 1);
            var left = 0d;
            foreach (var part in row)
            {
                var width = part == row[0] ? firstWidth : WidthOf(part);
                part.Arrange(new Rect(left, top, Math.Max(0, width), height));
                left += width + Spacing + spare;
            }

            top += height + Spacing;
        }

        return finalSize;
    }

    private bool Fills(Control part) => FillFirst && part == Children[0];

    // What is typed in a part that fills must not move the others to another row, so its content does not count
    private double WidthOf(Control part) => Fills(part) ? part.MinWidth : part.DesiredSize.Width;

    private double WidthOfOthers(List<Control> row) => row.Skip(1).Sum(part => Spacing + WidthOf(part));

    private static double HeightOf(List<Control> row) => row.Max(part => part.DesiredSize.Height);
}
