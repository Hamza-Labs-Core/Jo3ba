using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>One page of Settings in the navigation list.</summary>
public partial class SettingsCategory : ObservableObject
{
    public SettingsCategory(SettingsSection section, string title, string description, string iconPath)
    {
        Section = section;
        _title = title;
        Description = description;
        IconPath = iconPath;
    }

    public SettingsSection Section { get; }

    [ObservableProperty]
    private string _title;

    /// <summary>What the page is for, in a few words, shown under its title.</summary>
    public string Description { get; }

    /// <summary>The icon as SVG path data.</summary>
    public string IconPath { get; }

    private Geometry? _icon;

    /// <summary>The icon, made when the page list first shows it (it needs the UI to be running).</summary>
    public Geometry Icon => _icon ??= StreamGeometry.Parse(IconPath);

    /// <summary>How many settings on the page match the search; -1 when nothing is searched for.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MatchText))]
    [NotifyPropertyChangedFor(nameof(HasNoMatches))]
    private int _matchCount = -1;

    public string MatchText => MatchCount > 0 ? MatchCount.ToString(Loc.Culture) : string.Empty;

    /// <summary>True while searching, when nothing on the page matches.</summary>
    public bool HasNoMatches => MatchCount == 0;

    public override string ToString() => Title;
}
