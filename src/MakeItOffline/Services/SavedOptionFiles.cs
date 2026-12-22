using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>One saved set per file. Database and mirror IDs are local to the sending installation.</summary>
internal static class SavedOptionFiles
{
    private const int MaxBytes = 64 * 1024;
    private const string Schema = "jo3ba-options-1";
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Document(string Format, FFmpegOptionSet? FFmpeg = null, CustomOptions? CustomDownload = null);
    private sealed record CustomOptions(string Name, string? Profile, bool CheckFirst, bool FromMirror, string? Mirror,
        int? MinWaitSeconds, int? MaxWaitSeconds, bool OnlyWithSubtitles, string? SubtitleLanguages, CustomDownloadLivestreams Livestreams,
        bool? SplitIntoClips = null);

    private static InvalidDataException Invalid() => new(Loc.T("OptionFile.Invalid"));

    private static Document Read(string json)
    {
        try
        {
            var doc = JsonSerializer.Deserialize<Document>(json, Json);
            if (doc?.Format != Schema || (doc.FFmpeg == null) == (doc.CustomDownload == null))
                throw Invalid();
            return doc;
        }
        catch (JsonException)
        {
            throw Invalid();
        }
    }

    private static string AvailableName(string name, IEnumerable<string> existing)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl))
            throw Invalid();
        var used = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var original = name.Trim();
        var candidate = original;
        for (int n = 2; used.Contains(candidate); n++)
            candidate = $"{original} ({n})";
        return candidate;
    }

    public static string Export(CustomDownload set, string? profile, string? mirror)
    {
        Validate(set);
        if ((set.ProfileId != null && string.IsNullOrWhiteSpace(profile)) ||
            (set.FromMirror && set.MirrorId != null && string.IsNullOrWhiteSpace(mirror)))
            throw new InvalidDataException(Loc.T("OptionFile.Reference"));
        return JsonSerializer.Serialize(new Document(Schema, CustomDownload: new CustomOptions(
            set.Name, set.ProfileId == null ? null : profile, set.CheckFirst, set.FromMirror,
            set.FromMirror && set.MirrorId != null ? mirror : null, set.MinWaitSeconds, set.MaxWaitSeconds,
            set.OnlyWithSubtitles, set.SubtitleLanguages, set.Livestreams,
            set.SplitIntoClips ? true : null)), Json);
    }

    public static CustomDownload ImportCustom(string json, AppSettings settings, IEnumerable<ProfileChoice> profiles)
    {
        var data = Read(json).CustomDownload ?? throw Invalid();
        var set = new CustomDownload
        {
            Name = AvailableName(data.Name, (settings.CustomDownloads ?? []).Select(c => c.Name)),
            CheckFirst = data.CheckFirst,
            FromMirror = data.FromMirror,
            MinWaitSeconds = data.MinWaitSeconds,
            MaxWaitSeconds = data.MaxWaitSeconds,
            OnlyWithSubtitles = data.OnlyWithSubtitles,
            SubtitleLanguages = data.SubtitleLanguages,
            Livestreams = data.Livestreams,
            SplitIntoClips = data.SplitIntoClips == true
        };
        Validate(set);
        if (data.Profile != null)
        {
            var matches = profiles.Where(p => p.Id != null && string.Equals(p.Name, data.Profile, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1)
                throw new InvalidDataException(Loc.F("OptionFile.Missing", data.Profile));
            set.ProfileId = matches[0].Id;
        }
        if (data.Mirror != null && set.FromMirror)
        {
            var matches = (settings.Mirror?.Instances ?? []).Where(m => string.Equals(m.Name, data.Mirror, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1)
                throw new InvalidDataException(Loc.F("OptionFile.Missing", data.Mirror));
            set.MirrorId = matches[0].Id;
        }
        return set;
    }

    private static void Validate(CustomDownload set)
    {
        if (CustomDownloads.Problem(set) is { } problem)
            throw new InvalidDataException(problem);
        if (!Enum.IsDefined(set.Livestreams) || set.Name.Any(char.IsControl) ||
            set.SubtitleLanguages?.Any(char.IsControl) == true ||
            set.MinWaitSeconds is < 0 or > CustomDownload.LongestWaitSeconds ||
            set.MaxWaitSeconds is < 0 or > CustomDownload.LongestWaitSeconds)
            throw Invalid();
    }

    public static string Export(FFmpegOptionSet set)
    {
        Validate(set);
        return JsonSerializer.Serialize(new Document(Schema, FFmpeg: set), Json);
    }

    public static FFmpegOptionSet ImportFFmpeg(string json, AppSettings settings)
    {
        var set = Read(json).FFmpeg ?? throw Invalid();
        Validate(set);
        set.Name = AvailableName(set.Name, ConversionPreset.GetBuiltInPresets().Select(p => p.Name)
            .Concat((settings.FFmpegOptionSets ?? []).Select(p => p.Name)));
        return set;
    }

    /// <summary>Whether the FFmpeg option sets of an imported settings file hold only what a preset file may.</summary>
    internal static bool AreSafe(System.Text.Json.Nodes.JsonNode? sets)
    {
        try
        {
            foreach (var set in sets?.Deserialize<List<FFmpegOptionSet>>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [])
                Validate(set);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or NullReferenceException)
        {
            return false;
        }
    }

    // Only scalar encoding options can travel between installations. Never accept an extra input,
    // output, filter script or arbitrary command line from a preset file.
    private static void Validate(FFmpegOptionSet set)
    {
        if (!set.ToPreset().IsValid() || set.Name.Any(char.IsControl) ||
            !Regex.IsMatch(set.OutputFormat, @"\A[a-zA-Z0-9]{1,16}\z") ||
            new[] { set.VideoCodec, set.AudioCodec }.Any(s => s != null && !Regex.IsMatch(s, @"\A[a-zA-Z0-9_][a-zA-Z0-9_-]{0,47}\z")) ||
            new[] { set.AudioBitrate, set.VideoBitrate }.Any(s => s != null && !Regex.IsMatch(s, @"\A[0-9]{1,10}[kKmM]?\z")) ||
            (set.Resolution != null && !Regex.IsMatch(set.Resolution, @"\A[0-9]{1,5}x[0-9]{1,5}\z")) ||
            (set.EncoderSpeed != null && !FFmpegOptionSet.EncoderSpeeds.Contains(set.EncoderSpeed)) ||
            set.FileNameEnding?.Any(c => char.IsControl(c) || c is '/' or '\\' or ':') == true)
            throw Invalid();

        var args = (set.AdditionalArgs ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length || !(args[i] switch
            {
                "-preset" => FFmpegOptionSet.EncoderSpeeds.Contains(args[i + 1]),
                "-movflags" => args[i + 1] is "+faststart" or "faststart",
                "-deadline" => args[i + 1] is "good" or "best" or "realtime",
                "-crf" or "-cpu-used" or "-q:a" or "-q:v" or "-threads" => Regex.IsMatch(args[i + 1], @"\A[0-9]{1,3}\z"),
                "-b:v" or "-b:a" => Regex.IsMatch(args[i + 1], @"\A[0-9]{1,10}[kKmM]?\z"),
                _ => false
            }))
                throw new InvalidDataException(Loc.T("OptionFile.Arguments"));
        }
    }

    private static readonly FilePickerFileType[] Types = [new("JSON") { Patterns = ["*.json"] }];

    public static async Task<string?> PickAsync(string title, string? saveAs = null)
    {
        var owner = (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (owner == null)
            return null;
        return saveAs == null
            ? await FilePickers.PickFileAsync(owner, new FilePickerOpenOptions { Title = title, FileTypeFilter = Types })
            : await FilePickers.PickSaveFileAsync(owner, new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = saveAs,
                DefaultExtension = "json",
                FileTypeChoices = Types
            });
    }

    public static async Task<string> LoadAsync(string path)
    {
        await using var file = File.OpenRead(path);
        if (file.Length > MaxBytes)
            throw Invalid();
        using var reader = new StreamReader(file);
        return await reader.ReadToEndAsync();
    }

    public static Task SaveAsync(string path, string json)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(json) > MaxBytes)
            throw Invalid();
        return File.WriteAllTextAsync(path, json);
    }
}
