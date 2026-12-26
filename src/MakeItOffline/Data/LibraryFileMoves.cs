using System;
using System.Threading;
using System.Threading.Tasks;

namespace MakeItOffline.Avalonia.Data;

/// <summary>
/// Held while files get another name and the library follows them, so that nothing looks at them in between: a scan would
/// take a video for gone, and closing the app would leave the library with the old name.
/// </summary>
internal static class LibraryFileMoves
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    // Held by a rename in the background, and for a moment by a scan that starts
    private static readonly SemaphoreSlim Background = new(1, 1);
    private static int _scans;

    public static async Task<IDisposable> EnterAsync(CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Turn(() => Gate.Release());
    }

    /// <summary>
    /// For a scan, all the time it runs: it compares the files it read at its start with the library, so no rename in the
    /// background changes them meanwhile. Waits for the video being renamed.
    /// </summary>
    public static async Task<IDisposable> ScanAsync(CancellationToken cancellationToken = default)
    {
        await Background.WaitAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref _scans);
        Background.Release();
        return new Turn(() => Interlocked.Decrement(ref _scans));
    }

    /// <summary>For the files of one video renamed in the background: waits until no scan runs. A scan that starts meanwhile comes after it.</summary>
    public static async Task<IDisposable> InBackgroundAsync(CancellationToken cancellationToken = default)
    {
        await Background.WaitAsync(cancellationToken).ConfigureAwait(false);
        // The scans that run need nothing more to end
        try
        {
            while (Volatile.Read(ref _scans) != 0)
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Background.Release();
            throw;
        }

        return new Turn(() => Background.Release());
    }

    /// <summary>
    /// For when the app closes: waits for the files being renamed, and lets no more start. False when that takes too long.
    /// </summary>
    public static bool Finish(TimeSpan timeout) => Gate.Wait(timeout);

    private sealed class Turn(Action end) : IDisposable
    {
        private int _over;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _over, 1) == 0)
                end();
        }
    }
}
