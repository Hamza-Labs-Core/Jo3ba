using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.UI.Tests.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace MakeItOffline.UI.Tests.Performance;

/// <summary>
/// Render performance tests to ensure UI renders quickly
/// Target: 60 FPS (< 16ms per frame)
/// </summary>
public class RenderPerformanceTests : AvaloniaTestBase
{
    private readonly ITestOutputHelper _output;

    public RenderPerformanceTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [AvaloniaFact]
    public async Task MainWindow_InitialRender_ShouldComplete()
    {
        // Arrange
        var stopwatch = Stopwatch.StartNew();

        // Act - Create and show MainWindow
        var window = RunOnUIThread(() =>
        {
            var w = new MainWindow();
            // In headless mode, window is automatically "shown"
            return w;
        });

        WaitForIdle();
        stopwatch.Stop();

        // Assert
        stopwatch.ElapsedMilliseconds.Should().BeLessThan(2000,
            $"MainWindow initial render took {stopwatch.ElapsedMilliseconds}ms, should be < 2000ms");

        _output.WriteLine($"MainWindow initial render: {stopwatch.ElapsedMilliseconds}ms");
    }

    [AvaloniaFact]
    public async Task DownloadList_With100Items_Render_ShouldComplete()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();
        viewModel.DownloadItems.Clear();

        // Add 100 items first
        for (int i = 0; i < 100; i++)
        {
            viewModel.DownloadItems.Add(new DownloadItem
            {
                Url = $"https://example.com/video{i}",
                Title = $"Test Video {i}",
                Status = DownloadStatus.Downloading,
                Progress = i % 100,
                AddedDate = DateTime.UtcNow
            });
        }

        var stopwatch = Stopwatch.StartNew();

        // Act - Create window with data
        var window = RunOnUIThread(() =>
        {
            var w = new MainWindow
            {
                DataContext = viewModel
            };
            return w;
        });

        WaitForIdle();
        stopwatch.Stop();

        // Assert
        stopwatch.ElapsedMilliseconds.Should().BeLessThan(1000,
            $"Rendering 100 download items took {stopwatch.ElapsedMilliseconds}ms, should be < 1000ms");

        _output.WriteLine($"100 download items render: {stopwatch.ElapsedMilliseconds}ms");
    }

    [AvaloniaFact]
    public async Task SettingsView_Render_ShouldComplete()
    {
        // Arrange
        var stopwatch = Stopwatch.StartNew();

        // Act - Create and show Settings view
        var window = RunOnUIThread(() => new SettingsView());

        WaitForIdle();
        stopwatch.Stop();

        // Assert
        stopwatch.ElapsedMilliseconds.Should().BeLessThan(300,
            $"Settings view render took {stopwatch.ElapsedMilliseconds}ms, should be < 300ms");

        _output.WriteLine($"Settings view render: {stopwatch.ElapsedMilliseconds}ms");
    }

    [AvaloniaFact]
    public async Task UpdateDownloadProgress_Render_ShouldComplete()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();
        var downloadItem = new DownloadItem
        {
            Url = "https://example.com/test",
            Title = "Test Video",
            Status = DownloadStatus.Downloading,
            Progress = 0,
            AddedDate = DateTime.UtcNow
        };

        RunOnUIThread(() => viewModel.DownloadItems.Add(downloadItem));
        WaitForIdle();

        // Act - Measure single progress update
        var stopwatch = Stopwatch.StartNew();

        RunOnUIThread(() =>
        {
            downloadItem.Progress = 50;
            downloadItem.DownloadSpeed = 5 * 1024 * 1024; // 5 MB/s in bytes/sec
        });

        WaitForIdle();
        stopwatch.Stop();

        // Assert - Target 60 FPS = 16ms per frame
        stopwatch.ElapsedMilliseconds.Should().BeLessThan(16,
            $"Progress update render took {stopwatch.ElapsedMilliseconds}ms, should be < 16ms for 60 FPS");

        _output.WriteLine($"Single progress update render: {stopwatch.ElapsedMilliseconds}ms");
    }

    [AvaloniaFact]
    public async Task MultipleProgressUpdates_ShouldMaintain60FPS()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();
        viewModel.DownloadItems.Clear();

        // Add 10 downloading items
        for (int i = 0; i < 10; i++)
        {
            viewModel.DownloadItems.Add(new DownloadItem
            {
                Url = $"https://example.com/video{i}",
                Title = $"Test Video {i}",
                Status = DownloadStatus.Downloading,
                Progress = 0,
                AddedDate = DateTime.UtcNow
            });
        }

        WaitForIdle();

        // Act - Update all 10 items simultaneously
        var stopwatch = Stopwatch.StartNew();

        RunOnUIThread(() =>
        {
            foreach (var item in viewModel.DownloadItems)
            {
                item.Progress += 10;
                item.DownloadSpeed = (item.Progress / 10) * 1024 * 1024; // bytes/sec
            }
        });

        WaitForIdle();
        stopwatch.Stop();

        // Assert - Should still maintain 60 FPS
        stopwatch.ElapsedMilliseconds.Should().BeLessThan(16,
            $"Updating 10 progress bars took {stopwatch.ElapsedMilliseconds}ms, should be < 16ms for 60 FPS");

        _output.WriteLine($"10 simultaneous progress updates: {stopwatch.ElapsedMilliseconds}ms");
    }

    [AvaloniaFact]
    public async Task LibraryView_InitialRender_ShouldComplete()
    {
        // Arrange
        var stopwatch = Stopwatch.StartNew();

        // Act - Create LibraryView
        var view = RunOnUIThread(() => new LibraryView());

        WaitForIdle();
        stopwatch.Stop();

        // Assert
        stopwatch.ElapsedMilliseconds.Should().BeLessThan(300,
            $"LibraryView initial render took {stopwatch.ElapsedMilliseconds}ms, should be < 300ms");

        _output.WriteLine($"LibraryView initial render: {stopwatch.ElapsedMilliseconds}ms");
    }
}
