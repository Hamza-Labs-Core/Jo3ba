using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;
using static MakeItOffline.Tests.Helpers.DownloadHarness;

namespace MakeItOffline.Tests.Services;

/// <summary>A profile that only wants the sound does not download the picture first, unless it keeps it.</summary>
public sealed class AudioOnlyFormatTests : IAsyncLifetime
{
    private const string Sound = "bestaudio/best";
    private const string Both = "bestvideo+bestaudio/best";
    private DownloadHarness _harness = null!;

    public async Task InitializeAsync() => _harness = await CreateAsync();

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private async Task<string?> FormatAsync(DownloadProfile profile, string? route = null)
    {
        _harness.Downloads.Clear();
        await _harness.RunAsync(profile, route);
        var run = _harness.Downloads.Should().ContainSingle().Subject;
        All(run, "-f", "--format").Count.Should().BeLessThanOrEqualTo(1);
        return Last(run, "-f", "--format");
    }

    [Theory]
    [InlineData(null, false, Sound)]
    [InlineData(null, true, Both)]
    [InlineData("-k", false, Both)]
    [InlineData("--keep-video", false, Both)]
    [InlineData("--no-keep-video", true, Sound)]
    public async Task AnAudioProfile_ShouldOnlyFetchTheSound(string? arguments, bool keepVideo, string format)
    {
        DownloadProfile Profile() => new() { Name = "P", AudioOnly = true, AudioFormat = "mp3", KeepVideo = keepVideo, CustomArguments = arguments };

        (await FormatAsync(Profile())).Should().Be(format);
        (await FormatAsync(Profile(), Route)).Should().Be($"({format}){VpnRoutes.ProxiedProtocols}");
    }

    [Theory]
    [InlineData("-x", Sound)]
    [InlineData("--extract-audio --audio-format mp3", Sound)]
    [InlineData("-xk", Both)]
    public async Task ExtraArgumentsThatExtractTheSound_ShouldDoTheSame(string arguments, string format) =>
        (await FormatAsync(new DownloadProfile { Name = "P", CustomArguments = arguments })).Should().Be(format);

    [Fact]
    public async Task AListOfVideosInTheQueue_ShouldOnlyFetchTheSoundToo()
    {
        var profile = new DownloadProfile { Name = "Q", AudioOnly = true, AudioFormat = "mp3" };
        await using (var context = _harness.Factory.CreateDbContext())
        {
            context.Add(profile);
            await context.SaveChangesAsync();
        }

        var downloads = new DownloadService(_harness.Settings, _harness.Videos, _harness.Logger, null, _harness.Runner, null, new ProfileRepository(_harness.Factory));
        var queue = new DownloadQueueManager(new DownloadQueueRepository(_harness.Factory), downloads, _harness.Logger,
            new DownloadThrottleService(_harness.Settings, _harness.Logger), _harness.Settings)
        {
            AcquireTerminalAsync = title => Task.FromResult<TerminalInstance?>(new TerminalInstance { Title = title })
        };
        _harness.Settings.MaxConcurrentDownloads = 1;
        try
        {
            await TestWait.ForAsync(queue.QueueLoaded);
            foreach (var id in new[] { "aaaaaaaaaaa", "bbbbbbbbbbb" })
                await queue.AddToQueueAsync("https://www.youtube.com/watch?v=" + id, Avalonia.Models.DownloadPriority.Normal, VpnRoutes.Direct, profile.Id);
            await TestWait.UntilAsync(() => queue.QueueItems.Count == 2 && queue.QueueItems.All(item => item.Status == Avalonia.Models.DownloadStatus.Complete));

            _harness.Downloads.Should().HaveCount(2).And.OnlyContain(run => Last(run, "-f", "--format") == Sound);
        }
        finally
        {
            await queue.StopQueueAsync();
        }
    }

    [Fact]
    public async Task AChosenFormat_ShouldStay()
    {
        (await FormatAsync(new DownloadProfile { Name = "P", AudioOnly = true, FormatString = "22" })).Should().Be("22");
        (await FormatAsync(new DownloadProfile { Name = "P", CustomArguments = "-x", VideoQuality = "720" })).Should().StartWith("bestvideo[height<=720]");
        (await FormatAsync(new DownloadProfile { Name = "P", CustomArguments = "-x", FormatString = "18" })).Should().Be("18");
    }

    [Fact]
    public async Task OnlyOwnOptions_ShouldKeepTheVideoOnARouteToo()
    {
        (await FormatAsync(new DownloadProfile { Name = "P", OnlyCustomArguments = true, CustomArguments = "-x -k" }, Route)).Should().Be($"({Both}){VpnRoutes.ProxiedProtocols}");
        (await FormatAsync(new DownloadProfile { Name = "P", OnlyCustomArguments = true, CustomArguments = "-x" }, Route)).Should().Be($"({Sound}){VpnRoutes.ProxiedProtocols}");
        (await FormatAsync(new DownloadProfile { Name = "P", OnlyCustomArguments = true, CustomArguments = "-x" })).Should().BeNull("yt-dlp chooses the same by itself");
    }

    [Fact]
    public void TheCommandShownForAProfile_ShouldSayTheSame()
    {
        new DownloadProfile { Name = "A", AudioOnly = true }.ToYtDlpOptions().Should().Contain("-f bestaudio/best");
        new DownloadProfile { Name = "A", AudioOnly = true, KeepVideo = true }.ToYtDlpOptions().Should().Contain("-f bestvideo+bestaudio/best");
    }
}
