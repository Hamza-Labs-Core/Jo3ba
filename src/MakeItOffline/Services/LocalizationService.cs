using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

public sealed record InterfaceLanguage(string Code, string DisplayName, bool IsRightToLeft = false) : ShownRecord;

public interface ILocalizationService
{
    IReadOnlyList<InterfaceLanguage> AvailableLanguages { get; }

    /// <summary>What can be chosen: the computer's language (<see cref="LocalizationService.ComputersLanguage"/>), or one of <see cref="AvailableLanguages"/>.</summary>
    IReadOnlyList<InterfaceLanguage> Choices { get; }

    /// <summary>The one of <see cref="Choices"/> that is on.</summary>
    InterfaceLanguage Choice { get; }

    /// <summary>The code of the language that is shown.</summary>
    string CurrentLanguage { get; }
    bool IsRightToLeft { get; }
    FlowDirection CurrentFlowDirection { get; }

    /// <summary>
    /// The culture for dates, times and numbers shown in the window. English is the language of an
    /// installation whose language was never chosen, so English keeps the computer's own format; so does
    /// the computer's language. Every other language brings its own format.
    /// </summary>
    CultureInfo DisplayCulture { get; }

    ResourceDictionary Resources { get; }
    string this[string key] { get; }

    /// <summary>Another language is shown, or <see cref="Choice"/> is another one.</summary>
    event EventHandler? LanguageChanged;

    /// <param name="code">The code of one of <see cref="Choices"/>.</param>
    void SetLanguage(string code);
}

/// <summary>
/// Updates the application's merged resources on the UI thread, persists runtime language changes, and sets
/// the culture the window formats dates, times and numbers with.
/// </summary>
public sealed class LocalizationService : ILocalizationService, IDisposable
{
    /// <summary>The choice, and what the settings keep for it, to show the computer's language when Jo3ba has it, else English.</summary>
    public const string ComputersLanguage = "system";

    private readonly AppSettings _settings;
    private readonly SettingsService? _settingsService;
    private readonly ILoggerService _logger;
    private readonly CultureInfo _systemCulture = (CultureInfo)CultureInfo.CurrentCulture.Clone();
    private readonly CultureInfo _systemLanguage = CultureInfo.CurrentUICulture;
    private IReadOnlyDictionary<string, string> _strings;
    private InterfaceLanguage _language;
    private readonly FollowingCulture? _threadCulture;
    private bool _disposed;

    public IReadOnlyList<InterfaceLanguage> AvailableLanguages { get; } =
    [
        new("en", "English"),
        new("en-US", "English (United States)"),
        new("ar", "العربية (Arabic)", true),
        new("es", "Español"),
        new("fr", "Français"),
        new("de", "Deutsch"),
        new("nl", "Nederlands"),
        new("ru", "Русский"),
        new("tr", "Türkçe"),
        new("vi", "Tiếng Việt"),
        new("ta", "தமிழ்"),
        new("ja", "日本語"),
        new("ko", "한국어"),
        new("zh-Hans", "简体中文"),
        new("zh-Hant", "繁體中文")
    ];

    public IReadOnlyList<InterfaceLanguage> Choices { get; }
    public InterfaceLanguage Choice { get; private set; }

    private static readonly Lazy<IReadOnlyDictionary<string, string>> EnglishTexts = new(() => LoadCatalog("en"));

    /// <summary>The English catalog, which every other language falls back to.</summary>
    internal static IReadOnlyDictionary<string, string> English => EnglishTexts.Value;

    /// <summary>The codes of <see cref="AvailableLanguages"/>.</summary>
    internal static readonly string[] Codes = ["en", "en-US", "ar", "es", "fr", "de", "nl", "ru", "tr", "vi", "ta", "ja", "ko", "zh-Hans", "zh-Hant"];

