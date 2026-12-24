using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Options;
using static MakeItOffline.Tests.Helpers.DownloadHarness;

namespace MakeItOffline.Tests.Services;

/// <summary>A download with a VPN route never leaves it, whatever its profile's own yt-dlp options say.</summary>
public sealed class VpnRouteOptionTests : IAsyncLifetime
{
    private const string Filter = VpnRoutes.ProxiedProtocols;
    private DownloadHarness _harness = null!;

    public async Task InitializeAsync() => _harness = await DownloadHarness.CreateAsync();

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    private static DownloadProfile Profile(string arguments, bool only = true) =>
        new() { Name = "Own", CustomArguments = arguments, OnlyCustomArguments = only };

    [Theory]
    [InlineData("--proxy http://1.2.3.4:80")]
    [InlineData("--proxy=http://1.2.3.4:80")]
    [InlineData("--prox http://1.2.3.4:80")]
    [InlineData("--prox=http://1.2.3.4:80")]
    [InlineData("--proxy \"\"")]
    [InlineData("--geo-verification-proxy http://1.2.3.4:80")]
    [InlineData("--geo-ver=http://1.2.3.4:80")]
    [InlineData("--cn-verification-proxy http://1.2.3.4:80")]
    public async Task AProfilesProxy_ShouldBeLeftOut_AndTheLogSaysSo(string arguments)
    {
        foreach (var only in new[] { true, false })
        {
            _harness.Downloads.Clear();
            await _harness.RunAsync(Profile(arguments + " --no-mtime", only), Route);

            var run = _harness.Downloads.Should().ContainSingle().Subject;
            All(run, "--proxy").Should().Equal(RouteAddress);
            run.Should().NotContain(a => a.Contains("1.2.3.4") || a.StartsWith("--prox") && a != "--proxy" || a.StartsWith("--geo-ver") || a.StartsWith("--cn-ver"));
            run.Should().Contain("--no-mtime");
        }

        _harness.Terminal.Output.Should().Contain("VPN route").And.Contain("left out");
    }

    [Theory]
    [InlineData("-f 18", "18")]
    [InlineData("-f18", "18")]
    [InlineData("--format 18", "18")]
    [InlineData("--format=18", "18")]
    [InlineData("-f 18 -f best", "best")]
    [InlineData("-f bv*+ba/b,18", "bv*+ba/b,18")]
    [InlineData("-f \"bv[height<=720] + ba[ext='m4a']/b\"", "bv[height<=720] + ba[ext='m4a']/b")]
    [InlineData("-f \"bv[format_note~='(1080|720)p']+ba\"", "bv[format_note~='(1080|720)p']+ba")]
    [InlineData("-4f 18", "18")]
    [InlineData("-4f18", "18")]
    [InlineData("--all-formats", "all")]
    [InlineData("-t mp3", "ba[acodec^=mp3]/ba/b")]
    [InlineData("--preset-alias aac", "ba[acodec^=aac]/ba[acodec^=mp4a.40.]/ba/b")]
    public async Task AProfilesFormat_ShouldKeepTheProtocolFilter(string arguments, string selector)
    {
        foreach (var only in new[] { true, false })
        {
            _harness.Downloads.Clear();
            await _harness.RunAsync(Profile(arguments, only), Route);

            var run = _harness.Downloads.Should().ContainSingle().Subject;
            All(run, "-f", "--format").Should().Equal($"({selector}){Filter}");
            run.Should().NotContain(a => a.StartsWith("--all-f") || a == "-t" || a.StartsWith("--preset") || a.StartsWith("-f") && a != "-f");
            if (arguments.StartsWith("-4"))
                run.Should().Contain("-4");
            _harness.Fetches.Last().Should().Contain($"({selector}){Filter}");
        }
    }

    [Fact]
    public async Task AnAudioPreset_ShouldKeepItsConversion()
    {
        await _harness.RunAsync(Profile("-t mp3"), Route);

        _harness.Downloads.Single().Should().Contain("-x");
        Last(_harness.Downloads.Single(), "--audio-format").Should().Be("mp3");
    }

    [Theory]
    [InlineData("-f \"18]/22\"")]
    [InlineData("-f \"18)/(22\"")]
    [InlineData("-f \"18#\"")]
    [InlineData("-f -")]
    [InlineData("-f '18\"'")]
    [InlineData("-f 'b[ext=\"a\\\"]'")]
    [InlineData("-f \"b[ext=f'{1]}']\"")]
    [InlineData("-f")]
    [InlineData("-t something-new")]
    [InlineData("--download-sections *0-10")]
    [InlineData("--download-sec=*0-10")]
    public async Task WhatCannotBeKeptOnTheRoute_ShouldStopTheDownload(string arguments)
    {
        var item = await _harness.RunAsync(Profile(arguments), Route);

        _harness.Downloads.Should().BeEmpty();
        _harness.Fetches.Should().BeEmpty();
        item.Status.Should().Be(Avalonia.Models.DownloadStatus.Failed);
        item.ErrorMessage.Should().Contain("VPN route").And.Contain("profile");
        DownloadService.IsRetryableError(item.ErrorType).Should().BeFalse("the profile stays as it is");
    }

