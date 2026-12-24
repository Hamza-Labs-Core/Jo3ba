using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Interface text for code: view models, dialogs and notices read their words here, in the language the
/// user chose. Views use <c>{DynamicResource Loc.Key}</c> instead. Until the app hands over its
/// <see cref="ILocalizationService"/> (tests, design time) the English catalog is used.
/// </summary>
public static class Loc
{
    private static ILocalizationService? _service;

    /// <summary>How a text was made, so that it can be made again in another language; kept while the text is in use.</summary>
    private static readonly ConditionalWeakTable<string, Recipe> Recipes = new();

    /// <param name="Key">The key of the catalog, or null for a text put together from <paramref name="Pattern"/>.</param>
    private sealed record Recipe(string? Key, string? Pattern, object?[]? Args);

    /// <summary>
    /// Uses <paramref name="service"/> for every later lookup; null goes back to English. When its language
    /// changes, everything the windows show follows (<see cref="ShownText"/>).
    /// </summary>
    public static void Use(ILocalizationService? service)
    {
        if (_service != null)
            _service.LanguageChanged -= OnLanguageChanged;
        _service = service;
        if (service == null)
            return;
        service.LanguageChanged += OnLanguageChanged;
        // Texts made before the app knew its language
        ShownText.Refresh();
    }

    private static void OnLanguageChanged(object? sender, EventArgs e) => ShownText.Refresh();

    /// <summary>The text for <paramref name="key"/> in the current language, or the key itself when unknown.</summary>
    public static string T(string key)
    {
        var text = _service?[key] ?? LocalizationService.English.GetValueOrDefault(key, key);
        // The key itself comes back for an unknown key; it is not a text of the catalog
        return ReferenceEquals(text, key) || Recipes.TryGetValue(text, out _) ? text : Remember(text, new Recipe(key, null, null));
    }

    /// <summary>
    /// The name of a value in the current language, from the catalog text "Type.Value". A value without one keeps its
    /// name in the code; <c>LocalizationCoverageTests</c> lists the types that have them.
    /// </summary>
    public static string Name(Enum value)
    {
        var key = $"{value.GetType().Name}.{value}";
        return LocalizationService.English.ContainsKey(key) ? T(key) : value.ToString();
    }

    /// <summary>
    /// A text put together from other texts, like <c>Loc.Text($"{Loc.T(key)} · {name}")</c>: unlike a plain
    /// interpolated string it follows the interface language when a view model stores it.
    /// </summary>
    public static string Text(FormattableString text)
    {
        var args = text.GetArguments();
        return Remember(string.Format(Culture, text.Format, Translated(args)), new Recipe(null, text.Format, args));
    }

    /// <summary>
    /// The text for <paramref name="key"/> for what is kept: English, with the numbers of no country, whatever the
    /// interface language is. A window shows it with <see cref="Shown"/>, so the key needs a place in <see cref="SavedTexts"/>.
    /// </summary>
    public static string Saved(string key, params object?[] args) => InEnglish(new Recipe(key, null, args));

    /// <summary><paramref name="text"/> as it is kept (see <see cref="Saved"/>) when this class made it, else as it is.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? InEnglish(string? text) =>
        text != null && Recipes.TryGetValue(text, out var recipe) ? InEnglish(recipe) : text;

    private static string InEnglish(Recipe recipe)
    {
        var pattern = recipe.Pattern ?? LocalizationService.English.GetValueOrDefault(recipe.Key!, recipe.Key!);
        return recipe.Args == null
            ? pattern
            : string.Format(new CountForms(CultureInfo.InvariantCulture), pattern, Array.ConvertAll(recipe.Args, arg => arg is string part ? InEnglish(part) : arg));
    }

