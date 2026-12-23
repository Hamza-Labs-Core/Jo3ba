using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Behaviors;

/// <summary>
/// The right-click menu of every text that can be selected: Copy, Copy all, Select all. The built-in menu takes the
/// keyboard focus when it opens, which can clear the selection and leave Copy off. This one remembers the selection
/// from before it opened.
/// </summary>
internal static class CopyMenu
{
    private static bool _registered;

    /// <summary>Gives every <see cref="SelectableTextBlock"/> the menu. Call it once, when the app starts.</summary>
    public static void Register()
    {
        if (_registered)
            return;
        _registered = true;
        InputElement.PointerPressedEvent.AddClassHandler<SelectableTextBlock>((text, e) =>
        {
            if (e.GetCurrentPoint(text).Properties.IsRightButtonPressed)
                Prepare(text);
        }, RoutingStrategies.Tunnel);
        InputElement.KeyDownEvent.AddClassHandler<SelectableTextBlock>((text, e) =>
        {
            if (e.Key is Key.Apps or Key.F10)
                Prepare(text);
        }, RoutingStrategies.Tunnel);
    }

    private static void Prepare(SelectableTextBlock text)
    {
        if (text.ContextMenu != null)
            return;
        if (text.ContextFlyout is not CopyFlyout menu)
            text.ContextFlyout = menu = new CopyFlyout(text);
        menu.Remember();
    }

    private sealed class CopyFlyout : MenuFlyout
    {
        private readonly SelectableTextBlock _text;
        private readonly MenuItem _copy;
        private readonly MenuItem _copyAll;
        private string _selected = string.Empty;
        private int _start;
        private int _end;

        public CopyFlyout(SelectableTextBlock text)
        {
            _text = text;
            _copy = new MenuItem { InputGesture = new KeyGesture(Key.C, KeyModifiers.Control) };
            _copyAll = new MenuItem();
            var selectAll = new MenuItem { InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) };
            ShownText.Follow(this, () =>
            {
                _copy.Header = Loc.T("Common.Copy");
                _copyAll.Header = Loc.T("Common.CopyAll");
                selectAll.Header = Loc.T("Common.SelectAll2");
            });
            _copy.Click += (_, _) => Write(_selected);
            _copyAll.Click += (_, _) => Write(AllText);
            selectAll.Click += (_, _) =>
            {
                _text.Focus();
                _text.SelectAll();
            };
            Items.Add(_copy);
            Items.Add(_copyAll);
            Items.Add(selectAll);
        }

        private string AllText => (_text.Inlines is { Count: > 0 } inlines ? inlines.Text : _text.Text) ?? string.Empty;

        public void Remember()
        {
            _selected = _text.SelectedText;
            (_start, _end) = (_text.SelectionStart, _text.SelectionEnd);
            _copy.IsEnabled = _selected.Length > 0;
            _copyAll.IsEnabled = AllText.Length > 0;
        }

        protected override void OnOpened()
        {
            base.OnOpened();
            // Opening took the focus and with it the selection: show it again
            if (_selected.Length > 0 && _text.SelectedText.Length == 0)
            {
                _text.SetCurrentValue(SelectableTextBlock.SelectionStartProperty, _start);
                _text.SetCurrentValue(SelectableTextBlock.SelectionEndProperty, _end);
            }
        }

        private async void Write(string value)
        {
            try
            {
                if (value.Length > 0 && TopLevel.GetTopLevel(_text)?.Clipboard is { } clipboard)
                    await clipboard.SetTextAsync(value);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Could not copy the text to the clipboard");
            }
        }
    }
}