    public LocalizationService(AppSettings settings, ILoggerService logger, SettingsService? settingsService = null)
    {
        _settings = settings;
        _logger = logger;
        _settingsService = settingsService;
        Choices = [new(ComputersLanguage, Loc.T("General.ComputersLanguage")), .. AvailableLanguages];
        Choice = ResolveChoice(settings.Language);
        _language = LanguageOf(Choice);
        _strings = _language.Code == "en" ? English : LoadCatalog(_language.Code);
        ApplyResources();
        // Bindings, controls and view models on the UI thread format with CultureInfo.CurrentCulture, so the window
        // reads it from there. Parsing, storing, logging and the arguments of tools name their culture themselves and
        // are not touched. Without an application (unit tests) no thread is changed
        if (global::Avalonia.Application.Current != null)
            CultureInfo.CurrentCulture = _threadCulture = new FollowingCulture(() => DisplayCulture);
        if (!string.Equals(_settings.Language, Choice.Code, StringComparison.Ordinal))
            _settings.Language = Choice.Code;

        _logger.LogInformation("Interface language initialized: Language={Language}, RTL={IsRightToLeft}, Choice={Choice}, ComputersLanguage={ComputersLanguage}",
            _language.Code, _language.IsRightToLeft, Choice.Code, _systemLanguage.Name);

        _settings.PropertyChanged += OnSettingsPropertyChanged;
    }

    public string CurrentLanguage => _language.Code;
    public bool IsRightToLeft => _language.IsRightToLeft;
    public FlowDirection CurrentFlowDirection => IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <inheritdoc />
    public CultureInfo DisplayCulture { get; private set; } = CultureInfo.CurrentCulture;

    public ResourceDictionary Resources { get; } = new();
    public string this[string key] => Resolve(key, _strings, English);
    public event EventHandler? LanguageChanged;

    public void SetLanguage(string code)
    {
        if (global::Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetLanguage(code));
            return;
        }

