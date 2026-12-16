using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// What was known about an unfinished file when its run ended: the format it holds, that format's exact size, and the
/// route and server it came through.
/// </summary>
public sealed record PartFacts(string PartPath, string? FormatId, long? ExactSize, string? Route, string? Server);

/// <summary>Whether a later run may continue an unfinished file.</summary>
public sealed record PartDecision(bool Keep, string Reason);

/// <summary>
/// Guards <c>--continue</c> after a route or server change. Another server can offer another format, or the same
/// format at another size; appending to a part file of a different stream damages the video. A part is continued only
/// when its format ID and exact byte size match what the new server offers. Otherwise it is moved aside (never
/// deleted) and the download starts that file again.
/// </summary>
public static partial class PartResumeGuard
{
    /// <summary>The facts of each unfinished file that still exists.</summary>
    public static IReadOnlyList<PartFacts> Describe(IEnumerable<string> unfinishedFiles, VideoData? data, string? route, string? server)
    {
        var facts = new List<PartFacts>();
        foreach (var file in unfinishedFiles.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(file))
                continue;
            var formatId = FormatIdOf(file, data);
            facts.Add(new PartFacts(file, formatId, ExactSizeOf(formatId, data), route, server));
        }

        return facts;
    }

    /// <summary>Whether <paramref name="facts"/>' part may be continued by a run through this route and server.</summary>
    public static PartDecision Check(PartFacts facts, VideoData? data, string? route, string? server)
    {
        if (SameConnection(facts.Route, route) && SameConnection(facts.Server, server))
            return new PartDecision(true, "Same route and server.");

        if (facts.FormatId == null || facts.ExactSize == null)
            return new PartDecision(false, "The part's format or exact size was not known.");

        var chosen = (data?.FormatID ?? string.Empty).Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (!chosen.Contains(facts.FormatId, StringComparer.Ordinal))
            return new PartDecision(false, $"The new server chose another format ({(chosen.Length == 0 ? "unknown" : string.Join("+", chosen))}, was {facts.FormatId}).");

        var size = ExactSizeOf(facts.FormatId, data);
        if (size == null)
            return new PartDecision(false, $"The new server does not give the exact size of format {facts.FormatId}.");
        if (size != facts.ExactSize)
            return new PartDecision(false, $"Format {facts.FormatId} has another size on the new server ({size} bytes, was {facts.ExactSize}).");

        return new PartDecision(true, $"Format {facts.FormatId} and its size ({size} bytes) match.");
    }

    /// <summary>
    /// Renames the part and its fragment files so yt-dlp no longer finds them: <c>Talk.f137.mp4.part</c> becomes
    /// <c>Talk.f137.mp4.set-aside-20261216-101500.part</c>. Nothing is deleted. Returns the new names.
    /// </summary>
    public static IReadOnlyList<string> MoveAside(string partPath, DateTime nowUtc)
    {
        var moved = new List<string>();
        var folder = Path.GetDirectoryName(partPath);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            return moved;

        // Talk.f137.mp4.part -> Talk.f137.mp4; a plain piece (Talk.f137.mp4) is its own base
        var baseName = Path.GetFileName(partPath);
        if (baseName.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
            baseName = baseName[..^".part".Length];
        var stamp = nowUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

        foreach (var file in Directory.GetFiles(folder))
        {
            var name = Path.GetFileName(file);
            if (!name.StartsWith(baseName, StringComparison.OrdinalIgnoreCase))
                continue;
            var rest = name[baseName.Length..];
            if (rest.Length > 0 && !rest.StartsWith(".part", StringComparison.OrdinalIgnoreCase) &&
                !rest.StartsWith(".ytdl", StringComparison.OrdinalIgnoreCase))
                continue;

            var suffix = rest.Length == 0 ? Path.GetExtension(name) : rest;
            var stem = rest.Length == 0 ? Path.GetFileNameWithoutExtension(name) : baseName;
            var target = Path.Combine(folder, $"{stem}.set-aside-{stamp}{suffix}");
            for (var n = 2; File.Exists(target); n++)
                target = Path.Combine(folder, $"{stem}.set-aside-{stamp}-{n}{suffix}");
            File.Move(file, target);
            moved.Add(target);
        }

        return moved;
    }

    /// <summary>The format a part holds: the <c>.f137.</c> piece in its name, or the single format yt-dlp chose.</summary>
    internal static string? FormatIdOf(string partPath, VideoData? data)
    {
        var match = PieceFormatPattern().Match(Path.GetFileName(partPath));
        if (match.Success)
            return match.Groups["id"].Value;

        var chosen = (data?.FormatID ?? string.Empty).Split('+', StringSplitOptions.RemoveEmptyEntries);
        return chosen.Length == 1 ? chosen[0] : null;
    }

    /// <summary>The exact size yt-dlp gives for a format; an approximate size does not count.</summary>
    internal static long? ExactSizeOf(string? formatId, VideoData? data)
    {
        if (formatId == null || data?.Formats == null)
            return null;
        var format = data.Formats.FirstOrDefault(f => string.Equals(f.FormatId, formatId, StringComparison.Ordinal));
        return format?.FileSize is > 0 ? format.FileSize : null;
    }

    private static bool SameConnection(string? before, string? now) =>
        string.Equals(before ?? string.Empty, now ?? string.Empty, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\.f(?<id>[\w-]+)\.\w+(\.part)?$", RegexOptions.IgnoreCase)]
    private static partial Regex PieceFormatPattern();
}
