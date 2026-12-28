using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace MakeItOffline.Avalonia.Behaviors;

/// <summary>
/// Lets go of windows that were closed. The endless animation of a progress bar without a known end keeps running
/// after its window closes, also when the bar was hidden long before, and the animation keeps the bar, the whole
/// window and everything it shows in memory until the app ends. Stopping the bars ends that.
/// </summary>
internal static class ClosedWindowRelease
{
    private static IDisposable? _handler;

    /// <summary>Call it once, when the app starts.</summary>
    public static void Register() =>
        _handler ??= Window.WindowClosedEvent.AddClassHandler<Window>((window, _) => StopBars(window));

    private static void StopBars(Window window)
    {
        foreach (var bar in window.GetVisualDescendants().OfType<ProgressBar>().Where(b => b.IsIndeterminate).ToList())
            bar.SetCurrentValue(ProgressBar.IsIndeterminateProperty, false);
    }
}
