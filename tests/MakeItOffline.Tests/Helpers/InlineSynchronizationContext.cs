using System;
using System.Threading;
using System.Threading.Tasks;

namespace MakeItOffline.Tests.Helpers;

/// <summary>
/// Runs everything posted to it at once, on the thread that posts. Code that reports through Progress&lt;T&gt; then has
/// each report handled before Report returns, in the order sent, instead of on the thread pool some time later.
/// </summary>
internal sealed class InlineSynchronizationContext : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) => Send(d, state);

    public override void Send(SendOrPostCallback d, object? state)
    {
        var previous = Current;
        SetSynchronizationContext(this);
        try
        {
            d(state);
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>
    /// Starts <paramref name="action"/> on an inline context, which everything it awaits keeps. The calling thread gets
    /// its own context back before this returns, so the inline one never leaks to other tests run on that thread.
    /// </summary>
    public static Task RunAsync(Func<Task> action)
    {
        var previous = Current;
        SetSynchronizationContext(new InlineSynchronizationContext());
        try
        {
            return action();
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }
}
