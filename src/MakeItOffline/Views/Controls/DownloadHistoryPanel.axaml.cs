using System;
using Avalonia;
using Avalonia.Controls;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// The download history graph with its choices. The history is read the first time the panel is on screen with a
/// history to show, so nothing is read at start-up or for a tab that is never opened.
/// </summary>
public partial class DownloadHistoryPanel : UserControl
{
    public DownloadHistoryPanel()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LoadIfShown();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        LoadIfShown();
    }

    private void LoadIfShown()
    {
        if (DataContext is DownloadHistoryViewModel history && TopLevel.GetTopLevel(this) != null)
            _ = history.EnsureLoadedAsync();
    }
}
