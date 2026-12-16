using System;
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
        Win32Properties.AddWndProcHookCallback(window, HitTest);

        IntPtr HitTest(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const uint wmNcHitTest = 0x84;
            if (message != wmNcHitTest || !window.CanResize || window.WindowState != WindowState.Normal)
                return IntPtr.Zero;

            var point = window.PointToClient(new PixelPoint((short)lParam, (short)(lParam >> 16)));
            var edge = ResizeEdge(point, window.ClientSize, 8 / window.RenderScaling);
            handled = edge != Hit.Nowhere;
            return (IntPtr)edge;
        }
    }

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
        AutomationProperties.SetName(MaximizeButton, maximized ? Loc.T("WindowTitleBar.RestoreWindow") : Loc.T("WindowTitleBar.MaximizeWindow"));
        ToolTip.SetTip(MaximizeButton, maximized ? Loc.T("WindowTitleBar.Restore") : Loc.T("WindowTitleBar.Maximize"));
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
