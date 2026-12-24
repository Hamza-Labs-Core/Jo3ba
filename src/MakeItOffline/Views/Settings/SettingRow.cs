using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.Views.Settings;

/// <summary>
/// One setting: its name, a line saying what it does, the control that changes it, and a message when its value
/// has a problem. Settings search looks at the name, the description and the keywords.
/// </summary>
/// <remarks>
/// The control sits to the right of the text. Add the <c>Stacked</c> class for wide controls (paths, lists), which
/// then go under the text; in a narrow window every row is stacked.
/// </remarks>
public class SettingRow : ContentControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<SettingRow, string?>(nameof(Title));

    public static readonly StyledProperty<string?> DescriptionProperty =
        AvaloniaProperty.Register<SettingRow, string?>(nameof(Description));

    public static readonly StyledProperty<string?> KeywordsProperty =
        AvaloniaProperty.Register<SettingRow, string?>(nameof(Keywords));

    public static readonly StyledProperty<SettingsProblem?> ProblemProperty =
        AvaloniaProperty.Register<SettingRow, SettingsProblem?>(nameof(Problem));

    public static readonly StyledProperty<bool> IsFilteredOutProperty =
        AvaloniaProperty.Register<SettingRow, bool>(nameof(IsFilteredOut));

    static SettingRow()
    {
        ProblemProperty.Changed.AddClassHandler<SettingRow>((row, _) => row.ShowProblem());
    }

    /// <summary>The name of the setting, as people would call it.</summary>
    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>What the setting does, in one line of plain words.</summary>
    public string? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>Other words people may search for, separated by spaces.</summary>
    public string? Keywords
    {
        get => GetValue(KeywordsProperty);
        set => SetValue(KeywordsProperty, value);
    }

    /// <summary>What is wrong with the value, shown under the row; null when it is fine.</summary>
    public SettingsProblem? Problem
    {
        get => GetValue(ProblemProperty);
        set => SetValue(ProblemProperty, value);
    }

    /// <summary>True while Settings search is hiding the row because it does not match.</summary>
    public bool IsFilteredOut
    {
        get => GetValue(IsFilteredOutProperty);
        set => SetValue(IsFilteredOutProperty, value);
    }

    /// <summary>The texts Settings search matches against.</summary>
    public IEnumerable<string?> SearchTexts => [Title, Description, Keywords];

    private void ShowProblem()
    {
        PseudoClasses.Set(":error", Problem is { IsError: true });
        PseudoClasses.Set(":warning", Problem is { IsError: false });
    }
}

/// <summary>
/// One page of Settings: its title, what it is for, a button that puts its settings back to the defaults, and
/// its settings.
/// </summary>
public class SettingsPage : ContentControl
{
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<SettingsPage, string?>(nameof(Title));

    public static readonly StyledProperty<string?> DescriptionProperty =
        AvaloniaProperty.Register<SettingsPage, string?>(nameof(Description));

    public static readonly StyledProperty<Models.SettingsSection> SectionProperty =
        AvaloniaProperty.Register<SettingsPage, Models.SettingsSection>(nameof(Section));

    /// <summary>What the button that puts the settings back is called: "Reset Downloads to defaults".</summary>
    public static readonly StyledProperty<string?> ResetTextProperty =
        AvaloniaProperty.Register<SettingsPage, string?>(nameof(ResetText));

    public SettingsPage() => ShownText.Follow(this, WriteResetText);

    public string? ResetText
    {
        get => GetValue(ResetTextProperty);
        private set => SetValue(ResetTextProperty, value);
    }

    // Also when the title stays: "Downloads" is the same word in German
    private void WriteResetText() => ResetText = Loc.F("SettingsStyles.ResetToDefaultsFormat", Title);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TitleProperty)
            WriteResetText();
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Description
    {
        get => GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public static readonly StyledProperty<System.Windows.Input.ICommand?> ResetCommandProperty =
        AvaloniaProperty.Register<SettingsPage, System.Windows.Input.ICommand?>(nameof(ResetCommand));

    public Models.SettingsSection Section
    {
        get => GetValue(SectionProperty);
        set => SetValue(SectionProperty, value);
    }

    /// <summary>Puts this page's settings back to the defaults; the page's section is its parameter.</summary>
    public System.Windows.Input.ICommand? ResetCommand
    {
        get => GetValue(ResetCommandProperty);
        set => SetValue(ResetCommandProperty, value);
    }
}
