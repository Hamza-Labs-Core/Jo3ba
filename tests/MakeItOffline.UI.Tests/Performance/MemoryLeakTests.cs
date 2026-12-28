using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using MakeItOffline.UI.Tests.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace MakeItOffline.UI.Tests.Performance;

/// <summary>
/// Memory leak detection tests to ensure UI doesn't leak memory over time
/// </summary>
public class MemoryLeakTests : AvaloniaTestBase
{
    private readonly ITestOutputHelper _output;

    public MemoryLeakTests(ITestOutputHelper output)
    {
        _output = output;
    }

    /// <summary>
    /// Helper to force garbage collection and get accurate memory measurements
    /// </summary>
    private long GetCurrentMemoryUsage()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(false);
    }

    [AvaloniaFact]
    public void AddRemove100Cycles_ShouldNotLeakMemory()
    {
        // Arrange
        var viewModel = new MainWindowViewModel();
        var beforeMemory = GetCurrentMemoryUsage();

        // Act - Add and remove items 100 times
        for (int cycle = 0; cycle < 100; cycle++)
        {
            // Add 10 items
            for (int i = 0; i < 10; i++)
            {
                viewModel.DownloadItems.Add(new DownloadItem
                {
                    Url = $"https://example.com/video{cycle}_{i}",
                    Title = $"Test Video {cycle}_{i}",
                    Status = DownloadStatus.Queued,
                    Progress = 0,
                    AddedDate = DateTime.UtcNow
                });
            }

            // Remove all items
            viewModel.DownloadItems.Clear();
        }

        var afterMemory = GetCurrentMemoryUsage();
        var memoryIncreaseMB = (afterMemory - beforeMemory) / 1024.0 / 1024.0;

        // Assert
        memoryIncreaseMB.Should().BeLessThan(10,
            $"Memory increased by {memoryIncreaseMB:F2}MB after 100 add/remove cycles, should be < 10MB");

        _output.WriteLine($"Memory increase after 100 cycles: {memoryIncreaseMB:F2}MB");
    }

    [AvaloniaFact]
    public void UpdateProgress1000Times_ShouldNotLeakMemory()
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

        var beforeMemory = GetCurrentMemoryUsage();

        // Act - Update progress 1000 times
        for (int i = 0; i <= 1000; i++)
        {
            RunOnUIThread(() =>
            {
                downloadItem.Progress = i % 101; // 0-100 repeating
                downloadItem.DownloadSpeed = (i % 10) * 1024 * 1024; // bytes/sec
            });

            // Force GC every 100 iterations
            if (i % 100 == 0)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }

        WaitForIdle();
        var afterMemory = GetCurrentMemoryUsage();
        var memoryIncreaseMB = (afterMemory - beforeMemory) / 1024.0 / 1024.0;

        // Assert
        memoryIncreaseMB.Should().BeLessThan(3,
            $"Memory increased by {memoryIncreaseMB:F2}MB after 1000 progress updates, should be < 3MB");

        _output.WriteLine($"Memory increase after 1000 progress updates: {memoryIncreaseMB:F2}MB");
    }

    /// <summary>
    /// The endless animation of a "working" bar kept the closed dialog, its video and its pictures in memory until
    /// the app ended. The main window is left out: it lives as long as the app.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(typeof(VideoInfoDialog))]
    [InlineData(typeof(VideoCutDialog))]
    [InlineData(typeof(ImportDataDialog))]
    [InlineData(typeof(AutoDeleteConfirmDialog))]
    [InlineData(typeof(ImportWizardView))]
    [InlineData(typeof(TidyView))]
    [InlineData(typeof(DuplicatesView))]
    [InlineData(typeof(FileNameRefreshView))]
    public async Task ClosedDialog_ShouldLeaveMemory(Type dialog)
    {
        var closed = await OpenAndCloseAsync(() => (Window)Activator.CreateInstance(dialog)!, hideBars: false);

        (await IsReleasedAsync(closed)).Should().BeTrue($"a closed {dialog.Name} is not needed any more");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedWindow_WithAWorkingBar_ShouldLeaveMemory(bool hideBars)
    {
        var closed = await OpenAndCloseAsync(
            () => new Window { Content = new ProgressBar { IsIndeterminate = true, Width = 100, Height = 4 } }, hideBars);

        (await IsReleasedAsync(closed)).Should().BeTrue();
    }

    // Its own method, so that no local variable of the test keeps the window
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> OpenAndCloseAsync(Func<Window> make, bool hideBars)
    {
        var window = make();
        window.Show();
        WaitForIdle();
        await Task.Delay(20);
        if (hideBars)
        {
            foreach (var bar in window.GetVisualDescendants().OfType<ProgressBar>().ToList())
                bar.IsVisible = false;
            WaitForIdle();
        }

        window.Close();
        WaitForIdle();
        return new WeakReference(window);
    }

    private static async Task<bool> IsReleasedAsync(WeakReference window)
    {
        for (var i = 0; i < 40 && window.IsAlive; i++)
        {
            WaitForIdle();
            await Task.Delay(25);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        return !window.IsAlive;
    }
}
