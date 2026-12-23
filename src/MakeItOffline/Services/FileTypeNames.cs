using System;
using System.Collections.Generic;
using System.IO;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Typed yt-dlp outputs: a name and a folder per type. Video companions keep the video's stem, so they are found by
/// name, unless <see cref="FileNameRules.ExactTypeNames"/> is on or the type has a folder of its own: the library then
/// records them (<see cref="Data.SeparateFiles"/>).
/// </summary>
internal static partial class FileTypeNames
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

    /// <summary>yt-dlp's folder for unfinished downloads (--paths temp:); it has no name of its own.</summary>
    internal const string Temporary = "temp";

    /// <summary>What can have a folder: every type, and unfinished downloads.</summary>
    internal static readonly string[] FolderTypes = [.. Types, Temporary];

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

    internal static string Label(string type) =>
        type == Temporary ? Loc.T("FileNames.Type.temp") : Loc.T(Outputs[type].LabelKey);

    internal static string? Validate(FileNameRules rules) => ValidateNames(rules) ?? ValidateFolders(rules);

    private static string? ValidateFolders(FileNameRules rules)
    {
        foreach (var (type, value) in rules.TypeFolders ?? [])
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;
            if (!FolderTypes.Contains(type))
                return Loc.T("FileNames.BadType");
            if (FolderProblem(value.Trim()) is { } problem)
                return $"{Label(type)} — {problem}";
        }
        return null;
    }

    /// <summary>
    /// Why a type cannot be saved in <paramref name="folder"/>, or null when it can: a sub-folder of the video's folder,
    /// or a full path. Never "..", and no fields: a folder is a fixed place.
    /// </summary>
    internal static string? FolderProblem(string folder)
    {
        if (folder.Length > FileNameTemplate.MaxTemplateLength)
            return Loc.F("FileNames.FolderTooLong", FileNameTemplate.MaxTemplateLength);
        var full = Path.IsPathFullyQualified(folder);
        if (!full && Path.IsPathRooted(folder))
            return Loc.T("FileNames.FolderNotFull");
        var names = (full ? folder[(Path.GetPathRoot(folder)?.Length ?? 0)..] : folder)
            .Split(OperatingSystem.IsWindows() || !full ? ['/', '\\'] : ['/'], StringSplitOptions.RemoveEmptyEntries);
        if (names.Contains(".."))
            return Loc.T("FileNames.FolderHasDotDot");
        if (folder.Contains("%(", StringComparison.Ordinal))
            return Loc.T("FileNames.FolderHasFields");
        foreach (var name in names)
        {
            // A folder that is already there may have any name its system allows
            if (folder.Any(char.IsControl) || folder.Contains('"') || ((OperatingSystem.IsWindows() || !full) && Data.LibraryRename.FileNameProblem(name) != null))
                return Loc.F("FileNames.FolderBadName", name);
        }
        return null;
    }

    /// <summary>A sub-folder of the video's folder, on every system: not a full path, also not one of another system.</summary>
    internal static bool IsSubFolder(string folder) =>
        !Path.IsPathFullyQualified(folder) && !folder.StartsWith('/') && !folder.StartsWith('\\') && !folder.Contains(':');

    /// <summary>The folder <paramref name="type"/> is saved in: its own, or the video's.</summary>
    internal static string FolderFor(FileNameRules rules, string type, string videoFolder) =>
        rules.NormalizedFolders()?.GetValueOrDefault(type) is { } own ? Path.Combine(videoFolder, own) : videoFolder;

    /// <summary>
    /// Where yt-dlp keeps the unfinished files of a video that goes in <paramref name="videoFolder"/>, or null when that
    /// is the video's folder: in <see cref="TemporaryPath"/>, with the folders that stay in the output repeated.
    /// </summary>
    internal static string? TemporaryFolder(FileNameRules rules, string videoFolder) =>
        TemporaryPath(rules, videoFolder) is { } path ? Path.Combine(path, SplitForPaths(videoFolder).Remaining) : null;

    /// <summary>
    /// The folder for yt-dlp's --paths temp:, or null for none. One full path serves every channel, so each video folder
    /// has a sub-folder there: two channels' videos of the same name never share a part file.
    /// </summary>
    internal static string? TemporaryPath(FileNameRules rules, string videoFolder)
    {
        if (rules.NormalizedFolders()?.GetValueOrDefault(Temporary) is not { } own || Validate(rules) != null)
            return null;
        string path;
        if (!Path.IsPathFullyQualified(own))
        {
            path = Path.Combine(SplitForPaths(videoFolder).Home, own);
        }
        else
        {
            var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
                OperatingSystem.IsWindows() ? videoFolder.ToUpperInvariant() : videoFolder));
            path = Path.Combine(own, Convert.ToHexString(hash)[..12].ToLowerInvariant());
        }
        // Elsewhere a variable's name cannot be escaped, so a folder with the name of one that is set cannot be passed
        return !OperatingSystem.IsWindows() && VariableName().Matches(path).Any(m => Environment.GetEnvironmentVariable(m.Groups["name"].Value) != null)
            ? null
            : path;
    }

    [GeneratedRegex(@"\$(?:(?<name>[A-Za-z0-9_]+)|\{(?<name>[^}]*)\})")]
    private static partial Regex VariableName();

    /// <summary>
    /// The leading folders of <paramref name="folder"/> that --paths home: takes as they are, and the rest, which stays in
    /// the output: --paths knows no fields, and there "$$", "%%" and variables mean something else than in an output.
    /// </summary>
    internal static (string Home, string Remaining) SplitForPaths(string folder)
    {
        var home = Path.GetPathRoot(folder) ?? string.Empty;
        var names = folder[home.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        var plain = names.TakeWhile(n => !n.Contains('$') && !n.Contains('%')).Count();
        return (Path.Combine([home, .. names[..plain]]), Path.Combine([string.Empty, .. names[plain..]]));
    }

    /// <summary>
    /// A folder as --paths needs it, where yt-dlp expands variables: on Windows "$$" and "%%" are "$" and "%", but text
    /// between single quotes, and after one without a second, is not changed.
    /// </summary>
    internal static string EscapeForPaths(string folder)
    {
        if (!OperatingSystem.IsWindows())
            return folder;
        var parts = folder.Split('\'');
        for (var i = 0; i < parts.Length; i += 2)
            parts[i] = parts[i].Replace("$", "$$", StringComparison.Ordinal).Replace("%", "%%", StringComparison.Ordinal);
        return string.Join('\'', parts);
    }

    private static string? ValidateNames(FileNameRules rules)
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
            if (problem == null && IsCompanion(type) && !rules.ExactTypeNames && !rules.EffectiveTemplate.EndsWith(Extension, StringComparison.Ordinal))
                problem = Loc.T("FileNames.ExtensionLast");
            if (problem != null)
                return $"{Label(type)} — {problem}";
        }
        return null;
    }

    internal static string Output(string type, string template, string videoName, bool exact = false)
    {
        if (exact || !IsCompanion(type))
            return template;
        return videoName[..^Extension.Length] + "." + Outputs[type].Marker + template;
    }

    /// <summary>Chapter output is passed back so it only replaces the default when splitting is enabled.</summary>
    internal static string? Apply(OptionSet options, FileNameRules rules, string videoOutput, ILoggerService logger)
    {
        var templates = rules.NormalizedTemplates() ?? [];
        var folders = rules.NormalizedFolders() ?? [];
        var types = Types.Where(type => templates.ContainsKey(type) || folders.ContainsKey(type)).ToList();
        if (types.Count == 0)
            return null;
        var name = Path.GetFileName(videoOutput);
        if (Validate(rules) != null || (!rules.ExactTypeNames && templates.Keys.Any(IsCompanion) && !name.EndsWith(Extension, StringComparison.Ordinal)))
        {
            logger.LogWarning("Invalid file type templates or folders, using the default names: {Problem}", Validate(rules) ?? "the video's name does not end with its extension");
            return null;
        }
        var folder = Path.GetDirectoryName(videoOutput) ?? "";
        string? chapter = null;
        foreach (var type in types)
        {
            // A folder is a fixed place: "100%" is not the start of a field
            var ownFolder = folders.GetValueOrDefault(type)?.Replace("%", "%%", StringComparison.Ordinal);
            var typeFolder = ownFolder == null ? folder : Path.Combine(folder, ownFolder);
            var template = templates.GetValueOrDefault(type);
            if (type == "chapter")
            {
                chapter = "chapter:" + (template == null
                    ? Path.Combine(typeFolder, DownloadService.ChapterFileTemplate)
                    : rules.ExactTypeNames && ownFolder != null
                        ? Path.Combine(typeFolder, template)
                        : Path.Combine(typeFolder, "%(title)s - chapters", template));
                continue;
            }
            var output = template == null ? name : Output(type, template, name, rules.ExactTypeNames);
            options.AddCustomOption("--output", type + ":" + Path.Combine(typeFolder, output));
        }
        return chapter;
    }
}
