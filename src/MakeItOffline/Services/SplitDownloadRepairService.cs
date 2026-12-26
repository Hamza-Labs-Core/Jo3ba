using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Probed stream summary for a single media file.</summary>
public sealed record MediaStreamSummary(
    bool HasVideo,
    bool HasAudio,
    string? VideoCodec,
    string? AudioCodec,
    int? Width,
    int? Height,
    TimeSpan? Duration)
{
    /// <summary>How many sound tracks there are, for example one per language.</summary>
    public int AudioTracks { get; init; } = HasAudio ? 1 : 0;

    /// <summary>The channels of the first sound track (2: stereo); 0 when it is not known.</summary>
    public int AudioChannels { get; init; } = HasAudio ? 1 : 0;

    public bool IsVideoOnly => HasVideo && !HasAudio;
    public bool IsAudioOnly => HasAudio && !HasVideo;
    public bool HasBoth => HasVideo && HasAudio;
}

/// <summary>Result of running FFmpeg lossless stream muxing.</summary>
public sealed record SplitMuxResult(bool Success, string? ErrorMessage, string? CommandLine = null);

/// <summary>How a split video + audio pair was discovered on disk.</summary>
public enum SplitPairSourceKind
{
    /// <summary>yt-dlp format pieces such as <c>Title.f137.mp4</c> + <c>Title.f140.m4a</c>.</summary>
    FormatPiece,

    /// <summary>Same-stem files where the video has no audio track (e.g. <c>Title.mp4</c> + <c>Title.m4a</c>).</summary>
    SameStem,

    /// <summary>One piece without its counterpart, beside the finished file (e.g. <c>Title.f251.webm</c> + <c>Title.mp4</c>).</summary>
    Leftover
}

/// <summary>A discovered pair of separate video and audio files that belong to one download.</summary>
public sealed record SplitDownloadPair(
    string Folder,
    string BaseStem,
    string VideoPath,
    string AudioPath,
    long VideoSizeBytes,
    long AudioSizeBytes,
    string OutputPath,
    string OutputExtension,
    SplitPairSourceKind SourceKind,
    bool MergedFileAlreadyExists,
    string? ExistingMergedPath,
    MediaStreamSummary? VideoProbe,
    MediaStreamSummary? AudioProbe,
    IReadOnlyList<string> ExtraPiecePaths);

/// <summary>Progress reported while scanning folders for split downloads.</summary>
public sealed record SplitScanProgress(int FoldersScanned, int FilesExamined, int PairsFound, string CurrentFolder);

/// <summary>Summary of scanning folders for unmerged video + audio downloads.</summary>
public sealed record SplitScanResult(
    IReadOnlyList<SplitDownloadPair> Pairs,
    IReadOnlyList<string> FoldersScanned,
    IReadOnlyList<string> MissingFolders,
    int PartialFilesSkipped,
    bool FFmpegAvailable,
    string? ErrorMessage = null);

/// <summary>Outcome of repairing one split download pair.</summary>
public sealed record SplitRepairItemResult(
    SplitDownloadPair Pair,
    bool Success,
    string? OutputPath,
    long OutputSizeBytes,
    bool DeletedOriginals,
    int? LinkedVideoId,
    string? LinkedVideoTitle,
    string? ErrorMessage = null,
    string? PreservedOriginalVideoPath = null) : ShownRecord;

/// <summary>Outcome of verifying a merged file and deleting leftover split source files.</summary>
public sealed record SplitOriginalsCleanupResult(
    SplitDownloadPair Pair,
    bool Success,
    bool VerifiedHealthy,
    int DeletedFileCount,
    long ReclaimedBytes,
    MediaStreamSummary? MergedProbe,
    int? LinkedVideoId = null,
    string? ErrorMessage = null);

/// <summary>Outcome of directly deleting split source files (e.g. corrupt or failed-merge splits) from disk.</summary>
public sealed record SplitFilesDeleteResult(
    SplitDownloadPair Pair,
    bool Success,
    int DeletedFileCount,
    long ReclaimedBytes,
    string? ErrorMessage = null);

/// <summary>Abstraction around FFmpeg / FFprobe for probing streams and lossless muxing.</summary>
public interface ISplitMediaTool
{
    bool IsFFmpegAvailable(string? configuredFFmpegPath);
    string? ResolveFFmpegExecutable(string? configuredFFmpegPath);
    string? ResolveFFprobeExecutable(string? configuredFFmpegPath);
    Task<MediaStreamSummary?> ProbeAsync(string filePath, string? configuredFFmpegPath, CancellationToken cancellationToken = default);
    Task<SplitMuxResult> MuxAsync(string videoPath, string audioPath, string outputPath, string? configuredFFmpegPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// A part of the first sound track (<see cref="SoundMatch.Rate"/> samples a second for each channel, the channels in
    /// turn); null when it cannot be read.
    /// </summary>
    Task<short[]?> ReadSoundAsync(string filePath, TimeSpan start, TimeSpan length, int channels, string? configuredFFmpegPath, CancellationToken cancellationToken = default) =>
        Task.FromResult<short[]?>(null);
}

/// <summary>Default FFmpeg / FFprobe runner using ProcessStartInfo.ArgumentList (safe for spaces and Unicode).</summary>
public sealed class FfmpegSplitMediaTool : ISplitMediaTool
{
    private readonly ILoggerService _logger;

    public FfmpegSplitMediaTool(ILoggerService? logger = null)
    {
        _logger = logger ?? LoggerService.ForContext<FfmpegSplitMediaTool>();
    }

    public bool IsFFmpegAvailable(string? configuredFFmpegPath) =>
        ResolveFFmpegExecutable(configuredFFmpegPath) != null;

    public string? ResolveFFmpegExecutable(string? configuredFFmpegPath) =>
        ResolveExecutable(configuredFFmpegPath, "ffmpeg");

    public string? ResolveFFprobeExecutable(string? configuredFFmpegPath)
    {
        var ffmpeg = ResolveFFmpegExecutable(configuredFFmpegPath);
        if (!string.IsNullOrWhiteSpace(ffmpeg) && Path.IsPathRooted(ffmpeg))
        {
            var dir = Path.GetDirectoryName(ffmpeg);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var exeName = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
                var sibling = Path.Combine(dir, exeName);
                if (File.Exists(sibling))
                    return sibling;
            }
        }

        return ResolveExecutable("ffprobe", "ffprobe");
    }

