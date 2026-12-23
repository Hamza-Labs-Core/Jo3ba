using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;

namespace MakeItOffline.Avalonia.Services;

/// <summary>What stands between the columns of a CSV file Jo3ba writes (Tartube: <c>export_csv_separator</c>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CsvSeparator>))]
public enum CsvSeparator
{
    Comma,

    /// <summary>"|", as Tartube's own exports have it.</summary>
    VerticalBar
}

/// <summary>The rows of CSV files, with either separator: no database, no files.</summary>
public static class CsvText
{
    public const char Comma = ',';
    public const char VerticalBar = '|';

    public static char Character(CsvSeparator separator) => separator == CsvSeparator.VerticalBar ? VerticalBar : Comma;

    /// <summary>The value as one column: in double quotes when it holds the separator, a quote or a line break.</summary>
    public static string Escape(string? value, char separator)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        return value.IndexOfAny([separator, '"', '\r', '\n']) < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";
    }

    /// <summary>The columns of one row, trimmed: double quotes keep separators and quotes inside a column.</summary>
    public static List<string> Split(string line, char separator)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == separator)
            {
                fields.Add(field.ToString().Trim());
                field.Clear();
            }
            else
            {
                field.Append(c);
            }
        }

        fields.Add(field.ToString().Trim());
        return fields;
    }

    /// <summary>
    /// The separator a file was written with: the one that leaves a web address or channel ID on its own in more rows.
    /// A comma when neither does better.
    /// </summary>
    public static char DetectSeparator(IEnumerable<string> lines)
    {
        int commas = 0, bars = 0;
        foreach (var line in lines)
        {
            if (HasAddressColumn(line, Comma, VerticalBar))
                commas++;
            if (HasAddressColumn(line, VerticalBar, Comma))
                bars++;
        }

        return bars > commas ? VerticalBar : Comma;
    }

    private static bool HasAddressColumn(string line, char separator, char other) =>
        line.Contains(separator) && Split(line, separator).Any(field =>
            !field.Contains(other) && (SubscriptionUrls.IsWebAddress(field) || SubscriptionUrls.IsChannelId(field)));
}
