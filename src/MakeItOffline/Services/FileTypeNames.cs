using System;
using System.Collections.Generic;
using System.IO;
using System.IO;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Typed yt-dlp outputs. Video companions keep the video's stem for discovery and moves.</summary>
internal static class FileTypeNames
{
    internal const string Extension = ".%(ext)s";
    internal const string SubtitleMarker = "cc-";
    private static readonly Dictionary<string, (string LabelKey, string? Marker)> Outputs = new()
    {
        ["subtitle"] = ("FileNames.Type.subtitle", SubtitleMarker),
        ["thumbnail"] = ("FileNames.Type.thumbnail", "art-"),
        ["description"] = ("FileNames.Type.description", "desc-"),
        ["infojson"] = ("FileNames.Type.infojson", "info-"),
        ["chapter"] = ("FileNames.Type.chapter", null),
        ["annotation"] = ("FileNames.Type.annotation", "notes-"),
        ["pl_thumbnail"] = ("FileNames.Type.pl_thumbnail", null),
        ["pl_description"] = ("FileNames.Type.pl_description", null),
        ["pl_infojson"] = ("FileNames.Type.pl_infojson", null)
    };

    internal static readonly string[] Types = Outputs.Keys.ToArray();

    internal static bool IsCompanion(string type) => Outputs[type].Marker != null;

    // Only a marker for this file's type sets a lower bound on the video name.
    internal static int? MarkerPosition(string name)
    {
        if (!name.Contains('-'))
            return null;
        var type = CompanionFilePlacer.KindOf(name) switch
        {
            _ when Data.LanguageFiles.SubtitleExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase) => "subtitle",
            CompanionFilePlacer.Kind.Thumbnail => "thumbnail",
            CompanionFilePlacer.Kind.InfoJson => "infojson",
            CompanionFilePlacer.Kind.Description => "description",
            _ when name.EndsWith(".annotations.xml", StringComparison.OrdinalIgnoreCase) => "annotation",
            _ => null
        };
        if (type == null)
            return null;
        var index = name.IndexOf("." + Outputs[type].Marker, StringComparison.OrdinalIgnoreCase);
        return index > 0 ? index : null;
    }

    internal static string Label(string type) => Loc.T(Outputs[type].LabelKey);

    internal static string? Validate(FileNameRules rules)
    {
        if (rules.TypeTemplates == null)
            return null;
        foreach (var (type, value) in rules.TypeTemplates)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;
            if (!Types.Contains(type))
                return Loc.T("FileNames.BadType");
            var template = value.Trim();
            var problem = FileNameTemplate.Validate(template);
            if (problem == null && (template.Length <= Extension.Length || !template.EndsWith(Extension, StringComparison.Ordinal) ||
                FileNameTemplate.Fields(template[..^Extension.Length]).Contains("ext")))
                problem = Loc.T("FileNames.ExtensionLast");
            if (problem == null && type == "chapter" && !FileNameTemplate.Fields(template).Contains("section_number"))
                problem = Loc.T("FileNames.ChapterNumber");
            if (problem == null && IsCompanion(type) && !rules.EffectiveTemplate.EndsWith(Extension, StringComparison.Ordinal))
                problem = Loc.T("FileNames.ExtensionLast");
            if (problem != null)
                return $"{Label(type)} — {problem}";
        }
        return null;
    }

    internal static string Output(string type, string template, string videoName)
    {
        if (!IsCompanion(type))
            return template;
        return videoName[..^Extension.Length] + "." + Outputs[type].Marker + template;
    }

    /// <summary>Chapter output is passed back so it only replaces the default when splitting is enabled.</summary>
    internal static string? Apply(OptionSet options, FileNameRules rules, string videoOutput, ILoggerService logger)
    {
        if (rules.NormalizedTemplates() is not { } templates)
            return null;
        var name = Path.GetFileName(videoOutput);
        if (Validate(rules) != null || (templates.Keys.Any(IsCompanion) && !name.EndsWith(Extension, StringComparison.Ordinal)))
        {
            logger.LogWarning("Invalid file type templates, using the default names");
            return null;
        }
        var folder = Path.GetDirectoryName(videoOutput) ?? "";
        string? chapter = null;
        foreach (var (type, template) in templates)
        {
            var output = Output(type, template, name);
            if (type == "chapter")
                chapter = "chapter:" + Path.Combine(folder, "%(title)s - chapters", output);
            else
                options.AddCustomOption("--output", type + ":" + Path.Combine(folder, output));
        }
        return chapter;
    }
}
