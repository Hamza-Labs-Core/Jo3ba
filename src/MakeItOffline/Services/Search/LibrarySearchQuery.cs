using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MakeItOffline.Avalonia.Services.Search;

/// <summary>Which part of a video a search word must be found in.</summary>
public enum SearchField
{
    /// <summary>Any of the parts chosen for the search box (<see cref="SearchFields"/>).</summary>
    Any,
    Title,
    Description,
    Uploader,

    /// <summary>The saved comments (SE4).</summary>
    Comments
}

/// <summary>The parts of a video that a word typed without a field name is looked for in, like Tartube's search choices.</summary>
[Flags]
public enum SearchFields
{
    None = 0,
    Titles = 1,
    Descriptions = 2,
    Uploaders = 4,
    Comments = 8,

    /// <summary>The parts in the videos' own index.</summary>
    VideoText = Titles | Descriptions | Uploaders,

    /// <summary>What the search box looks in unless Settings says otherwise.</summary>
    Default = VideoText
}

/// <summary>One word or phrase of a search.</summary>
/// <param name="Text">What was typed, without quotes or field name.</param>
/// <param name="Field">Where it must be found.</param>
/// <param name="IsPhrase">Typed in quotes: the words must be found together, as whole words; otherwise anywhere in the text.</param>
public sealed record SearchTerm(string Text, SearchField Field, bool IsPhrase)
{
    /// <summary>
    /// Written without spaces (Chinese, Japanese), so there are no word starts to find: quoted or not, the text is
    /// looked for anywhere.
    /// </summary>
    public bool IsCjk => Text.Any(IsCjkCharacter);

    /// <summary>Found inside words too, not only as whole words.</summary>
    public bool SearchesInside => !IsPhrase || IsCjk;

    /// <summary>Too short for the three-letter index. Accents written as characters of their own do not count.</summary>
    public bool IsShort => Text.EnumerateRunes().Count(r => r.Value is < 0x300 or > 0x36F) < 3;

    /// <summary>Only letters and digits: then the text found inside words includes every word start.</summary>
    public bool IsOneWord => Text.All(char.IsLetterOrDigit);

    private static bool IsCjkCharacter(char c) =>
        c is >= '\u3040' and <= '\u30FF'   // Hiragana and Katakana
            or >= '\u3400' and <= '\u4DBF' // CJK Extension A
            or >= '\u4E00' and <= '\u9FFF' // CJK Unified Ideographs
            or >= '\uF900' and <= '\uFAFF' // CJK Compatibility Ideographs
            or >= '\uFF66' and <= '\uFF9F'; // Halfwidth Katakana
}

/// <summary>One regular expression of a search, typed as <c>re:/pattern/</c>.</summary>
/// <param name="Regex">The pattern, ignoring case, with a time limit for each match.</param>
/// <param name="Field">Where it must be found.</param>
/// <param name="Excluded">Typed with a minus or NOT: videos that match are left out.</param>
public sealed record SearchPattern(Regex Regex, SearchField Field, bool Excluded);

