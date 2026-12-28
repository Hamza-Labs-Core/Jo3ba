using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.UI.Tests.Helpers;

namespace MakeItOffline.UI.Tests.Interactions;

/// <summary>
/// Tests for button click interactions across the application.
/// </summary>
public class ButtonClickTests : AvaloniaTestBase
{
    [AvaloniaFact]
    public void AddDownloadButton_Click_ShouldOpenDialog()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();
        var window = RunOnUIThread(() => new MainWindow { DataContext = viewModel });
        WaitForIdle();

        viewModel.IsAddDownloadDialogOpen.Should().BeFalse();

        // Act - Execute the command (simulating button click)
        RunOnUIThread(() => viewModel.ShowAddDownloadDialogCommand.Execute(null));
        WaitForIdle();

        // Assert
        viewModel.IsAddDownloadDialogOpen.Should().BeTrue();
    }

    [AvaloniaFact]
    public void CancelButton_Click_ShouldUpdateStatus()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();

        // Add a downloading item
        var downloadItem = new DownloadItem
        {
            Url = "https://youtube.com/watch?v=test",
            Title = "Test Video",
            Status = DownloadStatus.Downloading,
            Progress = 50
        };

        RunOnUIThread(() => viewModel.DownloadItems.Add(downloadItem));
        WaitForIdle();

        // Act - Execute cancel command
        RunOnUIThread(() => viewModel.CancelDownloadCommand.Execute(downloadItem));
        WaitForIdle();

        // Assert
        downloadItem.Status.Should().Be(DownloadStatus.Cancelled);
    }

    [AvaloniaFact]
    public void RemoveButton_Click_ShouldRemoveItem()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();

        var downloadItem = new DownloadItem
        {
            Url = "https://youtube.com/watch?v=test",
            Title = "Test Video",
            Status = DownloadStatus.Complete
        };

        RunOnUIThread(() => viewModel.DownloadItems.Add(downloadItem));
        WaitForIdle();

        var initialCount = viewModel.DownloadItems.Count;

        // Act
        RunOnUIThread(() => viewModel.RemoveDownloadCommand.Execute(downloadItem));
        WaitForIdle();

        // Assert
        viewModel.DownloadItems.Should().NotContain(downloadItem);
        viewModel.DownloadItems.Count.Should().Be(initialCount - 1);
    }

    [AvaloniaFact]
    public async void RetryButton_Click_ShouldResetProgress()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();

        var downloadItem = new DownloadItem
        {
            Url = "https://youtube.com/watch?v=test",
            Title = "Test Video",
            Status = DownloadStatus.Failed,
            Progress = 33
        };

        RunOnUIThread(() => viewModel.DownloadItems.Add(downloadItem));
        WaitForIdle();

        // Act
        RunOnUIThread(() => viewModel.RetryDownloadCommand.Execute(downloadItem));

        // Assert - Check status synchronously set by command (before background task runs)
        // The RetryDownloadCommand sets status to Queued synchronously, then starts background task
        // We check immediately to catch the Queued status before async download fails
        downloadItem.Status.Should().Be(DownloadStatus.Queued);
        downloadItem.Progress.Should().Be(0);
    }

    [AvaloniaFact]
    public void SettingsButton_Click_ShouldExecuteCommand()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();
        var window = RunOnUIThread(() => new MainWindow { DataContext = viewModel });
        WaitForIdle();

        // Act & Assert - Verify the command can execute
        viewModel.NavigateToSettingsCommand.Should().NotBeNull();
        RunOnUIThread(() => viewModel.NavigateToSettingsCommand.CanExecute(null)).Should().BeTrue();
    }

    [AvaloniaFact]
    public void CloseDialogButton_Click_ShouldCloseDialog()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();

        // Open dialog first
        RunOnUIThread(() => viewModel.ShowAddDownloadDialogCommand.Execute(null));
        WaitForIdle();

        viewModel.IsAddDownloadDialogOpen.Should().BeTrue();

        // Act - Click close button
        RunOnUIThread(() => viewModel.CloseAddDownloadDialogCommand.Execute(null));
        WaitForIdle();

        // Assert
        viewModel.IsAddDownloadDialogOpen.Should().BeFalse();
    }

    [AvaloniaFact]
    public void NavigationButton_Click_ShouldChangeView()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();
        viewModel.CurrentView.Should().Be("Library"); // Default view

        // Act - Navigate to Channels
        RunOnUIThread(() => viewModel.NavigateToChannelsCommand.Execute(null));
        WaitForIdle();

        // Assert: Channels is a tab of Subscriptions
        viewModel.CurrentView.Should().Be("Subscriptions");
    }

    [AvaloniaFact]
    public void NavigationToLibrary_ShouldChangeView()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();

        // Act - Navigate to Library
        RunOnUIThread(() => viewModel.NavigateToLibraryCommand.Execute(null));
        WaitForIdle();

        // Assert
        viewModel.CurrentView.Should().Be("Library");
    }

    [AvaloniaFact]
    public void NavigationToSubscriptions_ShouldChangeView()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();

        // Act - Navigate to Subscriptions
        RunOnUIThread(() => viewModel.NavigateToSubscriptionsCommand.Execute(null));
        WaitForIdle();

        // Assert
        viewModel.CurrentView.Should().Be("Subscriptions");
    }
}
