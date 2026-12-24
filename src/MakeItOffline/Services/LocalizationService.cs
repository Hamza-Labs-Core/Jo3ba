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
    event EventHandler? LanguageChanged;
    void SetLanguage(string code);
}

/// <summary>
/// Updates the application's merged resources on the UI thread, persists runtime language changes, and sets
/// the culture the window formats dates, times and numbers with.
/// </summary>
public sealed class LocalizationService : ILocalizationService, IDisposable
{
    private readonly AppSettings _settings;
    private readonly SettingsService? _settingsService;
    private readonly ILoggerService _logger;
    private readonly CultureInfo _systemCulture = (CultureInfo)CultureInfo.CurrentCulture.Clone();
    private IReadOnlyDictionary<string, string> _strings;
    private InterfaceLanguage _language;
    private readonly FollowingCulture? _threadCulture;
    private bool _disposed;

    public IReadOnlyList<InterfaceLanguage> AvailableLanguages { get; } =
    [
        new("en", "English"),
        new("ar", "العربية (Arabic)", true),
        new("es", "Español"),
        new("fr", "Français"),
        new("de", "Deutsch")
    ];

    private static readonly Lazy<IReadOnlyDictionary<string, string>> EnglishTexts = new(() => LoadCatalog("en"));

    /// <summary>The English catalog, which every other language falls back to.</summary>
    internal static IReadOnlyDictionary<string, string> English => EnglishTexts.Value;

    /// <summary>The codes of <see cref="AvailableLanguages"/>.</summary>
    internal static readonly string[] Codes = ["en", "ar", "es", "fr", "de"];

    public LocalizationService(AppSettings settings, ILoggerService logger, SettingsService? settingsService = null)
    {
        _settings = settings;
        _logger = logger;
        _settingsService = settingsService;
        _language = ResolveLanguage(settings.Language, logUnknown: true);
        _strings = _language.Code == "en" ? English : LoadCatalog(_language.Code);
        ApplyResources();
        // Bindings, controls and view models on the UI thread format with CultureInfo.CurrentCulture, so the window
        // reads it from there. Parsing, storing, logging and the arguments of tools name their culture themselves and
        // are not touched. Without an application (unit tests) no thread is changed
        if (global::Avalonia.Application.Current != null)
            CultureInfo.CurrentCulture = _threadCulture = new FollowingCulture(() => DisplayCulture);
        if (!string.Equals(_settings.Language, _language.Code, StringComparison.Ordinal))
            _settings.Language = _language.Code;

        _logger.LogInformation("Interface language initialized: Language={Language}, RTL={IsRightToLeft}",
            _language.Code, _language.IsRightToLeft);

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
        if (string.Equals(target, CurrentLanguage, StringComparison.OrdinalIgnoreCase))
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
        var next = ResolveLanguage(code, logUnknown: true);
        var previous = CurrentLanguage;
        if (previous != next.Code)
        {
            _strings = next.Code == "en" ? English : LoadCatalog(next.Code);
            _language = next;
            ApplyResources();
        }

        if (!string.Equals(_settings.Language, next.Code, StringComparison.Ordinal))
            _settings.Language = next.Code;

        if (previous == next.Code)
            return;

        if (persist)
            _settingsService?.SaveSettings();

        _logger.LogInformation("Interface language changed from {PreviousLanguage} to {Language}", previous, next.Code);
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private InterfaceLanguage ResolveLanguage(string? code, bool logUnknown)
    {
        if (string.IsNullOrWhiteSpace(code))
            return AvailableLanguages[0];

        var match = AvailableLanguages.FirstOrDefault(l => string.Equals(l.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match != null)
            return match;

        if (logUnknown)
            _logger.LogWarning("Unknown interface language '{Code}'; falling back to 'en'", code);
        return AvailableLanguages[0];
    }

    /// <summary>
    /// The culture for dates, times and numbers in the window for <paramref name="code"/>: the computer's own
    /// (<paramref name="systemCulture"/>) for English, the default, and for the computer's language; otherwise
    /// the language's, without a region.
    /// </summary>
    internal static CultureInfo DisplayCultureFor(string code, CultureInfo systemCulture, CultureInfo uiCulture) =>
        code == "en"
        || string.Equals(code, systemCulture.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(code, uiCulture.TwoLetterISOLanguageName, StringComparison.OrdinalIgnoreCase)
            ? systemCulture
            : CultureInfo.GetCultureInfo(code);

    private void ApplyResources()
    {
        DisplayCulture = DisplayCultureFor(CurrentLanguage, _systemCulture, CultureInfo.CurrentUICulture);

        // Build off-tree so one switch doesn't invalidate the entire UI once per key.
        var catalog = new ResourceDictionary { ["Loc.FlowDirection"] = CurrentFlowDirection };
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
