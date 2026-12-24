using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>One SponsorBlock category with a checkbox in Settings.</summary>
public partial class SponsorBlockCategoryChoice : ShownObject
{
    private readonly SponsorBlockOptions _owner;

    public SponsorBlockCategoryChoice(SponsorBlockOptions owner, SponsorBlockCategory category, bool isChecked)
    {
        _owner = owner;
        Category = category;
        _isChecked = isChecked;
    }

    public SponsorBlockCategory Category { get; }
    public string Label => Category.Label;

    [ObservableProperty]
    private bool _isChecked;

    partial void OnIsCheckedChanged(bool value) => _owner.CategoriesChanged();
}

/// <summary>
/// The SponsorBlock part of Settings → Download Behavior: the mode and the categories, written straight into
/// the download settings that are saved with Save.
/// </summary>
public partial class SponsorBlockOptions : ShownObject
{
    /// <summary>The values of <see cref="Modes"/>; what the list shows is translated.</summary>
    public const string OffLabel = "Off";
    public const string MarkLabel = "Mark segments as chapters";
    public const string RemoveLabel = "Remove segments";

    private static readonly ILoggerService Logger = LoggerService.ForContext<SponsorBlockOptions>();
    private readonly DownloadSettings _settings;

    public SponsorBlockOptions(DownloadSettings settings)
    {
        _settings = settings;
        _settings.SponsorBlockCategories ??= [.. SponsorBlockCategory.Defaults];
        Categories = SponsorBlockCategory.All
            .Select(c => new SponsorBlockCategoryChoice(this, c, _settings.SponsorBlockCategories.Contains(c.Id)))
            .ToList();
    }

    public static IReadOnlyList<FormChoice<string>> Modes { get; } =
    [
        new(OffLabel, Loc.T("Library.OffForThisStream")), new(MarkLabel, Loc.T("SponsorBlock.Mark")), new(RemoveLabel, Loc.T("SponsorBlock.Remove"))
    ];

    public IReadOnlyList<SponsorBlockCategoryChoice> Categories { get; }

    /// <summary>The value of the chosen mode.</summary>
    public string SelectedMode
    {
        get => _settings.SponsorBlockMode switch
        {
            SponsorBlockMode.Mark => MarkLabel,
            SponsorBlockMode.Remove => RemoveLabel,
            _ => OffLabel
        };
        set
        {
            var mode = value switch
            {
                MarkLabel => SponsorBlockMode.Mark,
                RemoveLabel => SponsorBlockMode.Remove,
                _ => SponsorBlockMode.Off
            };
            if (mode == _settings.SponsorBlockMode)
                return;
            _settings.SponsorBlockMode = mode;
            Logger.LogInformation("SponsorBlock mode chosen: {Mode}", mode);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsEnabled));
        }
    }

    /// <summary>The categories only matter when SponsorBlock is on.</summary>
    public bool IsEnabled => _settings.SponsorBlockMode != SponsorBlockMode.Off;

    internal void CategoriesChanged()
    {
        _settings.SponsorBlockCategories = Categories.Where(c => c.IsChecked).Select(c => c.Category.Id).ToList();
        Logger.LogInformation("SponsorBlock categories chosen: {Categories}", string.Join(",", _settings.SponsorBlockCategories));
    }
}
