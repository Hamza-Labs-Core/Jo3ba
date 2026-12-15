using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;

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
        window.Bind(Window.PaddingProperty, window.GetObservable(Window.OffScreenMarginProperty));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (e.Root is Window window)
        {
            CaptionButtons.IsVisible = window.ExtendClientAreaToDecorationsHint;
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
        AutomationProperties.SetName(MaximizeButton, maximized ? "Restore window" : "Maximize window");
        ToolTip.SetTip(MaximizeButton, maximized ? "Restore" : "Maximize");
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
