using System;
using System.Collections.Generic;
using System.IO;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

public sealed class DownloaderLogTests
{
    [Fact]
    public void DisabledByDefaultAndResetWithAdvancedSettings()
    {
        var settings = new AppSettings();
        var lines = new List<string>();
        var log = new DownloaderLog(settings, lines.Add);
        log.Start(true, null);
        log.Finish(false, ["ERROR: example"], new VideoData());
        log.Observe(null).Should().BeNull();
        log.Track(null).Should().BeNull();
        lines.Should().BeEmpty();

        settings.LogDownloaderCommands = settings.LogDownloaderMetadata = settings.LogDownloaderProgress =
            settings.LogDownloaderErrors = settings.LogDownloaderOutput = true;
        SettingsDefaults.Reset(settings, SettingsSection.Advanced);
        log.Start(false, null);
        log.Finish(false, ["ERROR: example"], new VideoData());
        log.Observe(null).Should().BeNull();
        log.Track(null).Should().BeNull();
        lines.Should().BeEmpty();
    }

    [Fact]
    public void SummariesOmitRawArgumentsAddressesOutputAndMetadata()
    {
        var lines = new List<string>();
        var log = new DownloaderLog(new AppSettings
        {
            LogDownloaderCommands = true,
            LogDownloaderMetadata = true,
            LogDownloaderOutput = true,
            LogDownloaderErrors = true
        }, lines.Add);
        log.Start(true, new OptionSet { Proxy = "https://private.example", Output = "private.mp4", Format = "private" });
        log.Observe(null)!.Report("[download] Destination: private.mp4");
        log.Finish(false, ["WARNING: private", "ERROR: private"], new VideoData { Title = "private", Duration = 90 });
        string.Join("\n", lines).Should().Contain("--proxy").And.Contain("[download]")
            .And.Contain("[metadata]").And.Contain("90").And.Contain("[warning]")
            .And.Contain("[error]").And.NotContain("private");
    }

    [Fact]
    public void ProgressIsIndependentAndPreservesEveryCallback()
    {
        var lines = new List<string>();
        var log = new DownloaderLog(new AppSettings { LogDownloaderProgress = true }, lines.Add);
        log.Start(false, null);
        var observer = new ProgressObserver();
        var progress = log.Track(observer)!;
        progress.Report(new DownloadProgress(DownloadState.Downloading, 0.25f));
        progress.Report(new DownloadProgress(DownloadState.Downloading, 0.25f));
        log.Finish(true, []);
        observer.Count.Should().Be(2);
        lines.Should().ContainSingle().Which.Should().Contain("[progress] 25%");
    }

    [Fact]
    public void LogWriteFailureDoesNotStopTheDownload()
    {
        var log = new DownloaderLog(new AppSettings { LogDownloaderOutput = true }, _ => throw new IOException());
        log.Start(false, null);
        log.Observe(null)!.Report("[info] Downloading");
        log.Finish(true, []);
    }

    private sealed class ProgressObserver : IProgress<DownloadProgress>
    {
        public int Count { get; private set; }
        public void Report(DownloadProgress value) => Count++;
    }
}
