using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace MakeItOffline.Avalonia.Automation;

/// <summary>
/// Does to a control what a person would do, and refuses what a person could not do.
/// </summary>
public static class ElementActions
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Scroll the control into view and make sure that it can be used. Gives the screen a moment to catch up.
    /// </summary>
    public static async Task EnsureUsableAsync(Control control, bool force = false)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (true)
        {
            try
            {
                EnsureUsable(control, force);
                return;
            }
            catch (AutomationException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }
        }
    }

    private static void EnsureUsable(Control control, bool force)
    {
        control.BringIntoView();
        (control.GetVisualRoot() as Control)?.UpdateLayout();

        if (force)
        {
            return;
        }

        if (control.GetVisualRoot() is Window { OwnedWindows: { Count: > 0 } dialogs } && dialogs.FirstOrDefault(w => w.IsVisible) is { } dialog)
        {
            throw new AutomationException($"The window \"{dialog.Title}\" must be closed first");
        }

        if (!control.IsEffectivelyVisible)
        {
            throw new AutomationException($"{ElementFinder.Describe(control)} is not visible");
        }

        if (!control.IsEffectivelyEnabled)
        {
            throw new AutomationException($"{ElementFinder.Describe(control)} cannot be used now");
        }

        var cover = GetCoverOrDismissLayer(control);
        if (cover is LightDismissOverlayLayer)
        {
            // A click next to an open list or menu first closes it
            PointerInput.Click(control);
            (control.GetVisualRoot() as Control)?.UpdateLayout();
            cover = GetCoverOrDismissLayer(control);
        }

        if (cover != null)
        {
            throw new AutomationException(
                $"{ElementFinder.Describe(control)} is covered by {ElementFinder.Describe(cover)}. Close that first, or add --force.");
        }
    }

    public static void Click(Control control)
    {
        control.Focus();

        if (control is TabItem or ListBoxItem or TreeViewItem or ComboBoxItem)
        {
            Select(control);
            return;
        }

        if (control is Expander expander)
        {
            expander.IsExpanded = !expander.IsExpanded;
            return;
        }

        if (control is MenuItem menuItem)
        {
            if (menuItem.Items.Count > 0)
            {
                menuItem.Open();
                return;
            }

            ClickMenuItem(menuItem);
            CloseMenuOf(menuItem);
            return;
        }

        if (control is ComboBox combo)
        {
            combo.IsDropDownOpen = !combo.IsDropDownOpen;
            return;
        }

        switch (ControlAutomationPeer.CreatePeerForElement(control))
        {
            case IInvokeProvider invoke:
                invoke.Invoke();
                break;
            case IToggleProvider toggle:
                toggle.Toggle();
                break;
            default:
                PointerInput.Click(control);
                break;
        }
    }

    private static void CloseMenuOf(MenuItem item)
    {
        switch (item.GetLogicalAncestors().OfType<MenuBase>().LastOrDefault())
        {
            case ContextMenu menu:
                menu.Close();
                break;
            case MenuFlyoutPresenter presenter:
                presenter.Close();
                break;
        }
    }

    /// <summary>
    /// Put text in a field, replacing what is there.
    /// </summary>
    public static void Type(Control control, string text)
    {
        switch (control)
        {
            case TextBox { IsReadOnly: true }:
                throw new AutomationException($"{ElementFinder.Describe(control)} is read-only");
            case TextBox box:
                box.Focus();
                box.SelectAll();
                box.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Source = box, Text = text });
                if (box.Text != text)
                {
                    // Multiple lines, and clearing, are not text input
                    box.Text = text;
                }

                break;
            case NumericUpDown or Slider or ComboBox or DatePicker or TimePicker:
                SetValue(control, text);
                break;
            default:
                throw new AutomationException($"Cannot type into {ElementFinder.Describe(control)}");
        }
    }

    /// <summary>
    /// Give any kind of field a value.
    /// </summary>
    public static void SetValue(Control control, string value)
    {
        control.Focus();

        switch (control)
        {
            case ComboBox combo:
                combo.SelectedIndex = FindItem(combo, value);
                break;
            case NumericUpDown number:
                var amount = ParseNumber(value);
                if (amount < number.Minimum || amount > number.Maximum)
                {
                    throw new AutomationException($"{value} is outside {number.Minimum} to {number.Maximum}");
                }

                number.Value = amount;
                break;
            case RangeBase range:
                var position = (double)ParseNumber(value);
                if (position < range.Minimum || position > range.Maximum)
                {
                    throw new AutomationException($"{value} is outside {range.Minimum} to {range.Maximum}");
                }

                range.Value = position;
                break;
            case RadioButton radio:
                if (ParseSwitch(value) && radio.IsChecked != true)
                {
                    Click(radio);
                }

                break;
            case ToggleButton toggle:
                if (toggle.IsChecked != ParseSwitch(value))
                {
                    Click(toggle);
                }

                break;
            case DatePicker date:
                date.SelectedDate = DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var day)
                    ? day
                    : throw new AutomationException($"'{value}' is not a date (use 2026-01-31)");
                break;
            case TimePicker time:
                time.SelectedTime = TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var hour)
                    ? hour
                    : throw new AutomationException($"'{value}' is not a time (use 18:30)");
                break;
            case Expander expander:
                expander.IsExpanded = ParseSwitch(value);
                break;
            case ListBox or TreeView or TabControl:
                var items = (SelectingItemsControl)control;
                items.SelectedIndex = FindItem(items, value);
                break;
            case TextBox:
                Type(control, value);
                break;
            default:
                throw new AutomationException($"{ElementFinder.Describe(control)} has no value to set");
        }
    }

    /// <summary>
    /// The choices a field offers.
    /// </summary>
    public static IReadOnlyList<string> GetOptions(Control control)
    {
        return control is ItemsControl items
            ? items.Items.Select(ElementFinder.GetItemText).ToList()
            : throw new AutomationException($"{ElementFinder.Describe(control)} offers no choices");
    }

    public static void PressKey(Control target, string gesture)
    {
        var parsed = ParseGesture(gesture);
        var down = new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Source = target,
            Key = parsed.Key,
            KeyModifiers = parsed.KeyModifiers
        };
        target.RaiseEvent(down);

        target.RaiseEvent(new KeyEventArgs
        {
            RoutedEvent = InputElement.KeyUpEvent,
            Source = target,
            Key = parsed.Key,
            KeyModifiers = parsed.KeyModifiers
        });
    }

    /// <summary>
    /// Choose an entry of the menu that belongs to a control: the menu of a menu button, or a right-click menu.
    /// </summary>
    public static MenuItem FindMenuItem(Control owner, IReadOnlyList<string> path)
    {
        IEnumerable<MenuItem> level = GetMenuItems(owner);
        MenuItem? current = null;

        foreach (var name in path)
        {
            var entries = level.ToList();
            current = entries.FirstOrDefault(i => ElementFinder.IsMenuItemLabel(ElementFinder.GetMenuItemLabel(i), name))
                ?? throw new AutomationException($"The menu has no '{name}'. It has: {DescribeEntries(entries)}");
            level = current.Items.OfType<MenuItem>();
        }

        return current ?? throw new AutomationException("Which menu entry?");
    }

    /// <summary>
    /// The texts of a menu's entries, as a person reads them; an entry with no text yet is said to have none.
    /// </summary>
    public static string DescribeEntries(IEnumerable<MenuItem> entries)
    {
        return string.Join(", ", entries.Select(i => ElementFinder.GetMenuItemLabel(i) is { Length: > 0 } label ? label : "(no text)"));
    }

    /// <summary>
    /// The texts of the entries of a control's menu.
    /// </summary>
    public static IReadOnlyList<string> GetMenuLabels(Control owner)
    {
        return GetMenuItems(owner).Where(i => i.IsVisible).Select(ElementFinder.GetMenuItemLabel).ToList();
    }

    public enum MenuState
    {
        /// <summary>The menu's entries show their text.</summary>
        Ready,

        /// <summary>The menu is open but its entries do not show their text yet.</summary>
        Waiting,

        /// <summary>The control the menu was opened for has left the window, as a row does when its list is rebuilt.</summary>
        OwnerGone
    }

    /// <summary>
    /// Whether the open menu of a control can be read. An entry's text comes from the window's resources or
    /// from a binding, so it is there only once the entry has joined the window through the control. A control
    /// that has left the window (its row was rebuilt) opens a menu whose entries never get their text.
    /// With a name, the menu is ready once an entry has that text; without one, once every shown entry has text.
    /// </summary>
    public static MenuState GetMenuState(Control owner, string? name)
    {
        if (!IsInWindow(owner))
        {
            return MenuState.OwnerGone;
        }

        var entries = GetMenuItems(owner).ToList();
        if (entries.Count == 0)
        {
            return MenuState.Ready;
        }

        if (!entries.All(e => ((ILogical)e).IsAttachedToLogicalTree))
        {
            return MenuState.Waiting;
        }

        var ready = name == null
            ? entries.Where(e => e.IsVisible).All(e => ElementFinder.GetMenuItemLabel(e).Length > 0)
            : entries.Any(e => ElementFinder.IsMenuItemLabel(ElementFinder.GetMenuItemLabel(e), name));
        return ready ? MenuState.Ready : MenuState.Waiting;
    }

    /// <summary>
    /// Waits until the open menu of a control can be read (see <see cref="GetMenuState"/>), until its control
    /// has left the window, or until the deadline. Says which.
    /// </summary>
    public static async Task<MenuState> WaitForMenuAsync(Control owner, string? name, DateTime deadline)
    {
        var state = GetMenuState(owner, name);
        while (state == MenuState.Waiting && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
            state = GetMenuState(owner, name);
        }

        return state;
    }

    private static bool IsInWindow(Control control) =>
        control.GetVisualRoot() != null && ((ILogical)control).IsAttachedToLogicalTree;

    /// <summary>
    /// Whether the control has no menu because it has left the window: a row taken out of a list that is rebuilt is empty.
    /// </summary>
    public static bool LostItsMenu(Control owner) =>
        !IsInWindow(owner) && owner is not Button { Flyout: MenuFlyout } && FindContextMenu(owner) == null;

    public static IEnumerable<MenuItem> GetMenuItems(Control owner)
    {
        if (owner is Button { Flyout: MenuFlyout flyout })
        {
            return flyout.Items.OfType<MenuItem>();
        }

        var menu = FindContextMenu(owner)
            ?? throw new AutomationException($"{ElementFinder.Describe(owner)} has no menu");
        return menu.Items.OfType<MenuItem>();
    }

    /// <summary>
    /// Open the menu of a control, so that its entries know what they belong to.
    /// </summary>
    public static Action OpenMenu(Control owner)
    {
        if (owner is Button { Flyout: MenuFlyout flyout } button)
        {
            flyout.ShowAt(button);
            return flyout.Hide;
        }

        var menu = FindContextMenu(owner);
        if (menu == null)
        {
            throw new AutomationException($"{ElementFinder.Describe(owner)} has no menu");
        }

        menu.Open(FindContextMenuOwner(owner));
        return menu.Close;
    }

    /// <summary>
    /// Opens the menu of a control and waits until its entries are in the window. A row that was just scrolled
    /// into view can refuse to open its menu for a moment, and the entries of a menu that is not open have no
    /// text yet (their text comes from the window's resources), so the menu is opened again until it shows.
    /// </summary>
    public static async Task<Action> OpenMenuAsync(Control owner)
    {
        var deadline = DateTime.UtcNow + Patience;
        var close = OpenMenu(owner);
        // A control that has left the window cannot show its menu: the caller finds it again
        while (!IsMenuShown(owner) && IsInWindow(owner) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
            if (IsMenuShown(owner))
                break;
            close();
            owner.BringIntoView();
            (owner.GetVisualRoot() as Control)?.UpdateLayout();
            close = OpenMenu(owner);
        }

        return close;
    }

    private static bool IsMenuShown(Control owner)
    {
        var entries = GetMenuItems(owner).ToList();
        return entries.Count == 0 || entries.Any(entry => entry.GetVisualRoot() != null);
    }

    /// <summary>
    /// Clicks a menu entry once it can be used. A menu that has just opened binds its entries' commands as it
    /// joins the window, so an entry can be disabled for a moment: wait for it as a click waits for a button.
    /// The submenus above the entry are opened first, as a person does: the entries of a closed submenu do not
    /// find out whether their commands can run.
    /// </summary>
    public static async Task ClickMenuItemAsync(MenuItem item)
    {
        var submenus = item.GetLogicalAncestors().OfType<MenuItem>().Where(parent => !parent.IsSubMenuOpen).Reverse().ToList();
        submenus.ForEach(parent => parent.IsSubMenuOpen = true);
        try
        {
            var deadline = DateTime.UtcNow + Patience;
            while (!CanClick(item) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50);
            }

            ClickMenuItem(item);
        }
        finally
        {
            submenus.Reverse();
            submenus.ForEach(parent => parent.IsSubMenuOpen = false);
        }
    }

    private static bool CanClick(MenuItem item) =>
        item.IsEffectivelyEnabled && item.Command?.CanExecute(item.CommandParameter) != false;

    public static void ClickMenuItem(MenuItem item)
    {
        if (!CanClick(item))
        {
            throw new AutomationException($"{ElementFinder.GetMenuItemLabel(item)} cannot be used now");
        }

        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
    }

    public static void Scroll(Control control, double lines)
    {
        var viewer = control as ScrollViewer
            ?? control.FindAncestorOfType<ScrollViewer>()
            ?? control.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(v => v.IsEffectivelyVisible && v.Extent.Height > v.Viewport.Height)
            ?? control.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault(v => v.IsEffectivelyVisible)
            ?? throw new AutomationException("Nothing to scroll here");

        var target = Math.Clamp(viewer.Offset.Y + (lines * 40), 0, Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height));
        viewer.Offset = new Vector(viewer.Offset.X, target);
    }

    /// <summary>
    /// The command a control runs, if it runs one.
    /// </summary>
    public static ICommand? GetCommand(Control control) => (control as ICommandSource)?.Command ?? (control as Button)?.Command;

    private static void Select(Control item)
    {
        var owner = ItemsControl.ItemsControlFromItemContainer(item) as SelectingItemsControl;
        if (owner == null)
        {
            if (item is TreeViewItem tree)
            {
                tree.IsSelected = true;
                return;
            }

            throw new AutomationException($"{ElementFinder.Describe(item)} cannot be selected");
        }

        owner.SelectedIndex = owner.IndexFromContainer(item);
        if (owner is ComboBox combo)
        {
            combo.IsDropDownOpen = false;
        }
    }

    /// <summary>
    /// The control that lies on top of the middle of this one, if it is not part of it.
    /// </summary>
    public static Control? GetCover(Control control)
    {
        // What lies next to an open list or menu is one click further away, but it can be used
        return GetCoverOrDismissLayer(control) is { } cover and not LightDismissOverlayLayer ? cover : null;
    }

    private static Control? GetCoverOrDismissLayer(Control control)
    {
        if (control.GetVisualRoot() is not (Visual root and IInputElement input))
        {
            return null;
        }

        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root);
        if (center == null)
        {
            return null;
        }

        if (IsScrolledAway(control, root, center.Value))
        {
            // It can be scrolled to, unless the list itself is covered
            return control.FindAncestorOfType<ScrollViewer>() is { } list ? GetCoverOrDismissLayer(list) : null;
        }

        if (input.InputHitTest(center.Value) is not Visual hit)
        {
            return null;
        }

        // A tooltip disappears when the mouse moves on
        if (hit.FindAncestorOfType<ToolTip>(includeSelf: true) != null)
        {
            return null;
        }

        // Scrolled partly out of view still counts as reachable: the hit is then a container of the control
        var related = hit == control || control.IsVisualAncestorOf(hit) || hit.IsVisualAncestorOf(control);
        if (related)
        {
            return null;
        }

        var common = hit.GetSelfAndVisualAncestors().OfType<Control>().TakeWhile(a => !a.IsVisualAncestorOf(control)).LastOrDefault();
        return common;
    }

    private static bool IsScrolledAway(Control control, Visual root, Point center)
    {
        return control.GetVisualAncestors()
            .Where(a => a.ClipToBounds || a == root)
            .Any(a => root.TranslatePoint(center, a) is { } point && !new Rect(a.Bounds.Size).Contains(point));
    }

    private static int FindItem(ItemsControl control, string value)
    {
        var options = GetOptions(control);
        var exact = options.ToList().FindIndex(o => string.Equals(o, value, StringComparison.OrdinalIgnoreCase));
        if (exact >= 0)
        {
            return exact;
        }

        var partial = options.ToList().FindIndex(o => o.Contains(value, StringComparison.OrdinalIgnoreCase));
        return partial >= 0
            ? partial
            : throw new AutomationException($"There is no choice '{value}'. Choices: {string.Join(", ", options)}");
    }

    private static ContextMenu? FindContextMenu(Control control) => (FindContextMenuOwner(control))?.ContextMenu;

    private static Control? FindContextMenuOwner(Control control)
    {
        return control.GetSelfAndVisualAncestors().OfType<Control>().FirstOrDefault(c => c.ContextMenu != null)
            // A library row contains both the channel and playlist templates. Only one is visible.
            ?? control.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.ContextMenu != null && c.IsEffectivelyVisible);
    }

    private static decimal ParseNumber(string value)
    {
        return decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new AutomationException($"'{value}' is not a number");
    }

    private static bool ParseSwitch(string value)
    {
        return value.ToLowerInvariant() switch
        {
            "on" or "true" or "yes" or "1" or "checked" or "expanded" => true,
            "off" or "false" or "no" or "0" or "unchecked" or "collapsed" => false,
            _ => throw new AutomationException($"'{value}' is not on or off")
        };
    }

    private static KeyGesture ParseGesture(string gesture)
    {
        try
        {
            return KeyGesture.Parse(gesture);
        }
        catch (ArgumentException)
        {
            throw new AutomationException($"'{gesture}' is not a key (use Enter, Escape, Tab, Ctrl+A, ...)");
        }
    }
}