/// <summary>
/// What was typed in the Library search box, read into words that can be searched for with the full-text index or with
/// LIKE. Every word must be found, inside longer words too; <c>"exact phrase"</c> finds whole words together; <c>-word</c> or <c>NOT word</c> leaves
/// videos out; <c>a OR b</c> needs either; <c>title:</c>, <c>description:</c>, <c>uploader:</c> (or <c>channel:</c>)
/// search one field; <c>tag:</c> needs a tag; <c>re:/pattern/</c> needs a regular expression to match, and can follow a
/// field name or a minus. Any text is safe: each word is quoted for the index, so no character can make the full-text
/// query fail, and a pattern that is not a valid regular expression is left out with <see cref="PatternError"/> set.
/// </summary>
public sealed class LibrarySearchQuery
{
    private static readonly Dictionary<string, SearchField?> Fields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["title"] = SearchField.Title,
        ["description"] = SearchField.Description,
        ["desc"] = SearchField.Description,
        ["uploader"] = SearchField.Uploader,
        ["channel"] = SearchField.Uploader,
        ["comment"] = SearchField.Comments,
        ["comments"] = SearchField.Comments,
        ["tag"] = null,
        ["tags"] = null
    };

    private readonly List<List<SearchTerm>> _groups = [];
    private readonly List<SearchTerm> _excluded = [];
    private readonly List<string> _tags = [];
    private readonly List<string> _excludedTags = [];
    private readonly List<SearchPattern> _patterns = [];

    private static readonly string[] PatternPrefixes = ["re:", "regex:"];

    /// <summary>The longest pattern a search takes.</summary>
    public const int MaxPatternLength = 500;

    /// <summary>How long one pattern may take on one video before it counts as no match.</summary>
    public static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(100);

    private LibrarySearchQuery()
    {
    }

    /// <summary>Words that must be found: each group needs one of its words, and all groups are needed.</summary>
    public IReadOnlyList<IReadOnlyList<SearchTerm>> Groups => _groups;

    /// <summary>Words that leave a video out.</summary>
    public IReadOnlyList<SearchTerm> Excluded => _excluded;

    /// <summary>Tags a video must have.</summary>
    public IReadOnlyList<string> Tags => _tags;

    /// <summary>Tags that leave a video out.</summary>
    public IReadOnlyList<string> ExcludedTags => _excludedTags;

    /// <summary>The regular expressions; the full-text index cannot run them, so they are checked on each video.</summary>
    public IReadOnlyList<SearchPattern> Patterns => _patterns;

    /// <summary>Why a pattern was left out, such as an unclosed bracket; none when every pattern is valid.</summary>
    public string? PatternError { get; private set; }

    /// <summary>Where a word typed without a field name is looked for.</summary>
    public SearchFields AnyFields { get; private set; } = SearchFields.Default;

    /// <summary>The parts of a video a word or pattern with this field is looked for in.</summary>
    public SearchFields FieldsOf(SearchField field) => field switch
    {
        SearchField.Title => SearchFields.Titles,
        SearchField.Description => SearchFields.Descriptions,
        SearchField.Uploader => SearchFields.Uploaders,
        SearchField.Comments => SearchFields.Comments,
        _ => AnyFields
    };

    /// <summary>Some word or pattern is looked for in the saved comments, which have their own index.</summary>
    public bool UsesComments => _groups.SelectMany(g => g).Concat(_excluded).Select(t => t.Field)
        .Concat(_patterns.Select(p => p.Field))
        .Any(f => FieldsOf(f).HasFlag(SearchFields.Comments));

    /// <summary>Nothing to search for: every video matches.</summary>
    public bool IsEmpty => _groups.Count == 0 && _excluded.Count == 0 && _tags.Count == 0 && _excludedTags.Count == 0
        && _patterns.Count == 0;

    /// <summary>
    /// Whether a video passes every pattern: each one that is not excluded matches, and no excluded one does. A match
    /// that runs out of time counts as no match, so a slow pattern can never leave a video in.
    /// </summary>
    public bool MatchesPatterns(string? title, string? uploader, string? description, string? comments = null)
    {
        foreach (var pattern in _patterns)
        {
            bool found;
            try
            {
                var fields = FieldsOf(pattern.Field);
                found = (fields.HasFlag(SearchFields.Titles) && IsMatch(pattern.Regex, title))
                        || (fields.HasFlag(SearchFields.Uploaders) && IsMatch(pattern.Regex, uploader))
                        || (fields.HasFlag(SearchFields.Descriptions) && IsMatch(pattern.Regex, description))
                        || (fields.HasFlag(SearchFields.Comments) && IsMatch(pattern.Regex, comments));
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }

            if (found == pattern.Excluded)
                return false;
        }

        return true;
    }

    private static bool IsMatch(Regex regex, string? text) => !string.IsNullOrEmpty(text) && regex.IsMatch(text);

    /// <summary>
    /// The videos' full-text query that the found videos match, or none when no word must be found. Only for a search
    /// that does not use comments (<see cref="UsesComments"/>); otherwise each group is matched on its own.
    /// </summary>
    public string? MatchExpression
    {
        get
        {
            var groups = _groups.Select(g => (Main: MainExpression(g), g.Count)).Where(g => g.Main != null)
                .Select(g => g.Count > 1 ? "(" + g.Main + ")" : g.Main!)
                .ToList();
            return groups.Count == 0 ? null : string.Join(" AND ", groups);
        }
    }

    /// <summary>The videos' full-text query of the words that leave a video out, or none.</summary>
    public string? ExcludeExpression => MainExpression(_excluded);

    /// <summary>The comments' full-text query of the words that leave a video out, or none.</summary>
    public string? ExcludeCommentExpression => CommentExpression(_excluded);

    /// <summary>The videos' full-text query for one group (any of its words), or none when no word is looked for there.</summary>
    public string? MainExpression(IReadOnlyList<SearchTerm> group)
    {
        var parts = group.Select(RenderMain).OfType<string>().ToList();
        return parts.Count == 0 ? null : string.Join(" OR ", parts);
    }

    /// <summary>The comments' full-text query for one group, or none when no word of it is looked for in comments.</summary>
    public string? CommentExpression(IReadOnlyList<SearchTerm> group)
    {
        var parts = group.Select(RenderComment).OfType<string>().ToList();
        return parts.Count == 0 ? null : string.Join(" OR ", parts);
    }

    /// <summary>Reads what was typed. Never fails.</summary>
    /// <param name="text">What was typed.</param>
    /// <param name="anyFields">Where words without a field name are looked for; the title, description and uploader when none.</param>
    public static LibrarySearchQuery Parse(string? text, SearchFields anyFields = SearchFields.Default)
    {
        var query = new LibrarySearchQuery { AnyFields = anyFields == SearchFields.None ? SearchFields.Default : anyFields };
        if (string.IsNullOrWhiteSpace(text))
        {
            return query;
        }

        // Control characters cannot be part of a word
        var input = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
        var position = 0;
        var joinWithOr = false;
        var excludeNext = false;

        while (position < input.Length)
        {
            while (position < input.Length && char.IsWhiteSpace(input[position]))
                position++;
            if (position >= input.Length)
                break;

            var excluded = false;
            if (input[position] == '-' && position + 1 < input.Length && !char.IsWhiteSpace(input[position + 1]))
            {
                excluded = true;
                position++;
            }

            var (hasField, field) = ReadField(input, ref position);
            if ((!hasField || field != null) && ReadPatternPrefix(input, ref position))
            {
                query.AddPattern(ReadPattern(input, ref position), field ?? SearchField.Any, excluded || excludeNext);
                excludeNext = false;
                joinWithOr = false;
                continue;
            }

            var (value, isPhrase) = ReadValue(input, ref position);

            if (!excluded && !hasField && !isPhrase)
            {
                switch (value)
                {
                    case "AND":
                        continue;
                    case "OR":
                        joinWithOr = true;
                        continue;
                    case "NOT":
                        excludeNext = true;
                        continue;
                }
            }

            excluded |= excludeNext;
            excludeNext = false;
            var orWithPrevious = joinWithOr;
            joinWithOr = false;

            if (hasField && field == null)
            {
                var tag = value.Trim();
                if (tag.Length > 0)
                    (excluded ? query._excludedTags : query._tags).Add(tag);
                continue;
            }

            if (!value.Any(char.IsLetterOrDigit))
            {
                // Nothing the index could find, such as "-" or "*"
                continue;
            }

            var term = new SearchTerm(value, field ?? SearchField.Any, isPhrase);
            if (excluded)
                query._excluded.Add(term);
            else if (orWithPrevious && query._groups.Count > 0)
                query._groups[^1].Add(term);
            else
                query._groups.Add([term]);
        }

        return query;
    }

    /// <summary>Compiles a pattern, or keeps why it could not be.</summary>
    private void AddPattern(string pattern, SearchField field, bool excluded)
    {
        if (pattern.Length == 0)
            return;

        if (pattern.Length > MaxPatternLength)
        {
            PatternError ??= Loc.F("Library.RegexTooLong", MaxPatternLength);
            return;
        }

        try
        {
            var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, PatternTimeout);
            _patterns.Add(new SearchPattern(regex, field, excluded));
        }
        catch (ArgumentException ex)
        {
            PatternError ??= Loc.F("Library.RegexNotValid", pattern, ex.Message);
        }
    }

    /// <summary><c>re:</c> or <c>regex:</c>, which starts a regular expression.</summary>
    private static bool ReadPatternPrefix(string input, ref int position)
    {
        foreach (var prefix in PatternPrefixes)
        {
            if (string.Compare(input, position, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                position += prefix.Length;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The pattern after <c>re:</c>: between slashes, where it may hold spaces and ends at a slash followed by a space or
    /// the end; in quotes; or up to the next space.
    /// </summary>
    private static string ReadPattern(string input, ref int position)
    {
        if (position >= input.Length || input[position] != '/')
            return ReadValue(input, ref position).Value;

        var start = position + 1;
        for (var i = start; i < input.Length; i++)
        {
            if (input[i] == '\\')
            {
                i++;
                continue;
            }

            if (input[i] == '/' && (i + 1 == input.Length || char.IsWhiteSpace(input[i + 1])))
            {
                position = i + 1;
                return input[start..i];
            }
        }

        // No closing slash: the rest of the box is the pattern
        position = input.Length;
        return input[start..];
    }

    /// <summary>A known field name followed by a colon; unknown names stay part of the word.</summary>
    private static (bool HasField, SearchField? Field) ReadField(string input, ref int position)
    {
        var end = position;
        while (end < input.Length && char.IsAsciiLetter(input[end]))
            end++;

        if (end == position || end >= input.Length || input[end] != ':'
            || !Fields.TryGetValue(input[position..end], out var field))
        {
            return (false, null);
        }

        position = end + 1;
        return (true, field);
    }

    private static (string Value, bool IsPhrase) ReadValue(string input, ref int position)
    {
        if (position < input.Length && input[position] == '"')
        {
            var close = input.IndexOf('"', position + 1);
            var end = close < 0 ? input.Length : close;
            var phrase = input[(position + 1)..end];
            position = close < 0 ? input.Length : close + 1;
            return (phrase.Trim(), true);
        }

        var start = position;
        while (position < input.Length && !char.IsWhiteSpace(input[position]))
            position++;
        return (input[start..position], false);
    }

    /// <summary>The word quoted for the index, so no character can make the query fail; a word start unless a phrase.</summary>
    private static string Quote(SearchTerm term)
    {
        var text = new StringBuilder("\"").Append(term.Text.Replace("\"", "\"\"")).Append('"');
        if (!term.IsPhrase)
            text.Append('*');
        return text.ToString();
    }

    /// <summary>The word for the videos' index, limited to the columns it is looked for in; none when it is only for comments.</summary>
    private string? RenderMain(SearchTerm term) => InColumns(term, Quote(term));

    /// <summary>The text for the three-letter index, found anywhere; none when it is only for comments.</summary>
    public string? InsideExpression(SearchTerm term) => InColumns(term, "\"" + term.Text.Replace("\"", "\"\"") + "\"");

    /// <summary>
    /// A text of one or two letters for the three-letter index: any of the pieces that start with it
    /// (<paramref name="pieces"/>, from the index's own list).
    /// </summary>
    public string? InsideExpression(SearchTerm term, IReadOnlyCollection<string> pieces) =>
        InColumns(term, "(" + string.Join(" OR ", pieces.Select(p => "\"" + p.Replace("\"", "\"\"") + "\"")) + ")");

    /// <summary>A full-text expression limited to the columns the term is looked for in; none when it is only for comments.</summary>
    private string? InColumns(SearchTerm term, string text)
    {
        var fields = FieldsOf(term.Field) & SearchFields.VideoText;
        if (fields == SearchFields.None)
            return null;

        if (fields == SearchFields.VideoText)
            return text;

        var columns = new List<string>();
        if (fields.HasFlag(SearchFields.Titles))
            columns.Add("Title");
        if (fields.HasFlag(SearchFields.Descriptions))
            columns.Add("Description");
        if (fields.HasFlag(SearchFields.Uploaders))
            columns.Add("Uploader");
        return columns.Count == 1 ? columns[0] + " : " + text : "{" + string.Join(" ", columns) + "} : " + text;
    }

    /// <summary>The word for the comments' index, or none when it is not looked for in comments.</summary>
    private string? RenderComment(SearchTerm term) =>
        FieldsOf(term.Field).HasFlag(SearchFields.Comments) ? Quote(term) : null;
}
