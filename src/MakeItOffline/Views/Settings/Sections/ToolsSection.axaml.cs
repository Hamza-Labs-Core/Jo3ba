using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views.Settings.Sections;

/// <summary>Settings → Tools &amp; updates: yt-dlp, FFmpeg and app updates.</summary>
public partial class ToolsSection : UserControl
{
    public ToolsSection()
    {
        InitializeComponent();
    }

    /// <summary>Choose the yt-dlp, FFmpeg or JavaScript runtime program; the button's tag says which.</summary>
    private async void BrowseTool_Click(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null || DataContext is not MainWindowViewModel viewModel || sender is not Control { Tag: string tool })
        {
            return;
        }

        var patterns = OperatingSystem.IsWindows() ? new[] { "*.exe" } : new[] { "*" };
        var path = await FilePickers.PickFileAsync(topLevel, new FilePickerOpenOptions
        {
            Title = Loc.F("ToolsSection.ChooseTheProgram", tool),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Loc.T("Common.Programs")) { Patterns = patterns }]
        });
        if (path == null)
        {
            return;
        }

        if (tool == "ffmpeg")
        {
            viewModel.Settings.FFmpegPath = path;
        }
        else if (tool == "js")
        {
            viewModel.Settings.JavaScriptRuntimePath = path;
        }
        else
        {
            viewModel.Settings.YtDlpPath = path;
        }

        await viewModel.SettingsScreen.SaveNowAsync();
    }
}
