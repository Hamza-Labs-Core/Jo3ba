using System;
using System.Threading;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The checks a flow starts read their lists to the end: "Stop checking a channel after known videos" is not used for them
/// (a schedule with <see cref="Models.Data.ScheduledDownload.ReadWholeList"/>). What a download profile or playlist range
/// says still holds.
/// </summary>
internal static class WholeListChecks
{
    private static readonly AsyncLocal<Scope?> Current = new();

    internal static bool IsOn => Current.Value?.IsOpen == true;

    /// <summary>Until disposed, for the calling flow and what it starts; work that outlives it is no longer included.</summary>
    internal static IDisposable Begin() => Current.Value = new Scope();

    private sealed class Scope : IDisposable
    {
        private volatile bool _isOpen = true;

        internal bool IsOpen => _isOpen;

        public void Dispose() => _isOpen = false;
    }
}
