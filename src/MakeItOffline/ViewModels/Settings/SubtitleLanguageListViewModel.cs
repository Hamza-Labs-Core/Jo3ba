using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Avalonia.ViewModels.Settings;

/// <summary>
/// The chosen subtitle languages, in order, with a search to add more. Used by Settings → Subtitles and by the
/// download profile editor (<see cref="Views.Controls.SubtitleLanguagePicker"/>).
/// </summary>
public partial class SubtitleLanguageListViewModel : ViewModelBase
{
    private static readonly IReadOnlyList<SubtitleLanguage> AllLanguages = SubtitleLanguage.GetAllLanguages();
    private readonly ILoggerService _logger;
    private readonly string _owner;

    /// <param name="codes">The languages chosen now.</param>
    /// <param name="owner">Whose list this is, for the log, e.g. "Settings".</param>
    public SubtitleLanguageListViewModel(IEnumerable<string>? codes = null, string owner = "Settings", ILoggerService? logger = null)
    {
        _owner = owner;
        _logger = logger ?? LoggerService.ForContext<SubtitleLanguageListViewModel>();
        Fill(codes);
    }

    /// <summary>Raised with the new codes whenever a language is added or removed.</summary>
    public event Action<IReadOnlyList<string>>? Changed;

    /// <summary>The chosen languages, in order of preference.</summary>
    public ObservableCollection<SubtitleLanguage> Chosen { get; } = new();

    /// <summary>The languages the search finds that are not chosen yet.</summary>
    public ObservableCollection<SubtitleLanguage> Matches { get; } = new();

    /// <summary>The chosen codes, e.g. ["en", "ar"].</summary>
    public IReadOnlyList<string> Codes => Chosen.Select(l => l.Code).ToList();

    public bool HasNone => Chosen.Count == 0;

    /// <summary>Part of a language's name, its own name or its code.</summary>
    [ObservableProperty]
    private string _search = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddLanguageCommand))]
    private SubtitleLanguage? _selectedLanguageToAdd;

    partial void OnSearchChanged(string value) => RefreshMatches();

    /// <summary>Shows <paramref name="codes"/> as the chosen languages, e.g. after Reset.</summary>
    public void Fill(IEnumerable<string>? codes)
    {
        Chosen.Clear();
        foreach (var code in (codes ?? []).Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // A code the list does not know is kept: yt-dlp may still have it
            Chosen.Add(SubtitleLanguage.GetByCode(code.Trim()) ?? new SubtitleLanguage { Code = code.Trim(), Name = code.Trim() });
        }

        OnPropertyChanged(nameof(HasNone));
        RefreshMatches();
    }

    private void RefreshMatches()
    {
        var search = Search?.Trim() ?? string.Empty;
        var chosen = Chosen.Select(l => l.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Matches.Clear();
        foreach (var language in AllLanguages.Where(l => !chosen.Contains(l.Code) && IsMatch(l, search)))
            Matches.Add(language);

        // Typing a name picks the first language it finds, so Add is one click away
        if (search.Length > 0)
            SelectedLanguageToAdd = Matches.FirstOrDefault();
        else if (SelectedLanguageToAdd != null && !Matches.Contains(SelectedLanguageToAdd))
            SelectedLanguageToAdd = null;
        AddLanguageCommand.NotifyCanExecuteChanged();
    }

    private static bool IsMatch(SubtitleLanguage language, string search) =>
        search.Length == 0
        || language.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
        || ArabicMarks.Without(language.ShownName).Contains(ArabicMarks.Without(search), StringComparison.InvariantCultureIgnoreCase)
        || (language.NativeName is { } native && ArabicMarks.Without(native).Contains(ArabicMarks.Without(search), StringComparison.OrdinalIgnoreCase))
        || language.Code.Equals(search, StringComparison.OrdinalIgnoreCase);

    private bool CanAddLanguage() =>
        SelectedLanguageToAdd != null && Chosen.All(l => !l.Code.Equals(SelectedLanguageToAdd.Code, StringComparison.OrdinalIgnoreCase));

    [RelayCommand(CanExecute = nameof(CanAddLanguage))]
    private void AddLanguage()
    {
        if (!CanAddLanguage())
            return;

        var language = SelectedLanguageToAdd!;
        Chosen.Add(language);
        _logger.LogInformation("Subtitle language added ({Owner}): {Language}; now {Languages}", _owner, language.Code, string.Join(",", Codes));
        Search = string.Empty;
        SelectedLanguageToAdd = null;
        RefreshMatches();
        Notify();
    }

    [RelayCommand]
    private void RemoveLanguage(SubtitleLanguage? language)
    {
        if (language == null || !Chosen.Remove(language))
            return;

        _logger.LogInformation("Subtitle language removed ({Owner}): {Language}; now {Languages}", _owner, language.Code, string.Join(",", Codes));
        RefreshMatches();
        Notify();
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(HasNone));
        OnPropertyChanged(nameof(Codes));
        Changed?.Invoke(Codes);
    }
}
