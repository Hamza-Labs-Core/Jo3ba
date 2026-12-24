using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>One page of the help: a section of the user guide.</summary>
/// <param name="Title">The section's heading.</param>
/// <param name="Level">2 for a chapter (##), 3 for a part of one (###).</param>
/// <param name="Anchor">The heading's anchor on GitHub ("download-videos").</param>
/// <param name="Text">The section as plain text.</param>
public sealed record HelpSection(string Title, int Level, string Anchor, string Text) : ShownRecord
{
    /// <summary>The section in the user guide on GitHub.</summary>
    public string OnlineUrl => HelpPages.GuideUrl + "#" + Anchor;

    /// <summary>A part of a chapter is indented in the list.</summary>
    public bool IsPart => Level > 2;

    public override string ToString() => Title;
}

/// <summary>
/// The help pages in the app (Tartube's tutorial and help): docs/user-guide.md, built into the program, split at its
/// headings and shown as plain text, with each section's page on GitHub one click away. The guide is in English.
/// </summary>
public static partial class HelpPages
{
    /// <summary>The user guide on GitHub.</summary>
    public const string GuideUrl = "https://github.com/Hamza-Labs-Core/Jo3ba/blob/main/docs/user-guide.md";

    /// <summary>The name the guide is built into the program under.</summary>
    public const string ResourceName = "Jo3ba.UserGuide.md";

    private static IReadOnlyList<HelpSection>? _sections;

    /// <summary>The guide's sections, read once from the program.</summary>
    public static IReadOnlyList<HelpSection> Sections => _sections ??= Load();

    private static IReadOnlyList<HelpSection> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName);
        if (stream == null)
        {
            LoggerService.ForContext(nameof(HelpPages)).LogError("The user guide is not built into the program ({Resource})", ResourceName);
            return [];
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        var sections = Parse(reader.ReadToEnd());
        LoggerService.ForContext(nameof(HelpPages)).LogInformation("Help pages loaded: {Count} sections", sections.Count);
        return sections;
    }

    /// <summary>
    /// Splits the guide at its ## and ### headings. The title (#) and the table of contents are left out; code
    /// blocks are kept as they are.
    /// </summary>
    public static IReadOnlyList<HelpSection> Parse(string markdown)
    {
        var sections = new List<HelpSection>();
        string? title = null;
        var level = 0;
        var body = new List<string>();
        var inCode = false;
        var anchors = new Dictionary<string, int>(StringComparer.Ordinal);

        void Flush()
        {
            if (title != null && !string.Equals(title, "Contents", StringComparison.OrdinalIgnoreCase))
            {
                var anchor = Anchor(title);
                // GitHub numbers repeated headings: "livestreams", then "livestreams-1"
                anchors[anchor] = anchors.TryGetValue(anchor, out var seen) ? seen + 1 : 0;
                if (anchors[anchor] > 0)
                    anchor += "-" + anchors[anchor];
                sections.Add(new HelpSection(title, level, anchor, string.Join("\n", body).Trim()));
            }
            else if (title != null)
            {
                anchors[Anchor(title)] = 0;
            }

            body.Clear();
        }

        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                continue;
            }

            if (!inCode && HeadingPattern().Match(raw) is { Success: true } heading)
            {
                var hashes = heading.Groups[1].Value.Length;
                if (hashes == 1)
                    continue;
                Flush();
                title = PlainText(heading.Groups[2].Value.Trim());
                level = Math.Min(hashes, 3);
                continue;
            }

            if (title == null)
                continue;
            body.Add(inCode ? "    " + raw : PlainLine(raw));
        }

        Flush();
        return sections;
    }

    /// <summary>GitHub's anchor of a heading: lower case, punctuation left out, spaces become hyphens.</summary>
    public static string Anchor(string heading)
    {
        var text = new StringBuilder();
        foreach (var c in heading.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
                text.Append(c);
            else if (c == ' ')
                text.Append('-');
        }

        return text.ToString();
    }

    /// <summary>The sections whose title or text has <paramref name="search"/>; all of them for an empty search.</summary>
    public static IReadOnlyList<HelpSection> Find(IReadOnlyList<HelpSection> sections, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return sections;
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return sections.Where(s => words.All(w => s.Title.Contains(w, StringComparison.OrdinalIgnoreCase)
                                                  || s.Text.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>A line of markdown as plain text: table rows as cells, list marks as bullets, no emphasis or links.</summary>
    private static string PlainLine(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith('|'))
        {
            // The line under a table's header row
            if (TableRulePattern().IsMatch(trimmed))
                return string.Empty;
            var cells = trimmed.Trim('|').Split('|').Select(c => PlainText(c.Trim())).Where(c => c.Length > 0);
            return "  " + string.Join("  ·  ", cells);
        }

        var indent = line.Length - line.TrimStart().Length;
        var listItem = ListPattern().Match(trimmed);
        if (listItem.Success)
            return new string(' ', indent) + "•  " + PlainText(listItem.Groups[1].Value);
        if (trimmed.StartsWith('>'))
            return "  " + PlainText(trimmed.TrimStart('>').Trim());
        return PlainText(line);
    }

    /// <summary>Markdown without links, images, emphasis and code marks.</summary>
    private static string PlainText(string text)
    {
        text = ImagePattern().Replace(text, string.Empty);
        text = LinkPattern().Replace(text, "$1");
        text = text.Replace("**", string.Empty, StringComparison.Ordinal).Replace("__", string.Empty, StringComparison.Ordinal);
        text = text.Replace("`", string.Empty, StringComparison.Ordinal);
        text = HtmlPattern().Replace(text, string.Empty);
        return text;
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.*)$")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"^\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)*\|?$")]
    private static partial Regex TableRulePattern();

    [GeneratedRegex(@"^(?:[-*+]|\d+\.)\s+(.*)$")]
    private static partial Regex ListPattern();

    [GeneratedRegex(@"!\[[^\]]*\]\([^)]*\)")]
    private static partial Regex ImagePattern();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"</?[a-zA-Z][^>]*>")]
    private static partial Regex HtmlPattern();
}
