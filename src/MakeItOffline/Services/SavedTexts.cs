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
        // Saved with the queue, the videos and the schedules; older versions saved them in the interface language
        "Queue.CheckedOnly", "Queue.Skipped", "Queue.ListSkipped", "Download.ProxyList", "Download.SwitchingTo",
        "Download.EveryProxy", "Download.OnlyProxyFailed", "Download.NoProxyWorked", "Download.LastError", "Download.TemporaryHasFile",
        "Download.ClipNeedsYtDlp", "Subscriptions.NothingToCheckAllSkippedShort", "Schedule.Skipped", "Schedule.Stopped", "Schedule.CustomDownload",
        "CustomDownloads.CannotRun", "CustomDownloads.NothingToRunOn", "CustomDownloads.Queued", "CustomDownloads.AlreadyQueued",
        "CustomDownloads.DontDownloadSkipped", "CustomDownloads.LeftOut", "CustomDownloads.NotStarted", "CustomDownloads.Stopped", "CustomDownloads.ChecksFailed", "CustomDownloads.NeedsName",
        "SettingsValidator.WaitRange", "SettingsValidator.LongestWait", "SettingsValidator.Stall",
        "Queue.CannotAddAList", "Queue.TheDownloadedFileWasNot", "Redownload.",
        "Clips.Splitting", "Clips.NotSplitPartsRemoved", "Clips.SplitProblem", "Clips.NoClipsChosen", "Clips.NoFFmpeg", "Clips.NoFile", "Clips.NoNewFile",
        "Clips.CouldNotMakeFolder", "Clips.ClipIsEmpty", "Clips.StoppedAfter", "Clips.FFmpegExited",
        "Comments.StoppedFailures", "Comments.StoppedBotCheck", "Comments.LeftForNextCheck"];

    /// <summary>Wordings of older versions, which are still in the queue, the videos and the schedules of the user.</summary>
    internal static readonly Dictionary<string, (string Key, string Text)[]> OlderWordings = new()
    {
        ["de"] =
        [
            ("Download.ProxyListEmpty", "Die Proxy-Liste hat keinen nutzbaren Proxy, daher wurde nichts heruntergeladen. Fügen Sie einen unter Einstellungen → Netzwerk hinzu oder schalten Sie den Proxy aus."),
            ("Download.EveryProxyResting", "Alle Proxys der Liste ({0}) pausieren nach einer Sperre oder einer fehlgeschlagenen Verbindung. Versuchen Sie es später erneut."),
            ("Download.ProxyListNoUsableProxy", "Die Proxy-Liste hat keinen nutzbaren Proxy. Fügen Sie einen unter Einstellungen → Netzwerk hinzu oder schalten Sie den Proxy aus."),
            ("Download.EveryProxyRestingNoCount", "Alle Proxys der Liste pausieren nach einer Sperre oder einer fehlgeschlagenen Verbindung. Versuchen Sie es später erneut."),
            ("CustomDownloads.NeedsName", "Geben Sie dem Download einen Namen."),
            ("CustomDownloads.DontDownloadSkipped", "{0} ausgelassen, weil „Nicht laden“ an ist."),
            ("Redownload.OldCopyWaiting", "Die alte Kopie dieses Videos konnte noch nicht zurückgelegt werden: {0}. Schließen Sie das Programm, das sie verwendet, und versuchen Sie es erneut."),
            ("Redownload.OldFileInUse", "Die alte Datei wird gerade verwendet, daher wurde das Video nicht erneut heruntergeladen: {0}. Schließen Sie das Programm, das sie verwendet, und versuchen Sie es erneut."),
            ("Redownload.OldFileBack", "Die alte Datei des Videos ist wieder in der Bibliothek."),
            ("Download.ClipNeedsYtDlp", "{0} kann keinen Teil eines Videos herunterladen. Wählen Sie yt-dlp unter Einstellungen → Tools und Updates, oder laden Sie das ganze Video herunter und schneiden Sie den Clip daraus."),
            ("Download.TemporaryHasFile", "Dieses Video hat bereits eine Datei und wurde deshalb nicht vorübergehend heruntergeladen: {0}. Spielen Sie es in der Bibliothek ab. Wenn die Datei fehlt, laden Sie das Video in der Bibliothek erneut herunter."),
            ("Queue.CheckedOnlyAdded", "Es ist mit seinen Angaben in der Bibliothek, nicht heruntergeladen."),
        ],
        ["fr"] =
        [
            ("Clips.StoppedAfter", "Arrêté après {0} clips sur {1}."),
            ("Clips.Splitting", "Découpage de la vidéo en clips…"),
            ("Clips.NotSplitPartsRemoved", "Pas de découpage en clips : SponsorBlock ou une règle de chapitres a retiré des parties, les horodatages ne correspondent plus"),
            ("Clips.SplitProblem", "La vidéo n’a pas été entièrement découpée en clips : {0}"),
        ],
        ["ar"] =
        [
            ("SettingsValidator.StallMinutesRange", "يُعد التنزيل متوقفًا بعد {0} إلى {1} دقيقة بلا تقدم."),
            ("CustomDownloads.QueuedVideos", "أُضيف {0} من {1} فيديو إلى قائمة الانتظار بـ \"{2}\"."),
            ("Clips.StoppedAfter", "توقف بعد {0} من {1} مقاطع."),
            ("Queue.ListSkippedAfterErrors", "فشل. فشلت {0} من تنزيلات قناته أو قائمة تشغيله، لذلك أُزيلت {1} تنزيلات منتظرة من قائمة الانتظار (ملف التنزيل الشخصي)"),
        ],
    };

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
        // The longest part between the places
        private readonly string _words;
        private readonly List<(int Index, string Format)> _places = [];
        // Made on first use, by any thread. Which place each group of the expression is: several for a place whose words
        // depend on its number.
        private readonly Lazy<(Regex Regex, List<(int Index, string Format, int Form)> Groups)> _expression;

        public Pattern(string key, string text)
        {
            Key = key;
            text = WithoutMarks(text);
            _text = text;
            _expression = new(ToRegex);
            _words = Unescape(Place.Replace(text, "\0").Split('\0').MaxBy(words => words.Length)!);
            foreach (Match place in Place.Matches(text))
                _places.Add((int.Parse(place.Groups[1].Value, CultureInfo.InvariantCulture), place.Groups[2].Value));
        }

        public string Key { get; }

        /// <summary>More words than a title of a video is likely to share: "Paused" and "{0} videos" are not a reason.</summary>
        public bool IsReason => Place.Replace(_text, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(word => word.Any(char.IsLetter)) >= 3
                                || (_text.Contains(": {", StringComparison.Ordinal) && Place.Replace(_text, " ").Trim().Contains(' '));

        public bool HasPlaces => _places.Count > 0;

        /// <summary>The characters that are the same in every sentence made from this text.</summary>
        public int FixedLength => Place.Replace(_text, string.Empty).Length;

        public object?[]? Match(string sentence)
        {
            if (!HasPlaces)
                return sentence == Unescape(_text) ? [] : null;

            // Without its words it cannot be this text, and an expression for each of the texts would take megabytes
            if (!sentence.Contains(_words, StringComparison.Ordinal))
                return null;
            var (regex, groups) = _expression.Value;
            Match match;
            try
            {
                match = regex.Match(sentence);
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }

            if (!match.Success)
                return null;
            var values = new object?[_places.Max(place => place.Index) + 1];
            for (var i = 0; i < groups.Count; i++)
            {
                if (match.Groups[i + 1] is not { Success: true, Value: var value })
                    continue;
                var (index, format, form) = groups[i];
                values[index] = format.Length == 0 ? Size.Of(value) : value.Any(char.IsAsciiDigit) ? Number(value, format) : form + 1m;
            }

            return values;
        }

        private (Regex Regex, List<(int Index, string Format, int Form)> Groups) ToRegex()
        {
            var groups = new List<(int Index, string Format, int Form)>();
            var pattern = new StringBuilder(@"\A");
            var end = 0;
            foreach (Match place in Place.Matches(_text))
            {
                pattern.Append(Regex.Escape(Unescape(_text[end..place.Index]))).Append(PlaceExpression(groups, int.Parse(place.Groups[1].Value, CultureInfo.InvariantCulture), place.Groups[2].Value));
                end = place.Index + place.Length;
            }

            pattern.Append(Regex.Escape(Unescape(_text[end..]))).Append(@"\z");
            return (new Regex(pattern.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)), groups);
        }

        private static string PlaceExpression(List<(int Index, string Format, int Form)> groups, int index, string format)
        {
            if (!format.Contains('|'))
            {
                groups.Add((index, format, 0));
                return format.Length > 0 ? $"({WrittenNumber})" : "(.+?)";
            }

            // "one video|two videos|# videos": the words say the number, or it stands among them
            var forms = format.Split('|').Select((words, form) =>
            {
                groups.Add((index, format, form));
                var around = words.Split('#', 2);
                return around.Length == 1
                    ? $"({Regex.Escape(Unescape(words))})"
                    : $"{Regex.Escape(Unescape(around[0]))}({WrittenNumber}){Regex.Escape(Unescape(around[1]))}";
            });
            return $"(?:{string.Join('|', forms)})";
        }

        private static string Unescape(string text) => text.Replace("{{", "{").Replace("}}", "}");
    }

    // 1,234.5 and how the other languages write it: 1.234,5 with points, thin spaces or the Arabic separators
    private const string WrittenNumber = @"\d+(?:[.,\u066b\u066c\u00a0\u202f'\u2019]\d+)*";

    /// <summary>
    /// The number in <paramref name="written"/>, whatever country wrote it. No text has more than two decimals, so a last
    /// group longer than <paramref name="format"/> has decimals is a group of thousands: "1.234" is 1234 for {0:N0}.
    /// </summary>
    private static decimal Number(string written, string format)
    {
        var decimals = format.Contains('|') ? 0 : format.StartsWith('N') ? int.Parse("0" + format[1..], CultureInfo.InvariantCulture)
            : format.IndexOf('.') is var point and >= 0 ? format.Length - point - 1 : 0;
        var last = written.LastIndexOfAny(['.', ',', '\u066b']);
        var hasDecimals = last >= 0 && written.Length - last - 1 <= decimals;
        var digits = (hasDecimals ? written[..last] : written).Where(char.IsAsciiDigit);
        return decimal.Parse(string.Concat(digits) + (hasDecimals ? "." + written[(last + 1)..] : string.Empty), CultureInfo.InvariantCulture);
    }

    /// <summary>"931.5 GB", which every language writes in its own way, too.</summary>
    private sealed record Size(decimal Number, string Unit) : IFormattable
    {
        private static readonly Regex Written = new(@"\A(\d+)[.,\u066b](\d{1,2}) ([KMGT]?B)\z", RegexOptions.CultureInvariant);

        public static object Of(string text) => Written.Match(text) is { Success: true } size
            ? new Size(decimal.Parse($"{size.Groups[1].Value}.{size.Groups[2].Value}", CultureInfo.InvariantCulture), size.Groups[3].Value)
            : text;

        public string ToString(string? format, IFormatProvider? provider) => Number.ToString("0.0##", provider) + " " + Unit;
        public override string ToString() => ToString(null, CultureInfo.CurrentCulture);
    }

    /// <summary>Without the invisible marks that keep Latin words in an Arabic text in their place; older versions did not write them.</summary>
    private static string WithoutMarks(string text) => text.Replace("\u200e", string.Empty).Replace("\u200f", string.Empty);

    private static readonly string[] Separators = ["\n", ". ", "; "];

    /// <summary>
    /// <paramref name="text"/> in the interface language, or null when nothing in it is one of ours. Several of our
    /// sentences can stand in one text: on lines of their own, one after the other, or behind the title they are about.
    /// </summary>
    public static string? Translate(string text, bool reasonsOnly = false)
    {
        var isLong = text.Length > LongestText;
        if (text.Length > LongestList || (isLong && !text.Contains('\n')) || string.IsNullOrWhiteSpace(text))
            return null;
        if (!isLong && Find(text, reasonsOnly) is { } whole)
            return Sentences(text, whole.Values, reasonsOnly) ?? Loc.F(whole.Key, whole.Values);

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
                shown[i] = Translate(sentence, reasonsOnly) is { } translated ? translated : sentence;
                known |= !ReferenceEquals(shown[i], sentence);
            }

            if (known)
                return Loc.Join(stop == "." ? " " : separator, shown);
            if (isLong)
                return null;
        }

        for (var at = text.IndexOf(": ", StringComparison.Ordinal); at > 0; at = text.IndexOf(": ", at + 2, StringComparison.Ordinal))
        {
            if (Find(text[(at + 2)..], reasonsOnly) is { } reason)
                return Loc.Together(text[..(at + 2)], Loc.F(reason.Key, reason.Values));
        }

        return null;
    }

    /// <summary>
    /// The sentences of <paramref name="text"/>, when each is one of ours: "It cannot use the proxy {0}." also fits that
    /// sentence and all that follow it. Null when the text is one sentence.
    /// </summary>
    private static string? Sentences(string text, object?[] values, bool reasonsOnly)
    {
        if (!values.OfType<string>().Any(value => value.Contains(". ")))
            return null;
        var sentences = text.Split(". ");
        var shown = new string[sentences.Length];
        for (var i = 0; i < sentences.Length; i++)
        {
            if (Find(sentences[i] + (i < sentences.Length - 1 ? "." : string.Empty), reasonsOnly) is not { } found)
                return null;
            shown[i] = Loc.F(found.Key, found.Values);
        }

        return Loc.Join(" ", shown);
    }

    /// <summary>The key and the values of its places for <paramref name="sentence"/>, or null when it is not one of ours.</summary>
    /// <param name="reasonsOnly">
    /// The sentence stands inside another text, where it can also be the title of a video: only what is clearly ours
    /// counts, and only in English, as the services write it.
    /// </param>
    public static (string Key, object?[] Values)? Find(string sentence, bool reasonsOnly = false)
    {
        return Find(English.Value, sentence, reasonsOnly)
               ?? (reasonsOnly ? null : Others.Value.Select(texts => Find(texts, sentence, false)).FirstOrDefault(found => found != null));
    }

    private static (string Key, object?[] Values)? Find(Dictionary<string, List<Pattern>> texts, string sentence, bool reasonsOnly)
    {
        sentence = WithoutMarks(sentence);
        foreach (var start in new[] { FirstWord(sentence), string.Empty })
        {
            foreach (var pattern in texts.GetValueOrDefault(start) ?? [])
            {
                if ((!reasonsOnly || pattern.IsReason) && pattern.Match(sentence) is { } values)
                    return (pattern.Key, values);
            }
        }

        return null;
    }

    private static Dictionary<string, List<Pattern>> Read(string code) =>
        LocalizationService.ReadCatalog(code, key => Prefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal)))
            .Concat(OlderWordings.GetValueOrDefault(code) ?? [])
            .Select(text => (Value: WithoutMarks(text.Text), Pattern: new Pattern(text.Key, text.Text)))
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
