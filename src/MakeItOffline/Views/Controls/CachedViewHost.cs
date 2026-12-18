using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// Shows the view of <see cref="Content"/>, like a <see cref="ContentControl"/>, but keeps the view of every screen it
/// has shown: going back to a screen shows the same view again instead of building it anew. Only the view of the
/// current content is visible; the others are hidden, so focus, layout and the <c>mio</c> tree only see the screen
/// that is shown.
/// </summary>
public class CachedViewHost : Control
{
    public static readonly StyledProperty<object?> ContentProperty =
        AvaloniaProperty.Register<CachedViewHost, object?>(nameof(Content));

    private readonly Dictionary<object, Control> _views = new(ReferenceEqualityComparer.Instance);
    private readonly ILoggerService _logger = LoggerService.ForContext<CachedViewHost>();

    /// <summary>The view model whose view is shown.</summary>
    public object? Content
    {
        get => GetValue(ContentProperty);
        set => SetValue(ContentProperty, value);
    }

    /// <summary>The view shown now, or null when there is no content.</summary>
    public Control? CurrentView { get; private set; }

    /// <summary>The views built so far, one for each content shown.</summary>
    public IReadOnlyCollection<Control> CachedViews => _views.Values;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        // A view is built only once the host is in the window, so that it finds the data templates of the window
        if (change.Property == ContentProperty && ((ILogical)this).IsAttachedToLogicalTree)
            Show(change.NewValue);
    }

    protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
    {
        base.OnAttachedToLogicalTree(e);
        Show(Content);
    }

    private void Show(object? content)
    {
        var watch = Stopwatch.StartNew();
        var previous = CurrentView;
        var built = false;
        Control? next = null;
        if (content != null && !_views.TryGetValue(content, out next))
        {
            next = Build(content);
            _views[content] = next;
            built = true;
        }

        if (ReferenceEquals(previous, next))
            return;

        if (previous != null)
        {
            MoveFocusOutOf(previous);
            previous.IsVisible = false;
        }

        if (next != null)
            next.IsVisible = true;
        CurrentView = next;
        InvalidateMeasure();

        _logger.LogDebug("Screen switched to {Content} in {Elapsed} ms ({How})",
            content?.GetType().Name ?? "nothing", watch.Elapsed.TotalMilliseconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
            built ? "view built" : "view reused");
    }

    private Control Build(object content)
    {
        var view = this.FindDataTemplate(content)?.Build(content) ?? new TextBlock { Text = content.ToString() };
        view.DataContext = content;
        view.IsVisible = false;
        LogicalChildren.Add(view);
        VisualChildren.Add(view);
        return view;
    }

    /// <summary>A hidden view must not keep the keyboard: keys would go to a screen that is not shown.</summary>
    private void MoveFocusOutOf(Control view)
    {
        var focusManager = TopLevel.GetTopLevel(this)?.FocusManager;
        if (focusManager?.GetFocusedElement() is Visual focused && (ReferenceEquals(focused, view) || view.IsVisualAncestorOf(focused)))
            focusManager.ClearFocus();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = new Size();
        foreach (var view in VisualChildren.OfType<Control>().Where(v => v.IsVisible))
        {
            view.Measure(availableSize);
            size = new Size(Math.Max(size.Width, view.DesiredSize.Width), Math.Max(size.Height, view.DesiredSize.Height));
        }

        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var view in VisualChildren.OfType<Control>().Where(v => v.IsVisible))
            view.Arrange(new Rect(finalSize));
        return finalSize;
    }
}
