using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Moq;
using Xunit;
using QueueStatus = MakeItOffline.Avalonia.Models.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>PL7: "Download and watch" plays the stream while the video downloads, else its file once downloaded.</summary>
public class DownloadAndWatchTests
{
    private const string Url = "https://www.youtube.com/watch?v=watchme0001";

    [Fact]
    public void ArgumentsFor_ShouldAskOnlyForTheAddressOfOneFileWithPictureAndSound()
    {
        var arguments = DownloadAndWatch.ArgumentsFor(Url);

        arguments.Should().ContainInOrder("--get-url", "--format", DownloadAndWatch.StreamFormat);
        arguments.Should().Contain("--no-playlist");
        arguments[^2].Should().Be("--", "a URL is never read as an option");
        arguments[^1].Should().Be(Url);
        DownloadAndWatch.StreamFormat.Should().StartWith("best[acodec!=none][vcodec!=none]");
    }

    [Theory]
    [InlineData("https://rr1.example.com/videoplayback?sig=1\n", "https://rr1.example.com/videoplayback?sig=1")]
    [InlineData("WARNING: something\nhttps://a.example/v.mp4\nhttps://b.example/a.m4a", "https://a.example/v.mp4")]
    [InlineData("ftp://a.example/v.mp4\n", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void FirstWebAddress_ShouldTakeTheFirstHttpAddress(string? output, string? expected)
    {
        DownloadAndWatch.FirstWebAddress(output)?.AbsoluteUri.Should().Be(expected);
        if (expected == null)
            DownloadAndWatch.FirstWebAddress(output).Should().BeNull();
    }

    [Fact]
    public async Task PlanAsync_ShouldStreamWhenYtDlpGivesAnAddress()
    {
        IReadOnlyList<string>? asked = null;
        var watch = new DownloadAndWatch(() => "yt-dlp", (_, arguments, _) =>
        {
            asked = arguments;
            return Task.FromResult((0, "https://stream.example/video.mp4\n"));
        });

        var plan = await watch.PlanAsync(Url);

        plan.Way.Should().Be(WatchWay.Stream);
        plan.Stream!.Host.Should().Be("stream.example");
        asked.Should().NotBeNull().And.Contain(Url);
    }

    [Fact]
    public async Task PlanAsync_ShouldWaitForTheFileWhenThereIsNoAddress()
    {
        var failing = new DownloadAndWatch(() => "yt-dlp", (_, _, _) => Task.FromResult((1, "ERROR: Video unavailable")));
        var throwing = new DownloadAndWatch(() => "yt-dlp", (_, _, _) => throw new System.ComponentModel.Win32Exception("not found"));
        var missing = new DownloadAndWatch(() => null, (_, _, _) => throw new InvalidOperationException("must not run"));

        (await failing.PlanAsync(Url)).Should().Be(new WatchPlan(WatchWay.AfterDownload, null));
        (await throwing.PlanAsync(Url)).Way.Should().Be(WatchWay.AfterDownload);
        (await missing.PlanAsync(Url)).Way.Should().Be(WatchWay.AfterDownload);
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=x", true)]
    [InlineData("file:///C:/video.mp4", false)]
    [InlineData("", false)]
    public void CanWatch_ShouldNeedAWebAddress(string url, bool can)
    {
        DownloadAndWatch.CanWatch(new Video { Url = url, Title = "A video" }).Should().Be(can);
        DownloadAndWatch.CanWatch(null).Should().BeFalse();
    }

    [Fact]
    public async Task WaitForFileAsync_ShouldGiveTheFileWhenItsDownloadEnds()
    {
        var queue = new Mock<IDownloadQueueManager>();
        queue.SetupGet(q => q.QueueItems).Returns(new ObservableCollection<DownloadItem>());

        var waiting = DownloadAndWatch.WaitForFileAsync(queue.Object, Url);
        queue.Raise(q => q.DownloadEnded += null, queue.Object,
            new DownloadItem { Url = "https://www.youtube.com/watch?v=another", Status = QueueStatus.Complete, FilePath = "other.mp4" });
        waiting.IsCompleted.Should().BeFalse("another video ended");
        queue.Raise(q => q.DownloadEnded += null, queue.Object,
            new DownloadItem { Url = Url, Status = QueueStatus.Complete, FilePath = "watched.mp4" });

        (await waiting).Should().Be("watched.mp4");
    }

    [Fact]
    public async Task WaitForFileAsync_ShouldGiveNothingWhenTheDownloadFailed_OrHadAlreadyEnded()
    {
        var queue = new Mock<IDownloadQueueManager>();
        queue.SetupGet(q => q.QueueItems).Returns(new ObservableCollection<DownloadItem>
        {
            new() { Url = Url, Status = QueueStatus.Failed }
        });

        (await DownloadAndWatch.WaitForFileAsync(queue.Object, Url)).Should().BeNull();

        using var cancel = new CancellationTokenSource();
        var empty = new Mock<IDownloadQueueManager>();
        empty.SetupGet(q => q.QueueItems).Returns(new ObservableCollection<DownloadItem>());
        var waiting = DownloadAndWatch.WaitForFileAsync(empty.Object, Url, cancel.Token);
        cancel.Cancel();
        await FluentActions.Awaiting(() => waiting).Should().ThrowAsync<OperationCanceledException>();
    }
}
