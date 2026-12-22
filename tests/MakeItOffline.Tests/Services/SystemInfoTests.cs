using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>The system information in About (SY8): versions, paths, OS and folders, and Copy.</summary>
public sealed class SystemInfoTests
{
    [Theory]
    [InlineData("2025.10.22\n", "2025.10.22")]
    [InlineData("ffmpeg version 7.1-full_build-www.gyan.dev Copyright (c) 2000-2024\nbuilt with gcc", "7.1-full_build-www.gyan.dev")]
    [InlineData("v22.11.0", "22.11.0")]
    [InlineData("deno 2.1.4 (stable, release, x86_64-pc-windows-msvc)\nv8 13.0", "2.1.4")]
    [InlineData("no digits here", "no digits here")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void VersionIn_ShouldFindTheVersionOnTheFirstLine(string? output, string? expected)
    {
        SystemInfo.VersionIn(output).Should().Be(expected);
    }

    [Fact]
    public async Task CollectAsync_ShouldListEveryToolWithItsVersionAndPath_AndTheFolders()
    {
        var settings = new AppSettings { DownloadFolder = "/videos/jo3ba", YtDlpPath = "/tools/yt-dlp" };
        var asked = new List<string>();
        SystemInfo.Resolver resolve = (configured, name) => name switch
        {
            "yt-dlp" => configured,
            "ffmpeg" => "/tools/ffmpeg",
            "node" => "/usr/bin/node",
            _ => null
        };
        SystemInfo.Runner run = (path, arguments, _) =>
        {
            lock (asked)
                asked.Add($"{path} {arguments}");
            return Task.FromResult<string?>(path switch
            {
                "/tools/yt-dlp" => "2025.10.22",
                "/tools/ffmpeg" => "ffmpeg version 7.1 Copyright",
                _ => throw new InvalidOperationException("cannot run")
            });
        };

        var items = await SystemInfo.CollectAsync(settings, "0.3.52-beta", resolve, run, () => "3.0.21", () => null);
        var byLabel = items.ToDictionary(i => i.Label, i => i.Value);

        byLabel.Should().ContainKey("yt-dlp").WhoseValue.Should().Be("2025.10.22 — /tools/yt-dlp");
        byLabel["FFmpeg"].Should().Be("7.1 — /tools/ffmpeg");
        byLabel["Node.js"].Should().StartWith(Loc.T("SystemInfo.VersionUnknown")).And.EndWith("/usr/bin/node");
        byLabel["Deno"].Should().Be(Loc.T("SystemInfo.NotFound"));
        byLabel["LibVLC"].Should().Be($"3.0.21 — {Loc.T("SystemInfo.SystemVlc")}");
        items.First().Value.Should().Be("0.3.52-beta");
        items.Should().Contain(i => i.Value == "/videos/jo3ba");
        items.Should().Contain(i => i.Value == AppPaths.RoamingDataFolder);
        asked.Should().BeEquivalentTo("/tools/yt-dlp --version", "/tools/ffmpeg -version", "/usr/bin/node --version");
    }

    [Fact]
    public void ToText_ShouldWriteOneLabelAndValueALine()
    {
        var text = SystemInfo.ToText([new SystemInfoItem("Jo3ba", "1.0"), new SystemInfoItem("yt-dlp", "2025.10.22 — /tools/yt-dlp")]);

        text.Should().Be($"Jo3ba: 1.0{Environment.NewLine}yt-dlp: 2025.10.22 — /tools/yt-dlp");
    }

    [Fact]
    public async Task About_ShouldShowTheSystemInformation_AndCopyIt()
    {
        var about = new AboutDialogViewModel();
        string? copied = null;
        about.CopyText = text =>
        {
            copied = text;
            return Task.CompletedTask;
        };

        await about.LoadSystemInfoAsync(() => Task.FromResult<IReadOnlyList<SystemInfoItem>>([new SystemInfoItem("Jo3ba", "1.0"), new SystemInfoItem("OS", "Linux")]));
        await about.CopySystemInfoCommand.ExecuteAsync(null);

        about.SystemInformation.Should().HaveCount(2);
        about.IsCollectingSystemInfo.Should().BeFalse();
        copied.Should().Be($"Jo3ba: 1.0{Environment.NewLine}OS: Linux");
        about.SystemInfoMessage.Should().Be(Loc.T("SystemInfo.Copied"));
    }

    [Fact]
    public async Task About_ShouldSaySo_WhenCollectingFails()
    {
        var about = new AboutDialogViewModel();

        await about.LoadSystemInfoAsync(() => throw new InvalidOperationException("boom"));

        about.SystemInfoMessage.Should().Contain("boom");
        about.IsCollectingSystemInfo.Should().BeFalse();
    }

    [Fact]
    public async Task TestYtDlpAsync_ShouldRunTheConfiguredYtDlp_WithTheArgumentsSplitLikeACommandLine()
    {
        var settings = new AppSettings { YtDlpPath = "/tools/yt-dlp" };
        IReadOnlyList<string>? given = null;
        SystemInfo.CommandRunner run = (path, arguments, _) =>
        {
            path.Should().Be("/tools/yt-dlp");
            given = arguments;
            return Task.FromResult((2, "ERROR: Unsupported URL\n"));
        };

        var text = await SystemInfo.TestYtDlpAsync(settings, "-F \"https://example.com/a b\"", (configured, _) => configured, run);

        given.Should().Equal("-F", "https://example.com/a b");
        text.Should().StartWith("$ /tools/yt-dlp -F \"https://example.com/a b\"");
        text.Should().Contain("ERROR: Unsupported URL");
        text.Should().EndWith(Loc.F("SystemInfo.ExitCode", 2));
    }

    [Fact]
    public async Task SimulateAsync_ShouldRunTheTestLine_AndHideSecretsInTheOutput()
    {
        var command = new VideoDownloadCommand("-f best --password hunter2", "\"https://example.com/v\"", null, false);
        string? given = null;

        var text = await SystemInfo.SimulateAsync(new AppSettings { YtDlpPath = "/tools/yt-dlp" }, command, (configured, _) => configured,
            (_, arguments, _) =>
            {
                given = arguments;
                return Task.FromResult<string?>("Command-line config: --password hunter2\n");
            });

        given.Should().Be("-f best --password hunter2 --simulate --no-download-archive -- \"https://example.com/v\"");
        text.Should().Be("Command-line config: --password ***");
        (await SystemInfo.SimulateAsync(null, command, (_, _) => null)).Should().Be(Loc.T("SystemInfo.YtDlpNotFound"));
        (await SystemInfo.SimulateAsync(null, command, (_, _) => "/tools/yt-dlp", (_, _, _) => throw new InvalidOperationException("no such file")))
            .Should().Contain("no such file");
    }

    [Fact]
    public async Task TestYtDlpAsync_ShouldSaySo_WhenYtDlpIsMissingOrCannotStart()
    {
        (await SystemInfo.TestYtDlpAsync(null, "--version", (_, _) => null)).Should().Be(Loc.T("SystemInfo.YtDlpNotFound"));

        var failed = await SystemInfo.TestYtDlpAsync(null, "--version", (_, _) => "/tools/yt-dlp",
            (_, _, _) => throw new InvalidOperationException("no such file"));
        failed.Should().Contain("no such file");
    }

    [Fact]
    public async Task About_ShouldRunTheTestCommand_AndShowItsOutput()
    {
        var about = new AboutDialogViewModel { TestRunner = arguments => Task.FromResult($"ran {arguments}") };

        about.TestArguments.Should().Be("--version");
        await about.RunTestCommand.ExecuteAsync(null);

        about.TestOutput.Should().Be("ran --version");
        about.IsTesting.Should().BeFalse();
    }
}
