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
        arguments.Should().Contain("--check-formats").And.NotContain("--no-warnings");
        arguments[^2].Should().Be("--", "a URL is never read as an option");
        arguments[^1].Should().Be(Url);
        DownloadAndWatch.StreamFormat.Should().StartWith("best[acodec!=none][vcodec!=none]");
    }

    [Theory]
    [InlineData(JavaScriptRuntime.Automatic, "node", false)]
    [InlineData(JavaScriptRuntime.Node, @"node:C:\My tools\js.exe", true)]
    [InlineData(JavaScriptRuntime.Deno, @"deno:C:\My tools\js.exe", false)]
    public async Task BothStreamLookups_UseTheConfiguredRuntime(JavaScriptRuntime runtime, string value, bool exclusive)
    {
        var settings = new AppSettings { JavaScriptRuntime = runtime, JavaScriptRuntimePath = @"C:\My tools\js.exe" };
        settings.Update.InstalledYtDlpVersion = "2026.01.01";
        var calls = new List<IReadOnlyList<string>>();
        var resolver = new DownloadAndWatch(() => "yt-dlp", (_, args, _) =>
        {
            calls.Add(args);
            return Task.FromResult((0, "https://stream.example/movie"));
        }, settings: settings);

        (await resolver.ResolveStreamAsync(Url)).Should().NotBeNull();
        (await resolver.PlanAsync(Url)).Way.Should().Be(WatchWay.Stream);
        calls.Should().HaveCount(2);
        calls[0].Should().StartWith(new[] { "--ignore-config", "--simulate" });
        foreach (var args in calls)
        {
            args.Should().ContainInOrder("--check-formats", "--js-runtimes", value, "--", Url);
            if (exclusive)
                args.Should().ContainInOrder("--no-js-runtimes", "--js-runtimes");
            else
                args.Should().NotContain("--no-js-runtimes");
        }
        settings.Update.InstalledYtDlpVersion = "2024.03.01";
        DownloadAndWatch.ArgumentsFor(Url, settings).Should().NotContain("--js-runtimes").And.NotContain("--no-js-runtimes");

        // youtube-dl has neither, whatever version yt-dlp had before
        settings.YtDlpPath = "youtube-dl";
        settings.Update.InstalledYtDlpVersion = "2099.01.01";
        DownloadAndWatch.ArgumentsFor(Url, settings).Should().NotContain("--js-runtimes").And.NotContain("--check-formats");
    }

    [Fact]
    public async Task LookupFailure_LogsExactlyTheCopyableDetailsWithoutSecrets()
    {
        const string error = "WARNING: No supported JavaScript runtime could be found.\n" +
            "Authorization: Bearer private-token\nCookie: SID=private-cookie\n" +
            "ERROR: Requested format is not available. https://user:password@media.example/video?sig=secret";
        var logger = new Mock<ILoggerService>();
        var resolver = new DownloadAndWatch(() => "yt-dlp", (_, _, _) => Task.FromResult((1, error)), logger.Object);
        var result = await resolver.LookupStreamAsync(Url + "&token=private-query");

        result.Stream.Should().BeNull();
        result.Details.Should().Contain("watchme0001").And.Contain("exit code 1")
            .And.Contain("Requested format is not available").And.Contain("No supported JavaScript runtime")
            .And.NotContain("private-").And.NotContain("media.example").And.NotContain("secret").And.NotContain("password");
        logger.Verify(l => l.LogWarning(It.IsAny<string>(), It.Is<object[]>(a => (string)a[1] == result.Details)), Times.Once);
    }

    [Fact]
    public async Task LookupFailure_ShowsMissingToolAndTimeoutWithoutReusingPreviousErrors()
    {
        var missing = new DownloadAndWatch(() => null);
        (await missing.LookupStreamAsync(Url)).Details.Should().Contain("executable not found");
        var timeout = new DownloadAndWatch(() => "yt-dlp", (_, _, _) => throw new OperationCanceledException());
        (await timeout.LookupStreamAsync(Url)).Details.Should().Contain("timed out");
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
