using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

public class ConversionQueueServiceTests : IDisposable
{
    private readonly Mock<IConversionService> _mockConversionService;
    private readonly Mock<ILoggerService> _mockLogger;
    private readonly ConversionQueueService _service;

    public ConversionQueueServiceTests()
    {
        _mockConversionService = new Mock<IConversionService>();
        _mockLogger = new Mock<ILoggerService>();
        _service = new ConversionQueueService(_mockConversionService.Object, _mockLogger.Object);
    }

    public void Dispose()
    {
        _service.StopProcessingAsync().Wait();
    }

    [Fact]
    public async Task QueueConversionAsync_WithVideoId_ShouldAddJobToQueue()
    {
        // Arrange
        var videoId = 1;
        var preset = ConversionPreset.MP4_H264;

        // Act
        var jobId = await _service.QueueConversionAsync(videoId, preset);

        // Assert
        jobId.Should().NotBeEmpty();

        var jobs = await _service.GetQueueStatusAsync();
        jobs.Should().HaveCount(1);
        jobs.First().VideoId.Should().Be(videoId);
        jobs.First().Status.Should().Be(ConversionStatus.Queued);
    }

    [Fact]
    public async Task QueueConversionAsync_WithFilePaths_ShouldAddJobToQueue()
    {
        // Arrange
        var inputPath = "/videos/input.mp4";
        var outputPath = "/videos/output.mp4";
        var preset = ConversionPreset.MP4_H264;

        // Act
        var jobId = await _service.QueueConversionAsync(inputPath, outputPath, preset);

        // Assert
        jobId.Should().NotBeEmpty();

        var jobs = await _service.GetQueueStatusAsync();
        jobs.Should().HaveCount(1);
        jobs.First().InputPath.Should().Be(inputPath);
        jobs.First().OutputPath.Should().Be(outputPath);
        jobs.First().Status.Should().Be(ConversionStatus.Queued);
    }

    [Fact]
    public async Task GetJobAsync_WithExistingJobId_ShouldReturnJob()
    {
        // Arrange
        var inputPath = "/videos/input.mp4";
        var outputPath = "/videos/output.mp4";
        var preset = ConversionPreset.MP4_H264;
        var jobId = await _service.QueueConversionAsync(inputPath, outputPath, preset);

        // Act
        var job = await _service.GetJobAsync(jobId);

        // Assert
        job.Should().NotBeNull();
        job!.Id.Should().Be(jobId);
    }

    [Fact]
    public async Task GetJobAsync_WithNonExistentJobId_ShouldReturnNull()
    {
        // Arrange
        var nonExistentJobId = Guid.NewGuid();

        // Act
        var job = await _service.GetJobAsync(nonExistentJobId);

        // Assert
        job.Should().BeNull();
    }

    [Fact]
    public async Task CancelConversionAsync_WithQueuedJob_ShouldCancelJob()
    {
        // Arrange
        var inputPath = "/videos/input.mp4";
        var outputPath = "/videos/output.mp4";
        var preset = ConversionPreset.MP4_H264;
        var jobId = await _service.QueueConversionAsync(inputPath, outputPath, preset);

        // Act
        var result = await _service.CancelConversionAsync(jobId);

        // Assert
        result.Should().BeTrue();

        var job = await _service.GetJobAsync(jobId);
        job!.Status.Should().Be(ConversionStatus.Cancelled);
    }

