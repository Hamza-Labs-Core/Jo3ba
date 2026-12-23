using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

public partial class WelcomeWindow : Window
{
    public WelcomeWindow()
    {
        InitializeComponent();
    }

    public WelcomeWindow(WelcomeViewModel viewModel) : this()
    {
        DataContext = viewModel;
    }

    /// <summary>Chooses the yt-dlp or FFmpeg program (the button's Tag says which).</summary>
    private async void ChooseProgram_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not WelcomeViewModel viewModel || sender is not Control { Tag: string tool })
            return;

        var patterns = OperatingSystem.IsWindows() ? new[] { "*.exe" } : new[] { "*" };
        var path = await FilePickers.PickFileAsync(this, new FilePickerOpenOptions
        {
            Title = Loc.F("ToolsSection.ChooseTheProgram", tool),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Loc.T("Common.Programs")) { Patterns = patterns }]
        });
        if (path == null)
            return;

        if (tool == "ffmpeg")
            await viewModel.UseFFmpegAsync(path);
        else
            await viewModel.UseYtDlpAsync(path);
    }
}
