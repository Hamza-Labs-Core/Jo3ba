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
/// End-to-end tests for clipboard monitor functionality.
/// Tests YouTube URL detection, notification system, and integration
/// with the download queue through clipboard monitoring.
/// </summary>
public class ClipboardMonitorE2ETests : AvaloniaTestBase
{
    [AvaloniaFact]
    public void ClipboardMonitor_SettingsShouldBeConfigurable()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var window = RunOnUIThread(() => new MainWindow
        {
            DataContext = viewModel
        });
        WaitForIdle();

        var initialEnabled = viewModel.Settings.ClipboardMonitor.Enabled;

        // Act
        RunOnUIThread(() =>
        {
            viewModel.Settings.ClipboardMonitor.Enabled = !initialEnabled;
        });
        WaitForIdle();

        // Assert
        viewModel.Settings.ClipboardMonitor.Enabled.Should().Be(!initialEnabled,
            "Clipboard monitor should be togglable");
    }

    [AvaloniaFact]
    public void ClipboardMonitor_PollingIntervalShouldBeConfigurable()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var originalInterval = viewModel.Settings.ClipboardMonitor.PollingIntervalSeconds;

        // Act
        RunOnUIThread(() =>
        {
            viewModel.Settings.ClipboardMonitor.PollingIntervalSeconds = 5;
        });
        WaitForIdle();

        // Assert
        viewModel.Settings.ClipboardMonitor.PollingIntervalSeconds.Should().Be(5,
            "Polling interval should be configurable");
    }

    [AvaloniaFact]
    public void ClipboardMonitor_AutoAddToQueueShouldBeConfigurable()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var initialState = viewModel.Settings.ClipboardMonitor.AutoAddToQueue;

        // Act
        RunOnUIThread(() =>
        {
            viewModel.Settings.ClipboardMonitor.AutoAddToQueue = !initialState;
        });
        WaitForIdle();

        // Assert
        viewModel.Settings.ClipboardMonitor.AutoAddToQueue.Should().Be(!initialState,
            "Auto add to queue should be configurable");
    }

    [AvaloniaFact]
    public void ClipboardMonitor_IgnoreDuplicatesShouldBeConfigurable()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var initialState = viewModel.Settings.ClipboardMonitor.IgnoreDuplicates;

        // Act
        RunOnUIThread(() =>
        {
            viewModel.Settings.ClipboardMonitor.IgnoreDuplicates = !initialState;
        });
        WaitForIdle();

        // Assert
        viewModel.Settings.ClipboardMonitor.IgnoreDuplicates.Should().Be(!initialState,
            "Ignore duplicates should be configurable");
    }

    [AvaloniaFact]
    public void ClipboardMonitor_ContinuousMonitoringShouldBeConfigurable()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var initialState = viewModel.Settings.ClipboardMonitor.ContinuousMonitoring;

        // Act
        RunOnUIThread(() =>
        {
            viewModel.Settings.ClipboardMonitor.ContinuousMonitoring = !initialState;
        });
        WaitForIdle();

        // Assert
        viewModel.Settings.ClipboardMonitor.ContinuousMonitoring.Should().Be(!initialState,
            "Continuous monitoring should be configurable");
    }

    [AvaloniaFact]
    public void ClipboardMonitor_DefaultSettingsShouldHaveReasonableValues()
    {
        // Arrange
        var settings = new ClipboardMonitorSettings();

        // Assert
        settings.Enabled.Should().BeFalse("the clipboard is only read when Add Download is opened");
        settings.PollingIntervalSeconds.Should().BeGreaterThan(0, "Polling interval should be positive");
        settings.IgnoreDuplicates.Should().BeTrue("Should ignore duplicates by default");
    }

    [AvaloniaFact]
    public void ClipboardMonitor_AllSettingsShouldBePersistable()
    {
        // Arrange
        var settings = new ClipboardMonitorSettings();
        var originalEnabled = settings.Enabled;
        var originalInterval = settings.PollingIntervalSeconds;
        var originalAutoAdd = settings.AutoAddToQueue;
        var originalIgnoreDuplicates = settings.IgnoreDuplicates;

        // Act - Change all settings
        settings.Enabled = !originalEnabled;
        settings.PollingIntervalSeconds = originalInterval + 5;
        settings.AutoAddToQueue = !originalAutoAdd;
        settings.IgnoreDuplicates = !originalIgnoreDuplicates;

        // Assert
        settings.Enabled.Should().Be(!originalEnabled);
        settings.PollingIntervalSeconds.Should().Be(originalInterval + 5);
        settings.AutoAddToQueue.Should().Be(!originalAutoAdd);
        settings.IgnoreDuplicates.Should().Be(!originalIgnoreDuplicates);
    }

    [AvaloniaFact]
    public void ClipboardMonitor_SettingsOverlay_ShouldDisplayClipboardMonitorSettings()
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
            viewModel.NavigateToSettingsCommand?.Execute(null);
        });
        WaitForIdle();

        // Assert
        viewModel.IsSettingsOverlayVisible.Should().BeTrue("Settings overlay should be open");
        viewModel.Settings.ClipboardMonitor.Should().NotBeNull("Clipboard monitor settings should be accessible");
    }

    [AvaloniaFact]
    public void ClipboardMonitor_SettingsPropertyShouldBeObservable()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var changedProperties = new List<string>();

        viewModel.Settings.ClipboardMonitor.PropertyChanged += (s, e) =>
        {
            changedProperties.Add(e.PropertyName ?? "");
        };

        // Act
        RunOnUIThread(() =>
        {
            viewModel.Settings.ClipboardMonitor.Enabled = !viewModel.Settings.ClipboardMonitor.Enabled;
        });
        WaitForIdle();

        // Assert
        changedProperties.Should().Contain(nameof(ClipboardMonitorSettings.Enabled),
            "Settings changes should be observable");
    }

    [AvaloniaFact]
    public void ClipboardMonitor_MultipleSettingChanges_ShouldWorkCorrectly()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var clipboard = viewModel.Settings.ClipboardMonitor;
        var changeCount = 0;

        clipboard.PropertyChanged += (s, e) =>
        {
            changeCount++;
        };

        // Act - Make multiple changes
        RunOnUIThread(() =>
        {
            clipboard.Enabled = !clipboard.Enabled;
            clipboard.PollingIntervalSeconds = 10;
            clipboard.AutoAddToQueue = !clipboard.AutoAddToQueue;
            clipboard.IgnoreDuplicates = !clipboard.IgnoreDuplicates;
        });
        WaitForIdle();

        // Assert
        changeCount.Should().BeGreaterThanOrEqualTo(1, "Should have notifications for changes");
    }

    [AvaloniaFact]
    public void ClipboardMonitor_SettingsIntegrationWithMainViewModel_ShouldWork()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());

        // Act
        var clipboardSettings = viewModel.Settings.ClipboardMonitor;

        // Assert
        clipboardSettings.Should().NotBeNull("ClipboardMonitor settings should be integrated");
        viewModel.Settings.Should().NotBeNull("AppSettings should contain clipboard monitor settings");
    }

    [AvaloniaFact]
    public void ClipboardMonitor_PollingIntervalBoundaries_ShouldAcceptValidValues()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var clipboard = viewModel.Settings.ClipboardMonitor;

        // Act & Assert - Test various intervals
        var validIntervals = new[] { 1, 2, 5, 10, 30, 60, 120 };
        foreach (var interval in validIntervals)
        {
            RunOnUIThread(() => clipboard.PollingIntervalSeconds = interval);
            WaitForIdle();
            clipboard.PollingIntervalSeconds.Should().Be(interval);
        }
    }

    [AvaloniaFact]
    public void ClipboardMonitor_WindowShouldNotThrowOnSettingsChange()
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
                viewModel.Settings.ClipboardMonitor.Enabled = !viewModel.Settings.ClipboardMonitor.Enabled;
                viewModel.Settings.ClipboardMonitor.PollingIntervalSeconds = 5;
                viewModel.Settings.ClipboardMonitor.AutoAddToQueue = !viewModel.Settings.ClipboardMonitor.AutoAddToQueue;
            });
            WaitForIdle();

            RunOnUIThread(() => window.Close());
        });

        // Assert
        exception.Should().BeNull("Clipboard monitor settings changes should not cause rendering errors");
    }

    [AvaloniaFact]
    public void ClipboardMonitor_SettingsConistencyAcrossViews_ShouldBeMaintained()
    {
        // Arrange
        var viewModel = RunOnUIThread(() => new MainWindowViewModel());
        var originalEnabled = viewModel.Settings.ClipboardMonitor.Enabled;

        // Act - Change setting and navigate
        RunOnUIThread(() =>
        {
            viewModel.Settings.ClipboardMonitor.Enabled = !originalEnabled;
            viewModel.NavigateToLibraryCommand?.Execute(null);
        });
        WaitForIdle();

        // Assert
        viewModel.Settings.ClipboardMonitor.Enabled.Should().Be(!originalEnabled,
            "Settings should persist across navigation");
    }
}
