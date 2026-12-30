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
        "Download.ClipNeedsYtDlp", "Subscriptions.NothingToCheckAllSkippedShort", "Schedule.SkippedBusy", "Schedule.FolderVideos", "Schedule.OnlyFolderVideos", "Schedule.Stopped", "Schedule.CustomDownload",
        "CustomDownloads.CannotRun", "CustomDownloads.NothingToRunOn", "CustomDownloads.Queued", "CustomDownloads.AlreadyQueued",
        "CustomDownloads.DontDownloadSkipped", "CustomDownloads.LeftOut", "CustomDownloads.NotStarted", "CustomDownloads.Stopped", "CustomDownloads.ChecksFailed", "CustomDownloads.NeedsName",
        "SettingsValidator.WaitRange", "SettingsValidator.LongestWait", "SettingsValidator.Stall",
        "Queue.CannotAddAList", "Queue.TheDownloadedFileWasNot", "Queue.TheVideoIsNotInTheLibrary", "Redownload.",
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
            ("CustomDownloads.DontDownloadSkipped", "{0:N0} ausgelassen, weil „Nicht laden“ an ist."),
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
            ("CustomDownloads.QueuedVideos", "أُضيف {0:N0} من {1:N0} فيديو إلى قائمة الانتظار بـ \"{2}\"."),
            ("Clips.StoppedAfter", "توقف بعد {0} من {1} مقاطع."),
            ("Queue.ListSkippedAfterErrors", "فشل. فشلت {0} من تنزيلات قناته أو قائمة تشغيله، لذلك أُزيلت {1} تنزيلات منتظرة من قائمة الانتظار (ملف التنزيل الشخصي)"),
        ],
    };

    /// <summary>
    /// The places that hold a result or a reason of ours, never a title or an error: they are read like a text of their
    /// own. An older version can have saved the words around it in the interface language.
    /// </summary>
    private static readonly Dictionary<string, int[]> Results = new()
    {
        ["Saved.StoppedAtLimit"] = [0],
        ["Download.LastError"] = [0],
        ["Saved.Failed2"] = [0],
        ["Schedule.CustomDownloadRemoved"] = [0],
        ["Schedule.CustomDownloadNotRun"] = [1],
        ["Schedule.FolderVideos"] = [0],
        ["Saved.CheckedOf"] = [2],
    };

    /// <summary>The places that hold an error, which is mostly the text of yt-dlp (<see cref="Inside.Error"/>).</summary>
    private static readonly Dictionary<string, int[]> Errors = new()
    {
        ["Download.LastError"] = [1],
        ["Saved.Failed2"] = [2],
        ["Saved.CheckFailed"] = [0],
        ["Saved.LastError"] = [0],
        ["Saved.CompletedWithWarnings"] = [0],
        ["CustomDownloads.ChecksFailed"] = [1],
        ["Clips.SplitProblem"] = [0],
    };

    /// <summary>
    /// The texts that go on behind a whole result: "{0}; 2 failed (…)". They are looked for first, the last one written
    /// first, because the result in front also fits a text that ends with a place: "Checked 38 of 40: …".
    /// </summary>
    private static readonly string[] BehindAResult = ["Saved.StoppedAtLimit", "Download.LastError", "Saved.Failed2"];

    /// <summary>Where a text stands, which decides what in it counts as one of ours.</summary>
    internal enum Inside
    {
        /// <summary>On its own, or where only our own text goes: every text of ours, in every language.</summary>
        Nothing,

        /// <summary>In an error, mostly the text of yt-dlp: only what is clearly ours, in every language.</summary>
        Error,

        /// <summary>In a text of the window, where it can be a title: only what is clearly ours, in English, as the services write it.</summary>
        Text
    }

    // Longer than any of ours, e.g. the output of a tool; only its lines are looked at
    private const int LongestText = 2000;
    private const int LongestList = 100_000;

    private static readonly Regex Place = new(@"\{(\d+)(?::([^}]*))?\}", RegexOptions.CultureInvariant);

    // More sentences than any result has
    private const int MostSentences = 20;

    /// <summary>The texts of a language by their first word, and those of <see cref="BehindAResult"/>.</summary>
    private sealed record Texts(Dictionary<string, List<Pattern>> ByFirstWord, List<Pattern> BehindAResult);

    private static readonly Lazy<Texts> English = new(() => Read("en"));
    private static readonly Lazy<HashSet<string>> EnglishReasons =
        new(() => English.Value.ByFirstWord.Values.SelectMany(texts => texts).Where(text => text.IsReason).Select(text => text.Key).ToHashSet());

    /// <summary>
    /// The languages of the versions that saved their texts in the interface language. Those added since were never
    /// saved, so they are not read back.
    /// </summary>
    internal static readonly string[] SavedLanguages = ["ar", "es", "fr", "de"];
    private static readonly Lazy<Texts[]> Others = new(() => SavedLanguages.Select(Read).ToArray());

    /// <summary>A text of the catalog, and how to read its places back out of a finished sentence.</summary>
    private sealed class Pattern
    {
        private readonly string _text;
        // What the English text is, for the other languages: some say with one word what takes three in English
        private readonly Func<string, bool>? _isReason;
        // The longest part between the places
        private readonly string _words;
        private readonly List<(int Index, string Format)> _places = [];
        // Made on first use, by any thread. Which place each group of the expression is: several for a place whose words
        // depend on its number.
        private readonly Lazy<(Regex Regex, List<(int Index, string Format, int Form)> Groups)> _expression;

        public Pattern(string key, string text, Func<string, bool>? isReason)
        {
            Key = key;
            _isReason = isReason;
            text = WithoutMarks(text);
            _text = text;
            _expression = new(ToRegex);
            _words = Unescape(Place.Replace(text, "\0").Split('\0').MaxBy(words => words.Length)!);
            foreach (Match place in Place.Matches(text))
                _places.Add((int.Parse(place.Groups[1].Value, CultureInfo.InvariantCulture), place.Groups[2].Value));
        }

        public string Key { get; }

        /// <summary>More words than a title of a video is likely to share: "Paused" and "{0} videos" are not a reason.</summary>
        public bool IsReason => _isReason?.Invoke(Key) ?? (
                                Place.Replace(_text, " ").Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(word => word.Any(char.IsLetter)) >= 3
                                || (_text.Contains(": {", StringComparison.Ordinal) && Place.Replace(_text, " ").Trim().Contains(' ')));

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
    public static string? Translate(string text, Inside inside = Inside.Nothing)
    {
        var isLong = text.Length > LongestText;
        if (text.Length > LongestList || (isLong && !text.Contains('\n')) || string.IsNullOrWhiteSpace(text))
            return null;
        text = WithoutMarks(text);
        if (!isLong)
        {
            if (FindBehindAResult(text, inside) is { } result)
                return Loc.F(result.Key, result.Values);
            var whole = Find(text, inside);
            // "It cannot use the proxy {0}." also fits that sentence and all that follow it
            var behind = inside == Inside.Nothing && whole != null && Errors.ContainsKey(whole.Value.Key) ? Inside.Error : inside;
            if ((whole == null || whole.Value.Values.OfType<string>().Any(value => value.Contains(". "))) && Sentences(text, inside, behind) is { } all)
                return all;
            if (whole is { } found)
                return Loc.F(found.Key, found.Values);
        }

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
                shown[i] = Translate(sentence, inside) is { } translated ? translated : sentence;
                known |= !ReferenceEquals(shown[i], sentence);
            }

            if (known)
                return Loc.Join(stop == "." ? " " : separator, shown);
            if (isLong)
                return null;
        }

        for (var at = text.IndexOf(": ", StringComparison.Ordinal); at > 0; at = text.IndexOf(": ", at + 2, StringComparison.Ordinal))
        {
            if (Find(text[(at + 2)..], inside) is { } reason)
                return Loc.Together(text[..(at + 2)], Loc.F(reason.Key, reason.Values));
        }

        return null;
    }

    /// <summary>
    /// The sentences of <paramref name="text"/>, when each is one of ours. A name or an error in one can hold a full stop
    /// itself, so a sentence ends at the first full stop that leaves only sentences of ours behind it. Null when the text
    /// is one sentence.
    /// </summary>
    /// <param name="behind">Where the sentences after the first stand: maybe in the error the first one ends with.</param>
    private static string? Sentences(string text, Inside inside, Inside behind)
    {
        var ends = new List<int>();
        for (var at = text.IndexOf(". ", StringComparison.Ordinal); at >= 0; at = text.IndexOf(". ", at + 2, StringComparison.Ordinal))
            ends.Add(at + 1);
        if (ends.Count is 0 or >= MostSentences)
            return null;
        ends.Add(text.Length);

        // The sentences from each start that was looked at; null when what follows it is not all ours
        var known = new Dictionary<int, List<string>?>();
        return From(0) is { Count: > 1 } sentences ? Loc.Join(" ", sentences) : null;

        List<string>? From(int start)
        {
            if (known.TryGetValue(start, out var before))
                return before;
            foreach (var end in ends.Where(end => end > start))
            {
                if (start == 0 && end == text.Length)
                    break;
                if (Find(text[start..end], start == 0 ? inside : behind) is not { } found)
                    continue;
                var rest = end == text.Length ? [] : From(end + 1);
                if (rest != null)
                    return known[start] = [Loc.F(found.Key, found.Values), .. rest];
            }

            return known[start] = null;
        }
    }

    /// <summary>"20 videos, 1.5 GB": the limits a run stopped at.</summary>
    private static string Limits(string text) => Loc.Join(", ", text.Split(", ").Select(limit =>
        Size.Of(limit) is Size size ? Loc.Text($"{size}") : Translate(limit) ?? limit));

    /// <summary>The key and the values of its places for <paramref name="sentence"/>, or null when it is not one of ours.</summary>
    public static (string Key, object?[] Values)? Find(string sentence, Inside inside = Inside.Nothing) =>
        InLanguages(texts => Find(texts, sentence, inside), inside);

    private static (string Key, object?[] Values)? InLanguages(Func<Texts, (string Key, object?[] Values)?> find, Inside inside) =>
        find(English.Value) ?? (inside == Inside.Text ? null : Others.Value.Select(find).FirstOrDefault(found => found != null));

    /// <summary>One of <see cref="BehindAResult"/>, with a text of ours in front.</summary>
    private static (string Key, object?[] Values)? FindBehindAResult(string text, Inside inside) => InLanguages(texts =>
    {
        foreach (var pattern in texts.BehindAResult)
        {
            if (pattern.Match(text) is { } values && values[0] is string result && Translate(result, inside) is { } shown)
            {
                values[0] = shown;
                return (pattern.Key, WithParts(pattern.Key, values, inside));
            }
        }

        return null;
    }, inside);

    private static (string Key, object?[] Values)? Find(Texts texts, string sentence, Inside inside)
    {
        sentence = WithoutMarks(sentence);
        foreach (var start in new[] { FirstWord(sentence), string.Empty })
        {
            foreach (var pattern in texts.ByFirstWord.GetValueOrDefault(start) ?? [])
            {
                if ((inside == Inside.Nothing || pattern.IsReason) && pattern.Match(sentence) is { } values)
                    return (pattern.Key, WithParts(pattern.Key, values, inside));
            }
        }

        return null;
    }

    /// <summary><paramref name="values"/> with those that are a text of ours (<see cref="Results"/>, <see cref="Errors"/>) in the interface language.</summary>
    private static object?[] WithParts(string key, object?[] values, Inside inside)
    {
        foreach (var part in Results.GetValueOrDefault(key) ?? [])
            Show(part, inside);
        foreach (var part in Errors.GetValueOrDefault(key) ?? [])
            Show(part, inside == Inside.Nothing ? Inside.Error : inside);

        if (key == "Saved.StoppedAtLimit" && values[1]?.ToString() is { } limits)
            values[1] = Limits(limits);
        return values;

        void Show(int part, Inside where)
        {
            if (values[part] is string text)
                values[part] = Loc.Again(text) ?? Translate(text, where) ?? text;
        }
    }

    private static Texts Read(string code)
    {
        var texts = LocalizationService.ReadCatalog(code, key => Prefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal)))
            .Concat(OlderWordings.GetValueOrDefault(code) ?? [])
            .Select(text => (Value: WithoutMarks(text.Text), Pattern: new Pattern(text.Key, text.Text, code == "en" ? null : EnglishReasons.Value.Contains)))
            // The text that says the most comes first: "Failed: {0}" also fits "Failed: no space on {0}"
            .OrderByDescending(text => text.Pattern.FixedLength)
            .ToList();
        return new Texts(
            texts.GroupBy(text => FirstWord(text.Value), text => text.Pattern).ToDictionary(group => group.Key, group => group.ToList()),
            BehindAResult.SelectMany(key => texts.Where(text => text.Pattern.Key == key).Select(text => text.Pattern)).ToList());
    }

    /// <summary>The first word, by which the texts are kept; empty when a place is a part of it.</summary>
    private static string FirstWord(string text)
    {
        var end = text.IndexOfAny([' ', '\n']);
        var word = end < 0 ? text : text[..end];
        return word.Contains('{') ? string.Empty : word;
    }
}