    [Theory]
    [InlineData("-x", "bestaudio/best")]
    [InlineData("--extract-audio --audio-format mp3", "bestaudio/best")]
    [InlineData("-4x", "bestaudio/best")]
    [InlineData("--no-mtime", "bestvideo+bestaudio/best")]
    public async Task OnlyTheseOptions_WithoutAFormat_ShouldFilterYtDlpsOwnChoice(string arguments, string selector)
    {
        await _harness.RunAsync(Profile(arguments), Route);

        All(_harness.Downloads.Single(), "-f", "--format").Should().Equal($"({selector}){Filter}");
    }

    [Theory]
    [InlineData("--proxy http://1.2.3.4:80 -f 18")]
    [InlineData("--geo-verification-proxy http://1.2.3.4:80 -t mp3 --download-sections *0-10")]
    public async Task WithoutARoute_NothingChanges(string arguments)
    {
        await _harness.RunAsync(Profile(arguments));

        string.Join(' ', _harness.Downloads.Single()).Should().Contain(arguments).And.NotContain("protocol~=");
    }

    [Fact]
    public async Task YtDlpsOwnConfigFile_ShouldNotBeRead_ThroughARoute()
    {
        var file = System.IO.Path.Combine(_harness.Folder, "yt-dlp.conf");
        await System.IO.File.WriteAllTextAsync(file, "--geo-verification-proxy http://1.2.3.4:80");
        _harness.Settings.OtherLogins.UseYtDlpConfigFile = true;
        _harness.Settings.OtherLogins.YtDlpConfigFilePath = file;

        await _harness.RunAsync(null, Route);
        _harness.Downloads.Single().Should().NotContain(file);
        _harness.Fetches.Single().Should().NotContain(file);

        await _harness.RunAsync();
        _harness.Downloads.Last().Should().Contain(file);
    }

    [Fact]
    public async Task AFormatPickedForOneDownload_ShouldKeepTheFilter_OnTheMirrorToo()
    {
        _harness.Settings.Mirror = new MirrorSettings
        {
            Enabled = true,
            UseMirrorFallbackForDownloads = true,
            ActiveMirrorId = "m",
            Instances = [new MirrorInstance { Id = "m", Name = "Mirror", BaseUrl = "https://mirror.invalid", IsEnabled = true }]
        };
        // A login file, which never goes to a mirror: its options are built anew
        _harness.Settings.OtherLogins.AdobePassProvider = "Comcast_SSO";
        _harness.Download = (_, _, _) => new RunResult<string>(false, ["ERROR: Something failed"], null!);

        await _harness.Service().DownloadVideoAsync(new DownloadItem { Url = Url, VpnRoute = Route, FormatSelector = "18" }, null, _harness.Terminal);

        _harness.Downloads.Should().HaveCount(2).And.OnlyContain(run => Last(run, "-f") == $"(18){Filter}");
    }

    // ===== "Use only these options" =====

    [Theory]
    [InlineData("-x --audio-format mp3")]
    [InlineData("-f 18")]
    [InlineData("")]
    public async Task OnlyTheseOptions_ShouldNotAddAudioTracks(string arguments)
    {
        _harness.Settings.Download.AudioTracks = AudioTrackChoice.All;
        _harness.Details = new YoutubeDLSharp.Metadata.VideoData
        {
            ID = "aaaaaaaaaaa",
            Title = "Video",
            Formats =
            [
                new() { FormatId = "opus-en", VideoCodec = "none", AudioCodec = "opus", Language = "en" },
                new() { FormatId = "opus-es", VideoCodec = "none", AudioCodec = "opus", Language = "es" }
            ]
        };

        await _harness.RunAsync(Profile(arguments));

        var run = _harness.Downloads.Single();
        run.Should().NotContain("--audio-multistreams").And.NotContain(a => a.Contains("opus-"));
        All(run, "-f", "--format").Should().Equal(arguments == "-f 18" ? ["18"] : [], "without a format of its own, yt-dlp chooses");
    }

    [Fact]
    public async Task OnlyTheseOptions_ShouldFetchTheDetailsWithoutLogins()
    {
        _harness.Settings.Download.CookiesFromBrowser = "firefox";
        _harness.Settings.OtherLogins.UseNetrc = true;

        await _harness.RunAsync(Profile("-f 18"));
        _harness.Fetches.Single().Should().NotContain("--cookies-from-browser").And.NotContain("--netrc");

        await _harness.RunAsync(Profile("-f 18", only: false));
        _harness.Fetches.Last().Should().Contain("--cookies-from-browser").And.Contain("--netrc");
    }
}
