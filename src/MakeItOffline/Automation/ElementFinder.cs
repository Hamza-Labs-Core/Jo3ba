using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using LibVLCSharp.Avalonia;

namespace MakeItOffline.Avalonia.Automation;

/// <summary>
/// Finds controls the way a person does: by what they say, what they are, or where they are.
/// </summary>
public sealed class ElementFinder
{
    private static readonly List<Popup> OpenPopups = [];

    private readonly Func<IReadOnlyList<Window>> _getWindows;
    private readonly Dictionary<string, WeakReference<Control>> _references = new(StringComparer.OrdinalIgnoreCase);

    static ElementFinder()
    {
        // Menus, drop-downs and suggestions can be windows of their own
        Popup.IsOpenProperty.Changed.AddClassHandler<Popup>((popup, change) =>
        {
            OpenPopups.Remove(popup);
            if (change.NewValue is true)
            {
                OpenPopups.Add(popup);
            }
        });
    }

    public ElementFinder(Func<IReadOnlyList<Window>> getWindows)
    {
        _getWindows = getWindows;
    }

    /// <summary>
    /// The window that receives input: a dialog blocks its owner, otherwise the window opened last.
    /// </summary>
    public Window GetCurrentWindow(string? title = null)
    {
        var windows = _getWindows();
        if (windows.Count == 0)
        {
            throw new AutomationException("No window is open");
        }

        if (string.IsNullOrEmpty(title))
        {
            return windows[^1];
        }

        return windows.LastOrDefault(w => string.Equals(w.Title, title, StringComparison.OrdinalIgnoreCase))
            ?? windows.LastOrDefault(w => w.Title?.Contains(title, StringComparison.OrdinalIgnoreCase) == true)
            ?? throw new AutomationException(
                $"No open window is called '{title}'. Open windows: {string.Join(", ", windows.Select(w => w.Title))}");
    }

    /// <summary>
    /// All visible controls a person can act on, in reading order. With hidden ones, also those that appear on hover.
    /// </summary>
    public IReadOnlyList<Control> GetInteractive(Visual root, bool includeHidden = false)
    {
        var found = new List<Control>();
        foreach (var part in GetParts(root))
        {
            Walk(part, found, includeHidden);
        }

        return found;
    }

    /// <summary>
    /// A window together with the menus, drop-downs and suggestions that are open above it.
    /// </summary>
    public static IEnumerable<Visual> GetParts(Visual root)
    {
        return root is not Window window
            ? [root]
            : OpenPopups.ToList()
                .Select(p => p.Host)
                .OfType<PopupRoot>()
                .Where(r => r.IsVisible && GetOwner(r) == window && !r.GetVisualDescendants().OfType<ToolTip>().Any())
                .Cast<Visual>()
                .Prepend(window);
    }

    /// <summary>
    /// Close open menus and drop-downs, the innermost first.
    /// </summary>
    public static void CloseMenus()
    {
        foreach (var popup in Enumerable.Reverse(OpenPopups).ToList())
        {
            popup.IsOpen = false;
        }
    }

    private static TopLevel? GetOwner(PopupRoot popup)
    {
        TopLevel? owner = popup;
        while (owner is PopupRoot nested)
        {
            owner = nested.ParentTopLevel;
        }

        return owner;
    }

    /// <summary>
    /// Give a control a short reference (e1, e2, ...) that stays valid until the next listing.
    /// </summary>
    public IReadOnlyDictionary<Control, string> AssignReferences(IEnumerable<Control> controls)
    {
        _references.Clear();
        var result = new Dictionary<Control, string>();
        foreach (var control in controls)
        {
            var reference = $"e{result.Count + 1}";
            _references[reference] = new WeakReference<Control>(control);
            result[control] = reference;
        }

        return result;
    }

