using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Finds the catalog text a sentence was made from. The services write what they save, compare, log or hand on (the
/// state of a download, an error, the result of a schedule) in English, so that it stays the same whatever the
/// language is; a window shows it with <see cref="Loc.Shown"/>, which looks it up here by its English words. Data
/// written by older versions, also in another language, is found the same way. The texts are the ones of the
/// catalog whose key starts with one of <see cref="Prefixes"/>.
/// </summary>
internal static class SavedTexts
{
    private static readonly string[] Prefixes = ["Saved.",
        // Made by the services in the interface language and saved with the queue and the schedules
        "Queue.CheckedOnly", "Queue.Skipped", "Queue.ListSkipped", "Download.ProxyList", "Download.SwitchingTo",
        "Download.EveryProxy", "Download.OnlyProxyFailed", "Download.NoProxyWorked", "Download.LastError", "Download.TemporaryHasFile",
        "Download.ClipNeedsYtDlp", "Subscriptions.NothingToCheck"];

    // Longer than any of ours, e.g. the output of a tool; only its lines are looked at
    private const int LongestText = 2000;
    private const int LongestList = 100_000;

    private static readonly Regex Place = new(@"\{(\d+)(?::([^}]*))?\}", RegexOptions.CultureInvariant);

    private static readonly Lazy<Dictionary<string, List<Pattern>>> English = new(() => Read("en"));
    private static readonly Lazy<Dictionary<string, List<Pattern>>[]> Others =
        new(() => LocalizationService.Codes.Where(code => code != "en").Select(Read).ToArray());

    /// <summary>A text of the catalog, and how to read its places back out of a finished sentence.</summary>
    private sealed class Pattern
    {
        private readonly string _text;
        private Regex? _regex;
        private readonly List<(int Index, string Format)> _places = [];

        public Pattern(string key, string text)
        {
            Key = key;
            _text = text;
            foreach (Match place in Place.Matches(text))
                _places.Add((int.Parse(place.Groups[1].Value, CultureInfo.InvariantCulture), place.Groups[2].Value));
        }

        public string Key { get; }
        public bool HasPlaces => _places.Count > 0;
        public bool HasCountForms => _places.Any(place => place.Format.Contains('|'));

        /// <summary>The characters that are the same in every sentence made from this text.</summary>
        public int FixedLength => Place.Replace(_text, string.Empty).Length;

        public object?[]? Match(string sentence)
        {
            if (!HasPlaces)
                return sentence == Unescape(_text) ? [] : null;

            Match match;
            try
            {
                match = (_regex ??= ToRegex()).Match(sentence);
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }

            if (!match.Success)
                return null;
            var values = new object?[_places.Max(place => place.Index) + 1];
            for (var i = 0; i < _places.Count; i++)
            {
                var value = match.Groups[i + 1].Value;
                // {0:N1} is a number, which every language writes in its own way
                values[_places[i].Index] = _places[i].Format.Length > 0
                    && decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) ? number : value;
            }

            return values;
        }

        private Regex ToRegex()
        {
            var pattern = new StringBuilder(@"\A");
            var end = 0;
            foreach (Match place in Place.Matches(_text))
            {
                pattern.Append(Regex.Escape(Unescape(_text[end..place.Index]))).Append(place.Groups[2].Length > 0 ? @"([\d.,]+)" : "(.+?)");
                end = place.Index + place.Length;
            }

            pattern.Append(Regex.Escape(Unescape(_text[end..]))).Append(@"\z");
            return new Regex(pattern.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
        }

        private static string Unescape(string text) => text.Replace("{{", "{").Replace("}}", "}");
    }

    private static readonly string[] Separators = ["\n", ". ", "; "];

    /// <summary>
    /// <paramref name="text"/> in the interface language, or null when nothing in it is one of ours. Several of our
    /// sentences can stand in one text: on lines of their own, one after the other, or behind the title they are about.
    /// </summary>
    public static string? Translate(string text, bool everyLanguage)
    {
        var isLong = text.Length > LongestText;
        if (text.Length > LongestList || (isLong && !text.Contains('\n')) || string.IsNullOrWhiteSpace(text))
            return null;
        if (!isLong && Find(text, everyLanguage) is { } whole)
            return Loc.F(whole.Key, whole.Values);

        foreach (var separator in Separators)
        {
            if (!text.Contains(separator))
                continue;
            // The full stop belongs to the sentence before it
            var stop = separator[..^1];
            var sentences = text.Split(separator);
            var shown = new string[sentences.Length];
            var known = false;
            for (var i = 0; i < sentences.Length; i++)
            {
                var end = i == sentences.Length - 1 ? string.Empty : stop == "." ? stop : string.Empty;
                var sentence = sentences[i].TrimEnd('\r') + end;
                shown[i] = Translate(sentence, everyLanguage) is { } translated ? translated : sentence;
                known |= !ReferenceEquals(shown[i], sentence);
            }

            if (known)
                return Loc.Join(stop == "." ? " " : separator, shown);
            if (isLong)
                return null;
        }

        for (var at = text.IndexOf(": ", StringComparison.Ordinal); at > 0; at = text.IndexOf(": ", at + 2, StringComparison.Ordinal))
        {
            if (Find(text[(at + 2)..], everyLanguage) is { } reason)
                return Loc.Together(text[..(at + 2)], Loc.F(reason.Key, reason.Values));
        }

        return null;
    }

    /// <summary>The key and the values of its places for <paramref name="sentence"/>, or null when it is not one of ours.</summary>
    /// <param name="everyLanguage">Also look for sentences that were saved in another language than English.</param>
    public static (string Key, object?[] Values)? Find(string sentence, bool everyLanguage)
    {
        return Find(English.Value, sentence)
               ?? (everyLanguage ? Others.Value.Select(texts => Find(texts, sentence)).FirstOrDefault(found => found != null) : null);
    }

    private static (string Key, object?[] Values)? Find(Dictionary<string, List<Pattern>> texts, string sentence)
    {
        foreach (var start in new[] { FirstWord(sentence), string.Empty })
        {
            foreach (var pattern in texts.GetValueOrDefault(start) ?? [])
            {
                if (pattern.Match(sentence) is { } values)
                    return (pattern.Key, values);
            }
        }

        return null;
    }

    private static Dictionary<string, List<Pattern>> Read(string code) =>
        LocalizationService.LoadCatalog(code)
            .Where(pair => Prefixes.Any(prefix => pair.Key.StartsWith(prefix, StringComparison.Ordinal)))
            .Select(pair => (pair.Value, Pattern: new Pattern(pair.Key, pair.Value)))
            // "three videos" cannot be read back into a number
            .Where(text => !text.Pattern.HasCountForms)
            // The text that says the most comes first: "Failed: {0}" also fits "Failed: no space on {0}"
            .OrderByDescending(text => text.Pattern.FixedLength)
            .GroupBy(text => FirstWord(text.Value), text => text.Pattern)
            .ToDictionary(group => group.Key, group => group.ToList());

    /// <summary>The first word, by which the texts are kept; empty when a place is a part of it.</summary>
    private static string FirstWord(string text)
    {
        var end = text.IndexOfAny([' ', '\n']);
        var word = end < 0 ? text : text[..end];
        return word.Contains('{') ? string.Empty : word;
    }
}
