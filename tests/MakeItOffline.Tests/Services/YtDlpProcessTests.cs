using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp;

namespace MakeItOffline.Tests.Services;

/// <summary>Runs of a stand-in for yt-dlp.</summary>
public sealed class YtDlpProcessTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "YtDlpProcess", Guid.NewGuid().ToString("N"));

    public YtDlpProcessTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (IOException)
        {
        }
    }

    private string Program(string windows, string unix)
    {
        var program = Path.Combine(_folder, OperatingSystem.IsWindows() ? "yt-dlp.cmd" : "yt-dlp");
        File.WriteAllText(program, OperatingSystem.IsWindows() ? "@echo off\r\n" + windows.ReplaceLineEndings("\r\n") : "#!/bin/sh\n" + unix.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return program;
    }

    /// <summary>Says "started" and then runs for a minute.</summary>
    private string Endless() => Program("echo started\nping -n 60 127.0.0.1 >nul\n", "echo started\nsleep 60\n");

    [Fact]
    public async Task AList_ShouldGiveWhatIsSaidMeanwhile_ApartFromItsDetailsAndErrors()
    {
        var program = Program("echo [youtube:tab] UC1 page 2: Downloading API JSON\necho {\"id\": \"UC1\", \"title\": \"Videos\"}\n",
            "echo '[youtube:tab] UC1 page 2: Downloading API JSON'\necho '{\"id\": \"UC1\", \"title\": \"Videos\"}'\n");
        var runner = new YoutubeDlRunner(new AppSettings()) { YoutubeDLPath = program, FFmpegPath = "ffmpeg", OutputFolder = _folder };
        var steps = new List<string>();

        var result = await runner.RunListFetchAsync("https://example.com/list", null, steps.Add, default);

        steps.Should().Equal("[youtube:tab] UC1 page 2: Downloading API JSON");
        result.Success.Should().BeTrue();
        result.Data.ID.Should().Be("UC1");
        result.ErrorOutput.Should().BeEmpty();
    }

    [Fact]
    public async Task ARun_ShouldGiveItsLinesAndItsExitCode()
    {
        var output = new List<string>();
        var errors = new List<string>();

        var exitCode = await YtDlpProcess.RunAsync(
            Program("echo one\necho two\necho wrong>&2\nexit /b 3\n", "echo one\necho two\necho wrong >&2\nexit 3\n"),
            string.Empty, output.Add, errors.Add, default);

        exitCode.Should().Be(3);
        output.Should().Equal("one", "two");
        errors.Select(line => line.Trim()).Should().Equal("wrong");
    }

    [Fact]
    public async Task AStoppedRun_ShouldEndSoon()
    {
        using var stop = new CancellationTokenSource();
        var watch = Stopwatch.StartNew();

        var run = () => YtDlpProcess.RunAsync(Endless(), string.Empty, _ => stop.CancelAsync(), _ => { }, stop.Token);

        await run.Should().ThrowAsync<OperationCanceledException>();
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(40));
    }

    /// <summary>
    /// A run that is stopped while it ends by itself. With YoutubeDLSharp's own run this ended the application now and
    /// then: an exception in its event, which nothing can catch.
    /// </summary>
    [Fact]
    public async Task ARunStoppedAsItEnds_ShouldEitherEndOrBeStopped()
    {
        var program = Program("echo done\n", "echo done\n");

        for (var round = 0; round < 10; round++)
        {
            var runs = Enumerable.Range(0, 8).Select(async n =>
            {
                using var stop = new CancellationTokenSource();
                try
                {
                    // The output is there just before the end; each run is stopped a little later than the one before
                    return await YtDlpProcess.RunAsync(program, string.Empty, _ => stop.CancelAfter(n), _ => { }, stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return 0;
                }
            });

            (await TestWait.ForAsync(Task.WhenAll(runs))).Should().OnlyContain(exitCode => exitCode == 0);
        }
    }

    [Fact]
    public async Task AnErrorWhileReadingALine_ShouldEndTheRunAndReachTheCaller()
    {
        var run = () => YtDlpProcess.RunAsync(Endless(), string.Empty, _ => throw new InvalidDataException("line"), _ => { }, default);

        await TestWait.ForAsync(run.Should().ThrowAsync<InvalidDataException>());
    }

    [Fact]
    public async Task AFetch_ShouldReadTheDetails_AndKeepOtherLinesAsErrors()
    {
        var program = Program("echo A plugin says hello\ntype \"%~dp0details.json\"\n", "echo A plugin says hello\ncat \"$(dirname \"$0\")/details.json\"\n");
        await File.WriteAllTextAsync(Path.Combine(_folder, "details.json"), """{"id":"abc","title":"A film","ie_key":"Youtube","formats":[]}""" + "\n");
        var runner = new YoutubeDlRunner(new AppSettings()) { YoutubeDLPath = program, FFmpegPath = "ffmpeg", OutputFolder = _folder };

        var result = await runner.RunVideoDataFetchAsync("https://example.com/1");

        result.Success.Should().BeTrue(string.Join(" ", result.ErrorOutput));
        result.Data.Title.Should().Be("A film");
        result.Data.ExtractorKey.Should().Be("Youtube");
        result.ErrorOutput.Should().Equal("A plugin says hello");
    }

    [Fact]
    public async Task ADownload_ShouldNameTheFinishedFile()
    {
        var program = Program("echo outfile: C:\\Videos\\A film.mp4\n", "echo 'outfile: C:\\Videos\\A film.mp4'\n");
        var runner = new YoutubeDlRunner(new AppSettings()) { YoutubeDLPath = program, FFmpegPath = "ffmpeg", OutputFolder = _folder };

        var result = await runner.RunVideoDownloadAsync("https://example.com/1");

        result.Success.Should().BeTrue(string.Join(" ", result.ErrorOutput));
        result.Data.Should().Be("C:\\Videos\\A film.mp4");
    }

    [Fact]
    public void Progress_ShouldFollowTheDownloadAndWhatComesAfterIt()
    {
        var steps = new List<DownloadProgress>();
        var reader = new YtDlpProcess.ProgressReader(new Direct(steps.Add));

        foreach (var line in new[]
                 {
                     "[youtube] abc: Downloading webpage",
                     "[download] Downloading video 2 of 5",
                     "[download] Destination: film.mp4",
                     "[download]  42.5% of ~ 10.00MiB at    1.50MiB/s ETA 00:05",
                     "[Merger] Merging formats",
                     "[Metadata] Adding metadata"
                 })
            reader.Read(line);

        steps.Select(step => step.State).Should().Equal(DownloadState.Downloading, DownloadState.Downloading, DownloadState.Downloading, DownloadState.PostProcessing);
        var progress = steps[2];
        progress.Progress.Should().BeApproximately(0.425f, 0.0001f);
        progress.TotalDownloadSize.Should().Be("10.00MiB");
        progress.DownloadSpeed.Should().Be("1.50MiB/s");
        progress.ETA.Should().Be("00:05");
    }

    private sealed class Direct(Action<DownloadProgress> report) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value) => report(value);
    }
}
