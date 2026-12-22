using System;
using System.Linq;
using System.Reflection;
using System.Text;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Makes option values safe for the command line. YoutubeDLSharp puts quotes around a value but leaves the quotes inside
/// it alone, so a value such as <c>x" --exec calc "</c>, from an imported file or a site, would become options of its own.
/// </summary>
internal static class YtDlpCommandLine
{
    /// <summary>A copy of the options whose text values each stay one word. Use it once, right before yt-dlp runs.</summary>
    public static OptionSet Escaped(this OptionSet options)
    {
        // Not OptionSet.Clone: it writes the options as text and reads them again, which loses such a value
        var copy = new OptionSet { CustomOptions = (options.CustomOptions ?? []).Select(o => EscapedOption(o, true)).ToArray() };
        foreach (var field in OptionFields)
        {
            if (field.GetValue(options) is IOption option)
                field.SetValue(copy, EscapedOption(option, false));
        }
        return copy;
    }

    private static readonly FieldInfo[] OptionFields = typeof(OptionSet)
        .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        .Where(field => typeof(IOption).IsAssignableFrom(field.FieldType)).ToArray();

    private static IOption EscapedOption(IOption option, bool custom) => option switch
    {
        Option<string> { IsSet: true, Value: { } text } single when NeedsEscape(text) =>
            new Option<string>(custom, single.OptionStrings) { Value = EscapeValue(text) },
        MultiOption<string> { IsSet: true, Value.Values: { } texts } several when texts.Any(NeedsEscape) =>
            new MultiOption<string>(custom, several.OptionStrings) { Value = new MultiValue<string>(texts.Select(EscapeValue).ToArray()) },
        _ => option
    };

    private static bool NeedsEscape(string? value) => value != null && EscapeValue(value) != value;

    /// <summary>
    /// The value for between two quotes, as Windows and .NET read a command line: a quote gets a backslash, and
    /// backslashes before a quote or at the end are doubled.
    /// </summary>
    internal static string EscapeValue(string value)
    {
        if (!value.Contains('"') && !value.EndsWith('\\'))
            return value;
        var result = new StringBuilder(value.Length + 8);
        var backslashes = 0;
        foreach (var c in value)
        {
            if (c == '"')
                result.Append('\\', backslashes + 1);
            backslashes = c == '\\' ? backslashes + 1 : 0;
            result.Append(c);
        }
        return result.Append('\\', backslashes).ToString();
    }
}