    public async Task<MediaStreamSummary?> ProbeAsync(
        string filePath,
        string? configuredFFmpegPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        var ffprobe = ResolveFFprobeExecutable(configuredFFmpegPath);
        if (ffprobe == null)
            return null;

        var psi = new ProcessStartInfo(ffprobe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-show_entries");
        psi.ArgumentList.Add("stream=codec_type,codec_name,width,height,channels");
        psi.ArgumentList.Add("-show_entries");
        psi.ArgumentList.Add("format=duration");
        psi.ArgumentList.Add("-of");
        psi.ArgumentList.Add("json");
        psi.ArgumentList.Add(filePath);

        try
        {
            using var process = Process.Start(psi);
            if (process == null)
                return null;

            using var reg = cancellationToken.Register(() => TryKill(process));
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                _logger.LogDebug("ffprobe returned {ExitCode} for {FilePath}: {Stderr}", process.ExitCode, filePath, stderr.Trim());
                return null;
            }

            return ParseProbeJson(stdout);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug("ffprobe failed for {FilePath}: {Error}", filePath, ex.Message);
            return null;
        }
    }

    public async Task<short[]?> ReadSoundAsync(
        string filePath,
        TimeSpan start,
        TimeSpan length,
        int channels,
        string? configuredFFmpegPath,
        CancellationToken cancellationToken = default)
    {
        if (ResolveFFmpegExecutable(configuredFFmpegPath) is not { } ffmpeg)
            return null;
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        foreach (var argument in (string[])["-v", "error", "-nostdin", "-ss", Seconds(start), "-t", Seconds(length), "-i", filePath,
                     "-map", "0:a:0", "-ac", channels.ToString(CultureInfo.InvariantCulture), "-ar", SoundMatch.Rate.ToString(CultureInfo.InvariantCulture), "-f", "s16le", "-"])
            psi.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(psi);
            if (process == null)
                return null;
            using var reg = cancellationToken.Register(() => TryKill(process));
            using var sound = new MemoryStream();
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.StandardOutput.BaseStream.CopyToAsync(sound, cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var stderr = await stderrTask;
            if (process.ExitCode != 0)
            {
                _logger.LogDebug("ffmpeg returned {ExitCode} for the sound of {FilePath}: {Stderr}", process.ExitCode, filePath, stderr.Trim());
                return null;
            }

            return System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(sound.ToArray()).ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug("ffmpeg could not read the sound of {FilePath}: {Error}", filePath, ex.Message);
            return null;
        }
    }

    public async Task<SplitMuxResult> MuxAsync(
        string videoPath,
        string audioPath,
        string outputPath,
        string? configuredFFmpegPath,
        CancellationToken cancellationToken = default)
    {
        var ffmpeg = ResolveFFmpegExecutable(configuredFFmpegPath);
        if (ffmpeg == null)
        {
            return new SplitMuxResult(false, "FFmpeg was not found. Configure FFmpeg in Settings → Tools & updates.");
        }

        var args = new List<string>
        {
            "-hide_banner",
            "-loglevel", "error",
            "-y",
            "-i", videoPath,
            "-i", audioPath,
            "-map", "0:v:0",
            "-map", "1:a:0",
            "-c", "copy"
        };

        if (outputPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
            outputPath.EndsWith(".m4v", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-movflags");
            args.Add("+faststart");
        }

        args.Add(outputPath);

        var commandLine = $"{ffmpeg} {string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}";
        _logger.LogInformation("Running FFmpeg split-stream mux: {Command}", commandLine);

        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        var sw = Stopwatch.StartNew();
        try
        {
            using var process = Process.Start(psi);
            if (process == null)
                return new SplitMuxResult(false, "Could not start FFmpeg process.", commandLine);

            using var reg = cancellationToken.Register(() => TryKill(process));
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            _ = await stdoutTask;
            var stderr = (await stderrTask).Trim();

            if (process.ExitCode != 0)
            {
                _logger.LogWarning("FFmpeg mux failed in {ElapsedMs}ms (exit {ExitCode}): {Stderr}",
                    sw.ElapsedMilliseconds, process.ExitCode, stderr);
                var message = string.IsNullOrWhiteSpace(stderr)
                    ? $"FFmpeg exited with code {process.ExitCode}."
                    : stderr;
                return new SplitMuxResult(false, message, commandLine);
            }

            _logger.LogInformation("FFmpeg mux completed in {ElapsedMs}ms -> {OutputPath}", sw.ElapsedMilliseconds, outputPath);
            return new SplitMuxResult(true, null, commandLine);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("FFmpeg mux cancelled after {ElapsedMs}ms -> {OutputPath}", sw.ElapsedMilliseconds, outputPath);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "FFmpeg mux threw an exception for {OutputPath}", outputPath);
            return new SplitMuxResult(false, ex.Message, commandLine);
        }
    }

    internal static MediaStreamSummary? ParseProbeJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var hasVideo = false;
            var hasAudio = false;
            var audioTracks = 0;
            var audioChannels = 0;
            string? videoCodec = null;
            string? audioCodec = null;
            int? width = null;
            int? height = null;

            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    var codecType = stream.TryGetProperty("codec_type", out var ct) ? ct.GetString() : null;
                    var codecName = stream.TryGetProperty("codec_name", out var cn) ? cn.GetString() : null;

                    if (string.Equals(codecType, "video", StringComparison.OrdinalIgnoreCase))
                    {
                        // Ignore attached cover-art picture streams when codec is mjpeg/png and audio is present
                        if (string.Equals(codecName, "mjpeg", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(codecName, "png", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        hasVideo = true;
                        videoCodec ??= codecName;
                        if (width == null && stream.TryGetProperty("width", out var w) && w.TryGetInt32(out var wVal))
                            width = wVal;
                        if (height == null && stream.TryGetProperty("height", out var h) && h.TryGetInt32(out var hVal))
                            height = hVal;
                    }
                    else if (string.Equals(codecType, "audio", StringComparison.OrdinalIgnoreCase))
                    {
                        hasAudio = true;
                        if (audioTracks++ == 0 && stream.TryGetProperty("channels", out var c) && c.TryGetInt32(out var channels))
                            audioChannels = channels;
                        audioCodec ??= codecName;
                    }
                }
            }

            TimeSpan? duration = null;
            if (root.TryGetProperty("format", out var format) &&
                format.ValueKind == JsonValueKind.Object &&
                format.TryGetProperty("duration", out var dur) &&
                dur.ValueKind == JsonValueKind.String &&
                double.TryParse(dur.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                seconds > 0 && !double.IsInfinity(seconds) && !double.IsNaN(seconds))
            {
                duration = TimeSpan.FromSeconds(seconds);
            }

            return new MediaStreamSummary(hasVideo, hasAudio, videoCodec, audioCodec, width, height, duration) { AudioTracks = audioTracks, AudioChannels = audioChannels };
        }
        catch
        {
            return null;
        }
    }

