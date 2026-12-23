using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.LogicalTree;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Reads the text, dates and numbers that are already in the open windows again, right after the interface
/// language changed. A view model says that all of its properties changed, so every binding to it reads again.
/// A control that was given a plain object (a video of the library, a schedule) gets the same object again,
/// which reads its bindings again too.
/// </summary>
internal static class ShownText
{
    // ObservableObject.OnPropertyChanged(PropertyChangedEventArgs), protected: an empty name means every property
    private static readonly MethodInfo? AnnounceAll = typeof(ObservableObject).GetMethod(
        "OnPropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic, null,
        [typeof(PropertyChangedEventArgs)], null);

    /// <summary>Reads everything shown in the windows of the app again.</summary>
    public static void Refresh()
    {
        if (global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { Windows.Count: > 0 } desktop)
        {
            foreach (var window in desktop.Windows)
                Refresh(window);
        }
    }

    /// <summary>Reads everything shown in <paramref name="root"/> again.</summary>
    public static void Refresh(TopLevel root)
    {
        var told = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var control in root.GetLogicalDescendants().OfType<Control>().Prepend(root))
        {
            if (control.DataContext is not { } context)
                continue;

            if (context is INotifyPropertyChanged)
            {
                if (told.Add(context))
                    AnnounceAll?.Invoke(context, [new PropertyChangedEventArgs(string.Empty)]);
            }
            else if (control.Parent is not StyledElement { } parent || !ReferenceEquals(parent.DataContext, context))
            {
                // The object was given to this control itself (a row of a list), not inherited. Given again,
                // its bindings are read again; SetCurrentValue leaves a binding, a style or an inherited
                // value in place
                control.SetCurrentValue(Control.DataContextProperty, null);
                control.SetCurrentValue(Control.DataContextProperty, context);
            }
        }
    }
}
