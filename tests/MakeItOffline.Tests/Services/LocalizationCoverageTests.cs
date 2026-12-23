using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Converters;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Guards the translated interface: no hard-coded English in the views, every key used in
/// code or bindings exists, and every language keeps the placeholders of the English text.
/// </summary>
public class LocalizationCoverageTests
{
    private static readonly string[] TextAttributes =
    [
        "Text", "Content", "Header", "ToolTip.Tip", "Watermark", "PlaceholderText", "Title", "Description",
        "CopyLabel", "AutomationProperties.Name", "AutomationProperties.HelpText",
    ];

    // Controls whose Text is what the user types, not a label.
    private static readonly HashSet<string> InputElements = ["TextBox", "AutoCompleteBox", "NumericUpDown", "MaskedTextBox"];

    // Names that read the same in every language.
    private static readonly HashSet<string> AllowedLiterals = ["Jo3ba", "yt-dlp", "FFmpeg", "Streamlink", "LibVLC", "URL", "VPN", "OK"];

    private static readonly Regex TagRegex = new(@"<([A-Za-z_][\w.:]*)\b[^<>]*?/?>", RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex AttributeRegex = new(
        @"(?<![\w.:])(" + string.Join("|", TextAttributes.Select(Regex.Escape)) + @")=""([^""]*)""",
        RegexOptions.Compiled);

    private static readonly Regex PlaceholderRegex = new(@"\{(\d+)(?:[,:][^}]*)?\}", RegexOptions.Compiled);

    [Fact]
    public void XamlHasNoLiteralUserText()
    {
        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(SourceDir(), "*.axaml", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file))
                continue;
            var content = File.ReadAllText(file);
            foreach (Match tag in TagRegex.Matches(content))
            {
                var element = tag.Groups[1].Value;
                if (element.StartsWith("Design.", StringComparison.Ordinal) || element.StartsWith("d:", StringComparison.Ordinal))
                    continue;
                foreach (Match attribute in AttributeRegex.Matches(tag.Value))
                {
                    var name = attribute.Groups[1].Value;
                    if (name == "Text" && InputElements.Contains(element.Split('.')[^1]))
                        continue;
                    var value = LiteralValue(attribute.Groups[2].Value);
                    if (value is null || !value.Any(char.IsLetter) || AllowedLiterals.Contains(value.Trim()))
                        continue;
                    found.Add($"{Path.GetFileName(file)}: <{element} {name}=\"{value}\">");
                }
            }
        }

