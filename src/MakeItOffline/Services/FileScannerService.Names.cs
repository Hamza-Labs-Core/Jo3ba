using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Tells which video a file belongs to when its name is more than the title, as the file-name formats write it.</summary>
public partial class FileScannerService
{
    /// <summary>The file-name formats a file here may have been named with: the presets, and every one that is set.</summary>
    private sealed class NameFormats
    {
        private readonly List<FileNameRules> _formats = [];
        private readonly List<(Regex Before, Regex After)> _aroundTitle = [];
        private readonly Dictionary<int, string> _channels;

        /// <summary>The rules set in Settings, the profiles, the channels and the playlists.</summary>
        public IReadOnlyList<FileNameRules> Set { get; }

        /// <summary>The formats without a title in them, such as "%(id)s.%(ext)s".</summary>
        public bool AnyWithoutTitle { get; }

        /// <summary>Whether a format cuts long names off, so a file can have only the start of its title.</summary>
        public bool CutsTitles => _shortensTitle || _longestNames.Count > 0;

        private readonly HashSet<int> _longestNames = [];
        private readonly bool _shortensTitle;

        private NameFormats(IReadOnlyList<FileNameRules> set, Dictionary<int, string> channels)
        {
            Set = set;
            _channels = channels;
            var templates = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rules in set.Concat(OutputTemplatePresets.All.Select(p => new FileNameRules { Template = p.Template })))
            {
                if (FileNameTemplate.Validate(rules.EffectiveTemplate) != null)
                    continue;
                _formats.Add(rules);
                if (rules.MaxLength is int longest and > 0)
                    _longestNames.Add(longest);
                _shortensTitle |= FileNameTemplate.ShortensTitle(rules.EffectiveTemplate);
                if (!templates.Add(rules.EffectiveTemplate))
                    continue;
                if (FileNameTemplate.AroundTitle(rules.EffectiveTemplate) is { } around)
                    _aroundTitle.Add(around);
                else
                    AnyWithoutTitle = true;
            }
        }

        public static async Task<NameFormats> LoadAsync(MakeItOfflineDbContext context, FileNameRules? settings, CancellationToken cancellationToken)
        {
            var profiles = await context.DownloadProfiles.AsNoTracking().ToListAsync(cancellationToken);
            var channels = await context.Channels.AsNoTracking().Select(c => new { c.Id, c.Name, c.FileNames }).ToListAsync(cancellationToken);
            var playlists = await context.Playlists.AsNoTracking().Where(p => p.FileNames != null).Select(p => p.FileNames).ToListAsync(cancellationToken);
            var set = profiles.Select(p => p.GetFileNameRules())
                .Concat(channels.Where(c => c.FileNames != null).Select(c => FileNameRules.FromJson(c.FileNames)))
                .Concat(playlists.Select(FileNameRules.FromJson))
                .Append(settings)
                .OfType<FileNameRules>()
                .DistinctBy(r => r.ToJson())
                .ToList();
            return new NameFormats(set, channels.ToDictionary(c => c.Id, c => c.Name));
        }

        /// <summary>
        /// The names a download of the video gets, only from formats whose every field the library knows. The channel is
        /// its name in the library or the uploader the site reports: either can be the one yt-dlp wrote.
        /// </summary>
        public IEnumerable<string> NamesOf(Video video, string extension, bool withoutTitleOnly = false)
        {
            var channel = video.ChannelId is int id ? _channels.GetValueOrDefault(id) : null;
            var channels = new[] { channel, video.Uploader }.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct().DefaultIfEmpty(null).ToList();
            foreach (var rules in _formats)
            {
                var fields = FileNameTemplate.Fields(rules.EffectiveTemplate);
                if (withoutTitleOnly && fields.Any(f => f is "title" or "fulltitle"))
                    continue;
                foreach (var name in fields.Contains("channel") ? channels : channels.Take(1))
                {
                    var unknown = false;
                    var file = FileNameTemplate.Render(rules, field =>
                    {
                        var value = field == "channel" ? name : FileNameRefresh.Field(field, video, null, null);
                        unknown |= string.IsNullOrWhiteSpace(value);
                        return value;
                    }, extension);
                    if (!unknown)
                        yield return file;
                }
            }
        }

