using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Parts of videos (Add Download's time range): see <see cref="WholeVideoForParts"/>.</summary>
public partial class DownloadService
{
    /// <summary>
    /// How the parts of the item (and those a profile's own options name) are downloaded: cut out of the whole video where
    /// FFmpeg, which fetches parts for yt-dlp, would leave the VPN route or the proxy, else by yt-dlp itself. Null when no
    /// part is wanted. Throws when a part cannot be had without leaving them.
    /// </summary>
    /// <param name="usesStreamlink">Streamlink records the item: it takes no options of yt-dlp.</param>
    private WholeVideoForParts? WholeVideoFor(DownloadItem item, OptionSet options, string? route, string output, FileNameRules fileNames,
        bool usesStreamlink, TerminalInstance terminal)
    {
        // youtube-dl knows no parts: the item's were refused, a profile's are left out
        if (usesStreamlink || DownloaderChoice.IsYoutubeDl(_settings.YtDlpPath))
            return null;

        var own = WholeVideoForParts.SectionsOf(options);
        var sections = string.Join(',', new[] { item.DownloadSections?.Trim() ?? string.Empty }.Concat(own).Where(s => s.Length > 0));
        if (sections.Length == 0)
            return null;

        var routed = !string.IsNullOrWhiteSpace(route) && !VpnRoutes.IsDirect(route);
        var proxy = routed ? null : FFmpegProxy.Ignored(options);
        var readable = DownloadSectionParser.TryReadRanges(sections, out var parts);
        var key = $"{item.Url}\n{sections}";
        var temporaryFolder = FileTypeNames.TemporaryPath(fileNames, Path.GetDirectoryName(output) ?? string.Empty);
        var fetched = new WholeVideoForParts(null, output, key, temporaryFolder, several: own.Count > 0 || !readable || parts.Count > 1);
        var cut = new WholeVideoForParts(parts, output, key, temporaryFolder);
        if (!routed && proxy == null)
        {
            // Kept by an attempt on a route or through such a proxy: not needed any more
            DeleteWholeVideo(cut, terminal);
            // Parts only the profile names come as yt-dlp does them. A recording is stopped and kept where the video belongs
            return string.IsNullOrWhiteSpace(item.DownloadSections) || item.IsLiveRecording ? null : fetched;
        }

        DeleteWholeVideo(fetched, terminal);
        var name = sections.TrimStart('*');
        var through = routed ? $"VPN route {route}" : $"proxy {ProxyList.Redact(proxy!)}";
        if (!readable)
            throw WholeVideoForParts.Refused(name, through, "that is not a time range that can be cut.");
        if (item.IsLiveRecording)
            throw WholeVideoForParts.Refused(name, through, "that is not possible with a running livestream. Record it without a time range.");
        if (CutService?.IsFFmpegAvailable() != true)
            throw WholeVideoForParts.Refused(name, through, "FFmpeg, which cuts it, was not found. Set it in Settings → Tools & updates, or install it there.");

        _logger.LogInformation("Part {Sections} through the {Through}: downloading the whole video into {Folder}, Url={Url}", name, through, cut.Folder, item.Url);
        terminal.AppendLine(routed
            ? $"VPN route {route}: the whole video is downloaded, because a part of it would be fetched outside the route. {name} is cut out of it afterwards."
            : $"P{through[1..]}: the whole video is downloaded, because FFmpeg, which fetches parts, cannot use this proxy. {name} is cut out of it afterwards.");
        return cut;
    }

    /// <summary>Points yt-dlp at the download's own folder. Called once everything that follows from the finished file's place is set.</summary>
    /// <returns>The download archive that was set, to list the video in once its part is saved.</returns>
    private string? ApplyWholeVideo(OptionSet options, WholeVideoForParts whole, DownloadItem item, TerminalInstance terminal)
    {
        options.Output = whole.Output;
        if (!whole.IsCut)
        {
            ApplyDownloadSections(options, item.DownloadSections);
        }
        else
        {
            WholeVideoForParts.LeaveOutSections(options);
            if (WholeVideoForParts.LeaveOutOptions(options) is { Count: > 0 } leftOut)
            {
                _logger.LogInformation("Left out for a part of a video: {Options}", string.Join(", ", leftOut));
                terminal.AppendLine($"Left out, as only a part of the video is kept: {string.Join(", ", leftOut)}");
            }
        }

        // It would skip another part of the same video, and this one once more when it could not be cut
        return DownloadArchive.TakeOut(options);
    }

    /// <summary>
    /// Moves the parts yt-dlp fetched, with the files saved beside each, where the download's files go, under names nothing
    /// has there yet. Returns the first part's file and the files beside it.
    /// </summary>
    private (string Path, IReadOnlyList<string> SideFiles) MoveParts(WholeVideoForParts whole, DownloadItem item, string file,
        IReadOnlyList<string> sideFiles, OptionSet options, TerminalInstance terminal)
    {
        if (!whole.Contains(file))
        {
            // yt-dlp says it saved the part somewhere else: that file is the part, and it stays there
            _logger.LogWarning("The part is not in {Folder} but {Path}: {Url}", whole.Folder, file, item.Url);
            DeleteWholeVideo(whole, terminal);
            return (file, sideFiles);
        }

        if (!File.Exists(file))
            throw WholeVideoForParts.NotCut(item.DownloadSections!.Trim().TrimStart('*'), $"the downloaded file is not in {whole.Folder}");

        var folders = whole.HasPartFolders ? Directory.GetDirectories(whole.Folder).OrderBy(StartOf).ToArray() : [whole.Folder];
        var saved = new List<string>();
        try
        {
            string? first = null;
            var moved = new List<string>();
            foreach (var partFolder in folders)
            {
                var all = Directory.GetFiles(partFolder, "*", SearchOption.AllDirectories);
                var media = all.Where(f => MediaFileExtensions.Contains(Path.GetExtension(f))).ToList();
                // The other files yt-dlp was told to keep (-k) stand beside the finished one
                var part = media.Contains(file) ? file
                    : media.FirstOrDefault(f => !IsFormatPart(f) && Path.GetExtension(f) == Path.GetExtension(file)) ?? media.FirstOrDefault(f => !IsFormatPart(f));
                if (part == null)
                    continue;

                var folder = Path.GetDirectoryName(Path.Combine(whole.FinalFolder, Path.GetRelativePath(partFolder, part)))!;
                Directory.CreateDirectory(folder);
                var stem = Path.GetFileNameWithoutExtension(part);
                var name = MoveUnderFreeName([part, .. media.Where(f => f != part && KeepsVideo(options))], folder, stem, saved);
                var target = Path.Combine(folder, name + Path.GetExtension(part));
                NoteMadeFile(item, target);
                _logger.LogInformation("Part saved: {Path}, Url={Url}", target, item.Url);
                terminal.AppendLine($"Saved the part as {target}");
                var beside = MoveSideFiles(all.Except(media), folder, stem, name);
                if (first != null)
                    continue;
                first = target;
                moved = beside;
            }

            DeleteWholeVideo(whole, terminal);
            return (first!, [.. sideFiles.Where(f => !whole.Contains(f)), .. moved]);
        }
        catch
        {
            foreach (var part in saved)
                CleanupPartialFile(part, "The other parts could not be saved");
            throw;
        }

        // "90.0-120.0"
        static double StartOf(string folder) =>
            double.TryParse(Path.GetFileName(folder).Split('-')[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var start) ? start : 0;
    }

    /// <summary>
    /// Cuts the parts out of the whole video and puts them, with the files saved beside it, where the download's files go.
    /// Nothing of the whole video is left. Returns the first part's file and the files beside it.
    /// </summary>
    private async Task<(string Path, IReadOnlyList<string> SideFiles)> CutPartsAsync(WholeVideoForParts whole, DownloadItem item, string wholeFile,
        IReadOnlyList<string> sideFiles, OptionSet options, TerminalInstance terminal, CancellationToken cancellationToken)
    {
        if (!whole.Contains(wholeFile) || !File.Exists(wholeFile))
            throw WholeVideoForParts.NotCut(WholeVideoForParts.Describe(whole.Parts[0]), $"the downloaded file is not in {whole.Folder}");

        item.ProgressInfo = "Cutting...";
        var exact = WholeVideoForParts.CutsExactly(options);
        var cutFolder = Path.Combine(whole.Folder, "cut");
        var all = Directory.EnumerateFiles(whole.Folder, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(whole.Folder, f).StartsWith("cut" + Path.DirectorySeparatorChar, StringComparison.Ordinal)).ToList();
        // Beside the finished file only files the profile keeps are media too ("Keep the original files")
        var media = all.Where(f => MediaFileExtensions.Contains(Path.GetExtension(f)) && !AppPaths.SamePath(f, wholeFile)).Prepend(wholeFile)
            .Take(KeepsVideo(options) ? int.MaxValue : 1).ToList();
        var folder = Path.GetDirectoryName(Path.Combine(whole.FinalFolder, Path.GetRelativePath(whole.Folder, wholeFile)))!;
        var stem = Path.GetFileNameWithoutExtension(wholeFile);
        var saved = new List<string>();
        try
        {
            string? first = null;
            var moved = new List<string>();
            for (var i = 0; i < whole.Parts.Count; i++)
            {
                var part = whole.Parts[i];
                var cuts = new List<string>();
                foreach (var file in media)
                {
                    var cut = Path.Combine(cutFolder, i.ToString(System.Globalization.CultureInfo.InvariantCulture), Path.GetFileName(file));
                    var problem = await CutService!.CutPartAsync(file, part.Start, part.End, cut, exact, cancellationToken);
                    if (problem == null)
                        cuts.Add(cut);
                    else if (file == wholeFile)
                        throw WholeVideoForParts.NotCut(WholeVideoForParts.Describe(part), problem);
                    else
                        terminal.AppendLine($"{Path.GetFileName(file)} is not kept, its part could not be cut: {problem}");
                }

                // The last look before files appear in the download's folder
                cancellationToken.ThrowIfCancellationRequested();
                Directory.CreateDirectory(folder);
                var name = MoveUnderFreeName(cuts, folder, stem, saved);
                var target = Path.Combine(folder, name + Path.GetExtension(wholeFile));
                NoteMadeFile(item, target);
                terminal.AppendLine($"Cut {WholeVideoForParts.Describe(part)} out of the whole video: {target}");
                _logger.LogInformation("Part {Part} cut out of {Whole}: {Path}", WholeVideoForParts.Describe(part), wholeFile, target);
                if (first != null)
                    continue;
                first = target;
                moved.AddRange(MoveSideFiles(all.Except(media), folder, stem, name));
            }

            DeleteWholeVideo(whole, terminal);
            return (first!, [.. sideFiles.Where(f => !whole.Contains(f)), .. moved]);
        }
        catch
        {
            // A part of what was asked for is no finished download
            foreach (var file in saved)
                CleanupPartialFile(file, "The other parts could not be cut");
            throw;
        }
    }

    /// <summary>Moves the cut files to <paramref name="folder"/>, under a name none of them has there yet. Returns the name.</summary>
    private static string MoveUnderFreeName(IReadOnlyList<string> cuts, string folder, string stem, List<string> saved)
    {
        for (var number = 1; ; number++)
        {
            var name = number == 1 ? stem : $"{stem} ({number})";
            // "Talk.f137.mp4" keeps its ending
            var targets = cuts.Select(cut => Path.Combine(folder, Renamed(Path.GetFileName(cut), stem, name))).ToList();
            if (targets.Any(Path.Exists))
                continue;
            for (var i = 0; i < cuts.Count; i++)
            {
                try
                {
                    File.Move(cuts[i], targets[i]);
                }
                catch (IOException) when (i == 0 && File.Exists(cuts[i]) && File.Exists(targets[i]))
                {
                    // Another download took the name since
                    break;
                }

                saved.Add(targets[i]);
                if (i == cuts.Count - 1)
                    return name;
            }
        }
    }

    /// <summary>Moves the subtitles, thumbnail and details beside the first part. One that is there already stays, as with yt-dlp.</summary>
    private List<string> MoveSideFiles(IEnumerable<string> files, string folder, string stem, string name)
    {
        var moved = new List<string>();
        foreach (var file in files.Where(f => !IsUnfinished(f)))
        {
            var target = Path.Combine(folder, Renamed(Path.GetFileName(file), stem, name));
            try
            {
                if (!File.Exists(target))
                    File.Move(file, target);
                moved.Add(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Could not move {File} to {Target}: {Error}", file, target, ex.Message);
            }
        }

        return moved;

        static bool IsUnfinished(string file) =>
            Path.GetExtension(file) is ".part" or ".ytdl" or ".temp" || MediaFileExtensions.Contains(Path.GetExtension(file));
    }

    private static string Renamed(string file, string stem, string name) =>
        file.StartsWith(stem + ".", StringComparison.Ordinal) ? name + file[stem.Length..] : file;

    /// <summary>
    /// The download ended without its part. What there is of the whole video is kept when a later attempt continues it
    /// (as Settings say, never after a cancel or a failed cut), and the log says where; else all of it is deleted.
    /// </summary>
    private void SettleWholeVideo(WholeVideoForParts? whole, string? wholeFile, DownloadItem item, Video video, TerminalInstance terminal, bool cancelled)
    {
        if (whole == null)
            return;
        // Pausing, and closing the application, stop it in the same way as a cancel but set their own status first
        var continues = cancelled ? item.Status is Models.DownloadStatus.Paused or Models.DownloadStatus.Queued : wholeFile == null;
        if (item.KeepUnprovenFiles || (_settings.KeepPartialDownloads && continues))
        {
            if (!Directory.Exists(whole.Folder))
                return;
            video.PartialFilePath = wholeFile ?? video.PartialFilePath;
            _logger.LogInformation("What was downloaded of {Content} is kept in {Folder}: {Url}", whole.Content, whole.Folder, item.Url);
            terminal.AppendLine($"What was downloaded of {whole.Content} is kept in {whole.Folder}, to continue it.");
            return;
        }

        DeleteWholeVideo(whole, terminal);
        if (whole.Contains(video.PartialFilePath))
            video.PartialFilePath = null;
    }

    private void DeleteWholeVideo(WholeVideoForParts whole, TerminalInstance terminal)
    {
        if (WholeVideoForParts.Delete(whole.Folder) is not { } problem)
            return;
        _logger.LogWarning("Could not delete {Content} in {Folder}: {Error}", whole.Content, whole.Folder, problem);
        terminal.AppendLine($"What was downloaded of {whole.Content} could not be deleted from {whole.Folder}: {problem}");
    }

    /// <summary>Lists the video in the archive its part was downloaded without.</summary>
    private void ListInArchive(string? archive, VideoData? data)
    {
        if (archive == null || string.IsNullOrWhiteSpace(data?.ExtractorKey) || string.IsNullOrWhiteSpace(data.ID))
            return;
        try
        {
            DownloadArchive.Add(archive, data.ExtractorKey, data.ID);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Could not list {Id} in the download archive {Archive}: {Error}", data.ID, archive, ex.Message);
        }
    }

    /// <summary>Whether yt-dlp keeps the files it merges or converts (-k), by its last word on it.</summary>
    internal static bool KeepsVideo(OptionSet options)
    {
        var keeps = options.KeepVideo;
        foreach (var flag in (options.CustomOptions ?? []).SelectMany(o => o.OptionStrings))
        {
            if (VpnRouteArguments.Means(flag, "--keep-video", "--k") || VpnRouteArguments.HasShort(flag, 'k'))
                keeps = true;
            else if (VpnRouteArguments.Means(flag, "--no-keep-video", "--no-k"))
                keeps = false;
        }

        return keeps;
    }
}
