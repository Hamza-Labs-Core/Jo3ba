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
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A custom download read from a file, and what the user should know about it, in plain words.</summary>
internal sealed record ImportedCustomDownload(CustomDownload Set, IReadOnlyList<string> Notes);

/// <summary>
/// One saved set per file. Database and mirror IDs are local to the sending installation, so a custom download brings
/// its profile and mirror along.
/// </summary>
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
        bool? SplitIntoClips = null, JsonElement? ProfileOptions = null, string? MirrorAddress = null, MirrorKind? MirrorKind = null);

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

    /// <summary>Whether <paramref name="name"/> is one <see cref="AvailableName"/> made of <paramref name="original"/>: "Name (2)".</summary>
    private static bool IsNumbered(string name, string original) =>
        name.Length > original.Length && name.StartsWith(original, StringComparison.OrdinalIgnoreCase) &&
        Regex.IsMatch(name[original.Length..], @"\A \([0-9]{1,9}\)\z");

    /// <summary>
    /// The custom download as a file, with its profile and mirror. Without <paramref name="profileOptions"/> or
    /// <paramref name="mirrorOptions"/> only their names are in it, as earlier versions wrote it.
    /// </summary>
    public static string Export(CustomDownload set, string? profile, string? mirror,
        DownloadProfile? profileOptions = null, MirrorInstance? mirrorOptions = null)
    {
        Validate(set);
        if ((set.ProfileId != null && string.IsNullOrWhiteSpace(profile)) ||
            (set.FromMirror && set.MirrorId != null && string.IsNullOrWhiteSpace(mirror)))
            throw new InvalidDataException(Loc.T("OptionFile.Reference"));
        return JsonSerializer.Serialize(new Document(Schema, CustomDownload: new CustomOptions(
            set.Name, set.ProfileId == null ? null : profile, set.CheckFirst, set.FromMirror,
            set.FromMirror && set.MirrorId != null ? mirror : null, set.MinWaitSeconds, set.MaxWaitSeconds,
            set.OnlyWithSubtitles, set.SubtitleLanguages, set.Livestreams,
            set.SplitIntoClips ? true : null,
            set.ProfileId != null && profileOptions != null ? ProfilePortabilityService.ToElement(profileOptions) : null,
            set.FromMirror && set.MirrorId != null ? mirrorOptions?.BaseUrl : null,
            set.FromMirror && set.MirrorId != null ? mirrorOptions?.Kind : null)), Json);
    }

    /// <summary>
    /// Reads a custom download and adds the profile and mirror it needs when they are not here yet: the profile to the
    /// library, the mirror to <paramref name="settings"/>. One that is here with other options is left alone, and
    /// the file's is added under a new name. A new mirror is switched off, because the file decides its address: until
    /// the user turns it on, nothing is sent to it. The custom download itself is for the caller to add.
    /// </summary>
    public static async Task<ImportedCustomDownload> ImportCustomAsync(string json, AppSettings settings, ProfilesService? profiles)
    {
        var data = Read(json).CustomDownload ?? throw Invalid();
        var notes = new List<string>();
        var existing = profiles == null ? [] : (await profiles.GetAllProfilesAsync()).ToList();

        // What the file says is checked as a whole before anything is added
        var wantsMirror = data is { FromMirror: true, Mirror: not null, MirrorAddress: not null };
        var needsProfile = data.Profile != null && data.ProfileOptions != null;
        var set = Resolve(data with
        {
            Profile = needsProfile ? null : data.Profile,
            Mirror = wantsMirror ? null : data.Mirror
        }, settings, existing.Select(p => new ProfileChoice(p.Id, p.Name)));

        MirrorInstance? newMirror = null;
        if (wantsMirror)
        {
            var mirrors = settings.Mirror?.Instances ?? [];
            var addresses = new MirrorService(settings);
            if (!addresses.IsValidBaseUrl(data.MirrorAddress, out var address, out _) || !Enum.IsDefined(data.MirrorKind ?? MirrorKind.Custom))
                throw Invalid();
            var here = mirrors.FirstOrDefault(m => addresses.IsValidBaseUrl(m.BaseUrl, out var own, out _) &&
                                                   string.Equals(own, address, StringComparison.OrdinalIgnoreCase));
            if (here == null)
            {
                newMirror = new MirrorInstance
                {
                    Name = AvailableName(data.Mirror!, mirrors.Select(m => m.Name)),
                    BaseUrl = address,
                    Kind = data.MirrorKind ?? MirrorKind.Custom,
                    IsEnabled = false
                };
                notes.Add(Loc.F("OptionFile.MirrorAdded", newMirror.Name, address));
            }

            set.MirrorId = (here ?? newMirror)!.Id;
        }

        if (needsProfile)
        {
            if (profiles == null)
                throw new InvalidDataException(Loc.F("OptionFile.Missing", data.Profile!));
            DownloadProfile wanted;
            try
            {
                wanted = ProfilePortabilityService.FromElement(data.ProfileOptions!.Value);
                wanted.Name = data.Profile!.Trim();
            }
            catch (JsonException)
            {
                throw Invalid();
            }

            var sameName = existing.Where(p => string.Equals(p.Name, wanted.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            // Also one that an earlier import added beside another of this name
            var candidates = sameName.Concat(existing.Where(p => IsNumbered(p.Name, wanted.Name))).ToList();
            var same = candidates.FirstOrDefault(p => ProfilePortabilityService.SameOptions(p, wanted));
            if (same == null)
            {
                string? leftOut;
                try
                {
                    leftOut = ProfilePortabilityService.MakeSafe(wanted);
                }
                catch (ArgumentException ex)
                {
                    throw new InvalidDataException(Loc.F("OptionFile.ProfileRefused", data.Profile!, ex.Message));
                }

                // An earlier import left the same out
                same = candidates.FirstOrDefault(p => ProfilePortabilityService.SameOptions(p, wanted));
                if (same == null)
                {
                    var name = wanted.Name;
                    wanted.Name = AvailableName(name, existing.Select(p => p.Name));
                    same = await profiles.CreateProfileAsync(wanted);
                    notes.Add(sameName.Count == 0
                        ? Loc.F("OptionFile.ProfileAdded", same.Name)
                        : Loc.F("OptionFile.ProfileAddedBeside", name, same.Name));
                }

                if (leftOut != null)
                    notes.Add(leftOut);
            }

            set.ProfileId = same.Id;
        }

        if (newMirror != null)
        {
            settings.Mirror ??= new MirrorSettings();
            settings.Mirror.Instances ??= [];
            settings.Mirror.Instances.Add(newMirror);
        }

        if (!string.Equals(set.Name, data.Name.Trim(), StringComparison.Ordinal))
            notes.Add(Loc.F("OptionFile.Renamed", data.Name.Trim(), set.Name));
        return new ImportedCustomDownload(set, notes);
    }

    /// <summary>Reads a custom download whose profile and mirror must be here already, found by their names.</summary>
    public static CustomDownload ImportCustom(string json, AppSettings settings, IEnumerable<ProfileChoice> profiles) =>
        Resolve(Read(json).CustomDownload ?? throw Invalid(), settings, profiles);

    private static CustomDownload Resolve(CustomOptions data, AppSettings settings, IEnumerable<ProfileChoice> profiles)
    {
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

    /// <summary>
    /// What is wrong with the FFmpeg option sets of an imported settings file, in plain words, or null when they hold
    /// only what an option set file may.
    /// </summary>
    internal static string? ProblemOf(System.Text.Json.Nodes.JsonNode? sets)
    {
        try
        {
            foreach (var set in sets?.Deserialize<List<FFmpegOptionSet>>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [])
                Validate(set);
            return null;
        }
        catch (InvalidDataException ex)
        {
            return ex.Message;
        }
        catch (Exception ex) when (ex is JsonException or NullReferenceException)
        {
            return Loc.T("OptionFile.Invalid");
        }
    }

    // A file may come from a stranger: every setting has its own form, and the extra arguments only say how to encode.
    // Never accept another input, an output, a script or anything else that names a place.
    private static void Validate(FFmpegOptionSet set)
    {
        if (!set.ToPreset().IsValid() || set.Name.Any(char.IsControl) ||
            !Regex.IsMatch(set.OutputFormat, @"\A[a-zA-Z0-9]{1,16}\z") ||
            new[] { set.VideoCodec, set.AudioCodec }.Any(s => s != null && !Regex.IsMatch(s, @"\A[a-zA-Z0-9_][a-zA-Z0-9_-]{0,47}\z")) ||
            new[] { set.AudioBitrate, set.VideoBitrate }.Any(s => s != null && !Regex.IsMatch(s, @"\A[0-9]{1,10}[kKmM]?\z")) ||
            (set.Resolution != null && !Regex.IsMatch(set.Resolution, @"\A[0-9]{1,5}x[0-9]{1,5}\z")) ||
            (set.EncoderSpeed != null && !FFmpegOptionSet.EncoderSpeeds.Contains(set.EncoderSpeed)) ||
            (set.HardwareDecoding != null && !FFmpegOptionSet.HardwareDecoders.Contains(set.HardwareDecoding)) ||
            !Enum.IsDefined(set.Source) || !Enum.IsDefined(set.Output) || (set.Optimisations & ~FFmpegOptimisations.All) != 0 ||
            set.FileNameEnding?.Any(c => char.IsControl(c) || c is '/' or '\\' or ':') == true)
            throw Invalid();

        if (FFmpegOptionProblems.Of(set) is { } problem)
            throw new InvalidDataException(problem);

        if (FFmpegArgumentGuard.Refused(set.AdditionalArgs) is { Count: > 0 } refused)
            throw new InvalidDataException(Loc.F("OptionFile.Arguments", string.Join(", ", refused)));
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