        /// <summary>Whether the file has exactly the name a download of the video gets.</summary>
        public bool Names(Video video, string file)
        {
            var name = NormalizeForMatching(Path.GetFileName(file));
            return NamesOf(video, Path.GetExtension(file).TrimStart('.'))
                .Any(n => NormalizeForMatching(n).Equals(name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Whether a file whose name has a video's title in it may be that video: nothing else is in the name, a format
        /// puts what else is there, or the title is long enough to be no chance find.
        /// </summary>
        public bool MayName(string file, TitleInName title)
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            if (title.IsCut)
                return _shortensTitle || _longestNames.Any(longest => stem.Length <= longest && stem.Length > longest - 4);
            if (title.Length >= ShortestNameInsideTitle)
                return true;
            var name = Path.GetFileName(file);
            var before = name[..title.Start];
            var after = name[title.End..];
            return (LettersAndDigits(before).Length == 0 && LettersAndDigits(stem[title.End..]).Length == 0) ||
                   _aroundTitle.Any(a => a.Before.IsMatch(before) && a.After.IsMatch(after));
        }
    }

    /// <summary>Where a title was found in a file's name. Length counts its letters and digits.</summary>
    private readonly record struct TitleInName(int Start, int End, int Length, bool IsCut);

    /// <summary>
    /// Finds the titles a file name has in it as whole words, whatever signs are between or in place of them. Each run of
    /// words of the name is looked up, so the number of titles does not matter.
    /// </summary>
    private sealed class TitleIndex<T>
    {
        private const int MostWords = 80;

        /// <summary>The letters and digits the start of a cut title has at least.</summary>
        private const int ShortestStart = 8;

        private readonly Dictionary<string, List<T>> _titles = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<(string Title, T Item)>> _starts = new(StringComparer.Ordinal);
        private int _longest;

        public void Add(string title, T item)
        {
            var key = LettersAndDigits(title);
            if (key.Length == 0)
                return;
            _longest = Math.Max(_longest, key.Length);
            if (!_titles.TryGetValue(key, out var items))
                _titles[key] = items = [];
            items.Add(item);
            if (key.Length <= ShortestStart)
                return;
            if (!_starts.TryGetValue(key[..ShortestStart], out var longer))
                _starts[key[..ShortestStart]] = longer = [];
            longer.Add((key, item));
        }

        /// <param name="name">The file's name without its extension.</param>
        /// <param name="cut">Also the titles of which the name ends with only the start.</param>
        public IEnumerable<(T Item, TitleInName Where)> In(string name, bool cut)
        {
            if (_titles.Count == 0)
                yield break;
            var words = WordsOf(name);
            for (var from = 0; from < words.Count; from++)
            {
                var text = new StringBuilder();
                for (var to = from; to < words.Count && text.Length + words[to].Text.Length <= _longest; to++)
                {
                    text.Append(words[to].Text);
                    if (!_titles.TryGetValue(text.ToString(), out var items))
                        continue;
                    foreach (var item in items)
                        yield return (item, new TitleInName(words[from].Start, words[to].End, text.Length, false));
                }

                if (!cut)
                    continue;
                var rest = string.Concat(words.Skip(from).Select(w => w.Text));
                if (rest.Length < ShortestStart)
                    break;
                foreach (var (title, item) in _starts.GetValueOrDefault(rest[..ShortestStart]) ?? [])
                {
                    if (title.Length > rest.Length && title.StartsWith(rest, StringComparison.Ordinal))
                        yield return (item, new TitleInName(words[from].Start, name.Length, rest.Length, true));
                }
            }
        }

        private static List<(int Start, int End, string Text)> WordsOf(string name)
        {
            var words = new List<(int, int, string)>();
            for (var at = 0; at < name.Length && words.Count < MostWords;)
            {
                if (!IsPartOfWord(name[at]))
                {
                    at++;
                    continue;
                }

                var start = at;
                while (at < name.Length && IsPartOfWord(name[at]))
                    at++;
                if (LettersAndDigits(name[start..at]) is { Length: > 0 } text)
                    words.Add((start, at, text));
            }

            return words;
        }

        private static bool IsPartOfWord(char c) => char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;
    }

    /// <summary>The letters and digits of a text in lower case and without accents: what every way to write it as a file name keeps.</summary>
    internal static string LettersAndDigits(string text)
    {
        try
        {
            text = text.Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            // A Windows file name can hold half of a character pair, which cannot be normalized
        }

        var kept = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
                kept.Append(char.ToLowerInvariant(c));
        }

        return kept.ToString();
    }

    private static readonly Regex DateInName =
        new(@"^(?<date>\d{8}|\d{4}-\d{2}-\d{2})(?!\d)|(?<![\d-])(?<date>\d{8}|\d{4}-\d{2}-\d{2})[\])]?$", RegexOptions.Compiled);

    /// <summary>The date at the start or end of a name, as the formats write the upload date; null for other digits.</summary>
    internal static DateTime? DateOf(string name)
    {
        var match = DateInName.Match(name.Trim());
        if (!match.Success)
            match = DateInName.Match(NameEndsInBrackets.Replace(name, string.Empty).Trim());
        return match.Success &&
               DateTime.TryParseExact(match.Groups["date"].Value, ["yyyyMMdd", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) &&
               date.Year >= 2005 && date <= DateTime.Today.AddDays(1)
            ? date
            : null;
    }
}
