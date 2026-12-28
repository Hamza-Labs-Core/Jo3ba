using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.UI.Tests.Helpers;

namespace MakeItOffline.UI.Tests.Snapshots;

/// <summary>
/// Visual regression tests for MainWindow.
/// These tests capture snapshots and compare against verified baselines.
/// </summary>
public class MainWindowSnapshotTests : VisualRegressionTestBase
{
    /// <summary>
    /// Helper method to verify a bitmap snapshot
    /// </summary>
    private static async Task VerifyBitmapAsync(Bitmap? bitmap, string fileName)
    {
        using var stream = new MemoryStream();
        bitmap!.Save(stream);
        stream.Position = 0;

        await Verify(stream, "png")
            .UseFileName(fileName);
    }

    /// <summary>
    /// Empty state - No downloads in the list
    /// </summary>
    [AvaloniaFact]
    public async Task MainWindow_EmptyState_ShouldMatchBaseline()
    {
        // Arrange - Create MainWindow with empty ViewModel
        var viewModel = new MainWindowViewModel();
        viewModel.DownloadItems.Clear(); // Remove any sample data

        var window = await CreateWindowWithViewModelAsync<MainWindow, MainWindowViewModel>(
            () => viewModel);

        // Act - Capture snapshot
        var snapshot = await CaptureWindowSnapshotAsync(
            window,
            StandardWindowSize.Width,
            StandardWindowSize.Height);

        // Assert - Compare against verified baseline
        await VerifyBitmapAsync(snapshot, "MainWindow_EmptyState");
    }

    /// <summary>
    /// Add download dialog open state
    /// </summary>
    [AvaloniaFact]
    public async Task MainWindow_AddDownloadDialogOpen_ShouldMatchBaseline()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();
        viewModel.DownloadItems.Clear();

        var window = await CreateWindowWithViewModelAsync<MainWindow, MainWindowViewModel>(
            () => viewModel);

        // Act - Open the add download dialog
        RunOnUIThread(() => viewModel.ShowAddDownloadDialogCommand.Execute(null));
        viewModel.SaveFolder = "Videos"; // the real one is a new temp folder in every run
        WaitForIdle();

        var snapshot = await CaptureWindowSnapshotAsync(window, 1280, 720);

        // Assert
        await VerifyBitmapAsync(snapshot, "MainWindow_AddDownloadDialogOpen");
    }
}