    /// <summary>
    /// Find a control. What only appears on hover is hovered first, as a person would.
    /// </summary>
    public async Task<Control> FindAsync(string selector, string? windowTitle = null)
    {
        var matches = FindAll(selector, windowTitle);
        if (matches.Count == 0 && await RevealAsync(selector, windowTitle))
        {
            matches = FindAll(selector, windowTitle);
        }

        return Choose(selector, matches);
    }

    private async Task<bool> RevealAsync(string selector, string? windowTitle)
    {
        var hidden = FindAll(selector, windowTitle, includeHidden: true).FirstOrDefault(c => !c.IsEffectivelyVisible);
        var area = hidden?.GetVisualAncestors().OfType<Control>().FirstOrDefault(a => a.IsEffectivelyVisible);
        if (area == null)
        {
            return false;
        }

        area.BringIntoView();
        for (var attempt = 0; attempt < RevealAttempts; attempt++)
        {
            (area.GetVisualRoot() as Control)?.UpdateLayout();
            PointerInput.Hover(area);
            await Task.Delay(RevealDelay);

            if (hidden!.IsEffectivelyVisible)
            {
                return true;
            }
        }

        return false;
    }

    private const int RevealAttempts = 4;

    private static readonly TimeSpan RevealDelay = TimeSpan.FromMilliseconds(60);

    private static Control Choose(string selector, IReadOnlyList<Control> matches)
    {
        if (matches.Count > 1)
        {
            // What lies under a dialog is not meant
            var uncovered = matches.Where(m => ElementActions.GetCover(m) == null).ToList();
            matches = uncovered.Count > 0 ? uncovered : matches;
        }

        if (matches.Count == 1)
        {
            return matches[0];
        }

        if (matches.Count == 0)
        {
            throw new AutomationException($"Nothing visible matches '{selector}'. Use 'tree' to see what is there.");
        }

        var options = string.Join(Environment.NewLine, matches.Take(8).Select((m, i) => $"  {selector}[{i + 1}]  {Describe(m)}"));
        throw new AutomationException($"{matches.Count} controls match '{selector}'. Pick one:{Environment.NewLine}{options}");
    }

