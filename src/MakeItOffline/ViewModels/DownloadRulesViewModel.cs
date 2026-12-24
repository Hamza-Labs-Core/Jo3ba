using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Logging;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels;

/// <summary>One rule in the list of the Rules tab.</summary>
public sealed class RuleRow : ShownItem
{
    public RuleRow(DownloadRule rule, IReadOnlyDictionary<int, string> channelNames, IReadOnlyDictionary<int, string> playlistNames)
    {
        Rule = rule;
        var conditions = rule.GetConditions();
        var scope = conditions.Where(c => c.Type == RuleConditionType.ChannelIs)
            .Select(c => DownloadRulesViewModel.ReadScope(c.Value))
            .Where(s => s != null)
            .ToList();
        var names = scope.SelectMany(s => s!.ChannelIds.Select(id => channelNames.TryGetValue(id, out var n) ? n : Loc.T("DownloadRules.ARemovedChannel"))
                .Concat(s.PlaylistIds.Select(id => playlistNames.TryGetValue(id, out var n) ? n : Loc.T("DownloadRules.ARemovedPlaylist"))))
            .ToList();
        ScopeText = names.Count == 0 ? Loc.T("DownloadRules.AllChannelsAndPlaylists")
            : Loc.F("DownloadRules.Only", Loc.Join(", ", names));
        var rest = conditions.Where(c => c.Type != RuleConditionType.ChannelIs).Select(ConditionEditor.Describe).ToList();
        ConditionsText = rest.Count == 0
            ? Loc.T("DownloadRules.EveryVideo")
            : Loc.Join(Loc.T(rule.LogicOperator == RuleLogicOperator.All ? "DownloadRules.And" : "DownloadRules.Or"), rest);
    }

    public DownloadRule Rule { get; }

    public string Name => Rule.Name;

    public bool IsEnabled => Rule.IsEnabled;

    /// <summary>"Skip" or "Download".</summary>
    public string EffectText => Rule.GetActions().Effect == RuleEffect.Skip ? Loc.T("Common.Skip") : Loc.T("Action.Download");

    /// <summary>"All channels and playlists" or "Only Seeded channel, Lectures".</summary>
    public string ScopeText { get; }

    /// <summary>"Title contains 'tutorial' and Shorter than 2 minutes".</summary>
    public string ConditionsText { get; }

    /// <summary>"3 matches, last 01/12/2026 02:00", or "No matches yet".</summary>
    public string MatchText => Rule.MatchCount == 0
        ? Loc.T("DownloadRules.NoMatchesYet")
        : Loc.F(Rule.MatchCount == 1 ? "DownloadRules.MatchLast" : "DownloadRules.MatchesLast", Rule.MatchCount,
            Rule.LastMatchedAt is { } last ? Loc.Text($"{DateTime.SpecifyKind(last, DateTimeKind.Utc).ToLocalTime():g}") : Loc.T("DownloadRules.Never"));
}

