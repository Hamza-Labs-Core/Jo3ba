using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MakeItOffline.Avalonia.ViewModels;

namespace MakeItOffline.Avalonia.Views.Controls;

/// <summary>
/// "Descriptions" in the menu of a video, a channel, a playlist, a library folder or a system view: read them again from
/// the files saved with the videos, or clear them (LI34). One control, so every menu offers the same.
/// </summary>
public sealed class DescriptionsMenuItem : MenuItem
{
    /// <summary>Runs the chosen entry, given a <see cref="DescriptionsRequest"/> for the row of the menu.</summary>
    public static readonly StyledProperty<ICommand?> RunCommandProperty =
        AvaloniaProperty.Register<DescriptionsMenuItem, ICommand?>(nameof(RunCommand));

    public DescriptionsMenuItem()
    {
        this[!HeaderProperty] = new DynamicResourceExtension("Loc.Descriptions.Menu");
        Items.Add(Entry(clear: false, "Descriptions.Update"));
        Items.Add(Entry(clear: true, "Descriptions.Clear"));
    }

    private static MenuItem Entry(bool clear, string key) => new()
    {
        Tag = clear,
        [!HeaderProperty] = new DynamicResourceExtension("Loc." + key),
        [!ToolTip.TipProperty] = new DynamicResourceExtension("Loc." + key + "Tip")
    };

    /// <summary>A plain menu item to the theme.</summary>
    protected override Type StyleKeyOverride => typeof(MenuItem);

    public ICommand? RunCommand
    {
        get => GetValue(RunCommandProperty);
        set => SetValue(RunCommandProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != RunCommandProperty && change.Property != DataContextProperty)
            return;

        foreach (var item in Items)
        {
            if (item is not MenuItem { Tag: bool clear } entry)
                continue;
            entry.CommandParameter = new DescriptionsRequest(DataContext, clear);
            entry.Command = RunCommand;
        }
    }
}