    /// <summary>
    /// Selector: part >> part. A part is e5, #name, row:2, row:text, type:label, or just a label. Add [2] for the second match.
    /// </summary>
    public IReadOnlyList<Control> FindAll(string selector, string? windowTitle = null, bool includeHidden = false)
    {
        if (_references.TryGetValue(selector.Trim(), out var reference))
        {
            return reference.TryGetTarget(out var target) && target.IsEffectivelyVisible && target.GetVisualRoot() != null
                ? [target]
                : throw new AutomationException($"{selector} is gone. Use 'tree' to get new references.");
        }

        IReadOnlyList<Control> scope = [GetCurrentWindow(windowTitle)];
        foreach (var part in selector.Split(">>", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            scope = scope.SelectMany(s => FindPart(s, part, includeHidden)).Distinct().ToList();
        }

        return scope;
    }

    /// <summary>
    /// The label, kind and state of a control in one line.
    /// </summary>
    public static string Describe(Control control)
    {
        var label = GetLabels(control).FirstOrDefault();
        var value = GetValue(control);
        var parts = new List<string> { GetKind(control) };

        if (!string.IsNullOrEmpty(label))
        {
            parts.Add($"\"{Shorten(label)}\"");
        }

        if (!string.IsNullOrEmpty(value) && value != label)
        {
            parts.Add($"= {Shorten(value)}");
        }

        if (!control.IsEffectivelyEnabled)
        {
            parts.Add("(disabled)");
        }

        return string.Join(" ", parts);
    }

    /// <summary>
    /// The current value of a control as text: what a person would read from it.
    /// </summary>
    public static string GetValue(Control control)
    {
        return control switch
        {
            TextBox { PasswordChar: not '\0' } box => new string('*', box.Text?.Length ?? 0),
            TextBox box => box.Text ?? string.Empty,
            NumericUpDown number => number.Value?.ToString() ?? string.Empty,
            RangeBase range => range.Value.ToString("0.##"),
            ComboBox combo => GetItemText(combo.SelectedItem),
            ToggleButton toggle => toggle.IsChecked switch { true => "on", false => "off", _ => "mixed" },
            TabItem tab => tab.IsSelected ? "selected" : string.Empty,
            ListBoxItem item => item.IsSelected ? "selected" : string.Empty,
            Expander expander => expander.IsExpanded ? "expanded" : "collapsed",
            TreeViewItem tree => tree.IsSelected ? "selected" : string.Empty,
            DatePicker date => date.SelectedDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
            TimePicker time => time.SelectedTime?.ToString(@"hh\:mm") ?? string.Empty,
            AvaloniaEdit.TextEditor editor => editor.Text,
            SelectableTextBlock text => GetText(text),
            TextBlock text => GetText(text),
            _ => string.Empty
        };
    }

    /// <summary>
    /// How an item of a list or drop-down is shown.
    /// </summary>
    public static string GetItemText(object? item)
    {
        switch (item)
        {
            case null:
                return string.Empty;
            case string text:
                return text;
            case HeaderedContentControl { Header: not null } headered:
                return GetContentText(headered.Header);
            case ContentControl content:
                return GetContentText(content.Content);
        }

        foreach (var name in new[] { "DisplayName", "Title", "Name", "Label" })
        {
            if (item.GetType().GetProperty(name)?.GetValue(item) is string value && value.Length > 0)
            {
                return value;
            }
        }

        return item.ToString() ?? string.Empty;
    }

    /// <summary>
    /// The text a menu entry shows, or an empty text when it shows none yet. A header that comes from the
    /// window's resources or from a binding is empty until the menu has joined the window, so the shown header,
    /// then the entry's automation name, are read before a header that is data.
    /// </summary>
    public static string GetMenuItemLabel(MenuItem item)
    {
        var label = item.Header switch
        {
            null => string.Empty,
            string text => text,
            Visual visual => GetContentText(visual),
            _ => string.Empty
        };

        if (label.Length == 0)
        {
            label = item.GetVisualDescendants().OfType<ContentPresenter>()
                .Where(p => p.Name == "PART_HeaderPresenter")
                .Select(p => string.Join(" ", p.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => t.IsVisible).Select(GetText).Where(t => t.Length > 0)))
                .FirstOrDefault(t => t.Length > 0) ?? string.Empty;
        }

        if (label.Length == 0)
        {
            label = AutomationProperties.GetName(item) ?? string.Empty;
        }

        if (label.Length == 0 && item.Header is { } data and not Visual and not string)
        {
            label = GetItemText(data);
        }

        return label.Trim();
    }

