using System;
using System.Diagnostics;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Tests.Helpers;

/// <summary>
/// Waits for what a test is waiting for, instead of sleeping a fixed time that a busy machine can outrun.
/// The timeout is generous on purpose: a passing test returns as soon as the condition holds, and only a broken one
/// waits the whole time.
/// </summary>
internal static class TestWait
{
    /// <summary>How long a condition may take before the test fails: long enough for a CI machine under load.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(10);

    /// <summary>Polls the condition until it holds; fails the test with <paramref name="because"/> when it never does.</summary>
    public static async Task UntilAsync(Func<bool> condition, string because = "the condition holds", TimeSpan? timeout = null)
    {
        var limit = timeout ?? Timeout;
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > limit)
                throw new TimeoutException($"Waited {limit.TotalSeconds:0} s for: {because}");
            await Task.Delay(PollInterval);
        }
    }

    /// <summary>Polls an asynchronous condition (a database read, say) until it holds.</summary>
    public static async Task UntilAsync(Func<Task<bool>> condition, string because = "the condition holds", TimeSpan? timeout = null)
    {
        var limit = timeout ?? Timeout;
        var watch = Stopwatch.StartNew();
        while (!await condition())
        {
            if (watch.Elapsed > limit)
                throw new TimeoutException($"Waited {limit.TotalSeconds:0} s for: {because}");
            await Task.Delay(PollInterval);
        }
    }

    /// <summary>Waits for the task, failing the test (instead of hanging it) when it does not finish in time.</summary>
    public static Task ForAsync(Task task, TimeSpan? timeout = null) => task.WaitAsync(timeout ?? Timeout);

    /// <summary>Waits for the task, failing the test (instead of hanging it) when it does not finish in time.</summary>
    public static Task<T> ForAsync<T>(Task<T> task, TimeSpan? timeout = null) => task.WaitAsync(timeout ?? Timeout);

    /// <summary>
    /// Waits until the library has finished its first load and every load or typed search started since: what the
    /// list shows is then final.
    /// </summary>
    public static async Task ForIdleAsync(LibraryViewModel viewModel, TimeSpan? timeout = null)
    {
        await ForAsync(viewModel.InitialLoad, timeout);
        await UntilAsync(() => !viewModel.IsBusy, "the library finishes loading", timeout);
    }
}
