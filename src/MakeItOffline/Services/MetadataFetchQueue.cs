using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Where a long background job writes what it does: an operation in the Queue with its terminal.</summary>
public interface IOperationLog
{
    void Line(string text);
    void Progress(int done, int total);
    void Finish(bool success, string summary);
}

/// <summary>
/// Shows a job as one operation in the Queue's operations list, with its output in a terminal, like a channel check.
/// </summary>
public sealed class QueueOperationLog : IOperationLog
{
    private readonly OperationHistoryEntry _operation;
    private readonly TerminalInstance _terminal;

    private QueueOperationLog(string title, OperationType type)
    {
        _operation = OperationsHistoryService.Instance.AddOperation(type, title, "Starting...");
#pragma warning disable CS0618 // The checks use the same terminal; the pool reuses the oldest finished one
        _terminal = TerminalService.Instance.CreateTerminal(title);
#pragma warning restore CS0618
        _operation.TerminalRunId = _terminal.Attach(TerminalOwner.For(_operation));
    }

    public static IOperationLog Start(string title) => new QueueOperationLog(title, OperationType.Import);

    /// <summary>An operation of the given type, e.g. a livestream check.</summary>
    public static IOperationLog Start(string title, OperationType type) => new QueueOperationLog(title, type);

    public void Line(string text)
    {
        _terminal.AppendLine(text);
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() => _operation.AppendOutput(text));
    }

    public void Progress(int done, int total) =>
        OperationsHistoryService.Instance.UpdateProgress(_operation, done, total, $"{done} of {total}");

    public void Finish(bool success, string summary)
    {
        _terminal.AppendLine(summary);
        global::Avalonia.Threading.Dispatcher.UIThread.Post(() => _operation.Description = summary);
        OperationsHistoryService.Instance.Complete(_operation, success ? OperationStatus.Completed : OperationStatus.Failed);
        TerminalService.Instance.ReleaseTerminal(_terminal, success);
    }
}

/// <summary>
/// Runs a job for each item with at most <see cref="MaxParallel"/> at a time, e.g. fetching the details of
/// hundreds of imported channels without starting hundreds of yt-dlp processes.
/// </summary>
public static class MetadataFetchQueue
{
    /// <summary>How many fetches run at the same time.</summary>
    public const int MaxParallel = 2;

    /// <summary>
    /// Runs <paramref name="fetch"/> for every item, <paramref name="maxParallel"/> at a time, and calls
    /// <paramref name="done"/> after each with what went wrong, if anything. Returns how many succeeded.
    /// </summary>
    public static async Task<int> RunAsync<T>(
        IReadOnlyList<T> items,
        Func<T, CancellationToken, Task> fetch,
        Action<T, Exception?> done,
        int maxParallel = MaxParallel,
        CancellationToken cancellationToken = default)
    {
        using var slots = new SemaphoreSlim(maxParallel);
        var succeeded = 0;
        var tasks = new List<Task>(items.Count);
        try
        {
            foreach (var item in items)
            {
                await slots.WaitAsync(cancellationToken);
                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        await fetch(item, cancellationToken);
                        Interlocked.Increment(ref succeeded);
                        done(item, null);
                    }
                    catch (Exception ex)
                    {
                        done(item, ex);
                    }
                    finally
                    {
                        slots.Release();
                    }
                }, CancellationToken.None));
            }
        }
        finally
        {
            // Started fetches finish before the slots go away, also when the rest is cancelled
            await Task.WhenAll(tasks);
        }

        return succeeded;
    }
}
