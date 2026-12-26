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

    public static async Task<IDisposable> EnterAsync(CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new Turn();
    }

    /// <summary>
    /// For when the app closes: waits for the files being renamed, and lets no more start. False when that takes too long.
    /// </summary>
    public static bool Finish(TimeSpan timeout) => Gate.Wait(timeout);

    private sealed class Turn : IDisposable
    {
        private int _over;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _over, 1) == 0)
                Gate.Release();
        }
    }
}