        ApplyLanguageCore(code, persist: true);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _settings.PropertyChanged -= OnSettingsPropertyChanged;
        if (ReferenceEquals(CultureInfo.CurrentCulture, _threadCulture))
            CultureInfo.CurrentCulture = _systemCulture;
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(AppSettings.Language) or null or ""))
            return;

        var target = _settings.Language;
        if (string.Equals(target, Choice.Code, StringComparison.OrdinalIgnoreCase))
            return;

        if (global::Avalonia.Application.Current != null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ApplyLanguageCore(target, persist: false));
        }
        else
        {
            ApplyLanguageCore(target, persist: false);
        }
    }

    private void ApplyLanguageCore(string? code, bool persist)
    {
        var choice = ResolveChoice(code);
        var next = LanguageOf(choice);
        var previous = CurrentLanguage;
        var previousChoice = Choice.Code;
        Choice = choice;
        if (previous != next.Code)
        {
            _strings = next.Code == "en" ? English : LoadCatalog(next.Code);
            _language = next;
            ApplyResources();
        }

        if (!string.Equals(_settings.Language, choice.Code, StringComparison.Ordinal))
            _settings.Language = choice.Code;

        if (previous == next.Code && previousChoice == choice.Code)
            return;

        if (persist)
            _settingsService?.SaveSettings();

        _logger.LogInformation("Interface language changed from {PreviousLanguage} to {Language}, Choice={Choice}", previous, next.Code, choice.Code);
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private InterfaceLanguage ResolveChoice(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return AvailableLanguages[0];

        var match = Choices.FirstOrDefault(l => string.Equals(l.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match != null)
            return match;

        _logger.LogWarning("Unknown interface language '{Code}'; falling back to 'en'", code);
        return AvailableLanguages[0];
    }

    private InterfaceLanguage LanguageOf(InterfaceLanguage choice) => choice.Code != ComputersLanguage
        ? choice
        : AvailableLanguages.FirstOrDefault(l => l.Code == CodeOf(_systemLanguage)) ?? AvailableLanguages[0];

    /// <summary>
    /// The code a catalog has for the language of <paramref name="culture"/>. Chinese has two, by the script: a computer
    /// can name it ("zh-Hant-TW") or only the region ("zh-TW"), and Taiwan, Hong Kong and Macao write the traditional one.
    /// </summary>
    internal static string CodeOf(CultureInfo culture)
    {
        if (culture.TwoLetterISOLanguageName == "en")
            return culture.Name.Split('-').Contains("US", StringComparer.OrdinalIgnoreCase) ? "en-US" : "en";
        if (culture.TwoLetterISOLanguageName != "zh")
            return culture.TwoLetterISOLanguageName;
        var parts = culture.Name.Split('-');
        return !parts.Contains("Hans") && parts.Any(part => part is "Hant" or "TW" or "HK" or "MO") ? "zh-Hant" : "zh-Hans";
    }

    /// <summary>
    /// The culture for dates, times and numbers in the window for <paramref name="code"/>: the computer's own
    /// (<paramref name="systemCulture"/>) for English, the default, and for the computer's language; otherwise
    /// the language's, without a region.
    /// </summary>
    internal static CultureInfo DisplayCultureFor(string code, CultureInfo systemCulture, CultureInfo uiCulture) =>
        code == "en"
        || string.Equals(code, CodeOf(systemCulture), StringComparison.OrdinalIgnoreCase)
        || string.Equals(code, CodeOf(uiCulture), StringComparison.OrdinalIgnoreCase)
            ? systemCulture
            : CultureInfo.GetCultureInfo(code);

    /// <summary>
    /// The fonts for a language whose characters are drawn differently from country to country, best first; none for the
    /// others. Left alone, the system picks one without knowing the language: Simplified Chinese came out in a
    /// Traditional font, with its commas in the middle of the line.
    /// </summary>
    internal static IReadOnlyList<string> FontsFor(string code) => code switch
    {
        "zh-Hans" => ["Microsoft YaHei UI", "Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC", "Noto Sans SC", "Source Han Sans SC", "WenQuanYi Micro Hei"],
        "zh-Hant" => ["Microsoft JhengHei UI", "Microsoft JhengHei", "PingFang TC", "Noto Sans CJK TC", "Noto Sans TC", "Source Han Sans TC"],
        "ja" => ["Yu Gothic UI", "Meiryo UI", "Hiragino Sans", "Noto Sans CJK JP", "Noto Sans JP", "Source Han Sans JP"],
        "ko" => ["Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Noto Sans KR", "Source Han Sans KR"],
        _ => []
    };

    /// <summary>
    /// The first of <paramref name="fonts"/> the computer has, or null. It is loaded here on purpose: for a character the
    /// theme's font lacks, Avalonia looks only in fonts that were loaded before, and passes over one that is only named.
    /// </summary>
    private string? LoadFirstFont(IReadOnlyList<string> fonts)
    {
        // Without an application (unit tests) there are no fonts
        if (fonts.Count == 0 || global::Avalonia.Application.Current == null)
            return null;

        var font = fonts.FirstOrDefault(name =>
            FontManager.Current.SystemFonts.TryGetGlyphTypeface(name, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, out _));
        _logger.LogInformation("Interface font for {Language}: {Font}", CurrentLanguage, font ?? "none of the known ones, the system chooses");
        return font;
    }

    private void ApplyResources()
    {
        DisplayCulture = DisplayCultureFor(CurrentLanguage, _systemCulture, _systemLanguage);

        // Build off-tree so one switch doesn't invalidate the entire UI once per key.
        var catalog = new ResourceDictionary { ["Loc.FlowDirection"] = CurrentFlowDirection };
        if (LoadFirstFont(FontsFor(CurrentLanguage)) is { } font)
            catalog["ContentControlThemeFontFamily"] = new FontFamily("fonts:Inter#Inter, " + font);
        foreach (var key in English.Keys)
            catalog["Loc." + key] = this[key];

        if (Resources.MergedDictionaries.Count == 0)
            Resources.MergedDictionaries.Add(catalog);
        else
            Resources.MergedDictionaries[0] = catalog;
    }

    internal static string Resolve(string key, IReadOnlyDictionary<string, string> strings,
        IReadOnlyDictionary<string, string> english) =>
        strings.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value : english.GetValueOrDefault(key, key);

    /// <summary>
    /// The texts of a language whose keys fit <paramref name="isWanted"/>. The others are not made, which matters for a
    /// language that is not shown: a whole catalog is more than a megabyte.
    /// </summary>
    internal static List<(string Key, string Text)> ReadCatalog(string code, Func<string, bool> isWanted)
    {
        using var stream = OpenCatalog(code);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        var reader = new Utf8JsonReader(bytes);
        var texts = new List<(string, string)>();
        while (reader.Read())
        {
            if (reader.TokenType != JsonTokenType.PropertyName)
                continue;
            var key = reader.GetString()!;
            reader.Read();
            if (isWanted(key))
                texts.Add((key, reader.GetString()!));
        }

        return texts;
    }

    private static Stream OpenCatalog(string code) =>
        typeof(LocalizationService).Assembly.GetManifestResourceStream($"MakeItOffline.Avalonia.Localization.{code}.json")
        ?? throw new InvalidOperationException($"Missing interface language resource '{code}'.");

    internal static IReadOnlyDictionary<string, string> LoadCatalog(string code)
    {
        using var stream = OpenCatalog(code);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
               ?? throw new InvalidOperationException($"Empty interface language resource '{code}'.");
    }
}