    [Fact]
    public async Task CancelConversionAsync_WithNonExistentJob_ShouldReturnFalse()
    {
        // Arrange
        var nonExistentJobId = Guid.NewGuid();

        // Act
        var result = await _service.CancelConversionAsync(nonExistentJobId);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task RemoveJobAsync_WithCompletedJob_ShouldRemoveFromQueue()
    {
        // Arrange
        var inputPath = "/videos/input.mp4";
        var outputPath = "/videos/output.mp4";
        var preset = ConversionPreset.MP4_H264;
        var jobId = await _service.QueueConversionAsync(inputPath, outputPath, preset);

        var job = await _service.GetJobAsync(jobId);
        job!.MarkCompleted();

        // Act
        var result = await _service.RemoveJobAsync(jobId);

        // Assert
        result.Should().BeTrue();

        var jobs = await _service.GetQueueStatusAsync();
        jobs.Should().BeEmpty();
    }

    [Fact]
    public async Task RemoveJobAsync_WithActiveJob_ShouldNotRemove()
    {
        // Arrange
        var inputPath = "/videos/input.mp4";
        var outputPath = "/videos/output.mp4";
        var preset = ConversionPreset.MP4_H264;
        var jobId = await _service.QueueConversionAsync(inputPath, outputPath, preset);

        var job = await _service.GetJobAsync(jobId);
        job!.MarkStarted();

        // Act
        var result = await _service.RemoveJobAsync(jobId);

        // Assert
        result.Should().BeFalse();

        var jobs = await _service.GetQueueStatusAsync();
        jobs.Should().HaveCount(1);
    }

    [Fact]
    public async Task ClearCompletedJobsAsync_ShouldRemoveOnlyCompletedJobs()
    {
        // Arrange
        var preset = ConversionPreset.MP4_H264;

        var jobId1 = await _service.QueueConversionAsync("/videos/input1.mp4", "/videos/output1.mp4", preset);
        var jobId2 = await _service.QueueConversionAsync("/videos/input2.mp4", "/videos/output2.mp4", preset);
        var jobId3 = await _service.QueueConversionAsync("/videos/input3.mp4", "/videos/output3.mp4", preset);

        var job1 = await _service.GetJobAsync(jobId1);
        job1!.MarkCompleted();

        var job2 = await _service.GetJobAsync(jobId2);
        job2!.MarkFailed("Test error");

        // job3 remains queued

        // Act
        var clearedCount = await _service.ClearCompletedJobsAsync();

        // Assert
        clearedCount.Should().Be(2); // completed and failed jobs

        var jobs = await _service.GetQueueStatusAsync();
        jobs.Should().HaveCount(1);
        jobs.First().Id.Should().Be(jobId3);
    }

    [Fact]
    public async Task GetQueueStatusAsync_ShouldReturnAllJobs()
    {
        // Arrange
        var preset = ConversionPreset.MP4_H264;
        await _service.QueueConversionAsync("/videos/input1.mp4", "/videos/output1.mp4", preset);
        await _service.QueueConversionAsync("/videos/input2.mp4", "/videos/output2.mp4", preset);
        await _service.QueueConversionAsync("/videos/input3.mp4", "/videos/output3.mp4", preset);

        // Act
        var jobs = await _service.GetQueueStatusAsync();

        // Assert
        jobs.Should().HaveCount(3);
        jobs.Should().AllSatisfy(job => job.Status.Should().Be(ConversionStatus.Queued));
    }

    [Fact]
    public async Task StartProcessingAsync_ShouldBeginProcessingJobs()
    {
        // Arrange
        var inputPath = "/videos/input.mp4";
        var outputPath = "/videos/output.mp4";
        var preset = ConversionPreset.MP4_H264;

        _mockConversionService
            .Setup(x => x.ConvertVideoAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<ConversionPreset>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(outputPath);

        await _service.QueueConversionAsync(inputPath, outputPath, preset);

        // Act
        // Starting logs before it returns
        await _service.StartProcessingAsync();

        // Assert
        _mockLogger.Verify(
            x => x.LogInformation(It.IsAny<string>(), It.IsAny<object[]>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task StopProcessingAsync_ShouldStopProcessingJobs()
    {
        // Arrange
        await _service.StartProcessingAsync();

        // Act
        await _service.StopProcessingAsync();

        // Assert
        _mockLogger.Verify(
            x => x.LogInformation(It.Is<string>(s => s.Contains("stopped")), It.IsAny<object[]>()),
            Times.AtLeastOnce);
    }

    [Fact]
    public async Task JobStatusChanged_ShouldBeRaisedWhenStatusChanges()
    {
        // Arrange
        var eventRaised = false;
        ConversionJob? eventJob = null;

        _service.JobStatusChanged += (sender, args) =>
        {
            eventRaised = true;
            eventJob = args.Job;
        };

        var preset = ConversionPreset.MP4_H264;
        var jobId = await _service.QueueConversionAsync("/videos/input.mp4", "/videos/output.mp4", preset);

        // Act
        // The event is raised before the cancel returns
        await _service.CancelConversionAsync(jobId);

        // Assert
        eventRaised.Should().BeTrue();
        eventJob.Should().NotBeNull();
        eventJob!.Status.Should().Be(ConversionStatus.Cancelled);
    }

    [Fact]
    public async Task JobProgressChanged_ShouldBeRaisedWhenProgressUpdates()
    {
        // Arrange
        var progressEvents = new List<double>();
        var progressSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _service.JobProgressChanged += (sender, args) =>
        {
            lock (progressEvents)
                progressEvents.Add(args.Job.Progress);
            progressSeen.TrySetResult();
        };

        var inputPath = "/videos/input.mp4";
        var outputPath = "/videos/output.mp4";
        var preset = ConversionPreset.MP4_H264;

        _mockConversionService
            .Setup(x => x.ConvertVideoAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<ConversionPreset>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (string input, string output, ConversionPreset p, IProgress<double>? progress, CancellationToken ct) =>
            {
                // Reports are handled on the thread pool and dropped once the conversion ends, so it ends only
                // after one was handled
                progress?.Report(25);
                progress?.Report(50);
                progress?.Report(75);
                await TestWait.ForAsync(progressSeen.Task);
                progress?.Report(100);
                return output;
            });

        await _service.QueueConversionAsync(inputPath, outputPath, preset);

        // Act
        await _service.StartProcessingAsync();
        await TestWait.ForAsync(progressSeen.Task);

        // Assert
        lock (progressEvents)
            progressEvents.Should().NotBeEmpty();
    }

    [Fact]
    public async Task QueueConversionAsync_WithMultipleJobs_ShouldProcessOneAtATime()
    {
        // Arrange
        var preset = ConversionPreset.MP4_H264;
        var processingCount = 0;
        var maxConcurrent = 0;
        var finished = 0;
        var allFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _mockConversionService
            .Setup(x => x.ConvertVideoAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<ConversionPreset>(),
                It.IsAny<IProgress<double>>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (string input, string output, ConversionPreset p, IProgress<double>? progress, CancellationToken ct) =>
            {
                var running = Interlocked.Increment(ref processingCount);
                InterlockedMax(ref maxConcurrent, running);
                await Task.Delay(50);
                Interlocked.Decrement(ref processingCount);
                if (Interlocked.Increment(ref finished) == 3)
                    allFinished.TrySetResult();
                return output;
            });

        // Queue multiple jobs
        await _service.QueueConversionAsync("/videos/input1.mp4", "/videos/output1.mp4", preset);
        await _service.QueueConversionAsync("/videos/input2.mp4", "/videos/output2.mp4", preset);
        await _service.QueueConversionAsync("/videos/input3.mp4", "/videos/output3.mp4", preset);

        // Act
        await _service.StartProcessingAsync();

        // Wait for all three, however slow the machine is, instead of a fixed time
        await allFinished.Task.WaitAsync(TestWait.Timeout);

        // Assert
        maxConcurrent.Should().Be(1); // Should process one at a time
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    [Fact]
    public async Task QueueConversionAsync_WithNullPreset_ShouldThrowArgumentNullException()
    {
        // Act
        Func<Task> act = async () => await _service.QueueConversionAsync(
            "/videos/input.mp4",
            "/videos/output.mp4",
            null!);

        // Assert
        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task QueueConversionAsync_WithEmptyInputPath_ShouldThrowArgumentException()
    {
        // Act
        Func<Task> act = async () => await _service.QueueConversionAsync(
            "",
            "/videos/output.mp4",
            ConversionPreset.MP4_H264);

        // Assert
        await act.Should().ThrowAsync<ArgumentException>();
    }
}