    /// <summary>
    /// What a window shows for a text of a service: a state, a result or an error that is saved, compared or logged
    /// in English (<see cref="SavedTexts"/>) in the interface language, and anything else, like the words of
    /// yt-dlp or a title, as it is.
    /// </summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? Shown(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return text;
        return Again(text) ?? SavedTexts.Translate(text) ?? text;
    }

    /// <summary>What a window shows for an error that is mostly the text of yt-dlp: only a whole sentence of ours in it is translated.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? ShownError(string? text) =>
        string.IsNullOrWhiteSpace(text) ? text : Again(text) ?? SavedTexts.Translate(text, SavedTexts.Inside.Error) ?? text;

    /// <summary>
    /// <paramref name="args"/> with the sentences of a service among them in the interface language, so that
    /// "Could not save: {0}" reads the same language to its end. What a title could be, like "Paused" or "10 videos", is
    /// left alone (<see cref="SavedTexts"/>).
    /// </summary>
    private static object?[] Translated(object?[] args) => _service is null or { CurrentLanguage: "en" }
        ? args
        : Array.ConvertAll(args, arg => arg is string text && text.Contains(' ') && !Recipes.TryGetValue(text, out _)
            ? SavedTexts.Translate(text, SavedTexts.Inside.Text) ?? text
            : arg);

    /// <summary><paramref name="parts"/> one after the other, following the interface language.</summary>
    public static string Together(params string?[] parts) => Join(string.Empty, parts);

    /// <summary><paramref name="parts"/> with <paramref name="separator"/> between them, following the interface language.</summary>
    public static string Join(string separator, IEnumerable<string?> parts)
    {
        // The separator is a part too: it can be a word, like " and "
        var args = parts.Cast<object?>().Prepend(separator).ToArray();
        var pattern = string.Join("{0}", Enumerable.Range(1, args.Length - 1).Select(i => $"{{{i}}}"));
        return Remember(string.Format(Culture, pattern, Translated(args)), new Recipe(null, pattern, args));
    }

    /// <summary>
    /// <paramref name="text"/> in the language of now, when this class made it; otherwise null. Texts are known by
    /// their object, not their words: a title that happens to read "New" is not one of ours.
    /// </summary>
    internal static string? Again(string text)
    {
        if (!Recipes.TryGetValue(text, out var recipe))
            return null;
        if (recipe.Args == null)
            return T(recipe.Key!);

        var args = Array.ConvertAll(recipe.Args, arg => arg is string part ? Again(part) ?? part : arg);
        return recipe.Key != null
            ? F(recipe.Key, args)
            : Remember(string.Format(Culture, recipe.Pattern!, Translated(args)), new Recipe(null, recipe.Pattern, args));
    }

    private static string Remember(string text, Recipe recipe)
    {
        // The empty text is one object for the whole program
        if (text.Length > 0)
            Recipes.TryAdd(text, recipe);
        return text;
    }

    /// <summary>
    /// The culture for dates, times and numbers shown in the window (<see cref="ILocalizationService.DisplayCulture"/>):
    /// text built on any thread uses it, so a number in a sentence reads like one in a view.
    /// </summary>
    public static CultureInfo Culture => _service?.DisplayCulture ?? CultureInfo.CurrentCulture;

    /// <summary>
    /// Lets a translation word a number's noun: <c>{0:one|two|# few|# many|# hundreds}</c>, where # is the number.
    /// Arabic counts 1, 2, 3-10, 11-99 and 100 each in their own way (the forms of CLDR; 0 reads like 3-10). The
    /// last form can be left out when it is the same as the one before. Russian has three forms, <c>{0:# one|# few|# many}</c>:
    /// 1, 21, 31...; 2-4, 22-24... and fractions; and all others.
    /// </summary>
    private sealed class CountForms(CultureInfo culture, bool isRussian = false) : IFormatProvider, ICustomFormatter
    {
        public static CountForms Current => new(Culture, _service?.CurrentLanguage == "ru");

        public object? GetFormat(Type? type) => type == typeof(ICustomFormatter) ? this : culture.GetFormat(type);

        public string Format(string? format, object? arg, IFormatProvider? provider)
        {
            if (format?.Contains('|') != true)
                return arg is IFormattable value ? value.ToString(format, culture) : arg?.ToString() ?? string.Empty;

            var number = arg is IFormattable count ? count.ToString("#,0.##", culture) : arg?.ToString() ?? string.Empty;
            var forms = format.Split('|');
            // A number that was formatted before it came here is read back
            var isNumber = decimal.TryParse(number, NumberStyles.Number, culture, out var n);
            var known = isNumber && n == decimal.Truncate(n);
            var form = isRussian ? RussianForm(isNumber, n)
                : !known ? 3
                : n == 1 ? 0
                : n == 2 ? 1
                : n == 0 || n % 100 is >= 3 and <= 10 ? 2
                : n % 100 >= 11 ? 3
                : 4;
            return forms[Math.Min(form, forms.Length - 1)].Replace("#", number);
        }

        private static int RussianForm(bool isNumber, decimal n) =>
            !isNumber ? 2
            : n != decimal.Truncate(n) ? 1
            : n % 100 is >= 11 and <= 14 ? 2
            : (n % 10) switch { 1 => 0, >= 2 and <= 4 => 1, _ => 2 };
    }

    /// <summary>
    /// The text for <paramref name="key"/> with <paramref name="args"/> put in its {0}, {1}... places.
    /// A translation whose places don't match falls back to the English text rather than failing.
    /// </summary>
    public static string F(string key, params object?[] args)
    {
        try
        {
            return Remember(string.Format(CountForms.Current, T(key), Translated(args)), new Recipe(key, null, args));
        }
        catch (FormatException)
        {
            var english = LocalizationService.English.GetValueOrDefault(key, key);
            try
            {
                return Remember(string.Format(Culture, english, args), new Recipe(key, null, args));
            }
            catch (FormatException)
            {
                return english;
            }
        }
    }
}
