using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Xunit;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>What youtube-dl is given in place of yt-dlp's options, and what is left out (DL24).</summary>
public sealed class YoutubeDlOptionsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "YoutubeDl", Guid.NewGuid().ToString("N"));

    public YoutubeDlOptionsTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    private static OptionSet Custom(params string[] options)
    {
        var set = new OptionSet();
        foreach (var option in options)
        {
            var space = option.IndexOf(' ');
            if (space < 0)
                set.AddCustomOption(option, true);
            else
                set.AddCustomOption(option[..space], option[(space + 1)..]);
        }

        return set;
    }

    private static string Text(OptionSet options, out IReadOnlyList<string> leftOut) =>
        YoutubeDlOptions.Translate(options, out leftOut).ToString().Trim();

    [Fact]
    public void KnownOptions_ShouldStay_AndUnknownOnesBeLeftOutAndNamed()
    {
        var text = Text(Custom("--limit-rate 1M", "--sponsorblock-remove sponsor", "--write-info-json",
            "--cookies-from-browser firefox", "--write-comments"), out var leftOut);

        text.Should().Contain("--limit-rate \"1M\"").And.Contain("--write-info-json")
            .And.NotContain("sponsor").And.NotContain("firefox").And.NotContain("--write-comments");
        leftOut.Should().BeEquivalentTo("--sponsorblock-remove", "--cookies-from-browser", "--write-comments");
    }

    [Theory]
    [InlineData("--write-subs", "--write-sub")]
    [InlineData("--embed-metadata", "--add-metadata")]
    [InlineData("--no-check-certificates", "--no-check-certificate")]
    public void Switches_ShouldGetYoutubeDlsName(string given, string expected)
    {
        Text(Custom(given), out var leftOut).Should().Be(expected);
        leftOut.Should().BeEmpty();
    }

    [Theory]
    [InlineData("--sub-langs en,de", "--sub-lang \"en,de\"")]
    [InlineData("--sub-langs all", "--all-subs")]
    [InlineData("--downloader aria2c", "--external-downloader \"aria2c\"")]
    [InlineData("--downloader-args aria2c:-x 8", "--external-downloader-args \"-x 8\"")]
    [InlineData("--playlist-items 1:3,7,:2,9-10", "--playlist-items \"1-3,7,1-2,9-10\"")]
    [InlineData("-I 2:4", "--playlist-items \"2-4\"")]
    [InlineData("--proxy socks5h://user:pw@127.0.0.1:1080", "--proxy \"socks5://user:pw@127.0.0.1:1080\"")]
    [InlineData("--proxy socks4a://127.0.0.1:1080", "--proxy \"socks4a://127.0.0.1:1080\"")]
    [InlineData("--geo-verification-proxy socks5h://127.0.0.1:1080", "--geo-verification-proxy \"socks5://127.0.0.1:1080\"")]
    [InlineData("--recode-video mkv", "--recode-video \"mkv\"")]
    [InlineData("--fixup warn", "--fixup \"warn\"")]
    [InlineData("--postprocessor-args ffmpeg:-threads 1", "--postprocessor-args \"-threads 1\"")]
    [InlineData("--postprocessor-args -vf scale=1:2", "--postprocessor-args \"-vf scale=1:2\"")]
    [InlineData("--format bv*[height<=720]+ba/b", "--format \"bestvideo[height<=720]+bestaudio/best\"")]
    public void Values_ShouldBePutInYoutubeDlsWords(string given, string expected)
    {
        Text(Custom(given), out var leftOut).Should().Be(expected);
        leftOut.Should().BeEmpty();
    }

    [Theory]
    [InlineData("--recode-video", "mov")]
    [InlineData("--recode-video", "webm>mp4/mkv")]
    [InlineData("--fixup", "force")]
    [InlineData("--audio-format", "alac")]
    [InlineData("--convert-subs", "none")]
    [InlineData("--merge-output-format", "mp4/mkv")]
    [InlineData("--postprocessor-args", "Merger+ffmpeg_o:-threads 1")]
    [InlineData("--postprocessor-args", "ExtractAudio:-ac 1")]
    public void AValueYoutubeDlDoesNotKnow_ShouldLeaveTheOptionOutAndNameIt(string option, string value)
    {
        Text(Custom($"{option} {value}"), out var leftOut).Should().BeEmpty();
        leftOut.Should().Equal(option);
    }

    [Fact]
    public void WhatOnlyServesReadingYtDlp_ShouldBeLeftOutWithoutAWord()
    {
        Text(Custom("--force-overwrites", "--downloader m3u8:native", "--print-to-file after_move:filepath"), out var leftOut).Should().BeEmpty();
        leftOut.Should().BeEmpty();
    }

    [Fact]
    public void AnOptionJoinedToItsValue_ShouldBeRead()
    {
        var text = Text(Custom("--limit-rate=1M", "--concurrent-fragments=4"), out var leftOut);

        text.Should().Be("--limit-rate \"1M\"");
        leftOut.Should().Equal("--concurrent-fragments");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void EmbedThumbnail_ShouldStayForMp3Only(bool mp3, bool stays)
    {
        var options = new OptionSet { EmbedThumbnail = true, ExtractAudio = mp3 };
        if (mp3)
            options.AudioFormat = AudioConversionFormat.Mp3;

        Text(options, out var leftOut).Contains("--embed-thumbnail").Should().Be(stays);
        leftOut.Contains("--embed-thumbnail").Should().Be(!stays);
    }

    [Theory]
    [InlineData("%(title)s.%(ext)s", "%(title)s.%(ext)s")]
    [InlineData("%(uploader,channel|Unknown)s/%(title).100B.%(ext)s", "%(uploader)s/%(title).100s.%(ext)s")]
    [InlineData("%(upload_date>%Y-%m-%d)s %(id)s", "%(upload_date)s %(id)s")]
    [InlineData("100%% %(playlist_index)03d", "100%% %(playlist_index)03d")]
    public void Template_ShouldLoseOnlyYtDlpsExtras(string given, string expected)
    {
        YoutubeDlOptions.Template(given).Should().Be(expected);
    }

    [Theory]
    [InlineData("bestvideo+bestaudio/best", "bestvideo+bestaudio/best")]
    [InlineData("bv+ba/b", "bestvideo+bestaudio/best")]
    [InlineData("ba[ext=m4a]/w", "bestaudio[ext=m4a]/worst")]
    [InlineData("137+140", "137+140")]
    [InlineData("bv*+ba*/b*", "bestvideo+bestaudio/best")]
    [InlineData("bestvideo*[ext=mp4][fps<=30]+bestaudio*", "bestvideo[ext=mp4][fps<=30]+bestaudio")]
    [InlineData("bv*[height<=720]/ba*", "best[height<=720]/best")]
    [InlineData("wv*+wa*/wv*/worstaudio*", "worstvideo+worstaudio/worst/worst")]
    [InlineData("(bv*[vcodec^=avc]/bv*)[height<=720]+(ba/ba*)", "(bestvideo[vcodec^=avc]/bestvideo)[height<=720]+(bestaudio/bestaudio)")]
    [InlineData("(bv*+ba/b)[format_id!=b],bv*", "(bestvideo+bestaudio/best)[format_id!=b],best")]
    [InlineData("hls-b/b-1", "hls-b/b-1")]
    public void Format_ShouldHaveNoShortNames(string given, string expected)
    {
        YoutubeDlOptions.Format(given).Should().Be(expected);
    }

    [Fact]
    public void For_YtDlp_ShouldChangeNothing()
    {
        var options = Custom("--sponsorblock-remove sponsor", "--write-subs");

        YoutubeDlOptions.For(new AppSettings { YtDlpPath = "yt-dlp" }, options).ToString().Should().Be(options.Escaped().ToString());
        YoutubeDlOptions.For(null, options).ToString().Should().Contain("--sponsorblock-remove");
    }

    [Theory]
    [InlineData("youtube-dl", true, false)]
    [InlineData("my-fork", true, false)]
    [InlineData("youtube-dl", false, true)]
    [InlineData("my-fork", false, true)]
    [InlineData("yt-dlp", true, true)]
    public void For_AnotherDownloader_ShouldFilterUnlessTurnedOff(string program, bool filter, bool all)
    {
        var settings = new AppSettings { YtDlpPath = program, FilterYtDlpOptions = filter };

        YoutubeDlOptions.For(settings, Custom("--sponsorblock-remove sponsor", "--write-subs")).ToString().Trim()
            .Should().Be(all ? "--sponsorblock-remove \"sponsor\" --write-subs" : "--write-sub");
    }

    [Fact]
    public void TwoLoginFiles_ShouldBecomeOneThatIsDeletedAfterTheRun_AndTheUsersConfigFileIsLeftOut()
    {
        var first = LoginConfigFiles.Create([("--username", "me")]);
        var second = LoginConfigFiles.Create([("--video-password", "pw")]);
        try
        {
            string merged;
            using (var prepared = YoutubeDlOptions.Prepare(Custom($"--config-locations {first}", $"--config-locations {second}",
                       $"--config-locations {Path.Combine(_folder, "yt-dlp.conf")}")))
            {
                prepared.LeftOut.Should().Equal("--config-locations");
                var file = prepared.Options.CustomOptions.Should().ContainSingle().Subject;
                merged = file.ToString()!["--config-location \"".Length..^1];
                File.ReadAllText(merged).Should().Contain("--username").And.Contain("--video-password");
            }

            File.Exists(merged).Should().BeFalse();
        }
        finally
        {
            LoginConfigFiles.Delete(first);
            LoginConfigFiles.Delete(second);
        }
    }

    [Fact]
    public void ReadVideoData_ShouldGiveYouTubeListEntriesTheirAddress()
    {
        var data = YoutubeDlOptions.ReadVideoData(["not json", """
            {"_type":"playlist","id":"PL1","title":"List","entries":[
              {"_type":"url","ie_key":"Youtube","id":"dQw4w9WgXcQ","url":"dQw4w9WgXcQ","title":"One"},
              {"_type":"url","id":"2","url":"https://vimeo.com/2"}]}
            """.ReplaceLineEndings("")]);

        data!.Entries.Select(e => e.Url).Should().Equal("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "https://vimeo.com/2");
        YoutubeDlOptions.ReadVideoData(["ERROR"]).Should().BeNull();
    }

    // ===== The runner, with a stand-in program that saves what it was given =====

    private string StandIn(string output, string name = "youtube-dl")
    {
        var program = Path.Combine(_folder, OperatingSystem.IsWindows() ? name + ".cmd" : name);
        File.WriteAllText(Path.Combine(_folder, "output.txt"), output + "\n");
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(program, "@echo off\r\necho %* > \"%~dp0given.txt\"\r\ntype \"%~dp0output.txt\"\r\n");
        }
        else
        {
            File.WriteAllText(program, "#!/bin/sh\nd=$(dirname \"$0\")\necho \"$@\" > \"$d/given.txt\"\ncat \"$d/output.txt\"\n");
            File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return program;
    }

    private string Given => File.ReadAllText(Path.Combine(_folder, "given.txt"));

    private YoutubeDlRunner Runner(string output, string name = "youtube-dl", bool filter = true) => new(new AppSettings { FilterYtDlpOptions = filter })
    {
        YoutubeDLPath = StandIn(output, name),
        FFmpegPath = "ffmpeg",
        OutputFolder = _folder,
        OutputFileTemplate = "%(title)s.%(ext)s"
    };

    [Fact]
    public async Task Download_ShouldRunWithoutYtDlpsOptions_AndSayWhatWasLeftOut()
    {
        var lines = new List<string>();
        var progress = new List<float>();

        var result = await Runner("[download]  42.0% of 10.00MiB at 1.00MiB/s ETA 00:05").RunVideoDownloadAsync("https://example.com/1",
            new Direct<YoutubeDLSharp.DownloadProgress>(p => progress.Add(p.Progress)), new Direct<string>(lines.Add), default,
            Custom("--sponsorblock-remove sponsor", "--limit-rate 1M"));

        result.Success.Should().BeTrue(string.Join(" ", result.ErrorOutput ?? []));
        Given.Should().Contain("--newline").And.Contain("1M").And.Contain("https://example.com/1")
            .And.NotContain("--print").And.NotContain("--progress").And.NotContain("--force-overwrites").And.NotContain("sponsor");
        lines.Should().Contain("Left out, youtube-dl does not have them: --sponsorblock-remove");
        progress.Should().Contain(p => Math.Abs(p - 0.42f) < 0.001f);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnotherFork_ShouldGetYtDlpsOptions_OnlyWhenTheFilterIsOff(bool filter)
    {
        var runner = Runner("""{"id":"abc","title":"A film","formats":[]}""", "my-fork", filter);
        var lines = new List<string>();

        await runner.RunVideoDataFetchAsync("https://example.com/1", overrideOptions: Custom("--write-comments"));
        Given.Contains("--write-comments").Should().Be(!filter, Given);

        await runner.RunVideoDownloadAsync("https://example.com/1", null, new Direct<string>(lines.Add), default, Custom("--sponsorblock-remove sponsor"));
        Given.Contains("--sponsorblock-remove").Should().Be(!filter, Given);
        lines.Contains("Left out, my-fork does not have them: --sponsorblock-remove").Should().Be(filter);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("18", true)]
    public async Task Download_ShouldPassAFormat_OnlyWhenThereIsOne(string? format, bool passed)
    {
        foreach (var ytDlp in new[] { false, true })
        {
            var runner = Runner(string.Empty);
            if (ytDlp)
            {
                var program = Path.Combine(_folder, OperatingSystem.IsWindows() ? "yt-dlp.cmd" : "yt-dlp");
                File.Copy(runner.YoutubeDLPath, program);
                runner.YoutubeDLPath = program;
            }

            var options = Custom("-x");
            options.Format = format;
            await runner.RunVideoDownloadAsync("https://example.com/1", overrideOptions: options);

            Given.Contains(" -f ", StringComparison.Ordinal).Should().Be(passed, Given);
        }
    }

    [Fact]
    public async Task Fetch_ShouldReadYoutubeDlsDetails()
    {
        var result = await Runner("""{"id":"abc","title":"A film","formats":[]}""").RunVideoDataFetchAsync("https://example.com/1");

        result.Success.Should().BeTrue(string.Join(" ", result.ErrorOutput ?? []));
        result.Data.Title.Should().Be("A film");
        Given.Should().Contain("-J ").And.Contain("--flat-playlist");
    }

    private sealed class Direct<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