    internal static string? ResolveExecutable(string? configuredPath, string defaultName)
    {
        var tool = string.IsNullOrWhiteSpace(configuredPath) ? defaultName : configuredPath.Trim().Trim('"');
        var exeName = OperatingSystem.IsWindows() ? $"{defaultName}.exe" : defaultName;

        if (Path.IsPathRooted(tool) || tool.Contains(Path.DirectorySeparatorChar) || tool.Contains(Path.AltDirectorySeparatorChar))
        {
            if (File.Exists(tool))
                return tool;
            if (Directory.Exists(tool))
            {
                var inside = Path.Combine(tool, exeName);
                if (File.Exists(inside))
                    return inside;
            }

            return null;
        }

        var extensions = OperatingSystem.IsWindows() && !Path.HasExtension(tool)
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE").Split(';', StringSplitOptions.RemoveEmptyEntries)
            : [string.Empty];

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var cleanedDir = dir.Trim().Trim('"');
            if (string.IsNullOrEmpty(cleanedDir))
                continue;
            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(cleanedDir, tool + ext);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
    }
}

/// <summary>
/// Scans folders for downloads split into separate video and audio files (yt-dlp <c>.f###</c> pieces or same-stem
/// video-only + audio-only pairs), merges them losslessly via FFmpeg (<c>-c copy</c>), optionally removes the split
/// source files after verification, and updates matching entries in the library database.
/// </summary>
public sealed partial class SplitDownloadRepairService
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mkv", ".m4v", ".mov", ".avi", ".flv", ".ts"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".m4a", ".opus", ".ogg", ".aac", ".mp3", ".flac", ".wav", ".mka", ".weba"
    };

    private static readonly string[] MergedCandidateExtensions = [".mp4", ".mkv", ".webm", ".m4v", ".mov"];

    /// <summary>Well-known YouTube / yt-dlp audio-only numeric format IDs (used when ffprobe is unavailable).</summary>
    private static readonly HashSet<string> KnownAudioFormatIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "139", "140", "141", "171", "172", "249", "250", "251", "256", "258", "325", "327", "328", "380", "599", "600"
    };

    private readonly IDbContextFactory<MakeItOfflineDbContext> _contextFactory;
    private readonly AppSettings _settings;
    private readonly ILoggerService _logger;
    private readonly ISplitMediaTool _mediaTool;

    public SplitDownloadRepairService(
        IDbContextFactory<MakeItOfflineDbContext> contextFactory,
        AppSettings settings,
        ILoggerService? logger = null,
        ISplitMediaTool? mediaTool = null)
    {
        _contextFactory = contextFactory;
        _settings = settings;
        _logger = logger ?? LoggerService.ForContext<SplitDownloadRepairService>();
        _mediaTool = mediaTool ?? new FfmpegSplitMediaTool(_logger);
    }

    public bool IsFFmpegAvailable() => _mediaTool.IsFFmpegAvailable(_settings.FFmpegPath);

    /// <summary>Returns all library folders (channel/playlist folders, app download folder, Tartube folder).</summary>
    public async Task<IReadOnlyList<string>> GetLibraryScanFoldersAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var channelFolders = await context.Channels.AsNoTracking()
            .Where(c => c.DownloadFolder != null && c.DownloadFolder != "")
            .Select(c => c.DownloadFolder)
            .ToListAsync(cancellationToken);
        var playlistFolders = await context.Playlists.AsNoTracking()
            .Where(p => p.DownloadFolder != null && p.DownloadFolder != "")
            .Select(p => p.DownloadFolder)
            .ToListAsync(cancellationToken);

        return ScanFolders.ForAll(
            channelFolders.Concat(playlistFolders),
            _settings.DownloadFolder,
            tartubeFolder: null);
    }

    /// <summary>Scans <paramref name="folders"/> (recursively) for unmerged video + audio pairs.</summary>
    public async Task<SplitScanResult> ScanAsync(
        IReadOnlyList<string> folders,
        bool probeStreams = true,
        IProgress<SplitScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var ffmpegAvailable = IsFFmpegAvailable();
        var roots = FileScannerService.OutermostFolders(folders);
        var missing = roots.Where(f => !Directory.Exists(f)).ToList();
        var existingRoots = roots.Where(Directory.Exists).ToList();

        _logger.LogInformation(
            "Split download scan started: Roots={Roots}, Missing={Missing}, ProbeStreams={ProbeStreams}, FFmpegAvailable={FFmpegAvailable}",
            existingRoots.Count, missing.Count, probeStreams, ffmpegAvailable);

        if (existingRoots.Count == 0)
        {
            var missingText = missing.Count > 0 ? string.Join(", ", missing) : "(no folder)";
            return new SplitScanResult(
                [],
                [],
                missing,
                0,
                ffmpegAvailable,
                $"Directory not found: {missingText}");
        }

        var pairs = new List<SplitDownloadPair>();
        var foldersScanned = 0;
        var filesExamined = 0;
        var partialsSkipped = 0;
        var visitedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in existingRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var dir in EnumerateDirectoriesSafe(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!visitedDirs.Add(dir))
                    continue;

                foldersScanned++;
                string[] files;
                try
                {
                    files = Directory.GetFiles(dir);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    _logger.LogDebug("Skipped unreadable directory during split scan: {Dir} ({Error})", dir, ex.Message);
                    continue;
                }

                filesExamined += files.Length;
                if (foldersScanned == 1 || foldersScanned % 10 == 0)
                {
                    progress?.Report(new SplitScanProgress(foldersScanned, filesExamined, pairs.Count, dir));
                }

                var folderPairs = await AnalyzeFolderAsync(dir, files, probeStreams, () => partialsSkipped++, cancellationToken);
                if (folderPairs.Count > 0)
                {
                    pairs.AddRange(folderPairs);
                    progress?.Report(new SplitScanProgress(foldersScanned, filesExamined, pairs.Count, dir));
                }
            }
        }

        var ordered = pairs
            .OrderBy(p => p.MergedFileAlreadyExists)
            .ThenBy(p => p.Folder, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.BaseStem, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _logger.LogInformation(
            "Split download scan finished in {ElapsedMs}ms: Folders={Folders}, Files={Files}, Pairs={Pairs}, PartialsSkipped={Partials}",
            sw.ElapsedMilliseconds, foldersScanned, filesExamined, ordered.Count, partialsSkipped);

        return new SplitScanResult(ordered, existingRoots, missing, partialsSkipped, ffmpegAvailable);
    }

    /// <summary>
    /// Losslessly merges one split pair into a single container via a temporary file, verifies the output,
    /// optionally deletes the original split files, and optionally links the finished video in SQLite.
    /// </summary>
    public async Task<SplitRepairItemResult> RepairPairAsync(
        SplitDownloadPair pair,
        bool deleteOriginals,
        bool updateDatabase,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Repairing split download: Stem={Stem}, SourceKind={Kind}, Video={Video}, Audio={Audio}, Output={Output}, DeleteOriginals={Delete}, UpdateDb={UpdateDb}",
            pair.BaseStem, pair.SourceKind, pair.VideoPath, pair.AudioPath, pair.OutputPath, deleteOriginals, updateDatabase);

        if (!File.Exists(pair.VideoPath))
            return Failure(pair, $"Video file not found: {Path.GetFileName(pair.VideoPath)}");
        if (!File.Exists(pair.AudioPath))
            return Failure(pair, $"Audio file not found: {Path.GetFileName(pair.AudioPath)}");

        var isSameStemInPlace = pair.SourceKind == SplitPairSourceKind.SameStem && PathsEqual(pair.OutputPath, pair.VideoPath);
        if (!isSameStemInPlace && File.Exists(pair.OutputPath) && new FileInfo(pair.OutputPath).Length > 0)
        {
            return Failure(pair, $"Merged output file already exists: {Path.GetFileName(pair.OutputPath)}");
        }

        var tempOutputPath = Path.Combine(
            pair.Folder,
            $".{SanitizeTempPrefix(pair.BaseStem)}.mio-merge-{Guid.NewGuid():N}{pair.OutputExtension}");

        try
        {
            var muxResult = await _mediaTool.MuxAsync(
                pair.VideoPath,
                pair.AudioPath,
                tempOutputPath,
                _settings.FFmpegPath,
                cancellationToken);

            if (!muxResult.Success)
            {
                TryDeleteFile(tempOutputPath);
                return Failure(pair, muxResult.ErrorMessage ?? "FFmpeg muxing failed.");
            }

            if (!File.Exists(tempOutputPath))
                return Failure(pair, "FFmpeg reported success, but the output file was not created.");

            var tempSize = new FileInfo(tempOutputPath).Length;
            if (tempSize <= 0)
            {
                TryDeleteFile(tempOutputPath);
                return Failure(pair, "FFmpeg produced an empty output file.");
            }

            // Verify merged streams when ffprobe is available
            var verifyProbe = await _mediaTool.ProbeAsync(tempOutputPath, _settings.FFmpegPath, cancellationToken);
            if (verifyProbe != null && !verifyProbe.HasBoth)
            {
                _logger.LogWarning(
                    "Split repair verification failed for {TempPath}: HasVideo={HasVideo}, HasAudio={HasAudio}",
                    tempOutputPath, verifyProbe.HasVideo, verifyProbe.HasAudio);
                TryDeleteFile(tempOutputPath);
                return Failure(pair, "Merged output did not contain both video and audio streams; original files were kept.");
            }

            // Atomically move temp output into final destination
            var deletedOriginals = false;
            string? preservedOriginalVideoPath = null;
            if (isSameStemInPlace)
            {
                var backupPath = $"{pair.VideoPath}.mio-orig.bak";
                if (File.Exists(backupPath))
                    backupPath = $"{pair.VideoPath}.{Guid.NewGuid():N}.mio-orig.bak";

                File.Move(pair.VideoPath, backupPath);
                try
                {
                    File.Move(tempOutputPath, pair.OutputPath);
                }
                catch
                {
                    // Roll back original video if moving merged output failed
                    TryDeleteFile(tempOutputPath);
                    if (!File.Exists(pair.VideoPath) && File.Exists(backupPath))
                        File.Move(backupPath, pair.VideoPath);
                    throw;
                }

                if (deleteOriginals)
                {
                    deletedOriginals = TryDeleteFile(backupPath) & TryDeleteFile(pair.AudioPath);
                }
                else
                {
                    var candidatePreservedPath = UniquePath(pair.Folder, $"{pair.BaseStem}.video-only", Path.GetExtension(pair.VideoPath));
                    try
                    {
                        File.Move(backupPath, candidatePreservedPath);
                        preservedOriginalVideoPath = candidatePreservedPath;
                        _logger.LogInformation("Kept original video-only file at {PreservedPath}", candidatePreservedPath);
                    }
                    catch (Exception ex)
                    {
                        preservedOriginalVideoPath = backupPath;
                        _logger.LogWarning("Could not rename backup {BackupPath}: {Error}", backupPath, ex.Message);
                    }
                }
            }
            else
            {
                File.Move(tempOutputPath, pair.OutputPath, overwrite: File.Exists(pair.OutputPath) && new FileInfo(pair.OutputPath).Length == 0);
                if (deleteOriginals)
                {
                    var delVideo = TryDeleteFile(pair.VideoPath);
                    var delAudio = TryDeleteFile(pair.AudioPath);
                    deletedOriginals = delVideo && delAudio;
                    _logger.LogInformation(
                        "Deleted split originals after verified merge: VideoDeleted={DelV}, AudioDeleted={DelA}",
                        delVideo, delAudio);
                }
            }

            var finalSize = new FileInfo(pair.OutputPath).Length;
            int? linkedId = null;
            string? linkedTitle = null;
            if (updateDatabase)
            {
                (linkedId, linkedTitle) = await LinkMergedFileInDatabaseAsync(pair, finalSize, cancellationToken);
            }

            _logger.LogInformation(
                "Split download repaired: Output={OutputPath}, Size={SizeBytes}, DeletedOriginals={Deleted}, LinkedVideoId={VideoId}",
                pair.OutputPath, finalSize, deletedOriginals, linkedId?.ToString() ?? "(none)");

            return new SplitRepairItemResult(
                pair,
                Success: true,
                OutputPath: pair.OutputPath,
                OutputSizeBytes: finalSize,
                DeletedOriginals: deletedOriginals,
                LinkedVideoId: linkedId,
                LinkedVideoTitle: linkedTitle,
                PreservedOriginalVideoPath: preservedOriginalVideoPath);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(tempOutputPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempOutputPath);
            _logger.LogError(ex, "Split download repair failed for {Stem}", pair.BaseStem);
            return Failure(pair, ex.Message);
        }
    }

    /// <summary>
    /// Verifies that the merged file exists, is non-empty, and passes ffprobe health checks (both video and audio
    /// streams, valid duration, not truncated). Only when healthy does it delete the leftover split source files.
    /// </summary>
    public async Task<SplitOriginalsCleanupResult> VerifyAndDeleteOriginalsAsync(
        SplitDownloadPair pair,
        string? mergedFilePath = null,
        string? preservedOriginalVideoPath = null,
        bool updateDatabase = true,
        CancellationToken cancellationToken = default)
    {
        if (pair.SourceKind == SplitPairSourceKind.Leftover)
            return await VerifyAndDeleteLeftoverAsync(pair, cancellationToken);

        var mergedPath = !string.IsNullOrWhiteSpace(mergedFilePath)
            ? mergedFilePath
            : !string.IsNullOrWhiteSpace(pair.ExistingMergedPath)
                ? pair.ExistingMergedPath
                : pair.OutputPath;

        _logger.LogInformation(
            "Verifying merged file before deleting split originals: Stem={Stem}, MergedPath={MergedPath}",
            pair.BaseStem, mergedPath);

        if (string.IsNullOrWhiteSpace(mergedPath) || !File.Exists(mergedPath))
        {
            const string msg = "Merged file does not exist on disk; split files were kept.";
            _logger.LogWarning("Cleanup refused for {Stem}: {Reason}", pair.BaseStem, msg);
            return new SplitOriginalsCleanupResult(pair, false, false, 0, 0, null, ErrorMessage: msg);
        }

        var mergedSize = SafeFileLength(mergedPath);
        if (mergedSize <= 0)
        {
            const string msg = "Merged file is empty (0 bytes); split files were kept.";
            _logger.LogWarning("Cleanup refused for {Stem}: {Reason}", pair.BaseStem, msg);
            return new SplitOriginalsCleanupResult(pair, false, false, 0, 0, null, ErrorMessage: msg);
        }

        var hasFFprobe = _mediaTool.ResolveFFprobeExecutable(_settings.FFmpegPath) != null;
        var probe = await _mediaTool.ProbeAsync(mergedPath, _settings.FFmpegPath, cancellationToken);

        if (probe != null)
        {
            if (!probe.HasVideo)
            {
                const string msg = "Merged file has no video stream; split files were kept.";
                _logger.LogWarning("Cleanup refused for {Stem}: {Reason}", pair.BaseStem, msg);
                return new SplitOriginalsCleanupResult(pair, false, false, 0, 0, probe, ErrorMessage: msg);
            }

            if (!probe.HasAudio)
            {
                const string msg = "Merged file has no audio stream; split files were kept.";
                _logger.LogWarning("Cleanup refused for {Stem}: {Reason}", pair.BaseStem, msg);
                return new SplitOriginalsCleanupResult(pair, false, false, 0, 0, probe, ErrorMessage: msg);
            }

            if (probe.Duration is { } mergedDur)
            {
                if (mergedDur <= TimeSpan.Zero)
                {
                    const string msg = "Merged file has zero/invalid duration; split files were kept.";
                    _logger.LogWarning("Cleanup refused for {Stem}: {Reason}", pair.BaseStem, msg);
                    return new SplitOriginalsCleanupResult(pair, false, false, 0, 0, probe, ErrorMessage: msg);
                }

                if (pair.VideoProbe?.Duration is { } sourceDur
                    && sourceDur > TimeSpan.FromSeconds(5)
                    && mergedDur < TimeSpan.FromTicks((long)(sourceDur.Ticks * 0.90)))
                {
                    var msg = $"Merged file appears truncated ({mergedDur:hh\\:mm\\:ss} vs source {sourceDur:hh\\:mm\\:ss}); split files were kept.";
                    _logger.LogWarning("Cleanup refused for {Stem}: {Reason}", pair.BaseStem, msg);
                    return new SplitOriginalsCleanupResult(pair, false, false, 0, 0, probe, ErrorMessage: msg);
                }
            }
        }
        else if (hasFFprobe)
        {
            const string msg = "Merged file failed ffprobe check (corrupt or unreadable); split files were kept.";
            _logger.LogWarning("Cleanup refused for {Stem}: {Reason}", pair.BaseStem, msg);
            return new SplitOriginalsCleanupResult(pair, false, false, 0, 0, null, ErrorMessage: msg);
        }
        else
        {
            // ffprobe is not installed: require the merged file to be at least half the larger split stream size
            var minExpectedSize = Math.Max(pair.VideoSizeBytes, pair.AudioSizeBytes) / 2;
            if (minExpectedSize > 0 && mergedSize < minExpectedSize)
            {
                const string msg = "Merged file is much smaller than the split source files (and ffprobe is unavailable); split files were kept.";
                _logger.LogWarning("Cleanup refused for {Stem}: {Reason}", pair.BaseStem, msg);
                return new SplitOriginalsCleanupResult(pair, false, false, 0, 0, null, ErrorMessage: msg);
            }
        }

        // Collect all split source files, guarding strictly that we NEVER delete the merged file itself
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(preservedOriginalVideoPath))
            candidates.Add(preservedOriginalVideoPath);
        else
            candidates.Add(pair.VideoPath);
        candidates.Add(pair.AudioPath);
        candidates.AddRange(pair.ExtraPiecePaths);

        var deletedCount = 0;
        long reclaimedBytes = 0;
        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(path) || PathsEqual(path, mergedPath) || !File.Exists(path))
                continue;

            var len = SafeFileLength(path);
            if (TryDeleteFile(path))
            {
                deletedCount++;
                reclaimedBytes += len;
            }
        }

        int? linkedId = null;
        if (updateDatabase)
        {
            var effectivePair = PathsEqual(pair.OutputPath, mergedPath)
                ? pair
                : pair with { OutputPath = mergedPath, OutputExtension = Path.GetExtension(mergedPath) };
            (linkedId, _) = await LinkMergedFileInDatabaseAsync(effectivePair, mergedSize, cancellationToken);
        }

        _logger.LogInformation(
            "Verified merged file and deleted {Deleted} split file(s) for {Stem}, freed {Bytes} bytes",
            deletedCount, pair.BaseStem, reclaimedBytes);

        return new SplitOriginalsCleanupResult(
            pair,
            Success: true,
            VerifiedHealthy: true,
            DeletedFileCount: deletedCount,
            ReclaimedBytes: reclaimedBytes,
            MergedProbe: probe,
            LinkedVideoId: linkedId);
    }

    /// <summary>
    /// Deletes the split video/audio source files for a pair directly from disk (e.g. after a failed merge or
    /// when discarding broken split files). Never deletes an existing merged output file.
    /// </summary>
    public SplitFilesDeleteResult DeleteSplitFiles(
        SplitDownloadPair pair,
        string? preservedOriginalVideoPath = null)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(preservedOriginalVideoPath))
            candidates.Add(preservedOriginalVideoPath);
        else
            candidates.Add(pair.VideoPath);
        candidates.Add(pair.AudioPath);
        candidates.AddRange(pair.ExtraPiecePaths);

        var protectedMergedPath = !string.IsNullOrWhiteSpace(pair.ExistingMergedPath)
            ? pair.ExistingMergedPath
            : null;

        var deletedCount = 0;
        long reclaimedBytes = 0;
        var failedFiles = new List<string>();

        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;

            if (protectedMergedPath != null && PathsEqual(path, protectedMergedPath))
                continue;

            var len = SafeFileLength(path);
            if (TryDeleteFile(path))
            {
                deletedCount++;
                reclaimedBytes += len;
            }
            else
            {
                failedFiles.Add(Path.GetFileName(path));
            }
        }

        if (failedFiles.Count > 0)
        {
            var err = $"Could not delete {string.Join(", ", failedFiles)} (file may be in use).";
            _logger.LogWarning("Failed to delete split files for {Stem}: {Error}", pair.BaseStem, err);
            return new SplitFilesDeleteResult(pair, Success: false, deletedCount, reclaimedBytes, err);
        }

        _logger.LogInformation(
            "Deleted {Deleted} split file(s) for {Stem}, freed {Bytes} bytes",
            deletedCount, pair.BaseStem, reclaimedBytes);

        return new SplitFilesDeleteResult(pair, Success: true, deletedCount, reclaimedBytes);
    }

    private async Task<List<SplitDownloadPair>> AnalyzeFolderAsync(
        string folder,
        string[] files,
        bool probeStreams,
        Action onPartialSkipped,
        CancellationToken cancellationToken)
    {
        var results = new List<SplitDownloadPair>();
        var formatGroups = new Dictionary<string, List<PieceInfo>>(StringComparer.OrdinalIgnoreCase);
        var normalVideosByStem = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var normalAudiosByStem = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            if (IsTemporaryOrPartial(fileName))
            {
                onPartialSkipped();
                continue;
            }

            var ext = Path.GetExtension(file);
            if (!VideoExtensions.Contains(ext) && !AudioExtensions.Contains(ext))
                continue;

            var nameWithoutExt = Path.GetFileNameWithoutExtension(file);
            var formatMatch = FormatSuffixRegex().Match(nameWithoutExt);
            if (formatMatch.Success)
            {
                var baseStem = formatMatch.Groups["stem"].Value;
                var formatId = formatMatch.Groups["fmt"].Value;
                if (!formatGroups.TryGetValue(baseStem, out var list))
                {
                    list = [];
                    formatGroups[baseStem] = list;
                }

                list.Add(new PieceInfo(file, ext, formatId, SafeFileLength(file)));
            }
            else if (VideoExtensions.Contains(ext))
            {
                if (!normalVideosByStem.TryGetValue(nameWithoutExt, out var list))
                {
                    list = [];
                    normalVideosByStem[nameWithoutExt] = list;
                }
                list.Add(file);
            }
            else if (AudioExtensions.Contains(ext))
            {
                if (!normalAudiosByStem.TryGetValue(nameWithoutExt, out var list))
                {
                    list = [];
                    normalAudiosByStem[nameWithoutExt] = list;
                }
                list.Add(file);
            }
        }

        // 1. Format-piece groups (e.g. Title.f137.mp4 + Title.f140.m4a, Title.f313.webm + Title.f251.webm)
        foreach (var (baseStem, pieces) in formatGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existingMerged = FindExistingMergedFile(folder, baseStem, excludePath: null);
            if (pieces.Count < 2 && existingMerged == null)
                continue;

            var classified = new List<ClassifiedPiece>(pieces.Count);
            foreach (var piece in pieces)
            {
                if (piece.SizeBytes <= 0)
                    continue;

                MediaStreamSummary? probe = probeStreams
                    ? await InTimeAsync(token => _mediaTool.ProbeAsync(piece.Path, _settings.FFmpegPath, token), cancellationToken)
                    : null;

                var role = ClassifyPiece(piece, probe);
                classified.Add(new ClassifiedPiece(piece, probe, role));
            }

            var videoPiece = classified
                .Where(c => c.Role == StreamRole.Video)
                .OrderByDescending(c => c.Probe?.Height ?? 0)
                .ThenByDescending(c => c.Piece.SizeBytes)
                .FirstOrDefault();

            var audioPiece = classified
                .Where(c => c.Role == StreamRole.Audio)
                .OrderByDescending(c => c.Piece.SizeBytes)
                .FirstOrDefault();

            if (videoPiece == null || audioPiece == null)
            {
                if (existingMerged != null)
                    results.AddRange(LeftoverRows(folder, baseStem, existingMerged, classified));
                continue;
            }

            var outputExt = ChooseOutputExtension(
                videoPiece.Piece.Extension,
                audioPiece.Piece.Extension,
                videoPiece.Probe,
                audioPiece.Probe);
            var outputPath = Path.Combine(folder, baseStem + outputExt);
            var extras = pieces
                .Select(p => p.Path)
                .Where(p => !PathsEqual(p, videoPiece.Piece.Path) && !PathsEqual(p, audioPiece.Piece.Path))
                .ToList();

            results.Add(new SplitDownloadPair(
                folder,
                baseStem,
                videoPiece.Piece.Path,
                audioPiece.Piece.Path,
                videoPiece.Piece.SizeBytes,
                audioPiece.Piece.SizeBytes,
                outputPath,
                outputExt,
                SplitPairSourceKind.FormatPiece,
                MergedFileAlreadyExists: existingMerged != null,
                ExistingMergedPath: existingMerged,
                VideoProbe: videoPiece.Probe,
                AudioProbe: audioPiece.Probe,
                ExtraPiecePaths: extras));
        }

        // 2. Same-stem split files (e.g. Title.mp4 [video-only] + Title.m4a [audio-only]) — requires probing to avoid false positives!
        if (probeStreams)
        {
            foreach (var (stem, videoPaths) in normalVideosByStem)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (formatGroups.ContainsKey(stem))
                    continue;
                if (!normalAudiosByStem.TryGetValue(stem, out var audioPaths) || audioPaths.Count == 0)
                    continue;

                var videoPath = videoPaths.OrderByDescending(SafeFileLength).First();
                var audioPath = audioPaths.OrderByDescending(SafeFileLength).First();
                var videoSize = SafeFileLength(videoPath);
                var audioSize = SafeFileLength(audioPath);
                if (videoSize <= 0 || audioSize <= 0)
                    continue;

                var videoProbe = await _mediaTool.ProbeAsync(videoPath, _settings.FFmpegPath, cancellationToken);
                if (videoProbe == null || !videoProbe.IsVideoOnly)
                    continue;

                var audioProbe = await _mediaTool.ProbeAsync(audioPath, _settings.FFmpegPath, cancellationToken);
                if (audioProbe == null || !audioProbe.IsAudioOnly)
                    continue;

                var videoExt = Path.GetExtension(videoPath);
                var audioExt = Path.GetExtension(audioPath);
                var outputExt = ChooseOutputExtension(videoExt, audioExt, videoProbe, audioProbe);
                var outputPath = Path.Combine(folder, stem + outputExt);
                var existingMerged = FindExistingMergedFile(folder, stem, excludePath: videoPath);

                results.Add(new SplitDownloadPair(
                    folder,
                    stem,
                    videoPath,
                    audioPath,
                    videoSize,
                    audioSize,
                    outputPath,
                    outputExt,
                    SplitPairSourceKind.SameStem,
                    MergedFileAlreadyExists: existingMerged != null,
                    ExistingMergedPath: existingMerged,
                    VideoProbe: videoProbe,
                    AudioProbe: audioProbe,
                    ExtraPiecePaths: []));
            }
        }

        return results;
    }

    /// <summary>
    /// The row whose file or unfinished file is <paramref name="videoPath"/> or <paramref name="audioPath"/>. SQL only
    /// narrows the rows down by file name; the paths are compared in memory
    /// (<see cref="AppPaths.SameStoredPath(string?, string?)"/>), because a row can store its path in the
    /// Make-It-Offline form from before the rename (read back mapped), and on Windows in other casing or with other
    /// slashes, which SQL would take for another path.
    /// </summary>
    internal static async Task<Video?> FindRowForFilesAsync(
        MakeItOfflineDbContext context,
        string videoPath,
        string audioPath,
        bool windows,
        CancellationToken cancellationToken)
    {
        var videoPattern = AppPaths.FileNameLikePattern(AppPaths.FileNameOf(videoPath, windows));
        var audioPattern = AppPaths.FileNameLikePattern(AppPaths.FileNameOf(audioPath, windows));
        var candidates = await context.Videos
            .Where(v => EF.Functions.Like(v.FilePath!, videoPattern, AppPaths.LikeEscape) ||
                        EF.Functions.Like(v.FilePath!, audioPattern, AppPaths.LikeEscape) ||
                        EF.Functions.Like(v.PartialFilePath!, videoPattern, AppPaths.LikeEscape) ||
                        EF.Functions.Like(v.PartialFilePath!, audioPattern, AppPaths.LikeEscape))
            .ToListAsync(cancellationToken);

        bool Same(string? stored) =>
            AppPaths.SameStoredPath(stored, videoPath, windows) || AppPaths.SameStoredPath(stored, audioPath, windows);
        return candidates.FirstOrDefault(v => Same(v.FilePath) || Same(v.PartialFilePath));
    }

    private async Task<(int? VideoId, string? Title)> LinkMergedFileInDatabaseAsync(
        SplitDownloadPair pair,
        long finalSizeBytes,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            Video? matched = null;

            // 1. Existing DB row already pointing to one of the split files
            matched = await FindRowForFilesAsync(context, pair.VideoPath, pair.AudioPath, OperatingSystem.IsWindows(), cancellationToken);

            // 2. Match by YouTube/platform ID from [brackets] or sidecar .info.json
            if (matched == null)
            {
                var videoId = ExtractVideoId(pair.Folder, pair.BaseStem);
                if (!string.IsNullOrWhiteSpace(videoId))
                {
                    var candidates = await context.Videos
                        .Where(v => v.Url.Contains(videoId))
                        .ToListAsync(cancellationToken);
                    matched = candidates.FirstOrDefault(v => string.IsNullOrWhiteSpace(v.FilePath) || !File.Exists(v.FilePath))
                              ?? candidates.FirstOrDefault();
                }
            }

            // 3. Fallback: exact title match for a video with no existing file on disk
            if (matched == null)
            {
                var cleanTitle = IdInNameRegex().Replace(pair.BaseStem, string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(cleanTitle))
                {
                    var lowerTitle = cleanTitle.ToLowerInvariant();
                    var titleMatches = await context.Videos
                        .Where(v => v.Title.ToLower() == lowerTitle)
                        .ToListAsync(cancellationToken);
                    matched = titleMatches.FirstOrDefault(v => string.IsNullOrWhiteSpace(v.FilePath) || !File.Exists(v.FilePath));
                }
            }

            if (matched == null)
                return (null, null);

            matched.FilePath = pair.OutputPath;
            matched.FileSizeBytes = finalSizeBytes;
            matched.Format = pair.OutputExtension.TrimStart('.').ToUpperInvariant();
            matched.Status = DownloadStatus.Complete;
            matched.ErrorMessage = null;
            matched.PartialFilePath = null;
            matched.DownloadedAt ??= DateTime.UtcNow;
            matched.FileAddedAt = DateTime.UtcNow;

            await context.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Linked merged file to library video {VideoId} ({Title}): {OutputPath}",
                matched.Id, matched.Title, pair.OutputPath);
            return (matched.Id, matched.Title);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Merged file saved to {OutputPath}, but database linking failed: {Error}",
                pair.OutputPath, ex.Message);
            return (null, null);
        }
    }

    internal static string ChooseOutputExtension(
        string videoExt,
        string audioExt,
        MediaStreamSummary? videoProbe,
        MediaStreamSummary? audioProbe)
    {
        var vCodec = videoProbe?.VideoCodec?.ToLowerInvariant();
        var aCodec = audioProbe?.AudioCodec?.ToLowerInvariant();

        if (!string.IsNullOrEmpty(vCodec) && !string.IsNullOrEmpty(aCodec))
        {
            var mp4Video = vCodec is "h264" or "hevc" or "h265" or "av1" or "mpeg4";
            var mp4Audio = aCodec is "aac" or "mp3" or "ac3" or "eac3";
            if (mp4Video && mp4Audio)
                return ".mp4";

            var webmVideo = vCodec is "vp8" or "vp9" or "av1";
            var webmAudio = aCodec is "opus" or "vorbis";
            if (webmVideo && webmAudio && videoExt.Equals(".webm", StringComparison.OrdinalIgnoreCase))
                return ".webm";

            return ".mkv";
        }

        // Unprobed fallback based on input extensions
        if ((videoExt.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || videoExt.Equals(".m4v", StringComparison.OrdinalIgnoreCase)) &&
            (audioExt.Equals(".m4a", StringComparison.OrdinalIgnoreCase) || audioExt.Equals(".aac", StringComparison.OrdinalIgnoreCase) || audioExt.Equals(".mp4", StringComparison.OrdinalIgnoreCase)))
        {
            return ".mp4";
        }

        if (videoExt.Equals(".webm", StringComparison.OrdinalIgnoreCase) &&
            (audioExt.Equals(".webm", StringComparison.OrdinalIgnoreCase) || audioExt.Equals(".weba", StringComparison.OrdinalIgnoreCase) || audioExt.Equals(".opus", StringComparison.OrdinalIgnoreCase)))
        {
            return ".webm";
        }

        return ".mkv";
    }

    private static StreamRole ClassifyPiece(PieceInfo piece, MediaStreamSummary? probe)
    {
        if (probe != null)
        {
            if (probe.IsVideoOnly)
                return StreamRole.Video;
            if (probe.IsAudioOnly)
                return StreamRole.Audio;
            return StreamRole.Other;
        }

        if (AudioExtensions.Contains(piece.Extension))
            return StreamRole.Audio;

        // Check numeric prefix before any hyphen (e.g. "251-drc" -> "251", "140-0" -> "140")
        var dashIdx = piece.FormatId.IndexOf('-');
        var baseId = dashIdx > 0 ? piece.FormatId[..dashIdx] : piece.FormatId;
        if (KnownAudioFormatIds.Contains(baseId) ||
            piece.FormatId.Contains("audio", StringComparison.OrdinalIgnoreCase))
        {
            return StreamRole.Audio;
        }

        return VideoExtensions.Contains(piece.Extension) ? StreamRole.Video : StreamRole.Other;
    }

    private static string? FindExistingMergedFile(string folder, string baseStem, string? excludePath)
    {
        foreach (var ext in MergedCandidateExtensions)
        {
            var candidate = Path.Combine(folder, baseStem + ext);
            if (excludePath != null && PathsEqual(candidate, excludePath))
                continue;
            if (File.Exists(candidate) && SafeFileLength(candidate) > 0)
                return candidate;
        }

        return null;
    }

    private static string? ExtractVideoId(string folder, string baseStem)
    {
        var nameMatch = IdInNameRegex().Match(baseStem);
        if (nameMatch.Success)
            return nameMatch.Groups[1].Value;

        var infoJsonPath = Path.Combine(folder, baseStem + ".info.json");
        if (!File.Exists(infoJsonPath))
            return null;

        try
        {
            using var reader = new StreamReader(infoJsonPath);
            var buffer = new char[4096];
            var read = reader.Read(buffer, 0, buffer.Length);
            var head = new string(buffer, 0, read);
            var idMatch = IdInInfoJsonRegex().Match(head);
            return idMatch.Success ? idMatch.Groups[1].Value : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsTemporaryOrPartial(string fileName) =>
        fileName.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase) ||
        fileName.Contains(".part-Frag", StringComparison.OrdinalIgnoreCase) ||
        fileName.Contains(".temp.", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".temp", StringComparison.OrdinalIgnoreCase) ||
        fileName.Contains(".mio-merge-", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".mio-orig.bak", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> EnumerateDirectoriesSafe(string root)
    {
        var stack = new Stack<string>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            yield return current;

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (var child in children)
                stack.Push(child);
        }
    }

    private static long SafeFileLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch
        {
            return 0;
        }
    }

    private bool TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Could not delete file {Path}: {Error}", path, ex.Message);
            return false;
        }
    }

    private static string UniquePath(string folder, string stem, string ext)
    {
        var candidate = Path.Combine(folder, stem + ext);
        for (var i = 2; File.Exists(candidate); i++)
            candidate = Path.Combine(folder, $"{stem} ({i}){ext}");
        return candidate;
    }

    private static string SanitizeTempPrefix(string stem)
    {
        var shortStem = stem.Length > 40 ? stem[..40] : stem;
        var invalid = Path.GetInvalidFileNameChars();
        var chars = shortStem.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a),
            Path.GetFullPath(b),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static SplitRepairItemResult Failure(SplitDownloadPair pair, string error) =>
        new(pair, false, null, 0, false, null, null, error);

    private enum StreamRole { Other, Video, Audio }
    private sealed record PieceInfo(string Path, string Extension, string FormatId, long SizeBytes);
    private sealed record ClassifiedPiece(PieceInfo Piece, MediaStreamSummary? Probe, StreamRole Role);

    [GeneratedRegex(@"^(?<stem>.+?)\.f(?<fmt>(?:\d+(?:-[A-Za-z0-9]+)*|(?:hls|dash|audio|video)[A-Za-z0-9_-]*))$", RegexOptions.IgnoreCase)]
    private static partial Regex FormatSuffixRegex();

    [GeneratedRegex(@"\[([A-Za-z0-9_-]{6,})\]\s*$")]
    private static partial Regex IdInNameRegex();

    [GeneratedRegex("\"id\"\\s*:\\s*\"([^\"]+)\"")]
    private static partial Regex IdInInfoJsonRegex();
}
