using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// Buttons for wherever the app shows what happened: copy what is shown (when <see cref="Text"/> is set),
/// copy the newest lines of the shareable app log (details hidden), and open the log folder. Right-clicking
/// Copy log offers the full log, which shows addresses, titles and paths. The log folder's path is in the tooltips.
/// </summary>
public partial class LogActions : UserControl
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<LogActions, string?>(nameof(Text));

    public static readonly StyledProperty<string> CopyLabelProperty =
        AvaloniaProperty.Register<LogActions, string>(nameof(CopyLabel), "Copy");

    /// <summary>What "Copy" puts on the clipboard; the button is hidden when empty.</summary>
    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The label of the copy button, e.g. "Copy result".</summary>
    public string CopyLabel
    {
        get => GetValue(CopyLabelProperty);
        set => SetValue(CopyLabelProperty, value);
    }

    public LogActions()
    {
        InitializeComponent();
        ToolTip.SetTip(CopyLogButton,
            $"Copy the newest {AppLog.CopiedLines} lines of the shareable log (app-*.log in {AppLog.Folder}). " +
            "Addresses, titles, names and paths are hidden, so it is safe to share.\n" +
            "Right-click to copy the full log instead: it shows your addresses, titles and paths.");
        ToolTip.SetTip(CopyFullLogItem,
            $"Copy the newest {AppLog.CopiedLines} lines of the full log (makeitoffline-*.log). " +
            "It shows the addresses, titles, channel names and folders of your library: check it before sharing.");
        ToolTip.SetTip(OpenLogFolderButton, AppLog.Folder);
        Update();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty || change.Property == CopyLabelProperty)
            Update();
    }

    private void Update()
    {
        if (CopyTextButton == null)
            return;
        CopyTextButton.Content = CopyLabel;
        AutomationProperties.SetName(CopyTextButton, CopyLabel);
        CopyTextButton.IsVisible = !string.IsNullOrEmpty(Text);
    }

    private async void CopyText_Click(object? sender, RoutedEventArgs e) =>
        await ShowAsync(CopyTextButton, CopyLabel, await AppLog.CopyAsync(Text) ? "Copied" : "Nothing to copy");

    private async void CopyLog_Click(object? sender, RoutedEventArgs e) =>
        await ShowAsync(CopyLogButton, "Copy log", await AppLog.CopyLatestAsync() ? "Log copied" : "No log to copy");

    private async void CopyFullLog_Click(object? sender, RoutedEventArgs e) =>
        await ShowAsync(CopyLogButton, "Copy log",
            await AppLog.CopyLatestAsync(LogKind.Full) ? "Full log copied" : "No log to copy");

    private async void OpenLogFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (!AppLog.OpenFolder())
            await ShowAsync(OpenLogFolderButton, "Open log folder", "No log folder yet");
    }

    private static async Task ShowAsync(Button button, string label, string message)
    {
        button.Content = message;
        await Task.Delay(1500);
        button.Content = label;
    }
}
