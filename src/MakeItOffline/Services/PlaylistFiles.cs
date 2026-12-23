using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// The profile's --write-playlist-metafiles: the description, details and thumbnail of a channel or playlist itself.
/// yt-dlp writes them only while it reads the list, which Jo3ba does in a check, so the check's command writes them:
/// those of the three that Settings save with each video, into the folder of the list's videos or the one set for the
/// type, with the name set for the type.
/// </summary>
/// <param name="Outputs">The yt-dlp output of each file written, by its type without "pl_".</param>
internal sealed record PlaylistFiles(IReadOnlyDictionary<string, string> Outputs)
{
    private const string DefaultName = "%(title)s [%(id)s].%(ext)s";
    private static readonly string[] Types = ["infojson", "description", "thumbnail"];

    /// <summary>Null when Settings save none of the three, or their folders are not there.</summary>
    /// <param name="canWriteIn">Makes a folder; false when it cannot be made.</param>
    public static PlaylistFiles? For(string folder, DownloadSettings? settings, FileNameRules rules, Func<string, bool> canWriteIn)
    {
        var valid = FileTypeNames.Validate(rules) == null ? rules : new FileNameRules();
        var outputs = new Dictionary<string, string>();
        foreach (var type in Types.Where(type => IsSaved(type, settings)))
        {
            var typeFolder = FileTypeNames.FolderFor(valid, "pl_" + type, folder);
            if (!canWriteIn(typeFolder))
                continue;
            // A folder set for the type is a fixed place: "100%" is not the start of a field
            if (typeFolder != folder)
                typeFolder = Path.Combine(folder, valid.NormalizedFolders()!["pl_" + type].Replace("%", "%%", StringComparison.Ordinal));
            outputs[type] = Path.Combine(typeFolder, valid.NormalizedTemplates()?.GetValueOrDefault("pl_" + type) ?? DefaultName);
        }

        return outputs.Count > 0 ? new PlaylistFiles(outputs) : null;
    }

    private static bool IsSaved(string type, DownloadSettings? settings) => type switch
    {
        "infojson" => settings?.WriteInfoJson ?? true,
        "description" => settings?.WriteDescription ?? true,
        _ => settings?.WriteThumbnail ?? true
    };

    public void ApplyTo(OptionSet options)
    {
        // Reading a list as JSON writes nothing without --no-simulate; --skip-download keeps the videos out
        options.AddCustomOption("--no-simulate", true);
        options.SkipDownload = true;
        options.AddCustomOption("--write-playlist-metafiles", true);
        options.WriteInfoJson = Outputs.ContainsKey("infojson");
        options.WriteDescription = Outputs.ContainsKey("description");
        options.WriteThumbnail = Outputs.ContainsKey("thumbnail");
        foreach (var (type, output) in Outputs)
        {
            options.AddCustomOption("--output", $"pl_{type}:{output}");
            // Some sites' lists have the whole videos in them: an empty name writes no such file for each of those
            options.AddCustomOption("--output", type + ":");
        }
    }
}
