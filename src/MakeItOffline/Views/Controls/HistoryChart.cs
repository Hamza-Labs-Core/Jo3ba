using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// A bar chart of the download history, drawn by Avalonia itself: one bar per day, week or month, the highest value
/// at the top, a few dates under it. Its brushes come from the theme, so it follows dark and light. Pointing at a bar
/// shows what it holds.
/// </summary>
public sealed class HistoryChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<HistoryBucket>?> BucketsProperty =
        AvaloniaProperty.Register<HistoryChart, IReadOnlyList<HistoryBucket>?>(nameof(Buckets));

    public static readonly StyledProperty<bool> ShowsSizeProperty =
        AvaloniaProperty.Register<HistoryChart, bool>(nameof(ShowsSize));

    public static readonly StyledProperty<IBrush?> BarBrushProperty =
        AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(BarBrush), Brushes.SteelBlue);

    public static readonly StyledProperty<IBrush?> HighlightBrushProperty =
        AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(HighlightBrush), Brushes.DodgerBlue);

    public static readonly StyledProperty<IBrush?> AxisBrushProperty =
        AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(AxisBrush), Brushes.Gray);

    public static readonly StyledProperty<IBrush?> TextBrushProperty =
        AvaloniaProperty.Register<HistoryChart, IBrush?>(nameof(TextBrush), Brushes.Gray);

    private const double LabelHeight = 18;
    private const double ValueWidth = 56;
    private const double LabelFontSize = 10;
    private int _pointed = -1;

    static HistoryChart()
    {
        AffectsRender<HistoryChart>(BucketsProperty, ShowsSizeProperty, BarBrushProperty, HighlightBrushProperty, AxisBrushProperty, TextBrushProperty);
    }

    public IReadOnlyList<HistoryBucket>? Buckets
    {
        get => GetValue(BucketsProperty);
        set => SetValue(BucketsProperty, value);
    }

    /// <summary>Bars show the size of the videos instead of how many there are.</summary>
    public bool ShowsSize
    {
        get => GetValue(ShowsSizeProperty);
        set => SetValue(ShowsSizeProperty, value);
    }

    public IBrush? BarBrush
    {
        get => GetValue(BarBrushProperty);
        set => SetValue(BarBrushProperty, value);
    }

    /// <summary>The bar the pointer is on.</summary>
    public IBrush? HighlightBrush
    {
        get => GetValue(HighlightBrushProperty);
        set => SetValue(HighlightBrushProperty, value);
    }

    public IBrush? AxisBrush
    {
        get => GetValue(AxisBrushProperty);
        set => SetValue(AxisBrushProperty, value);
    }

    public IBrush? TextBrush
    {
        get => GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    private double ValueOf(HistoryBucket bucket) => ShowsSize ? bucket.Bytes : bucket.Videos;

    private string FormatValue(double value) =>
        ShowsSize ? DiskSpace.Format((long)value) : value.ToString("N0", CultureInfo.CurrentCulture);

    private Rect PlotArea => new(ValueWidth, 6, Math.Max(0, Bounds.Width - ValueWidth - 4), Math.Max(0, Bounds.Height - LabelHeight - 6));

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 480 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 160 : availableSize.Height);

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var buckets = Buckets;
        var plot = PlotArea;
        if (buckets is not { Count: > 0 } || plot.Width <= 0 || plot.Height <= 0)
            return;

        var axisPen = new Pen(AxisBrush, 1);
        var gridPen = new Pen(AxisBrush, 0.5, dashStyle: DashStyle.Dash);
        var max = Math.Max(1, buckets.Max(b => ValueOf(b)));

        // The top value and the middle one, with faint lines across
        foreach (var fraction in new[] { 1.0, 0.5 })
        {
            var y = plot.Bottom - plot.Height * fraction;
            context.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var text = Text(FormatValue(max * fraction));
            context.DrawText(text, new Point(Math.Max(0, plot.Left - 6 - text.Width), y - text.Height / 2));
        }

        context.DrawLine(axisPen, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Bottom));

        var slot = plot.Width / buckets.Count;
        var gap = Math.Min(4, slot * 0.2);
        for (var i = 0; i < buckets.Count; i++)
        {
            var value = ValueOf(buckets[i]);
            if (value <= 0)
                continue;
            var height = Math.Max(1, plot.Height * value / max);
            var bar = new Rect(plot.Left + i * slot + gap / 2, plot.Bottom - height, Math.Max(1, slot - gap), height);
            context.DrawRectangle(i == _pointed ? HighlightBrush : BarBrush, null, bar, 2, 2);
        }

        // The first date, the middle one and the last, under their bars
        foreach (var i in new[] { 0, buckets.Count / 2, buckets.Count - 1 }.Distinct())
        {
            var text = Text(buckets[i].Label);
            var x = Math.Clamp(plot.Left + (i + 0.5) * slot - text.Width / 2, plot.Left, Math.Max(plot.Left, Bounds.Width - text.Width));
            context.DrawText(text, new Point(x, plot.Bottom + 3));
        }
    }

    private FormattedText Text(string text) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection, Typeface.Default, LabelFontSize, TextBrush);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var buckets = Buckets;
        var plot = PlotArea;
        var x = e.GetPosition(this).X;
        var pointed = buckets is { Count: > 0 } && plot.Width > 0 && x >= plot.Left && x < plot.Right
            ? Math.Clamp((int)((x - plot.Left) / (plot.Width / buckets.Count)), 0, buckets.Count - 1)
            : -1;
        if (pointed == _pointed)
            return;

        _pointed = pointed;
        ToolTip.SetTip(this, pointed >= 0 ? buckets![pointed].Text : null);
        ToolTip.SetIsOpen(this, pointed >= 0);
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointed = -1;
        ToolTip.SetIsOpen(this, false);
        InvalidateVisual();
    }
}
