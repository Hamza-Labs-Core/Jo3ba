using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// "Mark all videos as" in the menu of a channel, a playlist or a library folder: one entry for each mark and its
/// opposite (Tartube's Mark videos). One control, so every menu offers the same marks.
/// </summary>
public sealed class MarkAllMenuItem : MenuItem
{
    /// <summary>Runs the chosen entry, given a <see cref="VideoMarkRequest"/> for the row of the menu.</summary>
    public static readonly StyledProperty<ICommand?> MarkCommandProperty =
        AvaloniaProperty.Register<MarkAllMenuItem, ICommand?>(nameof(MarkCommand));

    public MarkAllMenuItem()
    {
        this[!HeaderProperty] = new DynamicResourceExtension("Loc.MarkAll.Menu");
        this[!ToolTip.TipProperty] = new DynamicResourceExtension("Loc.MarkAll.MenuTip");
        foreach (var choice in VideoMarkChoice.All)
        {
            // Each mark stands with its opposite
            if (choice.On && Items.Count > 0)
                Items.Add(new Separator());
            Items.Add(new MenuItem { Tag = choice, [!HeaderProperty] = new DynamicResourceExtension("Loc." + choice.TextKey) });
        }
    }

    /// <summary>A plain menu item to the theme.</summary>
    protected override Type StyleKeyOverride => typeof(MenuItem);

    public ICommand? MarkCommand
    {
        get => GetValue(MarkCommandProperty);
        set => SetValue(MarkCommandProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != MarkCommandProperty && change.Property != DataContextProperty)
            return;

        foreach (var item in Items)
        {
            if (item is not MenuItem { Tag: VideoMarkChoice choice } entry)
                continue;
            entry.CommandParameter = new VideoMarkRequest(DataContext, choice);
            entry.Command = MarkCommand;
        }
    }
}
