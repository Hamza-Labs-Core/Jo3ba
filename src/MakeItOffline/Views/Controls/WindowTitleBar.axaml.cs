using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Hit = Avalonia.Controls.Win32Properties.Win32HitTestValue;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Views.Controls;

public partial class WindowTitleBar : UserControl
{
    public WindowTitleBar()
    {
        InitializeComponent();
    }

    public Control? Toolbar
    {
        get => ToolbarHost.Content as Control;
        set
        {
            ToolbarHost.Content = value;
            TitleLayout.ColumnDefinitions = new ColumnDefinitions(value == null ? "*,Auto" : "180,*");
        }
    }

    internal static void Configure(Window window)
    {
        // Keep the native resizable frame. Linux window managers and macOS own their entire caption.
        if (!OperatingSystem.IsWindows())
            return;

        window.ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
        window.ExtendClientAreaTitleBarHeightHint = 50;
        window.ExtendClientAreaToDecorationsHint = true;

        // The Win32 frame can extend a pixel farther than Avalonia's OffScreenMargin.
        // Recheck both size and position when maximizing or changing monitors.
        window.PositionChanged += (_, _) => UpdatePadding(window);
        window.PropertyChanged += (_, change) =>
        {
            if (change.Property == Window.OffScreenMarginProperty || change.Property == Window.WindowStateProperty ||
                change.Property == Window.ClientSizeProperty)
                UpdatePadding(window);
        };

        // An extended frame has no hit target outside the window. Reserve eight physical
        // pixels inside it, including the top corners over the caption and Close button.
        // Everything else falls through to Avalonia, which answers HTMAXBUTTON over the
        // Maximize button (NonClientHitTestResult) so Windows 11 shows Snap Layouts.
        var hovering = false;
        Win32Properties.AddWndProcHookCallback(window, WndProc);

        IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WmNcHitTest)
            {
                if (!window.CanResize || window.WindowState != WindowState.Normal)
                    return IntPtr.Zero;

                var point = window.PointToClient(new PixelPoint((short)lParam, (short)(lParam >> 16)));
                var edge = ResizeEdge(point, window.ClientSize, 8 / window.RenderScaling);
                handled = edge != Hit.Nowhere;
                return (IntPtr)edge;
            }

            if (message == WmMouseLeave && CursorHit(hwnd, out var cursor) == Hit.MaxButton)
            {
                // Entering the button from the client area ends Avalonia's client tracking: the
                // WM_MOUSELEAVE comes after the first non-client move and would clear the hover.
                // Repeat that move once Avalonia has handled the leave.
                PostMessage(hwnd, WmNcMouseMove, (IntPtr)Hit.MaxButton, cursor);
                return IntPtr.Zero;
            }

