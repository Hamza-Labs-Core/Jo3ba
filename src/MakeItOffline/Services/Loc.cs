using System;
using System.Collections.Generic;
using System.Globalization;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Interface text for code: view models, dialogs and notices read their words here, in the language the
/// user chose. Views use <c>{DynamicResource Loc.Key}</c> instead. Until the app hands over its
/// <see cref="ILocalizationService"/> (tests, design time) the English catalog is used.
/// </summary>
public static class Loc
{
    private static readonly Lazy<IReadOnlyDictionary<string, string>> English =
        new(() => LocalizationService.LoadCatalog("en"));

    private static ILocalizationService? _service;

    /// <summary>Uses <paramref name="service"/> for every later lookup; null goes back to English.</summary>
    public static void Use(ILocalizationService? service) => _service = service;

    /// <summary>The text for <paramref name="key"/> in the current language, or the key itself when unknown.</summary>
    public static string T(string key) =>
        _service?[key] ?? English.Value.GetValueOrDefault(key, key);

    /// <summary>
    /// The culture for dates, times and numbers shown in the window (<see cref="ILocalizationService.DisplayCulture"/>):
    /// text built on any thread uses it, so a number in a sentence reads like one in a view.
    /// </summary>
    public static CultureInfo Culture => _service?.DisplayCulture ?? CultureInfo.CurrentCulture;

    /// <summary>
    /// The text for <paramref name="key"/> with <paramref name="args"/> put in its {0}, {1}... places.
    /// A translation whose places don't match falls back to the English text rather than failing.
    /// </summary>
    public static string F(string key, params object?[] args)
    {
        try
        {
            return string.Format(Culture, T(key), args);
        }
        catch (FormatException)
        {
            var english = English.Value.GetValueOrDefault(key, key);
            try
            {
                return string.Format(Culture, english, args);
            }
            catch (FormatException)
            {
                return english;
            }
        }
    }
}