/// <summary>One condition being edited: its type and the value editor of that type.</summary>
public partial class ConditionEditor : ShownObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsText), nameof(IsRegex), nameof(IsDuration), nameof(IsDateRange), nameof(IsDays), nameof(IsViews), nameof(IsSubtitles), nameof(IsFileSize), nameof(IsAge), nameof(TextWatermark))]
    private FormChoice<RuleConditionType> _type = DownloadRulesViewModel.BasicConditionTypes[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RegexError), nameof(HasRegexError))]
    private string _text = string.Empty;

    [ObservableProperty]
    private decimal? _minMinutes;

    [ObservableProperty]
    private decimal? _maxMinutes;

    [ObservableProperty]
    private DateTimeOffset? _startDate;

    [ObservableProperty]
    private DateTimeOffset? _endDate;

    [ObservableProperty]
    private decimal? _days = 7;

    [ObservableProperty]
    private decimal? _minViews;

    [ObservableProperty]
    private decimal? _maxViews;

    [ObservableProperty]
    private bool _hasSubtitles = true;

    /// <summary>File size: the smallest, in MB.</summary>
    [ObservableProperty]
    private decimal? _minMegabytes;

    /// <summary>File size: the largest, in MB.</summary>
    [ObservableProperty]
    private decimal? _maxMegabytes;

    /// <summary>Suitable for age: the viewer's age.</summary>
    [ObservableProperty]
    private decimal? _age = 17;

    public bool IsText => Type.Value is RuleConditionType.TitleContains or RuleConditionType.UploaderMatches or RuleConditionType.ResolutionMatches or RuleConditionType.TitleMatchesRegex;

    public bool IsRegex => Type.Value == RuleConditionType.TitleMatchesRegex;

    public bool IsDuration => Type.Value == RuleConditionType.DurationRange;

    public bool IsDateRange => Type.Value == RuleConditionType.UploadDateRange;

    public bool IsDays => Type.Value == RuleConditionType.UploadedWithinDays;

    public bool IsViews => Type.Value == RuleConditionType.ViewCountRange;

    public bool IsSubtitles => Type.Value == RuleConditionType.HasSubtitles;

    public bool IsFileSize => Type.Value == RuleConditionType.FileSizeRange;

    public bool IsAge => Type.Value == RuleConditionType.AgeLimitAbove;

    public string TextWatermark => Type.Value switch
    {
        RuleConditionType.TitleMatchesRegex => Loc.T("DownloadRules.ExampleRegex"),
        RuleConditionType.UploaderMatches => Loc.T("DownloadRules.TheUploadersName"),
        RuleConditionType.ResolutionMatches => Loc.T("DownloadRules.ExampleResolution"),
        _ => Loc.T("DownloadRules.ExampleShorts")
    };

    /// <summary>Why the regular expression cannot be used, checked as it is typed; empty when it can.</summary>
    public string RegexError => IsRegex && Text.Length > 0 && !RuleEvaluator.IsValidPattern(Text) ? Loc.F("DownloadRules.NotAValidRegularExpression", Text) : string.Empty;

    public bool HasRegexError => RegexError.Length > 0;

    partial void OnTypeChanged(FormChoice<RuleConditionType> value) => OnPropertyChanged(nameof(RegexError));

    /// <summary>The condition, or why it cannot be saved.</summary>
    public (RuleCondition? Condition, string? Problem) ToCondition()
    {
        var label = Type.Label;
        string? value = null;
        switch (Type.Value)
        {
            case RuleConditionType.TitleContains or RuleConditionType.UploaderMatches or RuleConditionType.ResolutionMatches:
                if (string.IsNullOrWhiteSpace(Text))
                    return (null, Loc.F("DownloadRules.EnterTheTextFor", label));
                value = Text.Trim();
                break;
            case RuleConditionType.TitleMatchesRegex:
                if (string.IsNullOrWhiteSpace(Text))
                    return (null, Loc.F("DownloadRules.EnterThePatternFor", label));
                if (HasRegexError)
                    return (null, RegexError);
                value = Text;
                break;
            case RuleConditionType.DurationRange:
                if (MinMinutes == null && MaxMinutes == null)
                    return (null, Loc.T("DownloadRules.EnterAShortestOrLongest"));
                value = JsonSerializer.Serialize(new DurationRange
                {
                    MinSeconds = MinMinutes is { } min ? (int)(min * 60) : null,
                    MaxSeconds = MaxMinutes is { } max ? (int)(max * 60) : null
                });
                break;
            case RuleConditionType.UploadDateRange:
                if (StartDate == null && EndDate == null)
                    return (null, Loc.T("DownloadRules.ChooseAFirstOrLast"));
                value = JsonSerializer.Serialize(new DateRange { StartDate = StartDate?.Date, EndDate = EndDate?.Date.AddDays(1).AddTicks(-1) });
                break;
            case RuleConditionType.UploadedWithinDays:
                if (Days is not { } days || days < 1)
                    return (null, Loc.T("DownloadRules.EnterHowManyDays1"));
                value = ((int)days).ToString(CultureInfo.InvariantCulture);
                break;
            case RuleConditionType.ViewCountRange:
                if (MinViews == null && MaxViews == null)
                    return (null, Loc.T("DownloadRules.EnterFewestOrMostViews"));
                value = JsonSerializer.Serialize(new ViewCountRange { MinViews = (long?)MinViews, MaxViews = (long?)MaxViews });
                break;
            case RuleConditionType.HasSubtitles:
                value = HasSubtitles ? "true" : "false";
                break;
            case RuleConditionType.FileSizeRange:
                if (MinMegabytes == null && MaxMegabytes == null)
                    return (null, Loc.T("DownloadRules.EnterASmallestOrLargest"));
                value = JsonSerializer.Serialize(new FileSizeRange { MinMegabytes = (double?)MinMegabytes, MaxMegabytes = (double?)MaxMegabytes });
                break;
            case RuleConditionType.AgeLimitAbove:
                if (Age is not { } age || age < 0)
                    return (null, Loc.T("DownloadRules.EnterTheAge"));
                value = ((int)age).ToString(CultureInfo.InvariantCulture);
                break;
        }

        var condition = new RuleCondition { Type = Type.Value, Value = value ?? string.Empty };
        return condition.IsValid() ? (condition, null) : (null, Loc.F("DownloadRules.IsNotComplete", label));
    }

    /// <summary>An editor showing a saved condition.</summary>
    public static ConditionEditor From(RuleCondition condition)
    {
        var editor = new ConditionEditor { Type = DownloadRulesViewModel.AllConditionTypes.First(t => t.Value == condition.Type) };
        try
        {
            switch (condition.Type)
            {
                case RuleConditionType.DurationRange:
                    var duration = JsonSerializer.Deserialize<DurationRange>(condition.Value);
                    editor.MinMinutes = duration?.MinSeconds / 60m;
                    editor.MaxMinutes = duration?.MaxSeconds / 60m;
                    break;
                case RuleConditionType.UploadDateRange:
                    var dates = JsonSerializer.Deserialize<DateRange>(condition.Value);
                    editor.StartDate = dates?.StartDate is { } start ? new DateTimeOffset(start.Date) : null;
                    editor.EndDate = dates?.EndDate is { } end ? new DateTimeOffset(end.Date) : null;
                    break;
                case RuleConditionType.UploadedWithinDays:
                    editor.Days = int.TryParse(condition.Value, out var days) ? days : null;
                    break;
                case RuleConditionType.ViewCountRange:
                    var views = JsonSerializer.Deserialize<ViewCountRange>(condition.Value);
                    editor.MinViews = views?.MinViews;
                    editor.MaxViews = views?.MaxViews;
                    break;
                case RuleConditionType.HasSubtitles:
                    editor.HasSubtitles = condition.Value.Equals("true", StringComparison.OrdinalIgnoreCase);
                    break;
                case RuleConditionType.FileSizeRange:
                    var size = JsonSerializer.Deserialize<FileSizeRange>(condition.Value);
                    editor.MinMegabytes = (decimal?)size?.MinMegabytes;
                    editor.MaxMegabytes = (decimal?)size?.MaxMegabytes;
                    break;
                case RuleConditionType.AgeLimitAbove:
                    editor.Age = int.TryParse(condition.Value, out var age) ? age : null;
                    break;
                default:
                    editor.Text = condition.Value;
                    break;
            }
        }
        catch (JsonException)
        {
            // A damaged value opens empty; saving replaces it
        }

        return editor;
    }

    /// <summary>The parts of a description that are there, separated by a space.</summary>
    private static string Parts(string first, string second) =>
        string.Join(" ", new[] { first, second }.Where(part => part.Length > 0));

    /// <summary>What the list of conditions calls it, for one whose value cannot be read.</summary>
    private static string NameOf(RuleConditionType type) => DownloadRulesViewModel.AllConditionTypes.FirstOrDefault(choice => choice.Value == type)?.Label ?? type.ToString();

    /// <summary>A condition in words, for the list.</summary>
    public static string Describe(RuleCondition condition)
    {
        try
        {
            return condition.Type switch
            {
                RuleConditionType.TitleContains => Loc.F("DownloadRules.DescribeTitleContains", condition.Value),
                RuleConditionType.TitleMatchesRegex => Loc.F("DownloadRules.DescribeTitleMatchesRegex", condition.Value),
                RuleConditionType.UploaderMatches => Loc.F("DownloadRules.DescribeUploaderIs", condition.Value),
                RuleConditionType.ResolutionMatches => Loc.F("DownloadRules.DescribeResolution", condition.Value),
                RuleConditionType.UploadedWithinDays => Loc.F("DownloadRules.DescribeUploadedWithinDays", condition.Value),
                RuleConditionType.HasSubtitles => condition.Value == "true"
                    ? Loc.T("DownloadRules.DescribeHasSubtitles")
                    : Loc.T("DownloadRules.DescribeHasNoSubtitles"),
                RuleConditionType.DurationRange when JsonSerializer.Deserialize<DurationRange>(condition.Value) is { } d =>
                    Loc.F("DownloadRules.DescribeDuration", Parts(
                        d.MinSeconds is int min ? Loc.F("DownloadRules.DescribeFromMinutes", min / 60) : string.Empty,
                        d.MaxSeconds is int max ? Loc.F("DownloadRules.DescribeUpToMinutes", max / 60) : string.Empty)),
                RuleConditionType.UploadDateRange when JsonSerializer.Deserialize<DateRange>(condition.Value) is { } r =>
                    Loc.F("DownloadRules.DescribeUploaded", Parts(
                        r.StartDate is { } s ? Loc.F("DownloadRules.DescribeFrom", Loc.Text($"{s:d}")) : string.Empty,
                        r.EndDate is { } e ? Loc.F("DownloadRules.DescribeTo", Loc.Text($"{e:d}")) : string.Empty)),
                RuleConditionType.AgeLimitAbove => Loc.F("DownloadRules.DescribeAgeLimitAbove", condition.Value),
                RuleConditionType.FileSizeRange when JsonSerializer.Deserialize<FileSizeRange>(condition.Value) is { } f =>
                    (f.MinMegabytes, f.MaxMegabytes) switch
                    {
                        (double min, double max) => Loc.F("DownloadRules.DescribeFileSizeBetween", min, max),
                        (double min, null) => Loc.F("DownloadRules.DescribeFileSizeFrom", min),
                        (null, double max) => Loc.F("DownloadRules.DescribeFileSizeUpTo", max),
                        _ => NameOf(condition.Type)
                    },
                RuleConditionType.ViewCountRange when JsonSerializer.Deserialize<ViewCountRange>(condition.Value) is { } v =>
                    Loc.F("DownloadRules.DescribeViews", Parts(
                        v.MinViews is long min ? Loc.F("DownloadRules.DescribeFrom", Loc.Text($"{min:N0}")) : string.Empty,
                        v.MaxViews is long max ? Loc.F("DownloadRules.DescribeUpTo", Loc.Text($"{max:N0}")) : string.Empty)),
                _ => NameOf(condition.Type)
            };
        }
        catch (JsonException)
        {
            return NameOf(condition.Type);
        }
    }
}

