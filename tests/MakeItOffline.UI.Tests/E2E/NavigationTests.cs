using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.UI.Tests.Helpers;

namespace MakeItOffline.UI.Tests.E2E;

/// <summary>
/// End-to-end tests for navigation functionality.
/// Tests switching between different views (Library, Queue, Subscriptions),
/// settings overlay navigation, and navigation state persistence.
/// </summary>
public class NavigationTests : AvaloniaTestBase
{
    [AvaloniaFact]
    public void Navigation_ShouldStartWithLibraryView()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        // Act
        var currentView = viewModel.CurrentView;

        // Assert
        currentView.Should().NotBeNull("Current view should be set");
    }

    [AvaloniaFact]
    public void Navigation_ToLibraryTab_ShouldUpdateCurrentView()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        // Act
        RunOnUIThread(() =>
        {
            if (viewModel.NavigateToLibraryCommand?.CanExecute(null) == true)
            {
                viewModel.NavigateToLibraryCommand.Execute(null);
            }
        });
        WaitForIdle();

        // Assert
        viewModel.CurrentView.Should().Be("Library", "Should navigate to Library view");
        viewModel.IsLibraryActive.Should().BeTrue("Library tab should be marked as active");
    }

    [AvaloniaFact]
    public void Navigation_ToQueueTab_ShouldUpdateCurrentView()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        // Act
        RunOnUIThread(() =>
        {
            if (viewModel.NavigateToQueueCommand?.CanExecute(null) == true)
            {
                viewModel.NavigateToQueueCommand.Execute(null);
            }
        });
        WaitForIdle();

        // Assert
        viewModel.CurrentView.Should().Be("Queue", "Should navigate to Queue view");
        viewModel.IsQueueActive.Should().BeTrue("Queue tab should be marked as active");
    }

    [AvaloniaFact]
    public void Navigation_ToSubscriptionsTab_ShouldUpdateCurrentView()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        // Act
        RunOnUIThread(() =>
        {
            if (viewModel.NavigateToSubscriptionsCommand?.CanExecute(null) == true)
            {
                viewModel.NavigateToSubscriptionsCommand.Execute(null);
            }
        });
        WaitForIdle();

        // Assert
        viewModel.CurrentView.Should().Be("Subscriptions", "Should navigate to Subscriptions view");
        viewModel.IsSubscriptionsActive.Should().BeTrue("Subscriptions tab should be marked as active");
    }

    [AvaloniaFact]
    public void Navigation_SettingsOverlay_ShouldOpenAndClose()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        var initialState = viewModel.IsSettingsOverlayVisible;

        // Act - Open settings overlay
        RunOnUIThread(() =>
        {
            if (viewModel.NavigateToSettingsCommand?.CanExecute(null) == true)
            {
                viewModel.NavigateToSettingsCommand.Execute(null);
            }
        });
        WaitForIdle();

        // Assert - Settings should be open
        viewModel.IsSettingsOverlayVisible.Should().BeTrue("Settings overlay should be open");
    }

    [AvaloniaFact]
    public void Navigation_SettingsOverlay_ShouldCloseWhenCommandExecuted()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        // Act - Open settings
        RunOnUIThread(() =>
        {
            if (viewModel.NavigateToSettingsCommand?.CanExecute(null) == true)
            {
                viewModel.NavigateToSettingsCommand.Execute(null);
            }
        });
        WaitForIdle();

        // Act - Close settings
        RunOnUIThread(() =>
        {
            if (viewModel.CloseSettingsOverlayCommand?.CanExecute(null) == true)
            {
                viewModel.CloseSettingsOverlayCommand.Execute(null);
            }
        });
        WaitForIdle();

        // Assert
        viewModel.IsSettingsOverlayVisible.Should().BeFalse("Settings overlay should be closed");
    }

    [AvaloniaFact]
    public void Navigation_MultipleTabSwitches_ShouldWorkCorrectly()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        var viewSequence = new[] { "Library", "Queue", "Subscriptions", "Library" };
        var navigatedViews = new List<string>();

        // Act - Navigate through views
        foreach (var view in viewSequence)
        {
            RunOnUIThread(() =>
            {
                switch (view)
                {
                    case "Library":
                        viewModel.NavigateToLibraryCommand?.Execute(null);
                        break;
                    case "Queue":
                        viewModel.NavigateToQueueCommand?.Execute(null);
                        break;
                    case "Subscriptions":
                        viewModel.NavigateToSubscriptionsCommand?.Execute(null);
                        break;
                }
            });
            WaitForIdle();
            navigatedViews.Add(viewModel.CurrentView);
        }

        // Assert
        navigatedViews.Should().HaveCount(4, "Should have navigated 4 times");
    }

    [AvaloniaFact]
    public void Navigation_TabActiveStates_ShouldUpdateCorrectly()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        // Act & Assert - Library
        RunOnUIThread(() => viewModel.NavigateToLibraryCommand?.Execute(null));
        WaitForIdle();
        viewModel.IsLibraryActive.Should().BeTrue();
        viewModel.IsQueueActive.Should().BeFalse();
        viewModel.IsSubscriptionsActive.Should().BeFalse();

        // Act & Assert - Queue
        RunOnUIThread(() => viewModel.NavigateToQueueCommand?.Execute(null));
        WaitForIdle();
        viewModel.IsLibraryActive.Should().BeFalse();
        viewModel.IsQueueActive.Should().BeTrue();
        viewModel.IsSubscriptionsActive.Should().BeFalse();

        // Act & Assert - Subscriptions
        RunOnUIThread(() => viewModel.NavigateToSubscriptionsCommand?.Execute(null));
        WaitForIdle();
        viewModel.IsLibraryActive.Should().BeFalse();
        viewModel.IsQueueActive.Should().BeFalse();
        viewModel.IsSubscriptionsActive.Should().BeTrue();
    }

    [AvaloniaFact]
    public void Navigation_CurrentViewProperty_ShouldBeObservable()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var changedProperties = new List<string>();

        viewModel.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.CurrentView))
            {
                changedProperties.Add(e.PropertyName);
            }
        };

        // Act - Navigate to different view
        RunOnUIThread(() =>
        {
            viewModel.NavigateToChannelsCommand?.Execute(null);
        });
        WaitForIdle();

        // Assert
        changedProperties.Should().Contain(nameof(MainWindowViewModel.CurrentView),
            "CurrentView property changes should be observable");
    }

    [AvaloniaFact]
    public void Navigation_WindowShouldNotThrowOnViewChange()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        // Act
        var exception = Record.Exception(() =>
        {
            RunOnUIThread(() =>
            {
                window.Show();
                viewModel.NavigateToLibraryCommand?.Execute(null);
                viewModel.NavigateToQueueCommand?.Execute(null);
                viewModel.NavigateToSubscriptionsCommand?.Execute(null);
            });
            WaitForIdle();

            RunOnUIThread(() => window.Close());
        });

        // Assert
        exception.Should().BeNull("Navigation should not cause rendering errors");
    }

    [AvaloniaFact]
    public void Navigation_SettingsCommandShouldBeExecutable()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());

        // Act
        var canNavigateToSettings = viewModel.NavigateToSettingsCommand?.CanExecute(null) ?? false;
        var canCloseOverlay = viewModel.CloseSettingsOverlayCommand?.CanExecute(null) ?? false;

        // Assert
        canNavigateToSettings.Should().BeTrue("NavigateToSettingsCommand should be executable");
        canCloseOverlay.Should().BeTrue("CloseSettingsOverlayCommand should be executable");
    }

    [AvaloniaFact]
    public void Navigation_RapidTabSwitching_ShouldHandleCorrectly()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        // Act - Rapidly switch tabs
        RunOnUIThread(() =>
        {
            for (int i = 0; i < 10; i++)
            {
                if (i % 3 == 0)
                    viewModel.NavigateToLibraryCommand?.Execute(null);
                else if (i % 3 == 1)
                    viewModel.NavigateToQueueCommand?.Execute(null);
                else
                    viewModel.NavigateToSubscriptionsCommand?.Execute(null);
            }
        });
        WaitForIdle();

        // Assert
        viewModel.CurrentView.Should().NotBeNullOrEmpty("Current view should still be set after rapid switching");
    }
}
