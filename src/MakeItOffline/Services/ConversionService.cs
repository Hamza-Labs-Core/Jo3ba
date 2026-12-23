using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFMpegCore;
using FFMpegCore.Enums;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Service for video and audio format conversion using FFmpeg
/// </summary>
public class ConversionService : IConversionService
{
    private readonly AppSettings _settings;
    private readonly IVideoRepository _videoRepository;
    private readonly ILoggerService _logger;
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeConversions;

    public ConversionService(
        AppSettings settings,
        IVideoRepository videoRepository,
        ILoggerService logger)
    {
        _settings = settings;
        _videoRepository = videoRepository;
        _logger = logger;
        _activeConversions = new ConcurrentDictionary<Guid, CancellationTokenSource>();

        // Configure FFMpegCore to use the FFmpeg path from settings
        if (!string.IsNullOrEmpty(_settings.FFmpegPath))
        {
            GlobalFFOptions.Configure(options =>
            {
                options.BinaryFolder = Path.GetDirectoryName(_settings.FFmpegPath) ?? string.Empty;
            });
        }

        _logger.LogInformation("ConversionService initialized successfully: FFmpegPath={FFmpegPath}",
            _settings.FFmpegPath);
    }

    /// <summary>
    /// Convert a video by database ID using a conversion preset
    /// </summary>
    public async Task<string> ConvertVideoAsync(
        int videoId,
        ConversionPreset preset,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogInformation("Converting video by ID: VideoId={VideoId}, Preset={PresetName}",
            videoId, preset.Name);

        // Get video from database
        var video = await _videoRepository.GetByIdAsync(videoId);
        if (video == null)
        {
            _logger.LogError("Video not found: VideoId={VideoId}", videoId);
            throw new ArgumentException($"Video with ID {videoId} not found", nameof(videoId));
        }

        if (string.IsNullOrEmpty(video.FilePath) || !File.Exists(video.FilePath))
        {
            _logger.LogError("Video file not found or not yet downloaded: VideoId={VideoId}, FilePath={FilePath}",
                videoId, video.FilePath ?? "null");
            throw new ArgumentException($"Video with ID {videoId} has not been downloaded yet", nameof(videoId));
        }

        // Generate output path
        var inputPath = video.FilePath;
        var outputDirectory = Path.GetDirectoryName(inputPath) ?? _settings.DownloadFolder;
        var fileNameWithoutExt = Path.GetFileNameWithoutExtension(inputPath);
        var outputPath = Path.Combine(outputDirectory, $"{fileNameWithoutExt}_converted.{preset.OutputFormat}");

        _logger.LogDebug("Generated output path: InputPath={InputPath}, OutputPath={OutputPath}",
            inputPath, outputPath);

        return await ConvertVideoAsync(inputPath, outputPath, preset, progress, cancellationToken);
    }