/// <summary>
/// The Rules tab of Subscriptions: rules that skip or download the videos a check finds. Lists, adds, edits,
/// switches, orders, tests and deletes them. Nothing is loaded until the tab is first shown.
/// </summary>
public partial class DownloadRulesViewModel : ViewModelBase
{
    private const int TestSampleSize = 200;
    private readonly IDownloadRuleService _ruleService;
    private readonly IVideoRepository _videos;
    private readonly IChannelRepository _channels;
    private readonly IPlaylistRepository? _playlists;
    private readonly ILoggerService _logger;
    private Task? _firstLoad;
    private Dictionary<int, string> _channelNames = new();
    private Dictionary<int, string> _playlistNames = new();

    public DownloadRulesViewModel(IDownloadRuleService rules, IVideoRepository videos, IChannelRepository channels, IPlaylistRepository? playlists = null)
    {
        _ruleService = rules;
        _videos = videos;
        _channels = channels;
        _playlists = playlists;
        _logger = LoggerService.ForContext<DownloadRulesViewModel>();
    }

    public static IReadOnlyList<FormChoice<RuleConditionType>> BasicConditionTypes { get; } =
    [
        new(RuleConditionType.TitleContains, Loc.T("DownloadRules.TitleContains")),
        new(RuleConditionType.UploaderMatches, Loc.T("DownloadRules.UploaderIs")),
        new(RuleConditionType.DurationRange, Loc.T("DownloadRules.Duration")),
        new(RuleConditionType.UploadedWithinDays, Loc.T("DownloadRules.UploadedInTheLastN")),
        new(RuleConditionType.UploadDateRange, Loc.T("DownloadRules.UploadDateBetween")),
        new(RuleConditionType.ViewCountRange, Loc.T("DownloadRules.Views")),
        new(RuleConditionType.HasSubtitles, Loc.T("DownloadRules.HasSubtitles")),
        new(RuleConditionType.FileSizeRange, Loc.T("DownloadRules.FileSize")),
        new(RuleConditionType.AgeLimitAbove, Loc.T("DownloadRules.AgeLimitAbove"))
    ];

