using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Xunit;
using MakeItOffline.Tests.Helpers;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

public sealed class HoverPreviewServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _cacheDir;
    private readonly string _videoFile;

    public HoverPreviewServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"mio-hover-tests-{Guid.NewGuid():N}");
        _cacheDir = Path.Combine(_tempRoot, "hover-cache");
        Directory.CreateDirectory(_tempRoot);

        _videoFile = Path.Combine(_tempRoot, "sample-video.mp4");
        File.WriteAllBytes(_videoFile, new byte[256]);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    private Video CreateVideo(int id = 42, string? filePath = null, TimeSpan? duration = null) => new()
    {
        Id = id,
        Url = $"https://example.com/watch?v={id}",
        Title = $"Video {id}",
        FilePath = filePath ?? _videoFile,
        Duration = duration ?? TimeSpan.FromSeconds(100),
        Status = DownloadStatus.Complete,
        CreatedAt = DateTime.UtcNow
    };

    [Fact]
    public void CalculatePreviewTimestamps_WithValidDuration_Returns20_40_60_80Percent()
    {
        var timestamps = HoverPreviewService.CalculatePreviewTimestamps(TimeSpan.FromSeconds(100));

        timestamps.Should().HaveCount(4);
        timestamps[0].Should().Be(TimeSpan.FromSeconds(20));
        timestamps[1].Should().Be(TimeSpan.FromSeconds(40));
        timestamps[2].Should().Be(TimeSpan.FromSeconds(60));
        timestamps[3].Should().Be(TimeSpan.FromSeconds(80));
    }

    [Fact]
    public void CalculatePreviewTimestamps_WithNullOrZeroDuration_ReturnsFallbackTimestamps()
    {
        var nullTimestamps = HoverPreviewService.CalculatePreviewTimestamps(null);
        var zeroTimestamps = HoverPreviewService.CalculatePreviewTimestamps(TimeSpan.Zero);

        nullTimestamps.Should().NotBeEmpty();
        nullTimestamps.Should().HaveCount(4);
        nullTimestamps.Should().BeInAscendingOrder();
        zeroTimestamps.Should().Equal(nullTimestamps);
    }

    [Fact]
    public void CalculatePreviewTimestamps_WithVeryShortDuration_ReturnsSingleFrameAtZero()
    {
        var timestamps = HoverPreviewService.CalculatePreviewTimestamps(TimeSpan.FromMilliseconds(300));

        timestamps.Should().ContainSingle().Which.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public async Task GetOrCreatePreviewFramesAsync_WhenDisabledInSettings_ReturnsEmptyWithoutExtracting()
    {
        var settings = new AppSettings { EnableHoverPreview = false };
        var extractor = new FakeHoverPreviewFrameExtractor();
        var service = new HoverPreviewService(settings, extractor, cacheRoot: _cacheDir);

        var frames = await service.GetOrCreatePreviewFramesAsync(CreateVideo());

        frames.Should().BeEmpty();
        extractor.ExtractCallCount.Should().Be(0);
    }

    [Fact]
    public async Task GetOrCreatePreviewFramesAsync_WhenFileMissingOrNotDownloaded_ReturnsEmptyWithoutExtracting()
    {
        var settings = new AppSettings { EnableHoverPreview = true };
        var extractor = new FakeHoverPreviewFrameExtractor();
        var service = new HoverPreviewService(settings, extractor, cacheRoot: _cacheDir);

        var notDownloaded = new Video
        {
            Id = 1,
            Url = "https://example.com/1",
            Title = "Not downloaded",
            FilePath = null,
            Duration = TimeSpan.FromSeconds(60)
        };
        var missingFile = CreateVideo(id: 2, filePath: Path.Combine(_tempRoot, "does-not-exist.mp4"));

        (await service.GetOrCreatePreviewFramesAsync(notDownloaded)).Should().BeEmpty();
        (await service.GetOrCreatePreviewFramesAsync(missingFile)).Should().BeEmpty();
        extractor.ExtractCallCount.Should().Be(0);
    }

    [Fact]
    public async Task GetOrCreatePreviewFramesAsync_WhenFfmpegUnavailable_ReturnsEmptyGracefully()
    {
        var settings = new AppSettings { EnableHoverPreview = true };
        var extractor = new FakeHoverPreviewFrameExtractor { Available = false };
        var service = new HoverPreviewService(settings, extractor, cacheRoot: _cacheDir);

        var frames = await service.GetOrCreatePreviewFramesAsync(CreateVideo());

        frames.Should().BeEmpty();
        extractor.ExtractCallCount.Should().Be(0);
    }

    [Fact]
    public async Task GetOrCreatePreviewFramesAsync_ExtractsFramesAndReusesCacheOnSubsequentHover()
    {
        var settings = new AppSettings { EnableHoverPreview = true };
        var extractor = new FakeHoverPreviewFrameExtractor();
        var service = new HoverPreviewService(settings, extractor, cacheRoot: _cacheDir);
        var video = CreateVideo(id: 77, duration: TimeSpan.FromSeconds(200));

        var firstFrames = await service.GetOrCreatePreviewFramesAsync(video);
        var secondFrames = await service.GetOrCreatePreviewFramesAsync(video);

        firstFrames.Should().HaveCount(4);
        firstFrames.Should().AllSatisfy(path => File.Exists(path).Should().BeTrue());
        secondFrames.Should().Equal(firstFrames);
        extractor.ExtractCallCount.Should().Be(4, "second hover must reuse cached frames without calling FFmpeg again");
        extractor.RequestedTimestamps.Should().Equal(
            TimeSpan.FromSeconds(40),
            TimeSpan.FromSeconds(80),
            TimeSpan.FromSeconds(120),
            TimeSpan.FromSeconds(160));
    }

    [Fact]
    public async Task GetOrCreatePreviewFramesAsync_WhenCancelledDuringExtraction_StopsAndDoesNotReturnPartial()
    {
        var settings = new AppSettings { EnableHoverPreview = true };
        using var cts = new CancellationTokenSource();
        var extractor = new FakeHoverPreviewFrameExtractor
        {
            OnExtract = (callIndex, _) =>
            {
                if (callIndex == 1)
                    cts.Cancel();
            }
        };
        var service = new HoverPreviewService(settings, extractor, cacheRoot: _cacheDir);

        var act = async () => await service.GetOrCreatePreviewFramesAsync(CreateVideo(id: 88), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        extractor.ExtractCallCount.Should().BeLessThan(4);
    }

    [Fact]
    public async Task RunHoverPreviewSessionAsync_CancelledBeforeDebounce_NeverInvokesExtractor()
    {
        var settings = new AppSettings { EnableHoverPreview = true };
        var extractor = new FakeHoverPreviewFrameExtractor();
        var service = new HoverPreviewService(
            settings,
            extractor,
            cacheRoot: _cacheDir,
            // Longer than the test can take: the pointer leaves while the session still waits, however busy the machine
            hoverDebounceDelay: TestWait.Timeout,
            frameCycleInterval: TimeSpan.FromMilliseconds(30));

        var emittedFrames = new List<string?>();
        using var cts = new CancellationTokenSource();

        var session = service.RunHoverPreviewSessionAsync(
            CreateVideo(id: 91),
            frame => emittedFrames.Add(frame),
            cts.Token);
        cts.Cancel();
        await TestWait.ForAsync(session);

        extractor.ExtractCallCount.Should().Be(0, "exiting before debounce must not spawn frame extraction");
        emittedFrames.Should().BeEmpty();
    }

    [Fact]
    public async Task RunHoverPreviewSessionAsync_CyclesThroughFrames_AndRevertsToNullOnCancellation()
    {
        var settings = new AppSettings { EnableHoverPreview = true };
        var extractor = new FakeHoverPreviewFrameExtractor();
        var service = new HoverPreviewService(
            settings,
            extractor,
            cacheRoot: _cacheDir,
            hoverDebounceDelay: TimeSpan.FromMilliseconds(15),
            frameCycleInterval: TimeSpan.FromMilliseconds(25));

        var emittedFrames = new List<string?>();
        using var cts = new CancellationTokenSource();

        await service.RunHoverPreviewSessionAsync(
            CreateVideo(id: 92),
            frame =>
            {
                emittedFrames.Add(frame);
                if (emittedFrames.Count >= 5)
                    cts.Cancel();
            },
            cts.Token);

        emittedFrames.Count.Should().BeGreaterThanOrEqualTo(6);
        emittedFrames[^1].Should().BeNull("pointer exit must revert thumbnail immediately to normal image");
        emittedFrames[0].Should().NotBeNull();
        emittedFrames[1].Should().NotBeNull().And.NotBe(emittedFrames[0]);
        emittedFrames[4].Should().Be(emittedFrames[0], "frames should loop smoothly back to frame 0");
    }

    [Fact]
    public async Task CacheEviction_WhenExceedingMaxEntries_EvictsLeastRecentlyUsedEntries()
    {
        var settings = new AppSettings { EnableHoverPreview = true };
        var extractor = new FakeHoverPreviewFrameExtractor();
        var service = new HoverPreviewService(
            settings,
            extractor,
            cacheRoot: _cacheDir,
            maxCacheEntries: 2,
            maxCacheBytes: 10 * 1024 * 1024);

        var video1 = CreateVideo(id: 101);
        var video2 = CreateVideo(id: 102);
        var video3 = CreateVideo(id: 103);

        await service.GetOrCreatePreviewFramesAsync(video1);
        await Task.Delay(30);
        await service.GetOrCreatePreviewFramesAsync(video2);
        await Task.Delay(30);
        // Touch video1 so video2 becomes least recently used
        await service.GetOrCreatePreviewFramesAsync(video1);
        await Task.Delay(30);
        // Adding video3 should evict video2 (LRU), keeping video1 and video3
        await service.GetOrCreatePreviewFramesAsync(video3);

        Directory.Exists(Path.Combine(_cacheDir, "101")).Should().BeTrue("video1 was recently accessed");
        Directory.Exists(Path.Combine(_cacheDir, "103")).Should().BeTrue("video3 was just added");
        Directory.Exists(Path.Combine(_cacheDir, "102")).Should().BeFalse("video2 was least recently used and should be evicted");
    }

    [Fact]
    public void AppSettings_EnableHoverPreview_DefaultsToTrue_AndResetsWithSettingsDefaults()
    {
        var settings = new AppSettings();
        settings.EnableHoverPreview.Should().BeTrue();

        settings.EnableHoverPreview = false;
        SettingsDefaults.Reset(settings, SettingsSection.General);

        settings.EnableHoverPreview.Should().BeTrue();
    }

    private sealed class FakeHoverPreviewFrameExtractor : IHoverPreviewFrameExtractor
    {
        private int _extractCallCount;

        public bool Available { get; set; } = true;
        public int ExtractCallCount => _extractCallCount;
        public ConcurrentQueue<TimeSpan> RequestedTimestamps { get; } = new();
        public Action<int, TimeSpan>? OnExtract { get; set; }

        public bool IsAvailable(string? configuredFfmpegPath) => Available;

        public Task<bool> ExtractFrameAsync(
            string videoFilePath,
            TimeSpan timestamp,
            string outputFilePath,
            string? configuredFfmpegPath,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = Interlocked.Increment(ref _extractCallCount);
            RequestedTimestamps.Enqueue(timestamp);
            OnExtract?.Invoke(index, timestamp);
            cancellationToken.ThrowIfCancellationRequested();

            var dir = Path.GetDirectoryName(outputFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllBytes(outputFilePath, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9, (byte)index });
            return Task.FromResult(true);
        }

        public Task<TimeSpan?> ProbeDurationAsync(
            string videoFilePath,
            string? configuredFfmpegPath,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<TimeSpan?>(null);
        }
    }
}
