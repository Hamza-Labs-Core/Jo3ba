using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views;

/// <summary>Inline tab view for Library → Repair split downloads (no popup window).</summary>
public partial class SplitDownloadRepairView : UserControl
{
    public SplitDownloadRepairView()
    {
        InitializeComponent();
    }

    private async void BrowseFolder_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel == null || DataContext is not SplitDownloadRepairViewModel vm)
                return;

            var folder = await FilePickers.PickFolderAsync(topLevel, new FolderPickerOpenOptions
            {
                Title = Loc.T("SplitDownloadRepair.SelectFolderToScanFor"),
                AllowMultiple = false
            });
            if (!string.IsNullOrWhiteSpace(folder))
            {
                vm.CustomFolderPath = folder;
                vm.UseCustomFolder = true;
            }
        }
        catch (Exception ex)
        {
            LoggerService.ForContext<SplitDownloadRepairView>().LogError(ex, "Could not pick folder for split download repair");
        }
    }

    private void PlayRepaired_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button { DataContext: SplitDownloadRow { PlayPath: { } path } } && File.Exists(path) && SystemShell.IsMediaFile(path))
            {
                if (VideoPlayback.TryPlayFileInPlayerProgram(path))
                    return;
                if (OperatingSystem.IsWindows())
                    SystemShell.Start("explorer.exe", $"\"{path}\"");
                else if (OperatingSystem.IsMacOS())
                    SystemShell.StartWith("open", path);
                else
                    SystemShell.StartWith("xdg-open", path);
            }
        }
        catch (Exception ex)
        {
            LoggerService.ForContext<SplitDownloadRepairView>().LogError(ex, "Could not open repaired video file");
        }
    }
}