    /// <summary>The condition types under Advanced.</summary>
    public static IReadOnlyList<FormChoice<RuleConditionType>> AdvancedConditionTypes { get; } =
    [
        new(RuleConditionType.TitleMatchesRegex, Loc.T("DownloadRules.TitleMatchesARegularExpression")),
        new(RuleConditionType.ResolutionMatches, Loc.T("DownloadRules.ResolutionIs"))
    ];

    public static IReadOnlyList<FormChoice<RuleConditionType>> AllConditionTypes { get; } = BasicConditionTypes.Concat(AdvancedConditionTypes).ToList();

    public static IReadOnlyList<FormChoice<RuleEffect>> Effects { get; } =
    [
        new(RuleEffect.Skip, Loc.T("DownloadRules.SkipDoNotOfferIt")),
        new(RuleEffect.Download, Loc.T("DownloadRules.DownloadQueueItEvenWithout"))
    ];

    public static IReadOnlyList<FormChoice<RuleLogicOperator>> LogicOperators { get; } =
    [
        new(RuleLogicOperator.All, Loc.T("DownloadRules.AllConditions")),
        new(RuleLogicOperator.Any, Loc.T("DownloadRules.AnyCondition"))
    ];

    /// <summary>The rules, highest priority first.</summary>
    [ObservableProperty]
    private ObservableCollection<RuleRow> _rules = new();