    /// <summary>
    /// Whether a menu entry's text is the name asked for. The entry's access key mark ("_Open") is not part of it.
    /// </summary>
    public static bool IsMenuItemLabel(string label, string name)
    {
        return string.Equals(label, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(WithoutAccessKey(label), name, StringComparison.OrdinalIgnoreCase);
    }

    private static string WithoutAccessKey(string text)
    {
        return Regex.Replace(text, "_(_?)", "$1");
    }

    /// <summary>
    /// All visible text inside a control, in reading order.
    /// </summary>
    public static IEnumerable<string> GetVisibleTexts(Visual root)
    {
        return GetParts(root).SelectMany(GetTexts);
    }

    private static IEnumerable<string> GetTexts(Visual root)
    {
        foreach (var child in root.GetVisualChildren())
        {
            if (!child.IsVisible)
            {
                continue;
            }

            switch (child)
            {
                case TextBox box when !string.IsNullOrEmpty(box.Text):
                    yield return GetValue(box);
                    continue;
                case AvaloniaEdit.TextEditor editor when !string.IsNullOrEmpty(editor.Text):
                    yield return GetValue(editor);
                    continue;
                case TextBlock text:
                    if (GetText(text) is { Length: > 0 } value)
                    {
                        yield return value;
                    }

                    continue;
            }

            foreach (var nested in GetTexts(child))
            {
                yield return nested;
            }
        }
    }

    /// <summary>
    /// What a control is called, best name first.
    /// </summary>
    public static IReadOnlyList<string> GetLabels(Control control)
    {
        var labels = new List<string?> { AutomationProperties.GetName(control) };

        switch (control)
        {
            case TextBox box:
                labels.Add(GetPrecedingText(control));
                labels.Add(box.Watermark);
                break;
            case ComboBox combo:
                labels.Add(GetPrecedingText(control));
                labels.Add(combo.PlaceholderText);
                break;
            case NumericUpDown or RangeBase or DatePicker or TimePicker:
                labels.Add(GetPrecedingText(control));
                break;
            case HeaderedContentControl headered:
                labels.Add(GetContentText(headered.Header));
                break;
            case TreeViewItem tree:
                labels.Add(GetContentText(tree.Header));
                break;
            case MenuItem menu:
                labels.Add(GetContentText(menu.Header));
                break;
            case TextBlock text:
                labels.Add(GetText(text));
                break;
            case ContentControl content:
                labels.Add(content.Content is string plain ? plain : string.Join(" ", GetVisibleTexts(content)));
                break;
            default:
                labels.Add(string.Join(" ", GetVisibleTexts(control)));
                break;
        }

        labels.Add(ToolTip.GetTip(control) as string);
        labels.Add(control.Name);

        return labels.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l!.Trim()).Distinct().ToList();
    }

    public static string GetKind(Control control)
    {
        return control switch
        {
            Window => "window",
            CheckBox => "checkbox",
            RadioButton => "radio",
            ToggleSwitch => "switch",
            ToggleButton => "toggle",
            Button => "button",
            TextBox => "textbox",
            NumericUpDown => "number",
            ComboBox => "combobox",
            Slider => "slider",
            TabItem => "tab",
            ListBoxItem or ComboBoxItem => "item",
            Thumb => "handle",
            TreeViewItem => "treeitem",
            MenuItem => "menuitem",
            Expander => "expander",
            TextBlock => "text",
            ContentPresenter => "row",
            _ => control.GetType().Name.ToLowerInvariant()
        };
    }

    /// <summary>The class of a list whose entries are groups of rows (the gallery's lines of cards).</summary>
    public const string RowGroupsClass = "RowGroups";

    /// <summary>
    /// The entries of every visible list: rows, cards and list items.
    /// </summary>
    public static IReadOnlyList<Control> GetRows(Visual root)
    {
        return GetVisible(root)
            .Prepend(root)
            .OfType<ItemsControl>()
            .Where(i => i is not (TabControl or ComboBox or MenuBase))
            // A list that only groups rows, such as the gallery's lines of cards, is not a row itself: its cards are
            .Where(i => !i.Classes.Contains(RowGroupsClass))
            // A plain list inside a row, such as the tag chips of a video, is part of that row
            .Where(i => i.GetType() != typeof(ItemsControl) || i.FindAncestorOfType<ListBoxItem>() == null)
            .SelectMany(i => i.GetRealizedContainers().OrderBy(i.IndexFromContainer))
            .Where(c => c.IsEffectivelyVisible)
            .ToList();
    }

    private static Control? TryRealizeRowByIndex(Control scope, int index)
    {
        if (index < 0)
            return null;

        foreach (var listBox in GetVisible(scope).Prepend(scope).OfType<ListBox>())
        {
            if (index >= listBox.ItemCount)
                continue;

            listBox.ScrollIntoView(index);
            (listBox.GetVisualRoot() as Control)?.UpdateLayout();
            if (listBox.ContainerFromIndex(index) is Control container && container.IsEffectivelyVisible)
                return container;
        }

        return null;
    }

