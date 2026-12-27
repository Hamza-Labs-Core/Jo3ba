using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// The output of a terminal: read-only text to select and copy. Only the lines in view are laid out. A text block lays
/// out all of its lines for every line that is added, which takes a second or more for a terminal's 3,000 lines and
/// froze the window during a check.
/// </summary>
public sealed class TerminalText : TextEditor
{
    public static readonly StyledProperty<string?> OutputProperty = AvaloniaProperty.Register<TerminalText, string?>(nameof(Output));

    /// <summary>
    /// How often the end is scrolled to after one change. The height is an estimate that can change with every scroll, so
    /// without a limit this could go on forever.
    /// </summary>
    private const int MaxScrolls = 5;

    private string _shown = string.Empty;

    /// <summary>The last line is kept in view, until the reader scrolls up.</summary>
    private bool _follow = true;
    private double _lastOffset;
    private (double Extent, double Viewport) _settledSize;
    private int _scrollsLeft;
    private bool _scrollPending;

    public TerminalText()
    {
        IsReadOnly = true;
        ShowLineNumbers = false;
        // Commands, file names and addresses read from the left in every language
        FlowDirection = FlowDirection.LeftToRight;
        Options.EnableHyperlinks = false;
        Options.EnableEmailHyperlinks = false;
        Options.AllowScrollBelowDocument = false;
        Document.UndoStack.SizeLimit = 0;
        TextArea.Caret.CaretBrush = Brushes.Transparent;
        var copy = new MenuItem();
        copy.Bind(HeaderedSelectingItemsControl.HeaderProperty, copy.GetResourceObservable("Loc.Common.Copy"));
        copy.Click += (_, _) => Copy();
        ContextMenu = new ContextMenu { ItemsSource = new[] { copy } };
        TextArea.TextView.ScrollOffsetChanged += (_, _) => OnScrolled();
        // The height of wrapped lines is only known once they are laid out, so the end can move when it is reached
        TextArea.TextView.VisualLinesChanged += (_, _) => ScrollAgain();
        TextArea.TextView.SizeChanged += (_, _) => FollowEnd();
        // Tab goes on to the next control
        foreach (var tab in TextArea.DefaultInputHandler.Editing.KeyBindings.Where(b => b.Gesture?.Key == Key.Tab).ToList())
            TextArea.DefaultInputHandler.Editing.KeyBindings.Remove(tab);
    }

    protected override Type StyleKeyOverride => typeof(TextEditor);

    /// <summary>Everything the terminal shows.</summary>
    public string? Output
    {
        get => GetValue(OutputProperty);
        set => SetValue(OutputProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OutputProperty)
            Show(change.GetNewValue<string?>() ?? string.Empty);
        else if (change.Property == WordWrapProperty)
            FollowEnd();
    }

    /// <summary>Whether the last line is in view, so that new lines are followed.</summary>
    public bool IsAtEnd => ExtentHeight <= ViewportHeight || VerticalOffset >= ExtentHeight - ViewportHeight - 2 * TextArea.TextView.DefaultLineHeight;

    private void Show(string output)
    {
        var dropped = DroppedFromStart(_shown, output);
        using (Document.RunUpdate())
        {
            if (dropped < 0)
            {
                Document.Text = output;
            }
            else
            {
                // Only what changed, so a selection stays and the lines in view are not laid out again
                var kept = _shown.Length - dropped;
                if (output.Length > kept)
                    Document.Insert(Document.TextLength, output[kept..]);
                if (dropped > 0)
                    Document.Remove(0, dropped);
            }
        }

        _shown = output;
        FollowEnd();
    }

    private void OnScrolled()
    {
        var offset = TextArea.TextView.VerticalOffset;
        if (IsAtEnd)
            _follow = true;
        else if (offset < _lastOffset && _follow)
        {
            // Lines that are wrapped again, or a window of another size, also move the text; that is not the reader
            if (_settledSize == (ExtentHeight, ViewportHeight))
                _follow = false;
            else
                FollowEnd();
        }

        _lastOffset = offset;
    }

    private void FollowEnd()
    {
        _scrollsLeft = MaxScrolls;
        ScrollAgain();
    }

    private void ScrollAgain()
    {
        if (!_follow || _scrollPending || _scrollsLeft <= 0)
            return;
        _scrollPending = true;
        _scrollsLeft--;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollPending = false;
            if (!_follow)
                return;
            ScrollToEnd();
            _settledSize = (ExtentHeight, ViewportHeight);
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// How many characters at the start of <paramref name="before"/> are gone when <paramref name="after"/> is the rest
    /// of it with more at the end; -1 when it is another text.
    /// </summary>
    internal static int DroppedFromStart(string before, string after)
    {
        if (before.Length == 0 || after.StartsWith(before, StringComparison.Ordinal))
            return 0;
        if (after.Length == 0)
            return -1;
        var probe = after[..(after.IndexOf('\n') + 1 is > 0 and var line ? line : after.Length)];
        for (var start = before.IndexOf(probe, StringComparison.Ordinal); start >= 0; start = before.IndexOf(probe, start + 1, StringComparison.Ordinal))
        {
            if (after.AsSpan().StartsWith(before.AsSpan(start), StringComparison.Ordinal))
                return start;
        }

        return -1;
    }
}