    [ObservableProperty]
    private bool _isLoaded;

    // ===== The editor =====

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditorTitle), nameof(SaveLabel))]
    private DownloadRule? _editingRule;

    [ObservableProperty]
    private bool _isEditorOpen;

    [ObservableProperty]
    private string _ruleName = string.Empty;

    [ObservableProperty]
    private FormChoice<RuleEffect> _selectedEffect = Effects[0];

    [ObservableProperty]
    private FormChoice<RuleLogicOperator> _selectedLogic = LogicOperators[0];

    public ObservableCollection<ConditionEditor> Conditions { get; } = new();

    /// <summary>Advanced: also offer the regular expression and resolution conditions.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConditionTypes))]
    private bool _showAdvancedConditions;

    /// <summary>The condition types offered in the editor's pickers.</summary>
    public IReadOnlyList<FormChoice<RuleConditionType>> ConditionTypes =>
        ShowAdvancedConditions || Conditions.Any(c => AdvancedConditionTypes.Contains(c.Type)) ? AllConditionTypes : BasicConditionTypes;

    /// <summary>The channels and playlists a rule can be limited to; none ticked applies it to all.</summary>
    [ObservableProperty]
    private ObservableCollection<ScheduleTargetChoice> _scopeChoices = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationMessage))]
    private string _validationMessage = string.Empty;

    public bool HasValidationMessage => ValidationMessage.Length > 0;

    public string EditorTitle => EditingRule == null ? Loc.T("DownloadRules.AddRule") : Loc.T("RulesTab.EditRule");

    public string SaveLabel => EditingRule == null ? Loc.T("DownloadRules.AddRule") : Loc.T("RulesTab.SaveRule");

    // ===== Test =====

    /// <summary>The library videos a test looks at: all, or one channel's.</summary>
    [ObservableProperty]
    private ObservableCollection<FormChoice<int?>> _testSources = new() { new FormChoice<int?>(null, Loc.T("DownloadRules.TheWholeLibrary")) };

    [ObservableProperty]
    private FormChoice<int?>? _selectedTestSource;

    /// <summary>What the last test found; shown with the log actions until closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestResult))]
    private string _testResult = string.Empty;

    public bool HasTestResult => TestResult.Length > 0;

    /// <summary>The titles of the videos the last test matched.</summary>
    public ObservableCollection<ShownLabel> TestMatches { get; } = new();

    // ===== Delete =====

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeleteConfirmOpen))]
    private RuleRow? _pendingDelete;

    public bool IsDeleteConfirmOpen => PendingDelete != null;

    /// <summary>Loads the rules the first time the tab is shown; later calls wait for that same load.</summary>
    public Task EnsureLoadedAsync() => _firstLoad ??= LoadAsync();

    /// <summary>Clears any open editor or test result and reloads all rules from the active database.</summary>
    internal Task ReloadDatabaseAsync()
    {
        IsEditorOpen = false;
        EditingRule = null;
        PendingDelete = null;
        ValidationMessage = string.Empty;
        TestResult = string.Empty;
        TestMatches.Clear();
        IsLoaded = false;
        return _firstLoad = LoadAsync();
    }

    /// <summary>Reloads the rules and the channels and playlists to choose from.</summary>
    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            await LoadChoicesAsync();
            await LoadRulesAsync();
            IsLoaded = true;
            _logger.LogDebug("Rules tab loaded: {Rules} rule(s)", Rules.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading download rules");
            TestResult = Loc.F("DownloadRules.CouldNotLoadTheRules", ex.Message);
        }
    }

    /// <summary>The channels and playlists to limit a rule to or test against, as they are now; ticks stay.</summary>
    private async Task LoadChoicesAsync()
    {
        var channels = (await _channels.GetAllAsync()).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var playlists = _playlists == null ? [] : (await _playlists.GetAllAsync()).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        _channelNames = channels.ToDictionary(c => c.Id, c => c.Name);
        _playlistNames = playlists.ToDictionary(p => p.Id, p => p.Name);
        var chosen = ScopeChoices.Where(c => c.IsChosen).Select(c => (c.ChannelId, c.PlaylistId)).ToHashSet();
        ScopeChoices = new ObservableCollection<ScheduleTargetChoice>(
            channels.Select(c => new ScheduleTargetChoice { ChannelId = c.Id, Name = c.Name, IsChosen = chosen.Contains((c.Id, null)) })
                .Concat(playlists.Select(p => new ScheduleTargetChoice { PlaylistId = p.Id, Name = p.Name, IsChosen = chosen.Contains((null, p.Id)) })));
        var source = SelectedTestSource?.Value;
        TestSources = new ObservableCollection<FormChoice<int?>>(
            new[] { new FormChoice<int?>(null, Loc.T("DownloadRules.TheWholeLibrary")) }.Concat(channels.Select(c => new FormChoice<int?>(c.Id, Loc.F("DownloadRules.Channel", c.Name)))));
        SelectedTestSource = TestSources.FirstOrDefault(s => s.Value == source) ?? TestSources[0];
    }

    private async Task LoadRulesAsync()
    {
        var rules = (await _ruleService.GetAllRulesAsync()).OrderByDescending(r => r.Priority).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase);
        Rules = new ObservableCollection<RuleRow>(rules.Select(r => new RuleRow(r, _channelNames, _playlistNames)));
    }

    // ===== Editor =====

    [RelayCommand]
    private async Task ShowAddRuleAsync()
    {
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "AddRule" });
        await EnsureLoadedAsync();
        try
        {
            // Channels and playlists added since the tab was first shown can be chosen too
            await LoadChoicesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load the channels and playlists for the rule editor");
        }

        OpenEditor(null);
        Conditions.Add(new ConditionEditor());
        OnPropertyChanged(nameof(ConditionTypes));
    }

    [RelayCommand]
    private void ShowEditRule(RuleRow? row)
    {
        if (row == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "EditRule", RuleId = row.Rule.Id, row.Name });
        OpenEditor(row.Rule);
        RuleName = row.Rule.Name;
        SelectedEffect = Effects.First(e => e.Value == row.Rule.GetActions().Effect);
        SelectedLogic = LogicOperators.First(l => l.Value == row.Rule.LogicOperator);
        foreach (var condition in row.Rule.GetConditions())
        {
            if (condition.Type == RuleConditionType.ChannelIs)
            {
                var scope = ReadScope(condition.Value);
                foreach (var choice in ScopeChoices)
                    choice.IsChosen |= scope != null && ((choice.ChannelId is int c && scope.ChannelIds.Contains(c)) || (choice.PlaylistId is int p && scope.PlaylistIds.Contains(p)));
            }
            else
            {
                Conditions.Add(ConditionEditor.From(condition));
            }
        }

        ShowAdvancedConditions = Conditions.Any(c => AdvancedConditionTypes.Contains(c.Type));
        OnPropertyChanged(nameof(ConditionTypes));
    }

    private void OpenEditor(DownloadRule? editing)
    {
        EditingRule = editing;
        RuleName = string.Empty;
        SelectedEffect = Effects[0];
        SelectedLogic = LogicOperators[0];
        Conditions.Clear();
        ShowAdvancedConditions = false;
        foreach (var choice in ScopeChoices)
            choice.IsChosen = false;
        ValidationMessage = string.Empty;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void CloseEditor()
    {
        IsEditorOpen = false;
        EditingRule = null;
        ValidationMessage = string.Empty;
    }

    [RelayCommand]
    private void AddCondition()
    {
        Conditions.Add(new ConditionEditor());
        OnPropertyChanged(nameof(ConditionTypes));
    }

    [RelayCommand]
    private void RemoveCondition(ConditionEditor? condition)
    {
        if (condition != null)
            Conditions.Remove(condition);
        OnPropertyChanged(nameof(ConditionTypes));
    }

    /// <summary>The rule the editor describes, or why it cannot be saved.</summary>
    internal (DownloadRule? Rule, string? Problem) BuildRule()
    {
        if (string.IsNullOrWhiteSpace(RuleName))
            return (null, Loc.T("DownloadRules.GiveTheRuleAName"));

        var conditions = new List<RuleCondition>();
        foreach (var editor in Conditions)
        {
            var (condition, problem) = editor.ToCondition();
            if (problem != null)
                return (null, problem);
            conditions.Add(condition!);
        }

        var scope = new RuleScope
        {
            ChannelIds = ScopeChoices.Where(c => c.IsChosen && c.ChannelId.HasValue).Select(c => c.ChannelId!.Value).ToList(),
            PlaylistIds = ScopeChoices.Where(c => c.IsChosen && c.PlaylistId.HasValue).Select(c => c.PlaylistId!.Value).ToList()
        };
        if (scope.ChannelIds.Count + scope.PlaylistIds.Count > 0)
            conditions.Add(new RuleCondition { Type = RuleConditionType.ChannelIs, Value = JsonSerializer.Serialize(scope) });
        if (conditions.Count == 0)
            return (null, Loc.T("DownloadRules.AddAConditionOrLimit"));

        var rule = new DownloadRule
        {
            Name = RuleName.Trim(),
            LogicOperator = SelectedLogic.Value,
            ConditionsJson = "[]",
            ActionsJson = "{}"
        };
        rule.SetConditions(conditions);
        var actions = EditingRule?.GetActions() ?? new RuleAction();
        actions.Effect = SelectedEffect.Value;
        rule.SetActions(actions);
        return (rule, null);
    }

    [RelayCommand]
    private async Task SaveRuleAsync()
    {
        var editing = EditingRule;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick,
            new { Action = editing == null ? "SaveNewRule" : "SaveRule", RuleId = editing?.Id, Name = RuleName, Effect = SelectedEffect.Value, Conditions = Conditions.Count });
        var (built, problem) = BuildRule();
        if (problem != null)
        {
            ValidationMessage = problem;
            _logger.LogWarning("Rule not saved: {Problem}", problem);
            return;
        }

        try
        {
            if (editing == null)
            {
                built!.Priority = Rules.Count == 0 ? 0 : Rules.Max(r => r.Rule.Priority) + 1;
                await _ruleService.CreateRuleAsync(built);
            }
            else
            {
                editing.Name = built!.Name;
                editing.LogicOperator = built.LogicOperator;
                editing.ConditionsJson = built.ConditionsJson;
                editing.ActionsJson = built.ActionsJson;
                await _ruleService.UpdateRuleAsync(editing);
            }

            CloseEditor();
            await LoadRulesAsync();
            _logger.LogInformation("Rule saved: {RuleName}", built.Name);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving rule {RuleName}", RuleName);
            ValidationMessage = Loc.F("DownloadRules.CouldNotSave", ex.Message);
        }
    }

    // ===== Row actions =====

    [RelayCommand]
    private async Task ToggleRuleAsync(RuleRow? row)
    {
        if (row == null)
            return;

        row.Rule.IsEnabled = !row.Rule.IsEnabled;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "ToggleRule", RuleId = row.Rule.Id, row.Name, row.Rule.IsEnabled });
        try
        {
            await _ruleService.UpdateRuleAsync(row.Rule);
        }
        catch (Exception ex)
        {
            row.Rule.IsEnabled = !row.Rule.IsEnabled;
            _logger.LogError(ex, "Error switching rule {RuleName}", row.Name);
            TestResult = Loc.F("DownloadRules.CouldNotSwitch", row.Name, ex.Message);
        }

        await LoadRulesAsync();
    }

    [RelayCommand]
    private Task MoveRuleUpAsync(RuleRow? row) => MoveAsync(row, -1);

    [RelayCommand]
    private Task MoveRuleDownAsync(RuleRow? row) => MoveAsync(row, 1);

    /// <summary>Swaps the rule with its neighbour; priorities are numbered again from the list's order and saved.</summary>
    private async Task MoveAsync(RuleRow? row, int step)
    {
        if (row == null)
            return;
        var order = Rules.ToList();
        var index = order.IndexOf(row);
        var other = index + step;
        if (index < 0 || other < 0 || other >= order.Count)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = step < 0 ? "MoveRuleUp" : "MoveRuleDown", RuleId = row.Rule.Id, row.Name });
        (order[index], order[other]) = (order[other], order[index]);
        try
        {
            for (var i = 0; i < order.Count; i++)
            {
                var priority = order.Count - i;
                if (order[i].Rule.Priority == priority)
                    continue;
                order[i].Rule.Priority = priority;
                await _ruleService.UpdateRuleAsync(order[i].Rule);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error moving rule {RuleName}", row.Name);
            TestResult = Loc.F("DownloadRules.CouldNotMove", row.Name, ex.Message);
        }

        await LoadRulesAsync();
    }

    /// <summary>Ask before deleting a rule, unless Settings → General says not to.</summary>
    [RelayCommand]
    private async Task RequestDeleteRuleAsync(RuleRow? row)
    {
        PendingDelete = row;
        if (row != null && GetSettings()?.ConfirmBeforeDeleteRuleOrSchedule == false)
        {
            _logger.LogInformation("Deleting rule {RuleId} without asking (confirmation turned off)", row.Rule.Id);
            await ConfirmDeleteAsync();
        }
    }

    /// <summary>The app's settings, for whether deleting asks first; replaced in tests.</summary>
    internal Func<AppSettings?> GetSettings { get; set; } = () => App.ServiceProvider?.GetService(typeof(AppSettings)) as AppSettings;

    [RelayCommand]
    private void CancelDelete() => PendingDelete = null;

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        var row = PendingDelete;
        PendingDelete = null;
        if (row == null)
            return;

        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "DeleteRule", RuleId = row.Rule.Id, row.Name });
        try
        {
            await _ruleService.DeleteRuleAsync(row.Rule.Id);
            Rules.Remove(row);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting rule {RuleName}", row.Name);
            TestResult = Loc.F("DownloadRules.CouldNotDelete", row.Name, ex.Message);
        }
    }

    // ===== Test =====

    /// <summary>Tests the rule in the editor against the library, without saving it or changing anything.</summary>
    [RelayCommand]
    private async Task TestEditedRuleAsync()
    {
        var (rule, problem) = BuildRule();
        if (problem != null)
        {
            ValidationMessage = problem;
            return;
        }

        ValidationMessage = string.Empty;
        rule!.IsEnabled = true;
        await TestAsync(rule);
    }

    /// <summary>Tests a saved rule against the library; nothing is changed, its match count included.</summary>
    [RelayCommand]
    private Task TestRuleAsync(RuleRow? row) => row == null ? Task.CompletedTask : TestAsync(new DownloadRule
    {
        Name = row.Rule.Name,
        LogicOperator = row.Rule.LogicOperator,
        ConditionsJson = row.Rule.ConditionsJson,
        ActionsJson = row.Rule.ActionsJson,
        IsEnabled = true
    });

    /// <summary>
    /// Judges the rule against the newest <see cref="TestSampleSize"/> videos of the library, or of the chosen
    /// channel, and lists the matches. Nothing is written.
    /// </summary>
    internal async Task TestAsync(DownloadRule rule)
    {
        var channelId = SelectedTestSource?.Value;
        _logger.LogInformation("Event: {Event}, Data: {@Data}", LogEvents.UserClick, new { Action = "TestRule", rule.Name, ChannelId = channelId });
        try
        {
            var sample = await _videos.GetPageAsync(new LibraryFilter { ChannelId = channelId }, VideoSortBy.DateCreated, true, 0, TestSampleSize);
            var context = new RuleContext(null, null, DateTime.UtcNow, FoundByCheck: false);
            var results = sample.Select(v => (Video: v, Result: RuleEvaluator.Evaluate(rule, v, context))).ToList();
            var matches = results.Where(r => r.Result.Matches).Select(r => r.Video.Title).ToList();
            var unknown = results.Where(r => r.Result.Unknown != null).GroupBy(r => r.Result.Unknown!)
                .Select(g => Loc.F("DownloadRules.UnknownFor", g.Key, g.Count())).ToList();
            TestMatches.Clear();
            foreach (var title in matches)
                TestMatches.Add(title);
            var effect = rule.GetActions().Effect == RuleEffect.Skip ? Loc.T("DownloadRules.WouldSkip") : Loc.T("DownloadRules.WouldDownload");
            TestResult = Loc.Together(
                Loc.F("DownloadRules.TestResult", rule.Name, matches.Count, sample.Count, effect),
                unknown.Count == 0 ? "." : Loc.F("DownloadRules.TestNotJudged", Loc.Join(", ", unknown)),
                matches.Count == 0 ? string.Empty : $"{Environment.NewLine}{string.Join(Environment.NewLine, matches.Take(50))}");
            _logger.LogInformation("Rule test {RuleName}: {Matches} of {Count} match", rule.Name, matches.Count, sample.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error testing rule {RuleName}", rule.Name);
            TestResult = Loc.F("DownloadRules.CouldNotTest", rule.Name, ex.Message);
        }
    }

    [RelayCommand]
    private void CloseTestResult()
    {
        TestResult = string.Empty;
        TestMatches.Clear();
    }

    /// <summary>The channels and playlists of a channel condition, or null when it cannot be read.</summary>
    internal static RuleScope? ReadScope(string value)
    {
        try
        {
            return JsonSerializer.Deserialize<RuleScope>(value);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
