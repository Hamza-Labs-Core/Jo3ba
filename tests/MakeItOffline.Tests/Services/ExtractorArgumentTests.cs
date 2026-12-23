using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Options;
using static MakeItOffline.Tests.Helpers.DownloadHarness;

namespace MakeItOffline.Tests.Services;

/// <summary>yt-dlp keeps only the last --extractor-args of a site, so everything for one site goes in one argument.</summary>
public sealed class ExtractorArgumentTests : IAsyncLifetime
{
    private const string Token = "web.gvs+SECRETTOKEN";
    private DownloadHarness _harness = null!;

    public async Task InitializeAsync() => _harness = await DownloadHarness.CreateAsync();

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private static DownloadProfile Profile(string lines, string? arguments = null) =>
        new() { Name = "P", ExtractorArguments = lines, CustomArguments = arguments };

    private static IReadOnlyList<string> Sites(IReadOnlyList<string> run) => All(run, "--extractor-args");

    private void RefuseTheFirstRun() => _harness.Download = (_, _, _) =>
        new RunResult<string>(false, ["ERROR: unable to download video data: HTTP Error 403: Forbidden"], null!);

    [Fact]
    public async Task TwoLinesAndTheCommentLimit_ShouldBecomeOneArgument()
    {
        _harness.Settings.Download.WriteComments = true;
        _harness.Settings.Download.MaxComments = 500;

        await _harness.RunAsync(Profile($"youtube:skip=dash\nyoutube:po_token={Token}\ntwitch:client_id=a"));

        Sites(_harness.Downloads.Single()).Should().BeEquivalentTo($"youtube:max_comments=500;skip=dash;po_token={Token}", "twitch:client_id=a");
        Sites(_harness.Fetches.Single()).Should().BeEquivalentTo($"youtube:skip=dash;po_token={Token}", "twitch:client_id=a");
    }

    [Fact]
    public async Task TheUsersValue_ShouldWinOverSettings_InDownloadsAndChecks()
    {
        _harness.Settings.Download.WriteComments = true;
        _harness.Settings.Download.MaxComments = 500;

        await _harness.RunAsync(Profile("youtube:max-comments=7", "--extractor-args youtube:skip=hls"));
        Sites(_harness.Downloads.Single()).Should().Equal("youtube:max-comments=7;skip=hls");

        var check = new OptionSet();
        ProfileAdvancedOptions.ApplyToFetch(check, Profile("youtube:max-comments=7;skip=dash"));
        VideoComments.AddFetchOptions(check, 500);
        YtDlpArgs.Values(check, "--extractor-args").Should().Equal("youtube:max-comments=7;skip=dash");
    }

    [Fact]
    public async Task TheRetryAfterARefusal_ShouldKeepTheUsersArguments_WithTheOtherClient()
    {
        RefuseTheFirstRun();
        await _harness.RunAsync(Profile($"youtube:skip=dash;po_token={Token}"));

        Sites(_harness.Downloads[0]).Should().Equal($"youtube:skip=dash;po_token={Token}");
        Sites(_harness.Downloads[1]).Should().Equal($"youtube:skip=dash;po_token={Token};player_client=android,web");
        Sites(_harness.Fetches[1]).Should().Equal($"youtube:skip=dash;po_token={Token};player_client=android,web");
    }

    [Theory]
    [InlineData("youtube:player_client=tv", "youtube:player_client=android,web")]
    [InlineData("youtube:player_client=android,web", "youtube:player_client=default")]
    [InlineData("youtube:player-client=web, android", "youtube:player_client=default")]
    public async Task TheRetryAfterARefusal_ShouldDifferFromTheRefusedRequest(string own, string retry)
    {
        RefuseTheFirstRun();
        await _harness.RunAsync(Profile(own));

        Sites(_harness.Downloads[1]).Should().Equal(retry);
    }

    [Fact]
    public async Task ATokenInTheArguments_ShouldNotReachTheLog()
    {
        var log = new Mock<ILoggerService>();
        var service = new DownloadService(_harness.Settings, _harness.Videos, log.Object, null, _harness.Runner, null) { TartubeLibraryFolder = () => null };

        service.BuildOptionsFromProfile(Profile($"youtube:po_token={Token}", "--password hunter2 --extractor-args youtube:po_token=SECRETTOKEN2"), null);

        var logged = string.Join('\n', log.Invocations.SelectMany(i => i.Arguments.SelectMany(a => a as object[] ?? [a])));
        logged.Should().Contain("extra arguments").And.NotContain("SECRETTOKEN").And.NotContain("hunter2");
        await Task.CompletedTask;
    }

    [Fact]
    public void ADescription_ShouldHideSecrets()
    {
        new DownloadProfile { Name = "P", OnlyCustomArguments = true, CustomArguments = "-f 18 --password hunter2 --username me" }.GetDescription()
            .Should().StartWith("Only -f 18").And.NotContain("hunter2").And.NotContain(" me");
    }
}
