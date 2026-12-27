using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Automation;

/// <summary>
/// Carries out commands from the command line on the windows of the application.
/// </summary>
public sealed class UiDriver
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    // Some commands run as long as there is work, so they are not waited for to the end
    private static readonly TimeSpan ActionTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FrameDelay = TimeSpan.FromMilliseconds(50);

    private readonly IClassicDesktopStyleApplicationLifetime _desktop;
    private readonly ElementFinder _finder;
    private readonly ScreenCatalog _screens;
    private readonly ViewModelAccess _viewModels;
    private readonly ILoggerService _logger = LoggerService.ForContext<UiDriver>();

    public UiDriver(IClassicDesktopStyleApplicationLifetime desktop, IServiceProvider services)
    {
        _desktop = desktop;
        _finder = new ElementFinder(GetWindows);
        _screens = new ScreenCatalog(services, () => _desktop.MainWindow);
        _viewModels = new ViewModelAccess(services, GetWindows);
        Commands = CreateCommands();
    }

    /// <summary>
    /// A command, how it is used, and what it does.
    /// </summary>
    public sealed record Command(string Name, string Usage, string Description, Func<Arguments, Task<string>> Run);

    public IReadOnlyList<Command> Commands { get; }

    public IReadOnlyList<Screen> Screens => _screens.Screens;

    /// <summary>
    /// Run a command on the user interface thread.
    /// </summary>
    public Task<string> ExecuteAsync(AutomationRequest request)
    {
        return Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var arguments = new Arguments(request.Args.Skip(1), request.WorkingDirectory);
            var name = request.Args.FirstOrDefault() ?? "help";
            var command = Commands.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new AutomationException($"There is no command '{name}'. Use 'help'.");
            return await command.Run(arguments);
        });
    }

    private IReadOnlyList<Command> CreateCommands()
    {
        return
        [
            new("help", "help [command]", "Explain the commands", a => Task.FromResult(Help(a.Optional(0)))),
            new("status", "status", "Say whether the application is ready", _ => Task.FromResult(Status())),
            new("screens", "screens", "List the screens that 'open' knows", _ => Task.FromResult(ListScreens())),
            new("open", "open <screen> [what]", "Open a screen or window", OpenAsync),
            new("home", "home", "Close everything that is open and show the library", _ => HomeAsync()),
            new("windows", "windows", "List the open windows", _ => Task.FromResult(ListWindows())),
            new("close", "close [window]", "Close a window", CloseAsync),
            new("resize", "resize <width> <height> [--window <title>]", "Change the size of a window", ResizeAsync),
            new("tree", "tree [selector] [--all] [--window <title>]", "List the controls that can be used, with references e1, e2, ...", TreeAsync),
            new("text", "text [selector] [--window <title>]", "Show the visible text", TextAsync),
            new("rows", "rows [selector]", "List the rows of the visible lists", RowsAsync),
            new("get", "get <selector> [property]", "Show the value of a control (or enabled, label, kind, tooltip, bounds, selectable, hover)", GetValueAsync),
            new("options", "options <selector>", "List the choices of a drop-down or list", OptionsAsync),
            new("click", "click <selector> [--force] [--no-wait]", "Click a control", ClickAsync),
            new("doubleclick", "doubleclick <selector>", "Double-click a control", DoubleClickAsync),
            new("hover", "hover <selector>", "Move the mouse over something", HoverAsync),
            new("leave", "leave", "Move the mouse out of the window", LeaveAsync),
            new("drag", "drag <selector> <right> <down> | drag <selector> <target>", "Drag something by that many pixels, or onto something else", DragAsync),
            new("menu", "menu <selector> [entry] [entry]", "Choose from a menu button or right-click menu; lists it without an entry", MenuAsync),
            new("contextmenu", "contextmenu <selector>", "Open the right-click menu and leave it open", ContextMenuAsync),
            new("type", "type <selector> <text>", "Type text into a field, replacing what is there", a => ChangeAsync(a, ElementActions.Type)),
            new("clear", "clear <selector>", "Empty a field", ClearAsync),
            new("set", "set <selector> <value>", "Set any field: text, number, choice, date, on or off", a => ChangeAsync(a, ElementActions.SetValue)),
            new("select", "select <selector> [choice]", "Select a list entry, a tab, or a choice of a drop-down", SelectAsync),
            new("check", "check <selector>", "Switch on", a => SwitchAsync(a, "on")),
            new("uncheck", "uncheck <selector>", "Switch off", a => SwitchAsync(a, "off")),
            new("fill", "fill <label>=<value> ...", "Fill several fields of a form", FillAsync),
            new("press", "press <key> [selector]", "Press a key such as Enter, Escape or Ctrl+A", PressAsync),
            new("focus", "focus <selector>", "Move the keyboard focus", FocusAsync),
            new("scroll", "scroll <lines> [selector]", "Scroll down, or up with a negative number", ScrollAsync),
            new("wait", "wait <selector> [--gone] [--enabled] [--value <text>] [--timeout <seconds>]", "Wait for a control", WaitAsync),
            new("sleep", "sleep <seconds>", "Do nothing for a while", SleepAsync),
            new("pick", "pick <path>", "Answer the next file dialog with this path", a => Task.FromResult(Pick(a))),
            new("screenshot", "screenshot <file.png> [selector] [--window <title>]", "Save a picture", ScreenshotAsync),
            new("clipboard", "clipboard [text]", "Show or set the clipboard", ClipboardAsync),
            new("opened", "opened", "Show what the application last opened in another program", _ => Task.FromResult(SystemShell.LastOpened ?? "(nothing)")),
            new("coverage", "coverage", "List every control that has been found so far", _ => Task.FromResult(AutomationCoverage.Report())),
            new("vm", "vm list | show <vm> | get <vm>.<property> | set <vm>.<property> <value> | run <vm>.<command> [value]", "Use features that have no control on a screen", ViewModelAsync),
            new("exit", "exit", "Close the application", _ => Task.FromResult(Exit()))
        ];
    }

    // ---- Information

    private string Help(string? name)
    {
        if (name != null)
        {
            var command = Commands.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new AutomationException($"There is no command '{name}'");
            return $"{command.Usage}{Environment.NewLine}{command.Description}";
        }

        var width = Commands.Max(c => c.Name.Length) + 2;
        var lines = new StringBuilder("Commands:").AppendLine();
        foreach (var command in Commands)
        {
            lines.Append("  ").Append(command.Name.PadRight(width)).AppendLine(command.Description);
        }

        return lines
            .AppendLine()
            .AppendLine("Selectors:")
            .AppendLine("  Save                      the control called Save")
            .AppendLine("  e5                        a reference from 'tree'")
            .AppendLine("  #SearchBox                the control with that name")
            .AppendLine("  textbox:URL               a kind of control, and its label")
            .AppendLine("  row:2 >> Play video       a control inside the second row")
            .AppendLine("  row:Some title >> Cancel  a control inside the row with that text")
            .Append("  Save[2]                   the second control called Save")
            .ToString();
    }

    private string Status()
    {
        return _desktop.MainWindow is { IsVisible: true } window
            ? $"ready: {window.Title}"
            : "starting";
    }

    private string ListScreens()
    {
        var width = Screens.Max(s => s.Name.Length) + 2;
        return string.Join(Environment.NewLine, Screens.Select(s =>
            $"{s.Name.PadRight(width)}{s.Description}{(s.InApp ? string.Empty : "  [no button leads here]")}"));
    }

    private string ListWindows()
    {
        var current = GetWindows().LastOrDefault();
        return string.Join(Environment.NewLine, GetWindows().Select(w =>
            $"{(w == current ? "*" : " ")} {w.Title}  {w.Bounds.Width:0}x{w.Bounds.Height:0}"));
    }

    private async Task<string> TreeAsync(Arguments a)
    {
        Control root = a.Optional(0) is { } selector ? await _finder.FindAsync(selector, a.Window) : _finder.GetCurrentWindow(a.Window);
        var hovered = _finder.GetInteractive(root, includeHidden: true)
            .Where(c => !c.IsVisible || !c.IsEffectivelyVisible)
            .Where(c => IsOnlyHiddenUntilHover(c, root))
            .ToHashSet();
        var all = _finder.GetInteractive(root, includeHidden: true)
            .Where(c => c.IsEffectivelyVisible || hovered.Contains(c))
            .ToList();
        var controls = a.Has("all") ? all : all.Where(c => hovered.Contains(c) || ElementActions.GetCover(c) == null).ToList();
        var references = _finder.AssignReferences(controls);

        var title = root is Window window ? $"Window \"{window.Title}\"" : ElementFinder.Describe(root);
        controls.ForEach(AutomationCoverage.Record);
        var lines = controls.Select(c =>
            $"{new string(' ', 2 * CountListItems(c, root))}{references[c],-5}{ElementFinder.Describe(c)}{(hovered.Contains(c) ? " (on hover)" : string.Empty)}");
        var hidden = all.Count - controls.Count;
        var note = hidden == 0 ? Array.Empty<string>() : [$"  ({hidden} more under what is open, see them with --all)"];
        return string.Join(Environment.NewLine, lines.Prepend(title).Concat(note));
    }

    private static bool IsOnlyHiddenUntilHover(Control control, Visual root)
    {
        var hiding = control.GetSelfAndVisualAncestors().TakeWhile(v => v != root).Where(v => !v.IsVisible).ToList();
        return hiding.Count > 0 && hiding.All(Bindings.IsShownOnHover);
    }

    private static int CountListItems(Control control, Visual root)
    {
        return 1 + control.GetVisualAncestors().TakeWhile(v => v != root).Count(v => v is ListBoxItem or TreeViewItem);
    }

    private async Task<string> TextAsync(Arguments a)
    {
        Control root = a.Optional(0) is { } selector ? await _finder.FindAsync(selector, a.Window) : _finder.GetCurrentWindow(a.Window);
        return string.Join(Environment.NewLine, ElementFinder.GetVisibleTexts(root));
    }

    private async Task<string> RowsAsync(Arguments a)
    {
        Control root = a.Optional(0) is { } selector ? await _finder.FindAsync(selector, a.Window) : _finder.GetCurrentWindow(a.Window);
        var rows = ElementFinder.GetRows(root);
        return rows.Count == 0
            ? "(no rows)"
            : string.Join(Environment.NewLine, rows.Select((r, i) => $"{i + 1}. {string.Join(" | ", ElementFinder.GetVisibleTexts(r))}"));
    }

    private async Task<string> GetValueAsync(Arguments a)
    {
        var control = await _finder.FindAsync(a.Required(0, "selector"), a.Window);
        return a.Optional(1)?.ToLowerInvariant() switch
        {
            null or "value" => ElementFinder.GetValue(control),
            "bounds" => ScreenBounds(control),
            "enabled" => control.IsEffectivelyEnabled ? "yes" : "no",
            "label" => ElementFinder.GetLabels(control).FirstOrDefault() ?? string.Empty,
            "kind" => ElementFinder.GetKind(control),
            "tooltip" => ToolTip.GetTip(control)?.ToString() ?? string.Empty,
            "tooltip-open" => ToolTip.GetIsOpen(control) ? "yes" : "no",
            "selectable" => control is SelectableTextBlock or TextBox or AvaloniaEdit.TextEditor ? "yes" : "no",
            "hover" => control.IsPointerOver ? "yes" : "no",
            var other => throw new AutomationException($"There is no '{other}'. Use value, enabled, label, kind, tooltip, tooltip-open, bounds, selectable or hover.")
        };
    }

    private static string ScreenBounds(Control control)
    {
        var start = control.PointToScreen(default);
        var end = control.PointToScreen(new Point(control.Bounds.Width, control.Bounds.Height));
        return FormattableString.Invariant($"{Math.Min(start.X, end.X)} {Math.Min(start.Y, end.Y)} {Math.Max(start.X, end.X)} {Math.Max(start.Y, end.Y)}");
    }

    private async Task<string> OptionsAsync(Arguments a)
    {
        return string.Join(Environment.NewLine, ElementActions.GetOptions(await _finder.FindAsync(a.Required(0, "selector"), a.Window)));
    }

    // ---- Windows

    private async Task<string> OpenAsync(Arguments a)
    {
        var name = a.Required(0, "screen");
        await _screens.OpenAsync(name, a.Values.Count > 1 ? string.Join(" ", a.Values.Skip(1)) : null);
        await SettleAsync();
        return $"Opened {name}";
    }

    private async Task<string> HomeAsync()
    {
        FilePickers.ClearAnswers();
        ElementFinder.CloseMenus();
        PointerInput.Leave(_finder.GetCurrentWindow());
        foreach (var window in GetWindows().Where(w => w != _desktop.MainWindow))
        {
            window.Close();
        }

        await SettleAsync();
        _screens.CloseForms();
        await _screens.OpenAsync("library");
        await SettleAsync();
        return "At the library";
    }

    private async Task<string> CloseAsync(Arguments a)
    {
        var window = _finder.GetCurrentWindow(a.Optional(0) ?? a.Window);
        if (window == _desktop.MainWindow && window is not Views.MainWindow { ClosesToTray: true })
        {
            throw new AutomationException("That is the main window. Use 'exit' to close the application.");
        }

        window.Close();
        await SettleAsync();
        return window.IsVisible ? $"{window.Title} is still open" : $"Closed {window.Title}";
    }

    private async Task<string> ResizeAsync(Arguments a)
    {
        var window = _finder.GetCurrentWindow(a.Window);
        window.Width = a.Number(0, "width");
        window.Height = a.Number(1, "height");
        await SettleAsync();
        return $"{window.Title} is now {window.Width:0}x{window.Height:0}";
    }

    // ---- Actions

    private async Task<string> ClickAsync(Arguments a)
    {
        var control = await _finder.FindAsync(a.Required(0, "selector"), a.Window);
        await ElementActions.EnsureUsableAsync(control, a.Has("force"));
        var command = ElementActions.GetCommand(control);
        var before = ElementFinder.Describe(control);

        ElementActions.Click(control);

        var finished = a.Has("no-wait") || await SettleAsync(command, a.Timeout ?? ActionTimeout);
        var description = control.IsEffectivelyVisible && control.GetVisualRoot() != null ? ElementFinder.Describe(control) : before;
        return finished ? $"Clicked {description}" : $"Clicked {description} (still working)";
    }

    private async Task<string> DoubleClickAsync(Arguments a)
    {
        var control = await _finder.FindAsync(a.Required(0, "selector"), a.Window);
        await ElementActions.EnsureUsableAsync(control, a.Has("force"));
        PointerInput.DoubleClick(control);
        await SettleAsync();
        return $"Double-clicked {ElementFinder.Describe(control)}";
    }

    private async Task<string> HoverAsync(Arguments a)
    {
        var control = await _finder.FindAsync(a.Required(0, "selector"), a.Window);
        await ElementActions.EnsureUsableAsync(control, a.Has("force"));
        PointerInput.Hover(control);
        await SettleAsync();
        return $"The mouse is over {ElementFinder.Describe(control)}";
    }

    private async Task<string> LeaveAsync(Arguments a)
    {
        PointerInput.Leave(_finder.GetCurrentWindow(a.Window));
        await SettleAsync();
        return "The mouse is outside";
    }

    private async Task<string> DragAsync(Arguments a)
    {
        var control = await _finder.FindAsync(a.Required(0, "selector"), a.Window);
        await ElementActions.EnsureUsableAsync(control, a.Has("force"));

        // A second selector instead of a distance: drag it onto that, with the mouse held down all the way
        var second = a.Required(1, "right or target");
        if (!double.TryParse(second, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            var target = await _finder.FindAsync(second, a.Window);
            await ElementActions.EnsureUsableAsync(target, a.Has("force"));
            await PointerInput.DragToAsync(control, target);
            await SettleAsync();
            return $"Dragged {ElementFinder.Describe(control)} onto {ElementFinder.Describe(target)}";
        }

        await PointerInput.DragAsync(control, a.Number(1, "right"), a.Number(2, "down"));
        await SettleAsync();
        return $"Dragged {ElementFinder.Describe(control)}";
    }

    private async Task<string> MenuAsync(Arguments a)
    {
        var path = a.Values.Skip(1).ToList();
        var (owner, close) = await OpenReadableMenuAsync(a, path.FirstOrDefault());

        if (path.Count == 0)
        {
            var entries = ElementActions.GetMenuLabels(owner);
            close();
            return string.Join(Environment.NewLine, entries);
        }

        MenuItem item;
        ICommand? command;
        try
        {
            item = ElementActions.FindMenuItem(owner, path);
            command = item.Command;
            await ElementActions.ClickMenuItemAsync(item);
        }
        finally
        {
            close();
        }

        await SettleAsync(command, a.Timeout ?? ActionTimeout);
        return $"Chose {string.Join(" > ", path)}";
    }

    /// <summary>
    /// Opens the menu of a control and waits until its entries show their text, with the usual timeout. The
    /// entries get their text (from the window's resources or a binding) only once they join the window through
    /// the control. A row that was rebuilt just after it was found (a list that refreshes once a subscription is
    /// added) has left the window, and its menu would never get any text: the control is found again and its
    /// menu opened again. At the deadline the menu is left as it is, and choosing an entry says what it has.
    /// </summary>
    private async Task<(Control Owner, Action Close)> OpenReadableMenuAsync(Arguments a, string? firstEntry)
    {
        var selector = a.Required(0, "selector");
        var deadline = DateTime.UtcNow + (a.Timeout ?? ActionTimeout);
        while (true)
        {
            var owner = await _finder.FindAsync(selector, a.Window);
            await ElementActions.EnsureUsableAsync(owner, a.Has("force"));
            if (ElementActions.LostItsMenu(owner) && DateTime.UtcNow < deadline)
            {
                _logger.LogDebug("Automation: {Selector} left the window before its menu opened; finding it again", selector);
                await Task.Delay(50);
                continue;
            }

            var close = await ElementActions.OpenMenuAsync(owner);
            await SettleAsync();

            var state = await ElementActions.WaitForMenuAsync(owner, firstEntry, deadline);
            if (state != ElementActions.MenuState.OwnerGone || DateTime.UtcNow >= deadline)
            {
                if (state != ElementActions.MenuState.Ready)
                {
                    _logger.LogWarning("Automation: the menu of {Selector} was not ready in time ({State}); it has: {Entries}",
                        selector, state, ElementActions.DescribeEntries(ElementActions.GetMenuItems(owner)));
                }

                return (owner, close);
            }

            _logger.LogDebug("Automation: {Selector} left the window while its menu opened; finding it again", selector);
            close();
            await Task.Delay(50);
        }
    }

    private async Task<string> ContextMenuAsync(Arguments a)
    {
        var owner = await _finder.FindAsync(a.Required(0, "selector"), a.Window);
        await ElementActions.EnsureUsableAsync(owner, a.Has("force"));
        await ElementActions.OpenMenuAsync(owner);
        await SettleAsync();
        return $"Opened the menu of {ElementFinder.Describe(owner)}";
    }

    private async Task<string> ChangeAsync(Arguments a, Action<Control, string> change)
    {
        var control = await _finder.FindAsync(a.Required(0, "selector"), a.Window);
        var value = string.Join(" ", a.Values.Skip(1));
        if (a.Values.Count < 2)
        {
            throw new AutomationException("What value?");
        }

        await ElementActions.EnsureUsableAsync(control, a.Has("force"));
        change(control, value);
        await SettleAsync();
        return ElementFinder.Describe(control);
    }

    private async Task<string> ClearAsync(Arguments a)
    {
        var control = await _finder.FindAsync(a.Required(0, "selector"), a.Window);
        await ElementActions.EnsureUsableAsync(control, a.Has("force"));
        ElementActions.Type(control, string.Empty);
        await SettleAsync();
        return $"Cleared {ElementFinder.Describe(control)}";
    }

    private async Task<string> SelectAsync(Arguments a)
    {
        var control = await _finder.FindAsync(a.Required(0, "selector"), a.Window);
        await ElementActions.EnsureUsableAsync(control, a.Has("force"));

        if (a.Values.Count > 1)
        {
            ElementActions.SetValue(control, string.Join(" ", a.Values.Skip(1)));
        }
        else
        {
            ElementActions.Click(control);
        }

        await SettleAsync();
        return ElementFinder.Describe(control);
    }

    private async Task<string> SwitchAsync(Arguments a, string value)
    {
        var control = await _finder.FindAsync(a.Required(0, "selector"), a.Window);
        await ElementActions.EnsureUsableAsync(control, a.Has("force"));
        ElementActions.SetValue(control, value);
        await SettleAsync();
        return ElementFinder.Describe(control);
    }

    private async Task<string> FillAsync(Arguments a)
    {
        if (a.Values.Count == 0)
        {
            throw new AutomationException("Use: fill <label>=<value> ...");
        }

        var lines = new List<string>();
        foreach (var pair in a.Values)
        {
            var split = pair.IndexOf('=');
            if (split <= 0)
            {
                throw new AutomationException($"'{pair}' is not <label>=<value>");
            }

            var control = await _finder.FindAsync(pair[..split], a.Window);
            await ElementActions.EnsureUsableAsync(control, a.Has("force"));
            ElementActions.SetValue(control, pair[(split + 1)..]);
            await SettleAsync();
            lines.Add(ElementFinder.Describe(control));
        }

        return string.Join(Environment.NewLine, lines);
    }

    private async Task<string> PressAsync(Arguments a)
    {
        var key = a.Required(0, "key");
        var window = _finder.GetCurrentWindow(a.Window);
        var target = a.Optional(1) is { } selector
            ? await _finder.FindAsync(selector, a.Window)
            : window.FocusManager?.GetFocusedElement() as Control ?? window;

        if (a.Optional(1) != null)
        {
            await ElementActions.EnsureUsableAsync(target, a.Has("force"));
            target.Focus();
        }

        ElementActions.PressKey(target, key);
        await SettleAsync();

        if (string.Equals(key, "Escape", StringComparison.OrdinalIgnoreCase))
        {
            ElementFinder.CloseMenus();
        }
        return $"Pressed {key}";
    }

    private async Task<string> FocusAsync(Arguments a)
    {
        var control = await _finder.FindAsync(a.Required(0, "selector"), a.Window);
        await ElementActions.EnsureUsableAsync(control, a.Has("force"));
        var focused = control.Focus();
        await SettleAsync();
        return focused ? $"Focus is on {ElementFinder.Describe(control)}" : throw new AutomationException("It does not take the focus");
    }

    private async Task<string> ScrollAsync(Arguments a)
    {
        Control target = a.Optional(1) is { } selector ? await _finder.FindAsync(selector, a.Window) : _finder.GetCurrentWindow(a.Window);
        ElementActions.Scroll(target, a.Number(0, "lines"));
        await SettleAsync();
        return "Scrolled";
    }

    private async Task<string> WaitAsync(Arguments a)
    {
        var selector = a.Required(0, "selector");
        var deadline = DateTime.UtcNow + (a.Timeout ?? DefaultTimeout);
        var value = a.Value("value");

        while (true)
        {
            var found = FindQuietly(selector, a.Window);
            var satisfied = a.Has("gone")
                ? found.Count == 0
                : found.Any(c => (!a.Has("enabled") || c.IsEffectivelyEnabled)
                              && (value == null || ContainsValue(c, value)));
            if (satisfied)
            {
                return a.Has("gone") ? $"{selector} is gone" : ElementFinder.Describe(found[0]);
            }

            if (DateTime.UtcNow > deadline)
            {
                var now = found.Count == 0 ? "it is not there" : ElementFinder.Describe(found[0]);
                throw new AutomationException($"Waited in vain for {selector}: {now}");
            }

            await Task.Delay(100);
        }
    }

    private IReadOnlyList<Control> FindQuietly(string selector, string? window)
    {
        try
        {
            return _finder.FindAll(selector, window);
        }
        catch (AutomationException)
        {
            return [];
        }
    }

    private static bool ContainsValue(Control control, string value)
    {
        return ElementFinder.GetValue(control).Contains(value, StringComparison.OrdinalIgnoreCase)
            || ElementFinder.GetVisibleTexts(control).Any(t => t.Contains(value, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<string> SleepAsync(Arguments a)
    {
        await Task.Delay(TimeSpan.FromSeconds(a.Number(0, "seconds")));
        return "Done";
    }

    private static string Pick(Arguments a)
    {
        var path = a.Path(0, "path");
        FilePickers.PrepareAnswer(path);
        return $"The next file dialog gets {path}";
    }

    private async Task<string> ScreenshotAsync(Arguments a)
    {
        var path = a.Path(0, "file");
        Control target = a.Optional(1) is { } selector ? await _finder.FindAsync(selector, a.Window) : _finder.GetCurrentWindow(a.Window);
        await SettleAsync();
        target.UpdateLayout();

        var size = new PixelSize((int)Math.Ceiling(target.Bounds.Width), (int)Math.Ceiling(target.Bounds.Height));
        if (size.Width == 0 || size.Height == 0)
        {
            throw new AutomationException("It has no size");
        }

        using var bitmap = new RenderTargetBitmap(size);
        bitmap.Render(target);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        bitmap.Save(path);
        return $"Saved {path} ({size.Width}x{size.Height})";
    }

    private async Task<string> ClipboardAsync(Arguments a)
    {
        var clipboard = _desktop.MainWindow?.Clipboard ?? throw new AutomationException("There is no clipboard");
        if (a.Values.Count == 0)
        {
            return await clipboard.TryGetTextAsync() ?? string.Empty;
        }

        await clipboard.SetTextAsync(string.Join(" ", a.Values));
        return "Copied";
    }

    private string Exit()
    {
        Dispatcher.UIThread.Post(() => _desktop.TryShutdown(), DispatcherPriority.Background);
        return "Closing";
    }

    // ---- View models

    private async Task<string> ViewModelAsync(Arguments a)
    {
        var action = a.Required(0, "list, show, get, set or run").ToLowerInvariant();
        if (action == "list")
        {
            return string.Join(Environment.NewLine, ViewModelAccess.Types.Select(t =>
                $"{(_viewModels.IsLive(t) ? "*" : " ")} {ViewModelAccess.GetName(t)} ({ViewModelAccess.GetCommands(t).Count()} commands)"));
        }

        var path = a.Required(1, "view model");
        var split = path.IndexOf('.');
        var viewModel = _viewModels.Resolve(split < 0 ? path : path[..split]);
        var member = split < 0 ? null : path[(split + 1)..];

        if (action == "show")
        {
            return ShowViewModel(viewModel);
        }

        if (string.IsNullOrEmpty(member))
        {
            throw new AutomationException($"Use: vm {action} <vm>.<member>");
        }

        switch (action)
        {
            case "get":
                return ViewModelAccess.Format(_viewModels.Get(viewModel, member));
            case "set":
                _viewModels.Set(viewModel, member, string.Join(" ", a.Values.Skip(2)));
                await SettleAsync();
                return ViewModelAccess.Format(_viewModels.Get(viewModel, member));
            case "run":
                return await RunAsync(viewModel, member, a);
            default:
                throw new AutomationException("Use list, show, get, set or run");
        }
    }

    private async Task<string> RunAsync(object viewModel, string name, Arguments a)
    {
        var command = _viewModels.GetCommand(viewModel, name);
        var value = a.Values.Count > 2 ? string.Join(" ", a.Values.Skip(2)) : null;
        var parameter = _viewModels.ConvertParameter(viewModel, command, value);

        if (!command.CanExecute(parameter))
        {
            throw new AutomationException($"{name} cannot be used now");
        }

        command.Execute(parameter);
        var finished = a.Has("no-wait") || await SettleAsync(command, a.Timeout ?? ActionTimeout);

        if (command is IAsyncRelayCommand { ExecutionTask: { IsFaulted: true } task })
        {
            throw new AutomationException(task.Exception!.GetBaseException().Message);
        }

        return finished ? $"Ran {name}" : $"Ran {name} (still working)";
    }

    private static string ShowViewModel(object viewModel)
    {
        var type = viewModel.GetType();
        var lines = new List<string> { "Values:" };
        foreach (var property in ViewModelAccess.GetValues(type))
        {
            string value;
            try
            {
                var raw = property.GetValue(viewModel);
                value = raw is System.Collections.ICollection list ? $"({list.Count} entries)" : ViewModelAccess.Format(raw);
            }
            catch (Exception ex)
            {
                value = $"({ex.GetBaseException().GetType().Name})";
            }

            lines.Add($"  {property.Name} = {value.ReplaceLineEndings(" ")}");
        }

        lines.Add("Commands:");
        lines.AddRange(ViewModelAccess.GetCommands(type).Select(p =>
        {
            var parameter = p.PropertyType.IsGenericType ? $" <{p.PropertyType.GetGenericArguments()[0].Name}>" : string.Empty;
            return $"  {p.Name[..^"Command".Length]}{parameter}";
        }));
        return string.Join(Environment.NewLine, lines);
    }

    // ---- Shared

    private IReadOnlyList<Window> GetWindows() => _desktop.Windows.Where(w => w.IsVisible).ToList();

    /// <summary>
    /// Wait until the interface has caught up, and the command has finished or asks something in a new window.
    /// </summary>
    private async Task<bool> SettleAsync(ICommand? command = null, TimeSpan? timeout = null)
    {
        // What is shown lags a few frames behind what happened
        await Task.Delay(FrameDelay);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);

        if (command is not IAsyncRelayCommand { IsRunning: true } running)
        {
            return true;
        }

        var deadline = DateTime.UtcNow + (timeout ?? ActionTimeout);
        var windows = GetWindows().Count;
        while (running.IsRunning && GetWindows().Count == windows && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        return !running.IsRunning || GetWindows().Count != windows;
    }

    /// <summary>
    /// What was typed after the command name.
    /// </summary>
    public sealed class Arguments
    {
        private static readonly HashSet<string> OptionsWithValue = ["window", "timeout", "value"];
        private static readonly HashSet<string> Switches = ["force", "no-wait", "gone", "enabled", "all"];

        private readonly Dictionary<string, string?> _options = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _values = [];
        private readonly string _workingDirectory;

        public Arguments(IEnumerable<string> args, string workingDirectory)
        {
            _workingDirectory = workingDirectory;
            var queue = new Queue<string>(args);
            var onlyValues = false;

            while (queue.TryDequeue(out var arg))
            {
                var name = arg.StartsWith("--", StringComparison.Ordinal) ? arg[2..] : null;
                if (onlyValues || name == null)
                {
                    _values.Add(arg);
                }
                else if (name.Length == 0)
                {
                    onlyValues = true;
                }
                else if (OptionsWithValue.Contains(name))
                {
                    _options[name] = queue.TryDequeue(out var value)
                        ? value
                        : throw new AutomationException($"--{name} needs a value");
                }
                else if (Switches.Contains(name))
                {
                    _options[name] = null;
                }
                else
                {
                    // Text to type can start with dashes as well
                    _values.Add(arg);
                }
            }
        }

        public IReadOnlyList<string> Values => _values;

        public string? Window => Value("window");

        public TimeSpan? Timeout => Value("timeout") is { } text
            ? TimeSpan.FromSeconds(ParseNumber(text))
            : null;

        public bool Has(string option) => _options.ContainsKey(option);

        public string? Value(string option) => _options.GetValueOrDefault(option);

        public string? Optional(int index) => index < _values.Count ? _values[index] : null;

        public string Required(int index, string name) => Optional(index) ?? throw new AutomationException($"Missing: {name}");

        public double Number(int index, string name) => ParseNumber(Required(index, name));

        public string Path(int index, string name) => System.IO.Path.GetFullPath(Required(index, name), _workingDirectory);

        private static double ParseNumber(string text)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? number
                : throw new AutomationException($"'{text}' is not a number");
        }
    }
}
