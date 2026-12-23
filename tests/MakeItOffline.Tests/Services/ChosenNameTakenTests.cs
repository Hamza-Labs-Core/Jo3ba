using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;
using YoutubeDLSharp;
using static MakeItOffline.Tests.Helpers.DownloadHarness;
using VideoStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>A file name chosen for a download never makes it take over a file that is there already.</summary>
public sealed class ChosenNameTakenTests : IAsyncLifetime
{
    private DownloadHarness _harness = null!;

    public async Task InitializeAsync()
    {
        _harness = await DownloadHarness.CreateAsync();
        // As yt-dlp: a file with the name is taken for the finished download
        _harness.Download = (_, options, output) =>
        {
            var file = options.Output!.Replace("%%", "%", StringComparison.Ordinal).Replace("%(ext)s", "mp4", StringComparison.Ordinal);
            if (File.Exists(file))
                output!.Report($"[download] {file} has already been downloaded");
            else
                File.WriteAllText(file, "new video");
            return new RunResult<string>(true, [], file);
        };
    }

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private string PathOf(string name) => Path.Combine(_harness.Folder, name);

    private async Task<string?> FileOfAsync(string url)
    {
        await using var context = _harness.Factory.CreateDbContext();
        return (await context.Videos.SingleAsync(v => v.Url == url)).FilePath;
    }

    [Theory]
    [InlineData("Talk.mp4", true)]
    [InlineData("Talk.mkv", true)]
    [InlineData("Talk.mp4", false)]
    [InlineData("Talk.f137.mp4.part", false)]
    public async Task ANameOfAnotherFile_ShouldGetANumber(string existing, bool inLibrary)
    {
        await File.WriteAllTextAsync(PathOf(existing), "other video");
        await File.WriteAllTextAsync(PathOf("Talk (2).webm"), "a third one");
        if (inLibrary)
            await _harness.Videos.AddAsync(new Video { Url = Url + "b", Title = "Other", Status = VideoStatus.Complete, FilePath = PathOf(existing) });

        var item = await _harness.RunAsync(fileName: "Talk");

        item.Status.Should().Be(Avalonia.Models.DownloadStatus.Complete);
        (await FileOfAsync(Url)).Should().Be(PathOf("Talk (3).mp4"));
        (await File.ReadAllTextAsync(PathOf(existing))).Should().Be("other video");
        _harness.Terminal.Output.Should().Contain("Talk (3)");
    }

    [Theory]
    [InlineData("Talk.en.vtt")]
    [InlineData("Talk.info.json")]
    [InlineData("Talk about it.mp4")]
    [InlineData("Talk.part1.mp4")]
    public async Task OtherNames_ShouldNotCount(string existing)
    {
        await File.WriteAllTextAsync(PathOf(existing), "x");

        await _harness.RunAsync(fileName: "Talk");

        (await FileOfAsync(Url)).Should().Be(PathOf("Talk.mp4"));
    }

    [Fact]
    public async Task TheVideosOwnUnfinishedFile_ShouldBeContinued()
    {
        await File.WriteAllTextAsync(PathOf("Talk.mp4.part"), "first half");
        await _harness.Videos.AddAsync(new Video { Url = Url, Title = "Mine", Status = VideoStatus.Failed, PartialFilePath = PathOf("Talk.mp4.part") });

        await _harness.RunAsync(fileName: "Talk");

        (await FileOfAsync(Url)).Should().Be(PathOf("Talk.mp4"));
    }

    [Fact]
    public async Task AFailedDownload_ShouldKeepItsName_WhenItIsTriedAgain()
    {
        var usual = _harness.Download;
        _harness.Download = (_, options, _) =>
        {
            File.WriteAllText(options.Output!.Replace("%(ext)s", "f137.mp4.part", StringComparison.Ordinal), "half");
            return new RunResult<string>(false, ["ERROR: something"], null!);
        };
        var service = _harness.Service();
        var item = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, FileName = "Talk" };
        await service.DownloadVideoAsync(item, null, _harness.Terminal);
        _harness.Download = usual;
        await service.DownloadVideoAsync(item, null, _harness.Terminal);

        (await FileOfAsync(Url)).Should().Be(PathOf("Talk.mp4"));
    }

    [Fact]
    public async Task TwoDownloadsAtOnceWithOneName_ShouldGetTwoFiles()
    {
        var service = _harness.Service();
        var bothStarted = new TaskCompletionSource();
        var started = 0;
        var write = _harness.Download;
        _harness.Runner.DownloadHandler = async (_, _, output, _, options) =>
        {
            if (System.Threading.Interlocked.Increment(ref started) == 2)
                bothStarted.SetResult();
            await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(20));
            return write(0, options!, output);
        };

        var first = new DownloadItem { Url = Url, VpnRoute = VpnRoutes.Direct, FileName = "Talk" };
        var second = new DownloadItem { Url = Url + "b", VpnRoute = VpnRoutes.Direct, FileName = "Talk" };
        await Task.WhenAll(service.DownloadVideoAsync(first, null, _harness.Terminal),
            service.DownloadVideoAsync(second, null, new TerminalInstance { Title = "Second" }));

        new[] { await FileOfAsync(first.Url), await FileOfAsync(second.Url) }.Should().BeEquivalentTo(PathOf("Talk.mp4"), PathOf("Talk (2).mp4"));
    }
}
