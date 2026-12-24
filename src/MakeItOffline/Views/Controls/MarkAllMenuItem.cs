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

    /// <summary>In the menu of a library folder: only the videos put in the folder itself (Tartube's Just folder videos).</summary>
    public bool OnlyFolderVideos
    {
        get => _onlyFolderVideos;
        set
        {
            _onlyFolderVideos = value;
            this[!HeaderProperty] = new DynamicResourceExtension(value ? "Loc.MarkAll.FolderVideosMenu" : "Loc.MarkAll.Menu");
            this[!ToolTip.TipProperty] = new DynamicResourceExtension(value ? "Loc.MarkAll.FolderVideosMenuTip" : "Loc.MarkAll.MenuTip");
            UpdateEntries();
        }
    }

    private bool _onlyFolderVideos;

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
        if (change.Property == MarkCommandProperty || change.Property == DataContextProperty)
            UpdateEntries();
    }

    private void UpdateEntries()
    {
        foreach (var item in Items)
        {
            if (item is not MenuItem { Tag: VideoMarkChoice choice } entry)
                continue;
            entry.CommandParameter = new VideoMarkRequest(DataContext, choice, OnlyFolderVideos);
            entry.Command = MarkCommand;
        }
    }
}