            switch (MaximizeButtonMessage(message, wParam, hovering))
            {
                case MaximizeButtonAction.Track:
                    // Avalonia turns the move into a client pointer move (hover). Ask for
                    // WM_NCMOUSELEAVE so the hover can be cleared when the pointer leaves.
                    hovering = true;
                    var track = new TrackMouseEventInfo
                    {
                        Size = (uint)Marshal.SizeOf<TrackMouseEventInfo>(),
                        Flags = TmeLeave | TmeNonClient,
                        Window = hwnd
                    };
                    TrackMouseEvent(ref track);
                    break;
                case MaximizeButtonAction.Leave:
                    // Avalonia only learns about non-client moves over the buttons, so it would
                    // keep the button hovered after the pointer left through the frame or caption.
                    hovering = false;
                    if (CursorHit(hwnd, out _) != Hit.Client)
                        SendMessage(hwnd, WmMouseLeave, IntPtr.Zero, IntPtr.Zero);
                    break;
                case MaximizeButtonAction.Press:
                    // A quick second click arrives as a double-click, which Avalonia does not
                    // forward. Treat it as a press so the default handler never draws the
                    // classic caption button.
                    handled = true;
                    return SendMessage(hwnd, WmNcLButtonDown, wParam, lParam);
            }
            return IntPtr.Zero;
        }

        Serilog.Log.Debug("Custom title bar enabled with Snap Layouts on the Maximize button");
    }

    private const uint WmNcHitTest = 0x84;
    private const uint WmNcMouseMove = 0xA0;
    private const uint WmNcLButtonDown = 0xA1;
    private const uint WmNcLButtonDblClk = 0xA3;
    private const uint WmNcMouseLeave = 0x2A2;
    private const uint WmMouseLeave = 0x2A3;
    private const uint TmeLeave = 0x2;
    private const uint TmeNonClient = 0x10;

    internal enum MaximizeButtonAction { None, Track, Leave, Press }

    /// <summary>What the title bar does with a non-client mouse message, given the hit-test code in wParam.</summary>
    internal static MaximizeButtonAction MaximizeButtonMessage(uint message, IntPtr hitTest, bool hovering)
    {
        var overButton = hitTest == (IntPtr)Hit.MaxButton;
        return message switch
        {
            WmNcMouseMove when overButton => MaximizeButtonAction.Track,
            WmNcMouseMove or WmNcMouseLeave when hovering => MaximizeButtonAction.Leave,
            WmNcLButtonDblClk when overButton => MaximizeButtonAction.Press,
            _ => MaximizeButtonAction.None
        };
    }

    /// <summary>The window's hit-test code under the cursor, or Nowhere when another window is there.</summary>
    private static Hit CursorHit(IntPtr hwnd, out IntPtr lParam)
    {
        lParam = IntPtr.Zero;
        if (!GetCursorPos(out var cursor) || WindowFromPoint(cursor) != hwnd)
            return Hit.Nowhere;
        lParam = (IntPtr)((cursor.Y << 16) | (cursor.X & 0xffff));
        return (Hit)(int)SendMessage(hwnd, WmNcHitTest, IntPtr.Zero, lParam);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrackMouseEventInfo
    {
        public uint Size;
        public uint Flags;
        public IntPtr Window;
        public uint HoverTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")] private static extern bool TrackMouseEvent(ref TrackMouseEventInfo info);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    private static void UpdatePadding(Window window)
    {
        var padding = window.OffScreenMargin;
        if (window.WindowState == WindowState.Maximized && window.Screens.ScreenFromWindow(window) is { } screen)
        {
            var client = new PixelRect(window.PointToScreen(default),
                PixelSize.FromSize(window.ClientSize, window.RenderScaling));
            padding = MaximizedPadding(padding, client, screen.WorkingArea, window.RenderScaling);
        }
        window.Padding = padding;
    }

    internal static Thickness MaximizedPadding(Thickness margin, PixelRect client, PixelRect work, double scale) =>
        new(Math.Max(margin.Left, (work.X - client.X) / scale),
            Math.Max(margin.Top, (work.Y - client.Y) / scale),
            Math.Max(margin.Right, (client.Right - work.Right) / scale),
            Math.Max(margin.Bottom, (client.Bottom - work.Bottom) / scale));

    internal static Hit ResizeEdge(Point point, Size size, double band)
    {
        if (!new Rect(size).ContainsExclusive(point))
            return Hit.Nowhere;

        var left = point.X < band;
        var right = point.X >= size.Width - band;
        if (point.Y < band)
            return left ? Hit.TopLeft : right ? Hit.TopRight : Hit.Top;
        if (point.Y >= size.Height - band)
            return left ? Hit.BottomLeft : right ? Hit.BottomRight : Hit.Bottom;
        return left ? Hit.Left : right ? Hit.Right : Hit.Nowhere;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (e.Root is Window window)
        {
            var custom = window.ExtendClientAreaToDecorationsHint;
            WindowIdentity.IsVisible = CaptionButtons.IsVisible = custom;
            if (Toolbar != null)
                TitleLayout.ColumnDefinitions[0].Width = new GridLength(custom ? 180 : 14);
            window.PropertyChanged += OnWindowPropertyChanged;
            UpdateState(window);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (e.Root is Window window)
            window.PropertyChanged -= OnWindowPropertyChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty && sender is Window window)
            UpdateState(window);
    }

    private void UpdateState(Window window)
    {
        IsVisible = window.WindowState != WindowState.FullScreen;
        var maximized = window.WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        ShownText.Follow(MaximizeButton, () =>
        {
            AutomationProperties.SetName(MaximizeButton, maximized ? Loc.T("WindowTitleBar.RestoreWindow") : Loc.T("WindowTitleBar.MaximizeWindow"));
            ToolTip.SetTip(MaximizeButton, maximized ? Loc.T("WindowTitleBar.Restore") : Loc.T("WindowTitleBar.Maximize"));
        });
    }

    private void Minimize(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window)
            window.WindowState = WindowState.Minimized;
    }

    private void ToggleMaximize(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window)
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Close(object? sender, RoutedEventArgs e) => (TopLevel.GetTopLevel(this) as Window)?.Close();
}