    /// <summary>
    /// Convert a video file using a conversion preset
    /// </summary>
    public async Task<string> ConvertVideoAsync(
        string inputPath,
        string outputPath,
        ConversionPreset preset,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var conversionId = Guid.NewGuid();
        var stopwatch = Stopwatch.StartNew();

        _logger.LogInformation("Conversion started: ConversionId={ConversionId}, InputPath={InputPath}, OutputPath={OutputPath}, Preset={PresetName}",
            conversionId, inputPath, outputPath, preset.Name);

        // Validate inputs
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            throw new ArgumentException("Input path cannot be null or empty", nameof(inputPath));
        }

        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Output path cannot be null or empty", nameof(outputPath));
        }

        if (!File.Exists(inputPath))
        {
            _logger.LogError("Input file not found: InputPath={InputPath}", inputPath);
            throw new FileNotFoundException("Input file not found", inputPath);
        }

        if (!preset.IsValid())
        {
            _logger.LogError("Invalid conversion preset: PresetName={PresetName}", preset.Name);
            throw new ArgumentException("Invalid conversion preset", nameof(preset));
        }

        // Check cancellation before starting
        cancellationToken.ThrowIfCancellationRequested();

        // Create cancellation token source for this conversion
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _activeConversions.TryAdd(conversionId, cts);

        try
        {
            // Get input media info. Each program run has a token source of its own: a finished one stays registered on
            // its token, and would throw when a later run is cancelled.
            IMediaAnalysis mediaInfo;
            using (var probe = CancellationTokenSource.CreateLinkedTokenSource(cts.Token))
                mediaInfo = await FFProbe.AnalyseAsync(inputPath, null, probe.Token);
            var duration = mediaInfo.Duration;

            _logger.LogDebug("Input media analyzed: Duration={Duration}s, Width={Width}, Height={Height}, VideoCodec={VideoCodec}",
                duration.TotalSeconds,
                mediaInfo.PrimaryVideoStream?.Width ?? 0,
                mediaInfo.PrimaryVideoStream?.Height ?? 0,
                mediaInfo.PrimaryVideoStream?.CodecName ?? "none");

            var audio = preset.Options is { Output: FFmpegOutput.Merge, OnlyAdditionalArgs: false }
                ? ConversionCommand.FindAudioFor(inputPath)
                  ?? throw new InvalidOperationException(Loc.F("ConvertVideoDialog.NoAudioToMerge", Path.GetFileName(inputPath)))
                : null;
            var passes = ConversionCommand.Build(preset, Path.GetExtension(outputPath).TrimStart('.'));

            // The statistics that a first pass leaves for the second go in a folder of their own
            var passFolder = passes.Count > 1 ? Directory.CreateTempSubdirectory("jo3ba-convert-") : null;
            var success = true;
            try
            {
                for (var pass = 0; pass < passes.Count && success; pass++)
                    success = await RunPassAsync(passes[pass], pass, passes.Count);
            }
            catch (Exception) when (cts.IsCancellationRequested)
            {
                await DeleteUnfinishedAsync(outputPath);
                throw new OperationCanceledException(cts.Token);
            }
            finally
            {
                DeletePassFolder(passFolder);
            }

            async Task<bool> RunPassAsync(ConversionPass pass, int number, int count)
            {
                using var run = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                run.Token.ThrowIfCancellationRequested();
                var input = FFMpegArguments.FromFileInput(Path.GetFullPath(inputPath), true, options => options.WithCustomArgument(pass.InputOptions));
                if (audio != null)
                    input = input.AddFileInput(Path.GetFullPath(audio));
                var processor = input
                    .OutputToFile(pass.WritesOutput ? Path.GetFullPath(outputPath) : ConversionCommand.NoOutput, true, options =>
                    {
                        if (pass.OutputOptions.Length > 0)
                            options.WithCustomArgument(pass.OutputOptions);
                    })
                    .CancellableThrough(run.Token);
                if (passFolder != null)
                    processor.Configure(options => options.WorkingDirectory = passFolder.FullName);

                // Set up progress tracking
                var lastProgress = 0.0;
                var lastLogTime = DateTime.UtcNow;

                processor.NotifyOnProgress(progressTime =>
                {
                    if (duration.TotalSeconds > 0)
                    {
                        var ofPass = Math.Min(100, progressTime.TotalSeconds / duration.TotalSeconds * 100.0);
                        var currentProgress = (number * 100 + ofPass) / count;
                        progress?.Report(currentProgress);

                        // Log progress every 10% or every 10 seconds
                        var now = DateTime.UtcNow;
                        if (currentProgress - lastProgress >= 10 || (now - lastLogTime).TotalSeconds >= 10)
                        {
                            _logger.LogDebug("Conversion progress: ConversionId={ConversionId}, Progress={Progress}%",
                                conversionId, currentProgress);
                            lastProgress = currentProgress;
                            lastLogTime = now;
                        }
                    }
                });

                _logger.LogInformation("Starting FFmpeg conversion: ConversionId={ConversionId}, Pass={Pass} of {Count}, Arguments={Arguments}",
                    conversionId, number + 1, count, pass.OutputOptions);
                var done = await processor.ProcessAsynchronously(throwOnError: true);
                cts.Token.ThrowIfCancellationRequested();
                return done;
            }

            stopwatch.Stop();

            if (success)
            {
                var outputFileInfo = new FileInfo(outputPath);

                _logger.LogPerformance("ConvertVideo", stopwatch.Elapsed, new
                {
                    ConversionId = conversionId,
                    InputPath = inputPath,
                    OutputPath = outputPath,
                    PresetName = preset.Name,
                    InputSize = new FileInfo(inputPath).Length,
                    OutputSize = outputFileInfo.Length,
                    Duration = duration.TotalSeconds
                });

                _logger.LogInformation("Conversion completed successfully: ConversionId={ConversionId}, OutputPath={OutputPath}, OutputSize={OutputSize}MB, ConversionTime={ConversionTime}s",
                    conversionId, outputPath, outputFileInfo.Length / 1024.0 / 1024.0, stopwatch.Elapsed.TotalSeconds);

                progress?.Report(100);
                return outputPath;
            }
            else
            {
                stopwatch.Stop();
                _logger.LogError("Conversion failed: ConversionId={ConversionId}, Duration={Duration}s",
                    conversionId, stopwatch.Elapsed.TotalSeconds);

                throw new InvalidOperationException("FFmpeg conversion failed");
            }
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            _logger.LogWarning("Conversion cancelled: ConversionId={ConversionId}, Duration={Duration}s",
                conversionId, stopwatch.Elapsed.TotalSeconds);
            throw;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Conversion exception: ConversionId={ConversionId}, Duration={Duration}s, ErrorType={ErrorType}, Message={Message}",
                conversionId, stopwatch.Elapsed.TotalSeconds, ex.GetType().Name, ex.Message);
            throw;
        }
        finally
        {
            _activeConversions.TryRemove(conversionId, out _);
            cts.Dispose();
        }
    }

    /// <summary>A cancelled conversion leaves no half file that looks finished.</summary>
    private async Task DeleteUnfinishedAsync(string path)
    {
        // FFmpeg can hold the file for a moment after it was told to stop
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 50)
                {
                    _logger.LogWarning("Unfinished conversion not deleted: {Path}: {Error}", path, ex.Message);
                    return;
                }
            }
            await Task.Delay(100);
        }
    }

    private void DeletePassFolder(DirectoryInfo? folder)
    {
        if (folder == null)
            return;
        try
        {
            folder.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Statistics of the first pass not deleted: {Path}: {Error}", folder.FullName, ex.Message);
        }
    }

    /// <summary>
    /// Get supported video and audio formats from FFmpeg
    /// </summary>
    public async Task<Dictionary<string, string>> GetSupportedFormatsAsync()
    {
        _logger.LogDebug("Getting supported FFmpeg formats");

        await Task.CompletedTask;

        // Return common formats (FFMpegCore doesn't expose a direct API for this)
        var formats = new Dictionary<string, string>
        {
            { "mp4", "MPEG-4 Part 14 (widely compatible)" },
            { "mkv", "Matroska (open format, supports multiple tracks)" },
            { "webm", "WebM (web-optimized format)" },
            { "avi", "Audio Video Interleave (legacy format)" },
            { "mov", "QuickTime File Format" },
            { "wmv", "Windows Media Video" },
            { "flv", "Flash Video" },
            { "mp3", "MPEG Audio Layer III (audio only)" },
            { "m4a", "MPEG-4 Audio (audio only)" },
            { "aac", "Advanced Audio Coding (audio only)" },
            { "opus", "Opus Audio (audio only)" },
            { "flac", "Free Lossless Audio Codec (audio only)" },
            { "wav", "Waveform Audio File Format (audio only)" },
            { "ogg", "Ogg Vorbis (audio only)" }
        };

        _logger.LogDebug("Returned {Count} supported formats", formats.Count);
        return formats;
    }

    /// <summary>
    /// Get video file information (duration, resolution, codecs)
    /// </summary>
    public async Task<VideoFileInfo> GetVideoInfoAsync(string filePath)
    {
        _logger.LogDebug("Getting video info: FilePath={FilePath}", filePath);

        if (!File.Exists(filePath))
        {
            _logger.LogError("File not found: FilePath={FilePath}", filePath);
            throw new FileNotFoundException("File not found", filePath);
        }

        try
        {
            var mediaInfo = await FFProbe.AnalyseAsync(filePath);

            var videoStream = mediaInfo.PrimaryVideoStream;
            var audioStream = mediaInfo.PrimaryAudioStream;

            var info = new VideoFileInfo
            {
                Duration = mediaInfo.Duration,
                Width = videoStream?.Width ?? 0,
                Height = videoStream?.Height ?? 0,
                VideoCodec = videoStream?.CodecName,
                AudioCodec = audioStream?.CodecName,
                Format = mediaInfo.Format.FormatName,
                Bitrate = (long)mediaInfo.Format.BitRate,
                FileSize = new FileInfo(filePath).Length,
                FrameRate = videoStream?.FrameRate ?? 0
            };

            _logger.LogInformation("Video info retrieved: FilePath={FilePath}, Duration={Duration}s, Resolution={Width}x{Height}, VideoCodec={VideoCodec}, AudioCodec={AudioCodec}",
                filePath, info.Duration.TotalSeconds, info.Width, info.Height, info.VideoCodec, info.AudioCodec);

            return info;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get video info: FilePath={FilePath}, ErrorType={ErrorType}, Message={Message}",
                filePath, ex.GetType().Name, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// Estimate the output file size for a conversion
    /// </summary>
    public async Task<long> EstimateOutputSizeAsync(string inputPath, ConversionPreset preset)
    {
        _logger.LogDebug("Estimating output size: InputPath={InputPath}, Preset={PresetName}",
            inputPath, preset.Name);

        if (!File.Exists(inputPath))
        {
            _logger.LogError("File not found: InputPath={InputPath}", inputPath);
            throw new FileNotFoundException("Input file not found", inputPath);
        }

        try
        {
            var mediaInfo = await FFProbe.AnalyseAsync(inputPath);
            var duration = mediaInfo.Duration.TotalSeconds;

            // Estimate based on bitrate
            long estimatedBitrate = 0;

            // Parse video bitrate if specified
            if (!string.IsNullOrEmpty(preset.VideoBitrate))
            {
                estimatedBitrate += ParseBitrate(preset.VideoBitrate);
            }
            else if (preset.CRF.HasValue && !string.IsNullOrEmpty(preset.VideoCodec))
            {
                // Estimate bitrate based on CRF
                // This is a rough approximation
                estimatedBitrate += EstimateBitrateFromCRF(preset.CRF.Value, mediaInfo.PrimaryVideoStream?.Width ?? 1920);
            }

            // Parse audio bitrate if specified
            if (!string.IsNullOrEmpty(preset.AudioBitrate))
            {
                estimatedBitrate += ParseBitrate(preset.AudioBitrate);
            }
            else if (!string.IsNullOrEmpty(preset.AudioCodec))
            {
                // Default audio bitrate estimate
                estimatedBitrate += 192_000; // 192 kbps
            }

            // Calculate estimated file size in bytes
            var estimatedSize = (long)((double)estimatedBitrate * duration / 8.0);

            _logger.LogInformation("Estimated output size: InputPath={InputPath}, EstimatedSize={EstimatedSize}MB, Bitrate={Bitrate}kbps",
                inputPath, estimatedSize / 1024.0 / 1024.0, estimatedBitrate / 1000);

            return estimatedSize;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to estimate output size: InputPath={InputPath}, ErrorType={ErrorType}, Message={Message}",
                inputPath, ex.GetType().Name, ex.Message);
            throw;
        }
    }

    /// <summary>
    /// Cancel an ongoing conversion by job ID
    /// </summary>
    public async Task<bool> CancelConversionAsync(Guid conversionId)
    {
        _logger.LogInformation("Cancelling conversion: ConversionId={ConversionId}", conversionId);

        if (_activeConversions.TryGetValue(conversionId, out var cts))
        {
            cts.Cancel();
            _logger.LogInformation("Conversion cancelled successfully: ConversionId={ConversionId}", conversionId);
            await Task.CompletedTask;
            return true;
        }

        _logger.LogWarning("Conversion not found for cancellation: ConversionId={ConversionId}", conversionId);
        await Task.CompletedTask;
        return false;
    }

    /// <summary>
    /// Check if FFmpeg is available and properly configured
    /// </summary>
    public async Task<bool> IsFFmpegAvailableAsync()
    {
        var stopwatch = Stopwatch.StartNew();
        _logger.LogDebug("Checking FFmpeg availability: FFmpegPath={FFmpegPath}", _settings.FFmpegPath);

        try
        {
            // Try to probe a simple operation to check if FFmpeg is available
            await Task.Run(() =>
            {
                try
                {
                    // Simple test - check if we can access FFMpeg
                    GlobalFFOptions.GetFFMpegBinaryPath();
                }
                catch
                {
                    throw new InvalidOperationException("FFmpeg not found");
                }
            });

            stopwatch.Stop();
            _logger.LogInformation("FFmpeg is available: CheckDuration={Duration}ms",
                stopwatch.ElapsedMilliseconds);
            return true;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "FFmpeg is NOT available: FFmpegPath={FFmpegPath}, CheckDuration={Duration}ms, ErrorType={ErrorType}, Message={Message}",
                _settings.FFmpegPath, stopwatch.ElapsedMilliseconds, ex.GetType().Name, ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Parse bitrate string to bits per second
    /// </summary>
    internal static long ParseBitrate(string bitrate)
    {
        var trimmed = bitrate.Trim().ToLowerInvariant();

        if (trimmed.EndsWith("m"))
        {
            if (double.TryParse(trimmed.TrimEnd('m'), NumberStyles.Float, CultureInfo.InvariantCulture, out var megabits))
            {
                return (long)(megabits * 1_000_000);
            }
        }
        else if (trimmed.EndsWith("k"))
        {
            if (double.TryParse(trimmed.TrimEnd('k'), NumberStyles.Float, CultureInfo.InvariantCulture, out var kilobits))
            {
                return (long)(kilobits * 1_000);
            }
        }
        else if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bits))
        {
            return bits;
        }

        // Default fallback
        return 2_000_000; // 2 Mbps
    }

    /// <summary>
    /// Estimate bitrate from CRF value
    /// </summary>
    private long EstimateBitrateFromCRF(int crf, int width)
    {
        // This is a rough estimation
        // Lower CRF = higher bitrate
        // Larger resolution = higher bitrate

        var baseBitrate = width switch
        {
            >= 3840 => 20_000_000, // 4K
            >= 1920 => 5_000_000,  // 1080p
            >= 1280 => 2_500_000,  // 720p
            _ => 1_000_000         // SD
        };

        // Adjust based on CRF (18-28 range is typical)
        var crfFactor = (51 - crf) / 51.0;
        return (long)(baseBitrate * crfFactor);
    }
}
