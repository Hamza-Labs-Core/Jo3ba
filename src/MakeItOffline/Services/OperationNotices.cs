using System;
using System.Threading;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Tells whoever listens (the OS notifications) that an operation ended: a check, the downloads, an update of yt-dlp, a
/// scan of the folders, tidying or converting files (Tartube's notice at the end of every operation, SY2).
/// </summary>
public static class OperationNotices
{
    private static readonly AsyncLocal<bool> Grouped = new();

    /// <summary>An operation ended: its name, and what it did.</summary>
    public static event Action<string, string>? Ended;

    /// <summary>Whether the operations of this flow are part of a larger one, which tells of its own end.</summary>
    internal static bool IsGrouped => Grouped.Value;

    /// <summary>Until disposed, what this flow starts ends without a notice of its own.</summary>
    internal static IDisposable Group()
    {
        Grouped.Value = true;
        return new Scope();
    }

    internal static void Raise(string name, string result)
    {
        if (IsGrouped)
            return;
        try
        {
            Ended?.Invoke(name, result);
        }
        catch (Exception ex)
        {
            LoggerService.ForContext(nameof(OperationNotices)).LogError(ex, "An operation-ended handler failed for {Name}", name);
        }
    }

    private sealed class Scope : IDisposable
    {
        public void Dispose() => Grouped.Value = false;
    }
}
