using System;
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
        AvaloniaProperty.Register<LogActions, string>(nameof(CopyLabel), string.Empty);

    /// <summary>What "Copy" puts on the clipboard; the button is hidden when empty.</summary>
    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    /// <summary>The label of the copy button, e.g. "Copy result"; "Copy" when empty.</summary>
    public string CopyLabel
    {
        get => GetValue(CopyLabelProperty);
        set => SetValue(CopyLabelProperty, value);
    }

    private string CopyButtonText => CopyLabel.Length > 0 ? CopyLabel : Loc.T("Common.Copy");

    public LogActions()
    {
        InitializeComponent();
        ShownText.Follow(this, () =>
        {
            ToolTip.SetTip(CopyLogButton,
                Loc.F("LogActions.CopyTheNewestLinesOf2", AppLog.CopiedLines, AppLog.Folder) +
                Loc.T("LogActions.AddressesTitlesNamesAndPaths") +
                Loc.T("LogActions.RightClickToCopyThe"));
            ToolTip.SetTip(CopyFullLogItem,
                Loc.F("LogActions.CopyTheNewestLinesOf", AppLog.CopiedLines) +
                Loc.T("LogActions.ItShowsTheAddressesTitles"));
            CopyLogButton.Content = Loc.T("LogActions.CopyLog");
            OpenLogFolderButton.Content = Loc.T("LogActions.OpenLogFolder");
            Update();
        });
        ToolTip.SetTip(OpenLogFolderButton, AppLog.Folder);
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
        CopyTextButton.Content = CopyButtonText;
        AutomationProperties.SetName(CopyTextButton, CopyButtonText);
        CopyTextButton.IsVisible = !string.IsNullOrEmpty(Text);
    }

    private async void CopyText_Click(object? sender, RoutedEventArgs e) =>
        await ShowAsync(CopyTextButton, () => CopyButtonText, await AppLog.CopyAsync(Text) ? Loc.T("Subscriptions.Copied") : Loc.T("LogActions.NothingToCopy"));

    private async void CopyLog_Click(object? sender, RoutedEventArgs e) =>
        await ShowAsync(CopyLogButton, () => Loc.T("LogActions.CopyLog"), await AppLog.CopyLatestAsync() ? Loc.T("LogActions.LogCopied") : Loc.T("LogActions.NoLogToCopy"));

    private async void CopyFullLog_Click(object? sender, RoutedEventArgs e) =>
        await ShowAsync(CopyLogButton, () => Loc.T("LogActions.CopyLog"),
            await AppLog.CopyLatestAsync(LogKind.Full) ? Loc.T("LogActions.FullLogCopied") : Loc.T("LogActions.NoLogToCopy"));

    private async void OpenLogFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (!AppLog.OpenFolder())
            await ShowAsync(OpenLogFolderButton, () => Loc.T("LogActions.OpenLogFolder"), Loc.T("LogActions.NoLogFolderYet"));
    }

    private static async Task ShowAsync(Button button, Func<string> label, string message)
    {
        button.Content = message;
        await Task.Delay(1500);
        button.Content = label();
    }
}
