using System.Linq;
using Avalonia.Controls.ApplicationLifetimes;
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
    /// <summary>Call it once, when the app starts, with its windows.</summary>
    public static void Register(IClassicDesktopStyleApplicationLifetime desktop) =>
        // After the layout that the new texts cause
        ShownText.Follow(desktop, () => Dispatcher.UIThread.Post(() => Arrange(desktop), DispatcherPriority.Loaded));

    private static void Arrange(IClassicDesktopStyleApplicationLifetime desktop)
    {
        foreach (var part in desktop.Windows.SelectMany(window => window.GetVisualDescendants()).OfType<Layoutable>())
            part.InvalidateArrange();
    }
}
