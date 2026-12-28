using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.UI.Tests.Helpers;

/// <summary>
/// Base class for Avalonia headless UI tests.
/// Provides helper methods for common testing scenarios.
/// </summary>
public abstract class AvaloniaTestBase
{
    /// <summary>
    /// Runs an action on the UI thread and waits for it to complete.
    /// </summary>
    protected static void RunOnUIThread(Action action)
    {
        Dispatcher.UIThread.Invoke(action);
    }

    /// <summary>
    /// Runs an async action on the UI thread and waits for it to complete.
    /// </summary>
    protected static T RunOnUIThread<T>(Func<T> func)
    {
        return Dispatcher.UIThread.Invoke(func);
    }

    /// <summary>
    /// Runs an async task on the UI thread and waits for it to complete.
    /// </summary>
    protected static async Task<T> RunOnUIThreadAsync<T>(Func<Task<T>> func)
    {
        return await Dispatcher.UIThread.InvokeAsync(func);
    }

    /// <summary>
    /// Creates and shows a window for testing, returning it for assertions.
    /// </summary>
    protected static async Task<T> ShowWindowAsync<T>() where T : Window, new()
    {
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var window = new T();
            window.Show();
            return window;
        });
    }

    /// <summary>
    /// Waits for the UI thread to become idle.
    /// </summary>
    protected static void WaitForIdle()
    {
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// The saved settings replace the first ones a moment after the start; a change made before that is lost.
    /// </summary>
    protected static MainWindowViewModel LoadedViewModel()
    {
        var viewModel = new MainWindowViewModel();
        var first = viewModel.Settings;
        for (var i = 0; i < 100 && ReferenceEquals(viewModel.Settings, first); i++)
        {
            System.Threading.Thread.Sleep(10);
            WaitForIdle();
        }

        return viewModel;
    }
}
