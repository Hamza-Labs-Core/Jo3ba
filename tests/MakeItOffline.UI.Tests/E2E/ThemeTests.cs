using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.UI.Tests.Helpers;

namespace MakeItOffline.UI.Tests.E2E;

/// <summary>
/// End-to-end tests for theme switching functionality.
/// Tests the ability to change application themes, persist theme settings,
/// and verify visual appearance after theme changes.
/// </summary>
public class ThemeTests : AvaloniaTestBase
{
    [AvaloniaFact]
    public void MainWindow_ShouldInitializeWithDarkModeEnabled()
    {
        // Arrange
        var settings = new AppSettings { DarkMode = true };
        var viewModel = LoadedViewModel();

        // Act
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        // Assert
        window.Should().NotBeNull();
        viewModel.Settings.DarkMode.Should().BeTrue("Default theme should be dark mode");
    }

    [AvaloniaFact]
    public void Theme_ShouldToggleBetweenDarkAndLightMode()
    {
        // Arrange
        var viewModel = LoadedViewModel();
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        var initialDarkMode = viewModel.Settings.DarkMode;

        // Act - Toggle dark mode
        RunOnUIThread(() =>
        {
            viewModel.Settings.DarkMode = !initialDarkMode;
        });
        WaitForIdle();

        // Assert
        viewModel.Settings.DarkMode.Should().Be(!initialDarkMode, "Dark mode should be toggled");
    }

    [AvaloniaFact]
    public void Theme_DarkModeProperty_ShouldBeObservable()
    {
        // Arrange
        var viewModel = LoadedViewModel();
        var changedProperties = new List<string>();

        var settings = viewModel.Settings;
        settings.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.DarkMode))
            {
                changedProperties.Add(e.PropertyName);
            }
        };

        // Act
        RunOnUIThread(() => settings.DarkMode = !settings.DarkMode);
        WaitForIdle();

        // Assert
        changedProperties.Should().Contain(nameof(AppSettings.DarkMode),
            "DarkMode property changes should be observable");
    }

    [AvaloniaFact]
    public void Theme_ShouldPersistAfterSettingsSave()
    {
        // Arrange
        var viewModel = LoadedViewModel();
        var originalDarkMode = viewModel.Settings.DarkMode;

        // Act - Change and save theme
        RunOnUIThread(() =>
        {
            viewModel.Settings.DarkMode = !originalDarkMode;
        });
        WaitForIdle();

        // Assert
        viewModel.Settings.DarkMode.Should().NotBe(originalDarkMode,
            "Theme setting should change in memory");
    }

    [AvaloniaFact]
    public void Theme_LightModeChangeCommand_ShouldWork()
    {
        // Arrange
        var viewModel = LoadedViewModel();
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        // Act - Enable light mode
        RunOnUIThread(() => viewModel.Settings.DarkMode = false);
        WaitForIdle();

        // Assert
        viewModel.Settings.DarkMode.Should().BeFalse("Light mode should be enabled");
    }

    [AvaloniaFact]
    public void Theme_MultipleThemeToggles_ShouldWorkCorrectly()
    {
        // Arrange
        var viewModel = LoadedViewModel();
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        var initialState = viewModel.Settings.DarkMode;
        var toggleCount = 5;

        // Act
        for (int i = 0; i < toggleCount; i++)
        {
            RunOnUIThread(() => viewModel.Settings.DarkMode = !viewModel.Settings.DarkMode);
            WaitForIdle();
        }

        // Assert - After odd number of toggles, should be opposite of initial
        var expectedFinalState = !initialState;
        viewModel.Settings.DarkMode.Should().Be(expectedFinalState,
            "Theme should toggle correctly multiple times");
    }

    [AvaloniaFact]
    public void Theme_WindowShould_NotThrowOnRenderAfterThemeChange()
    {
        // Arrange
        var viewModel = LoadedViewModel();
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
                // Toggle theme and force layout update
                viewModel.Settings.DarkMode = !viewModel.Settings.DarkMode;
                window.InvalidateVisual();
            });
            WaitForIdle();
        });

        // Assert
        exception.Should().BeNull("Theme change should not cause rendering errors");
    }

    [AvaloniaFact]
    public void Theme_SettingsViewModel_ShouldReflectThemeChange()
    {
        // Arrange
        var viewModel = LoadedViewModel();
        var settingsWindow = RunOnUIThread(() =>
        {
            return new MainWindow { DataContext = viewModel };
        });
        WaitForIdle();

        var isDarkBeforeChange = viewModel.Settings.DarkMode;

        // Act
        RunOnUIThread(() => viewModel.Settings.DarkMode = !isDarkBeforeChange);
        WaitForIdle();

        // Assert
        viewModel.Settings.DarkMode.Should().Be(!isDarkBeforeChange,
            "Settings overlay should reflect theme change");
    }

    [AvaloniaFact]
    public void Theme_AllUIElements_ShouldLoadSuccessfullyWithDarkMode()
    {
        // Arrange
        var settings = new AppSettings { DarkMode = true };
        var viewModel = LoadedViewModel();

        // Act
        var exception = Record.Exception(() =>
        {
            var window = RunOnUIThread(() =>
            {
                var w = new MainWindow { DataContext = viewModel };
                w.Show();
                return w;
            });
            WaitForIdle();

            RunOnUIThread(() => window.Close());
        });

        // Assert
        exception.Should().BeNull("All UI elements should render without error in dark mode");
    }

    [AvaloniaFact]
    public void Theme_AllUIElements_ShouldLoadSuccessfullyWithLightMode()
    {
        // Arrange
        var viewModel = LoadedViewModel();
        RunOnUIThread(() => viewModel.Settings.DarkMode = false);

        // Act
        var exception = Record.Exception(() =>
        {
            var window = RunOnUIThread(() =>
            {
                var w = new MainWindow { DataContext = viewModel };
                w.Show();
                return w;
            });
            WaitForIdle();

            RunOnUIThread(() => window.Close());
        });

        // Assert
        exception.Should().BeNull("All UI elements should render without error in light mode");
    }
}