        Assert.True(found.Count == 0,
            "Put these texts in Localization/en.json and use {DynamicResource Loc.<Key>}:\n" + string.Join("\n", found));
    }

    [Fact]
    public void LiteralScanCatchesPlainTextAndSkipsBindingsAndSymbols()
    {
        static IEnumerable<string> Scan(string xaml) =>
            TagRegex.Matches(xaml).SelectMany(tag => AttributeRegex.Matches(tag.Value)
                .Select(a => LiteralValue(a.Groups[2].Value))
                .Where(v => v is not null && v.Any(char.IsLetter) && !AllowedLiterals.Contains(v.Trim()))
                .Select(v => v!));

        Assert.Equal(new[] { "Save" }, Scan("<Button Content=\"Save\" />"));
        Assert.Equal(new[] { "Literal {braces}" }, Scan("<TextBlock Text=\"{}Literal {braces}\" />"));
        Assert.Empty(Scan("<TextBlock Text=\"{DynamicResource Loc.Common.Save}\" />"));
        Assert.Empty(Scan("<TextBlock Text=\"{Binding Name}\" ToolTip.Tip=\"✕\" />"));
        Assert.Empty(Scan("<TextBlock Text=\"·\" /><TextBlock Text=\"FFmpeg\" /><TextBlock Text=\"42\" />"));
        Assert.Empty(Scan("<TextBlock x:Name=\"Title\" d:Text=\"Preview\" />"));
    }

    [Fact]
    public void KeysUsedInCodeExistInEnglishCatalog()
    {
        var english = LocalizationService.LoadCatalog("en");
        var regex = new Regex(@"\bLoc\.[TF]\(\s*""([^""]+)""", RegexOptions.Compiled);
        var missing = new List<string>();
        var used = 0;
        foreach (var file in Directory.EnumerateFiles(SourceDir(), "*.cs", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file))
                continue;
            foreach (Match match in regex.Matches(File.ReadAllText(file)))
            {
                used++;
                if (!english.ContainsKey(match.Groups[1].Value))
                    missing.Add($"{Path.GetFileName(file)}: {match.Groups[1].Value}");
            }
        }

        Assert.True(used > 100, $"Expected the code to read its texts through Loc, found {used} uses.");
        Assert.Empty(missing);
    }

    [Fact]
    public void LocFormatConverterKeysExistInEnglishCatalog()
    {
        var english = LocalizationService.LoadCatalog("en");
        var regex = new Regex(@"(?:LocFormatConverter|BoolLocConverter)\.Instance\}\s*,\s*ConverterParameter=([^,}\s]+)", RegexOptions.Compiled);
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(SourceDir(), "*.axaml", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file))
                continue;
            foreach (Match match in regex.Matches(File.ReadAllText(file)))
            {
                foreach (var key in match.Groups[1].Value.Split(';'))
                {
                    if (!english.ContainsKey(key))
                        missing.Add($"{Path.GetFileName(file)}: {key}");
                }
            }
        }

        Assert.Empty(missing);
    }

    [Theory]
    [InlineData("ar")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("de")]
    public void TranslationsKeepTheEnglishPlaceholders(string code)
    {
        var english = LocalizationService.LoadCatalog("en");
        var catalog = LocalizationService.LoadCatalog(code);
        var mismatched = english
            .Where(pair => catalog.TryGetValue(pair.Key, out var translated)
                && !Placeholders(pair.Value).SetEquals(Placeholders(translated)))
            .Select(pair => $"{pair.Key}: \"{pair.Value}\" → \"{catalog[pair.Key]}\"")
            .ToList();

        Assert.True(mismatched.Count == 0, string.Join("\n", mismatched));
    }

    [Theory]
    [InlineData("ar")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("de")]
    public void TranslationsFormatWithoutErrors(string code)
    {
        var catalog = LocalizationService.LoadCatalog(code);
        var args = Enumerable.Range(0, 10).Select(i => (object)i).ToArray();
        var broken = new List<string>();
        foreach (var (key, value) in catalog)
        {
            if (!PlaceholderRegex.IsMatch(value))
                continue;
            try
            {
                _ = string.Format(CultureInfo.InvariantCulture, value, args);
            }
            catch (FormatException)
            {
                broken.Add(key);
            }
        }

        Assert.Empty(broken);
    }

    /// <summary>A text that sends the user to a settings page calls it by the page's own title.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("de")]
    public void SettingsPagesAreCalledByTheirTitle(string code)
    {
        var catalog = LocalizationService.LoadCatalog(code);
        var titles = new[] { "General", "Downloads", "Quality", "Subtitles", "Library", "Subscriptions", "Network", "Tools", "Advanced" }
            .Select(page => catalog["Settings." + page]).ToList();
        var path = new Regex(Regex.Escape(catalog["Nav.Settings"]) + @"\s*(?:→|>)\s*(.+)", RegexOptions.Singleline);
        var wrong = catalog.SelectMany(pair => path.Matches(pair.Value).Select(match => (pair.Key, Page: match.Groups[1].Value)))
            .Where(use => !use.Page.StartsWith('{') && !titles.Any(title => use.Page.StartsWith(title, StringComparison.Ordinal)))
            .Select(use => $"{use.Key}: {use.Page}")
            .ToList();

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void LocReadsEnglishWhenNoLanguageServiceIsSet()
    {
        Assert.Equal("Library", Loc.T("Nav.Library"));
        Assert.Equal("Not.A.Key", Loc.T("Not.A.Key"));
        Assert.Equal("Could not delete A: B", Loc.F("DownloadRules.CouldNotDelete", "A", "B"));
    }

    [Fact]
    public void LocFormatConverterFormatsTheValueAndFallsBackForEmptyValues()
    {
        var converter = LocFormatConverter.Instance;

        Assert.Equal("Could not save: disk full",
            converter.Convert("disk full", typeof(string), "DownloadRules.CouldNotSave", CultureInfo.InvariantCulture));
        Assert.Equal("Library",
            converter.Convert(null, typeof(string), "DownloadRules.CouldNotSave;Nav.Library", CultureInfo.InvariantCulture));
        Assert.Equal("Library",
            converter.Convert("", typeof(string), "DownloadRules.CouldNotSave;Nav.Library", CultureInfo.InvariantCulture));
        Assert.Throws<NotSupportedException>(() =>
            converter.ConvertBack("x", typeof(string), "DownloadRules.CouldNotSave", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void BoolLocConverterShowsTheTextForTheSwitchState()
    {
        var converter = BoolLocConverter.Instance;

        Assert.Equal("Allow checks", converter.Convert(true, typeof(string), "Subscriptions.AllowChecks;Subscriptions.DontCheck", CultureInfo.InvariantCulture));
        Assert.Equal("Don't check", converter.Convert(false, typeof(string), "Subscriptions.AllowChecks;Subscriptions.DontCheck", CultureInfo.InvariantCulture));
        Assert.Equal("Don't check", converter.Convert(null, typeof(string), "Subscriptions.AllowChecks;Subscriptions.DontCheck", CultureInfo.InvariantCulture));
        Assert.Equal("Library", converter.Convert(true, typeof(string), "Nav.Library", CultureInfo.InvariantCulture));
        Assert.Null(converter.Convert(false, typeof(string), "Nav.Library", CultureInfo.InvariantCulture));
        Assert.Null(converter.Convert(true, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Throws<NotSupportedException>(() =>
            converter.ConvertBack("x", typeof(string), "Nav.Library", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void AutoDownloadButtonConverterSaysWhatAClickDoes()
    {
        var converter = new AutoDownloadButtonConverter();

        Assert.Equal("Disable Auto-download", converter.Convert(true, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("Enable Auto-download", converter.Convert(false, typeof(string), null, CultureInfo.InvariantCulture));
        Assert.Equal("Toggle Auto-download", converter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture));
    }

    // The small words an English sentence has several of; a name, a format or a unit has none
    private static readonly HashSet<string> EnglishWords =
        [.. "the a an is are not no to of and or for with was were be been this that it its on in at by from your you".Split(' ')];

    // Labels that are also the value a choice is compared and saved by, so they stay English
    private static readonly HashSet<string> LabelIsValue =
    [
        "Only channels with auto-download on",
        "Download it for channels with auto-download on",
        "Download it only if the recording was interrupted"
    ];

    private static readonly Regex AnyString = new(@"\$?@?""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);
    private static readonly Regex LogCall = new(@"\bLog(?:\.\w+|\w*)\s*\(", RegexOptions.Compiled);
    private static readonly Regex ComparedOrTechnical = new(
        @"(==|!=|\.Equals\(|StartsWith\(|EndsWith\(|\.Contains\(|IndexOf\(|\.Replace\(|\.Split\(|Compare\(|nameof\(|throw new|Exception\(|DllImport|GeneratedRegex|new Regex|typeof\()",
        RegexOptions.Compiled);
    private static readonly Regex InterpolationHole = new(@"\{[^}]*\}", RegexOptions.Compiled);
    private static readonly Regex EnglishWord = new(@"[A-Za-z][A-Za-z'\u2019-]*", RegexOptions.Compiled);

    /// <summary>
    /// The code behind the views (view models, code-behind, converters) writes no English sentence of its own:
    /// a sentence has three or more words, two of them small English words. Logs, patterns, compared values,
    /// exceptions and file names are left alone.
    /// </summary>
    [Fact]
    public void CodeBehindTheViewsHasNoInlineEnglishSentences()
    {
        var found = new List<string>();
        foreach (var dir in new[] { "ViewModels", "Views", "Converters", "Behaviors" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(SourceDir(), dir), "*.cs", SearchOption.AllDirectories))
            {
                if (IsBuildOutput(file))
                    continue;

                var lines = File.ReadAllLines(file);
                var open = 0;
                var inLog = false;
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i].Trim();
                    if (line.StartsWith("//"))
                        continue;

                    // Count brackets without the ones written in texts; a log call can span lines
                    var code = AnyString.Replace(line, _ => "\"\"");
                    if (LogCall.IsMatch(code))
                        inLog = true;
                    open += code.Count(c => c == '(') - code.Count(c => c == ')');

                    if (!inLog && !ComparedOrTechnical.IsMatch(code))
                    {
                        // A text before => is a pattern a value is compared with, not a result
                        var arrow = code.LastIndexOf("=>", StringComparison.Ordinal);
                        foreach (Match literal in AnyString.Matches(line))
                        {
                            if (arrow >= 0 && literal.Index < arrow || LabelIsValue.Contains(literal.Groups[1].Value))
                                continue;
                            var words = EnglishWord.Matches(InterpolationHole.Replace(literal.Groups[1].Value, " "))
                                .Select(match => match.Value.ToLowerInvariant()).ToList();
                            if (words.Count >= 3 && words.Distinct().Count(EnglishWords.Contains) >= 2)
                                found.Add($"{Path.GetRelativePath(SourceDir(), file)}:{i + 1}: {line}");
                        }
                    }

                    if (open > 0)
                        continue;
                    open = 0;
                    inLog = false;
                }
            }
        }

        Assert.True(found.Count == 0,
            "Put these texts in Localization/en.json and read them through Loc.T / Loc.F:\n" + string.Join("\n", found));
    }

    [Fact]
    public void InlineEnglishScanIgnoresLogsPatternsAndComparisonsButFindsSentences()
    {
        static bool Flags(string line)
        {
            var code = AnyString.Replace(line, _ => "\"\"");
            if (LogCall.IsMatch(code) || ComparedOrTechnical.IsMatch(code))
                return false;
            var arrow = code.LastIndexOf("=>", StringComparison.Ordinal);
            foreach (Match literal in AnyString.Matches(line))
            {
                if (arrow >= 0 && literal.Index < arrow || LabelIsValue.Contains(literal.Groups[1].Value))
                    continue;
                var words = EnglishWord.Matches(InterpolationHole.Replace(literal.Groups[1].Value, " "))
                    .Select(match => match.Value.ToLowerInvariant()).ToList();
                if (words.Count >= 3 && words.Distinct().Count(EnglishWords.Contains) >= 2)
                    return true;
            }
            return false;
        }

        Assert.True(Flags("""StatusText = $"Could not open {path}: is it there?";"""));
        Assert.True(Flags("""=> "Not a valid mirror address","""));
        Assert.False(Flags("""_logger.LogError(ex, "Could not open {Path}", path);"""));
        Assert.False(Flags("""Serilog.Log.Information("Window closed to the tray; the app keeps running");"""));
        Assert.False(Flags("""if (value == "Custom") return "Custom";"""));
        Assert.False(Flags("""var name = channel?.Name ?? Loc.F("Subscriptions.ChannelNumber", channelId);"""));
        Assert.False(Flags("""FileNameRules = [%(title)s.%(ext)s, en.srt, info.json],"""));
    }

    private static HashSet<string> Placeholders(string text) =>
        PlaceholderRegex.Matches(text).Select(m => m.Groups[1].Value).ToHashSet();

    private static string? LiteralValue(string raw)
    {
        if (raw.StartsWith("{}", StringComparison.Ordinal))
            return WebUtility.HtmlDecode(raw[2..]);
        return raw.StartsWith('{') ? null : WebUtility.HtmlDecode(raw);
    }

    internal static bool IsBuildOutput(string path)
    {
        var parts = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Contains("bin") || parts.Contains("obj");
    }

    internal static string SourceDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var src = Path.Combine(dir.FullName, "src", "MakeItOffline");
            if (Directory.Exists(src))
                return src;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