    private static Control? TryRealizeRowByLabel(Control scope, string label)
    {
        foreach (var listBox in GetVisible(scope).Prepend(scope).OfType<ListBox>())
        {
            var items = listBox.Items;
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                var text = GetItemText(item);
                if (!text.Contains(label, StringComparison.OrdinalIgnoreCase))
                    continue;

                listBox.ScrollIntoView(i);
                (listBox.GetVisualRoot() as Control)?.UpdateLayout();
                if (listBox.ContainerFromIndex(i) is Control container && container.IsEffectivelyVisible)
                    return container;
            }
        }

        return null;
    }

    private IEnumerable<Control> FindPart(Control scope, string part, bool includeHidden)
    {
        var position = 0;
        var indexed = Regex.Match(part, @"^(?<part>.+)\[(?<n>\d+)\]$");
        if (indexed.Success)
        {
            part = indexed.Groups["part"].Value;
            position = int.Parse(indexed.Groups["n"].Value);
        }

        var matches = MatchPart(scope, part, includeHidden).ToList();
        if (position == 0)
        {
            return matches;
        }

        return matches.Count >= position
            ? [matches[position - 1]]
            : throw new AutomationException($"There are only {matches.Count} matches for '{part}'");
    }

    private IEnumerable<Control> MatchPart(Control scope, string part, bool includeHidden)
    {
        if (part.StartsWith('#'))
        {
            var name = part[1..];
            return GetVisible(scope, includeHidden).OfType<Control>().Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        var separator = part.IndexOf(':');
        if (separator > 0)
        {
            var kind = part[..separator].ToLowerInvariant();
            var label = part[(separator + 1)..];

            if (kind == "row")
            {
                var rows = GetRows(scope);
                if (int.TryParse(label, out var number))
                {
                    if (number >= 1 && number <= rows.Count)
                        return [rows[number - 1]];

                    var scrolledByIndex = TryRealizeRowByIndex(scope, number - 1);
                    if (scrolledByIndex != null)
                        return [scrolledByIndex];

                    throw new AutomationException($"There is no row {number}, there are {rows.Count} rows");
                }

                var matched = MatchLabel(rows, label, r => [string.Join(" ", GetVisibleTexts(r))]).Take(1).ToList();
                if (matched.Count > 0)
                    return matched;

                var scrolledByLabel = TryRealizeRowByLabel(scope, label);
                return scrolledByLabel != null ? [scrolledByLabel] : [];
            }

            if (kind == "text")
            {
                var texts = GetVisible(scope).OfType<TextBlock>();
                return MatchLabel(texts, label, t => [GetText(t)]);
            }

            if (KnownKinds.Contains(kind))
            {
                var ofKind = GetInteractive(scope, includeHidden).Where(c => GetKind(c) == kind);
                return label is "" or "*" ? ofKind : MatchLabel(ofKind, label, GetLabels);
            }
        }

        return MatchLabel(GetInteractive(scope, includeHidden), part, GetLabels);
    }

    private static readonly HashSet<string> KnownKinds =
    [
        "button", "toggle", "checkbox", "radio", "switch", "textbox", "number", "combobox", "slider", "tab", "item",
        "treeitem", "expander", "menuitem", "handle"
    ];

    private static IReadOnlyList<Control> MatchLabel(
        IEnumerable<Control> candidates,
        string label,
        Func<Control, IReadOnlyList<string>> getLabels)
    {
        var labelled = candidates.Select(c => (Control: c, Labels: getLabels(c))).ToList();

        // The best name wins over other names, and a full match over a partial one
        var primary = labelled.Where(c => c.Labels.Count > 0 && Same(c.Labels[0], label)).Select(c => c.Control).ToList();
        if (primary.Count > 0)
        {
            return primary;
        }

        var exact = labelled.Where(c => c.Labels.Any(l => Same(l, label))).Select(c => c.Control).ToList();
        return exact.Count > 0
            ? exact
            : labelled.Where(c => c.Labels.Any(l => l.Contains(label, StringComparison.OrdinalIgnoreCase))).Select(c => c.Control).ToList();
    }

    private static IReadOnlyList<Control> MatchLabel(
        IEnumerable<TextBlock> candidates,
        string label,
        Func<TextBlock, IReadOnlyList<string>> getLabels)
    {
        return MatchLabel(candidates.Cast<Control>(), label, c => getLabels((TextBlock)c));
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static void Walk(Visual visual, List<Control> found, bool includeHidden)
    {
        foreach (var child in visual.GetVisualChildren())
        {
            if ((!child.IsVisible && !includeHidden) || child is ScrollBar)
            {
                continue;
            }

            if (child is Control control && IsInteractive(control))
            {
                found.Add(control);
                if (IsLeaf(control))
                {
                    continue;
                }
            }

            Walk(child, found, includeHidden);
        }
    }

    private static bool IsInteractive(Control control)
    {
        // The parts a composite control is built from are not separate controls to a person
        if (control.TemplatedParent is Expander or TreeViewItem or Slider)
        {
            return false;
        }

        return control is Button or TextBox or NumericUpDown or ComboBox or ComboBoxItem or Slider or TabItem or ListBoxItem
            or TreeViewItem or Expander or DatePicker or TimePicker or MenuItem or Thumb { Name: not null }
            // The player's video takes clicks itself: play and pause, fullscreen
            or VideoView;
    }

    private static bool IsLeaf(Control control)
    {
        return control is Button or TextBox or NumericUpDown or ComboBox or ComboBoxItem or Slider or DatePicker or TimePicker or Thumb
            or VideoView;
    }

    private static IEnumerable<Visual> GetVisible(Visual root, bool includeHidden = false)
    {
        return GetParts(root).SelectMany(p => GetVisibleDescendants(p, includeHidden));
    }

    private static IEnumerable<Visual> GetVisibleDescendants(Visual root, bool includeHidden)
    {
        foreach (var child in root.GetVisualChildren().Where(c => c.IsVisible || includeHidden))
        {
            yield return child;
            foreach (var nested in GetVisibleDescendants(child, includeHidden))
            {
                yield return nested;
            }
        }
    }

    private static string GetContentText(object? content)
    {
        return content switch
        {
            null => string.Empty,
            string text => text,
            TextBlock text => GetText(text),
            Visual visual => GetLogicalText(visual),
            _ => GetItemText(content)
        };
    }

    private static string GetLogicalText(Visual visual)
    {
        return string.Join(" ", ((ILogical)visual).GetLogicalDescendants().OfType<TextBlock>()
            .Where(t => t.IsVisible).Select(GetText).Where(t => t.Length > 0));
    }

    private static string GetText(TextBlock block)
    {
        if (block.Inlines is { Count: > 0 } inlines)
        {
            return string.Concat(inlines.OfType<Run>().Select(r => r.Text)).Trim();
        }

        return block.Text?.Trim() ?? string.Empty;
    }

    /// <summary>
    /// A form field is usually called after the text in front of it.
    /// </summary>
    private static string? GetPrecedingText(Control control)
    {
        Visual current = control;
        for (var level = 0; level < 4; level++)
        {
            var parent = current.GetVisualParent();
            if (parent == null)
            {
                return null;
            }

            var text = parent.GetVisualChildren()
                .TakeWhile(c => c != current)
                .Where(c => c.IsVisible)
                .Reverse()
                .Select(c => c is TextBlock block ? GetText(block) : GetFirstText(c))
                .FirstOrDefault(t => !string.IsNullOrEmpty(t));

            if (text != null)
            {
                return text.TrimEnd(':');
            }

            current = parent;
        }

        return null;
    }

    private static string? GetFirstText(Visual visual)
    {
        // Only groups of plain text count as a label, not other fields or lists
        return visual is Panel or Border && !GetVisible(visual).OfType<Control>().Any(IsInteractive)
            ? GetVisibleTexts(visual).FirstOrDefault()
            : null;
    }

    private static string Shorten(string text)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length <= 80 ? line : line[..77] + "...";
    }
}
