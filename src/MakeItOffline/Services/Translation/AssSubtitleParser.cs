using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using MakeItOffline.Models.Translation;

namespace MakeItOffline.Services.Translation;

/// <summary>
/// Parser for Advanced SubStation Alpha (ASS/SSA) subtitle format
/// </summary>
public class AssSubtitleParser : SubtitleParserBase
{
    private static readonly Regex DialoguePattern = new(
        @"^Dialogue:\s*(.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex FormatPattern = new(
        @"^Format:\s*(.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    protected override string SupportedFormat => "ass";

    public AssSubtitleParser(ILogger<AssSubtitleParser>? logger = null) : base(logger)
    {
    }

    /// <summary>
    /// Check if parser supports the format (ASS or SSA)
    /// </summary>
    public override bool SupportsFormat(string format)
    {
        return format.Equals("ass", StringComparison.OrdinalIgnoreCase) ||
               format.Equals("ssa", StringComparison.OrdinalIgnoreCase) ||
               format.Equals(".ass", StringComparison.OrdinalIgnoreCase) ||
               format.Equals(".ssa", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parse ASS/SSA subtitle file
    /// </summary>
    public override async Task<SubtitleDocument> ParseAsync(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Subtitle file not found: {filePath}");

        _logger?.LogDebug("Parsing ASS file: {FilePath}", filePath);

        var lines = await ReadAllLinesAsync(filePath);
        var document = new SubtitleDocument
        {
            Format = "ass",
            FilePath = filePath,
            Encoding = (await DetectEncodingAsync(filePath)).WebName
        };

        var entries = new List<SubtitleEntry>();
        var scriptInfo = new Dictionary<string, string>();
        var styles = new List<string>();
        var formatFields = new List<string>();
        var currentSection = "";
        var entryIndex = 1;

        foreach (var line in lines)
        {
            var trimmedLine = line.Trim();

            if (string.IsNullOrEmpty(trimmedLine))
                continue;

            // Check for section headers
            if (trimmedLine.StartsWith('[') && trimmedLine.EndsWith(']'))
            {
                currentSection = trimmedLine.Substring(1, trimmedLine.Length - 2).ToLowerInvariant();
                continue;
            }

            switch (currentSection)
            {
                case "script info":
                    ParseScriptInfo(trimmedLine, scriptInfo);
                    break;

                case "v4 styles":
                case "v4+ styles":
                case "v4 styles+":
                    if (trimmedLine.StartsWith("Style:", StringComparison.OrdinalIgnoreCase))
                    {
                        styles.Add(trimmedLine);
                    }
                    else if (FormatPattern.IsMatch(trimmedLine))
                    {
                        // Store style format
                        document.Metadata["StyleFormat"] = trimmedLine;
                    }
                    break;

                case "events":
                    if (FormatPattern.IsMatch(trimmedLine))
                    {
                        // Parse format line to know field order
                        var formatMatch = FormatPattern.Match(trimmedLine);
                        formatFields = formatMatch.Groups[1].Value
                            .Split(',')
                            .Select(f => f.Trim())
                            .ToList();
                    }
                    else if (DialoguePattern.IsMatch(trimmedLine))
                    {
                        var entry = ParseDialogue(trimmedLine, formatFields, entryIndex++);
                        if (entry != null)
                        {
                            entries.Add(entry);
                        }
                    }
                    break;
            }
        }

        document.Entries = entries;

        // Store metadata
        foreach (var info in scriptInfo)
        {
            document.Metadata[info.Key] = info.Value;
        }

        if (styles.Count > 0)
        {
            document.Metadata["Styles"] = string.Join(Environment.NewLine, styles);
        }

        _logger?.LogInformation("Parsed {Count} dialogue entries from ASS file", document.Entries.Count);

        var errors = document.Validate();
        if (errors.Count > 0)
        {
            _logger?.LogWarning("ASS validation warnings: {Errors}", string.Join("; ", errors));
        }

        return document;
    }

    /// <summary>
    /// Parse script info section
    /// </summary>
    private void ParseScriptInfo(string line, Dictionary<string, string> scriptInfo)
    {
        var colonIndex = line.IndexOf(':');
        if (colonIndex > 0)
        {
            var key = line.Substring(0, colonIndex).Trim();
            var value = line.Substring(colonIndex + 1).Trim();
            scriptInfo[key] = value;
        }
    }

    /// <summary>
    /// Parse dialogue line
    /// </summary>
    private SubtitleEntry? ParseDialogue(string line, List<string> formatFields, int index)
    {
        var match = DialoguePattern.Match(line);
        if (!match.Success)
            return null;

        var values = SplitDialogueValues(match.Groups[1].Value, formatFields.Count);
        if (values.Count != formatFields.Count)
        {
            _logger?.LogWarning("Field count mismatch. Expected {Expected}, got {Actual}",
                formatFields.Count, values.Count);
            return null;
        }

        var fieldMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < formatFields.Count; i++)
        {
            fieldMap[formatFields[i]] = values[i];
        }

        // Extract timing
        if (!fieldMap.TryGetValue("Start", out var startStr) ||
            !fieldMap.TryGetValue("End", out var endStr))
        {
            _logger?.LogWarning("Missing Start or End time in dialogue line");
            return null;
        }

        var startTime = ParseAssTime(startStr);
        var endTime = ParseAssTime(endStr);

        // Extract text
        if (!fieldMap.TryGetValue("Text", out var text))
        {
            _logger?.LogWarning("Missing Text field in dialogue line");
            return null;
        }

        // Process ASS formatting tags (basic handling)
        text = ProcessAssText(text);

        var entry = new SubtitleEntry
        {
            Index = index,
            StartTime = startTime,
            EndTime = endTime,
            Text = text
        };

        // Store style if present
        if (fieldMap.TryGetValue("Style", out var style))
        {
            entry.Style = style;
        }

        // Store other fields as properties
        foreach (var field in fieldMap)
        {
            if (field.Key != "Start" && field.Key != "End" && field.Key != "Text" && field.Key != "Style")
            {
                entry.Properties[field.Key] = field.Value;
            }
        }

        return entry;
    }

    /// <summary>
    /// Split dialogue values considering the Text field may contain commas
    /// </summary>
    private List<string> SplitDialogueValues(string values, int expectedCount)
    {
        var result = new List<string>();
        var parts = values.Split(',');

        // All fields except Text are single values
        for (int i = 0; i < Math.Min(parts.Length, expectedCount - 1); i++)
        {
            result.Add(parts[i].Trim());
        }

        // The last field (Text) may contain commas, so join remaining parts
        if (parts.Length >= expectedCount)
        {
            var textParts = parts.Skip(expectedCount - 1).ToArray();
            result.Add(string.Join(",", textParts).Trim());
        }

        return result;
    }

    /// <summary>
    /// Parse ASS time format (H:MM:SS.CC)
    /// </summary>
    private TimeSpan ParseAssTime(string timeStr)
    {
        timeStr = timeStr.Trim();

        // ASS format: H:MM:SS.CC (centiseconds)
        var parts = timeStr.Split(':');
        if (parts.Length != 3)
        {
            _logger?.LogWarning("Invalid ASS time format: {Time}", timeStr);
            return TimeSpan.Zero;
        }

        if (!int.TryParse(parts[0], out var hours))
            hours = 0;

        if (!int.TryParse(parts[1], out var minutes))
            minutes = 0;

        // Parse seconds and centiseconds
        var secondsParts = parts[2].Split('.');
        if (!int.TryParse(secondsParts[0], out var seconds))
            seconds = 0;

        var milliseconds = 0;
        if (secondsParts.Length > 1 && int.TryParse(secondsParts[1], out var centiseconds))
        {
            milliseconds = centiseconds * 10; // Convert centiseconds to milliseconds
        }

        return new TimeSpan(0, hours, minutes, seconds, milliseconds);
    }

    /// <summary>
    /// Process ASS text formatting (basic handling)
    /// </summary>
    private string ProcessAssText(string text)
    {
        // Handle line breaks
        text = text.Replace(@"\N", Environment.NewLine);
        text = text.Replace(@"\n", Environment.NewLine);

        // Remove or preserve formatting tags based on requirements
        // For translation, we might want to preserve these
        // Basic tag removal for now (can be enhanced)
        text = Regex.Replace(text, @"\{[^}]*\}", "");

        return text.Trim();
    }

    /// <summary>
    /// Write ASS subtitle document to file
    /// </summary>
    public override async Task WriteAsync(SubtitleDocument document, string filePath)
    {
        _logger?.LogDebug("Writing ASS file: {FilePath}", filePath);

        var lines = new List<string>();

        // Script Info section
        lines.Add("[Script Info]");
        lines.Add("; Script generated by Jo3ba");
        lines.Add($"Title: {document.Metadata.GetValueOrDefault("Title", "Translated Subtitle")}");
        lines.Add($"ScriptType: v4.00+");
        lines.Add($"Collisions: {document.Metadata.GetValueOrDefault("Collisions", "Normal")}");
        lines.Add($"PlayDepth: {document.Metadata.GetValueOrDefault("PlayDepth", "0")}");
        lines.Add($"Timer: {document.Metadata.GetValueOrDefault("Timer", "100.0000")}");
        lines.Add($"WrapStyle: {document.Metadata.GetValueOrDefault("WrapStyle", "0")}");

        // Add custom script info
        foreach (var meta in document.Metadata.Where(m => !IsReservedField(m.Key)))
        {
            if (meta.Key != "Styles" && meta.Key != "StyleFormat")
            {
                lines.Add($"{meta.Key}: {meta.Value}");
            }
        }
        lines.Add(string.Empty);

        // Styles section
        lines.Add("[V4+ Styles]");
        if (document.Metadata.TryGetValue("StyleFormat", out var styleFormat))
        {
            lines.Add(styleFormat);
        }
        else
        {
            lines.Add("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        }

        if (document.Metadata.TryGetValue("Styles", out var styles))
        {
            lines.Add(styles);
        }
        else
        {
            // Default style if none exists
            lines.Add("Style: Default,Arial,20,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,2,2,2,10,10,10,1");
        }
        lines.Add(string.Empty);

        // Events section
        lines.Add("[Events]");
        lines.Add("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");

        foreach (var entry in document.Entries)
        {
            var layer = entry.Properties.GetValueOrDefault("Layer", "0");
            var style = entry.Style ?? "Default";
            var name = entry.Properties.GetValueOrDefault("Name", "");
            var marginL = entry.Properties.GetValueOrDefault("MarginL", "0");
            var marginR = entry.Properties.GetValueOrDefault("MarginR", "0");
            var marginV = entry.Properties.GetValueOrDefault("MarginV", "0");
            var effect = entry.Properties.GetValueOrDefault("Effect", "");

            // Format text for ASS
            var text = entry.Text.Replace(Environment.NewLine, @"\N");

            lines.Add($"Dialogue: {layer},{FormatAssTime(entry.StartTime)},{FormatAssTime(entry.EndTime)},{style},{name},{marginL},{marginR},{marginV},{effect},{text}");
        }

        await WriteAllLinesAsync(filePath, lines, document.Encoding);

        _logger?.LogInformation("Wrote {Count} dialogue entries to ASS file", document.Entries.Count);
    }

    /// <summary>
    /// Check if field name is reserved
    /// </summary>
    private bool IsReservedField(string fieldName)
    {
        var reserved = new[] { "Title", "ScriptType", "Collisions", "PlayDepth", "Timer", "WrapStyle" };
        return reserved.Contains(fieldName, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Format TimeSpan as ASS time string (H:MM:SS.CC)
    /// </summary>
    private string FormatAssTime(TimeSpan time)
    {
        var centiseconds = time.Milliseconds / 10;
        return $"{time.Hours:D1}:{time.Minutes:D2}:{time.Seconds:D2}.{centiseconds:D2}";
    }
}