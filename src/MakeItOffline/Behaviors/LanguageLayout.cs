using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Behaviors;

/// <summary>
/// Lays every open window out once more after a change of language. So many texts change at once then that Avalonia
/// measures the tabs of a page anew but leaves them where they were, with the widths of the old language: "Regeln" was
/// cut off to the width of "Rules".
/// </summary>
internal static class LanguageLayout
{
    private static bool _registered;

    /// <summary>Call it once, when the app starts.</summary>
    public static void Register()
    {
        if (_registered)
            return;
        _registered = true;
        Control.LoadedEvent.AddClassHandler<Window>((window, _) =>
        {
            var isNew = true;
            ShownText.Follow(window, () =>
            {
                // After the layout that the new texts cause; a new window is laid out anyway
                if (!isNew)
                    Dispatcher.UIThread.Post(() => Arrange(window), DispatcherPriority.Loaded);
                isNew = false;
            });
        });
    }

    private static void Arrange(Window window)
    {
        foreach (var part in window.GetVisualDescendants())
            (part as Layoutable)?.InvalidateArrange();
    }
}
