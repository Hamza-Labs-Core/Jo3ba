using System;
using System.Collections.Generic;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Metadata;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// What the Terminal tab shows of yt-dlp and what the downloader log keeps of it are chosen apart (as Tartube's Output
/// tab and downloader log), and neither has a password, cookie or token.
/// </summary>
public sealed class YtDlpTextTests
{
    private const string Arguments = "Arguments:  --newline -o \"a.mp4\" -- \"https://example.com/v\"\n";
    private const string ProgressLine = "[download]  12.3% of   10.00MiB at    1.20MiB/s ETA 00:07";
    private const string UnknownSize = "[download]    1.50MiB at    1.20MiB/s (00:00:01)";
    private const string Json = "{\"id\": \"v\", \"title\": \"T\"}";
    private const string Destination = "[download] Destination: C:\\v\\a.mp4";
    private const string Warning = "WARNING: careful";

    [Fact]
    public void Terminal_ByDefault_ShouldShowWhatItAlwaysDid() =>
        Terminal(new AppSettings()).Should().Equal(Arguments, ProgressLine, UnknownSize, Json, Destination);

    [Fact]
    public void Terminal_ShouldLeaveOutTheCommand() =>
        Terminal(new AppSettings { TerminalCommands = false }).Should().Equal(ProgressLine, UnknownSize, Json, Destination);

    [Fact]
    public void Terminal_ShouldLeaveOutTheOutput_ButNotTheCommand() =>
        Terminal(new AppSettings { TerminalOutput = false }).Should().Equal(Arguments);

    [Fact]
    public void Terminal_ShouldLeaveOutProgress() =>
        Terminal(new AppSettings { TerminalLeaveOutProgress = true }).Should().Equal(Arguments, Json, Destination);

    [Fact]
    public void Terminal_ShouldLeaveOutJson() =>
        Terminal(new AppSettings { TerminalLeaveOutJson = true }).Should().Equal(Arguments, ProgressLine, UnknownSize, Destination);

    [Fact]
    public void Terminal_ShouldShowErrorsOfDownloads_WhenAsked() =>
        Terminal(new AppSettings { TerminalDownloadErrors = true, TerminalOutput = false }).Should().Equal(Arguments, Warning);

    [Fact]
    public void Terminal_LeavingOutTheOutput_ShouldStillFindTheFilesOfTheRun()
    {
        var output = new DownloadOutput(new TerminalInstance(), settings: new AppSettings { TerminalOutput = false });
        output.Report(Destination);
        output.UnfinishedCandidates().Should().Equal("C:\\v\\a.mp4.part");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Terminal_ShouldShowTheCommandOfARun_OnlyWhenAsked(bool shown)
    {
        var terminal = new TerminalInstance();
        var output = new DownloadOutput(terminal, settings: new AppSettings { TerminalCommands = shown });
        output.ReportCommand(new OptionSet { Password = "hunter2" }, "https://example.com/v");
        terminal.Output.Contains("> yt-dlp").Should().Be(shown);
        terminal.Output.Should().NotContain("hunter2");
    }

    [Fact]
    public void Reset_ShouldPutEveryChoiceBack()
    {
        var settings = new AppSettings
        {
            TerminalCommands = false,
            TerminalOutput = false,
            TerminalCheckErrors = false,
            TerminalDownloadErrors = true,
            TerminalLeaveOutJson = true,
            TerminalLeaveOutProgress = true,
            LogDownloaderFullCommands = true,
            LogDownloaderFullOutput = true,
            LogDownloaderFullErrors = true,
            LogDownloaderLeaveOutJson = false,
            LogDownloaderLeaveOutProgress = false
        };
        SettingsDefaults.Reset(settings, SettingsSection.Advanced);
        settings.TerminalCommands.Should().BeTrue();
        settings.TerminalOutput.Should().BeTrue();
        settings.TerminalCheckErrors.Should().BeTrue();
        settings.TerminalDownloadErrors.Should().BeFalse();
        settings.TerminalLeaveOutJson.Should().BeFalse();
        settings.TerminalLeaveOutProgress.Should().BeFalse();
        settings.LogDownloaderFullCommands.Should().BeFalse();
        settings.LogDownloaderFullOutput.Should().BeFalse();
        settings.LogDownloaderFullErrors.Should().BeFalse();
        settings.LogDownloaderLeaveOutJson.Should().BeTrue();
        settings.LogDownloaderLeaveOutProgress.Should().BeTrue();
    }

    [Fact]
    public void Log_ShouldKeepTheCommand_WithSecretsHidden()
    {
        var command = Logged(new AppSettings { LogDownloaderFullCommands = true }).Should().ContainSingle().Which;
        command.Should().Contain("[command] > yt-dlp ").And.Contain("https://example.com/v").And.Contain("-p ***").And.NotContain("hunter2");
    }

    [Fact]
    public void Log_ShouldKeepTheOutput_WithoutTheCommandJsonAndProgress() =>
        Logged(new AppSettings { LogDownloaderFullOutput = true }).Should().ContainSingle().Which.Should().EndWith($"[stdout] {Destination}");

    [Fact]
    public void Log_ShouldKeepJsonAndProgress_WhenAsked()
    {
        var lines = Logged(new AppSettings { LogDownloaderFullOutput = true, LogDownloaderLeaveOutJson = false, LogDownloaderLeaveOutProgress = false });
        lines.Should().HaveCount(4);
        lines.Should().Contain(l => l.EndsWith(Json)).And.Contain(l => l.EndsWith(ProgressLine));
    }

    [Fact]
    public void Log_ShouldKeepErrorsOnce() =>
        Logged(new AppSettings { LogDownloaderFullErrors = true }).Should().ContainSingle().Which.Should().EndWith($"[stderr] {Warning}");

    [Fact]
    public void Log_OfACheck_ShouldKeepItsErrorsAndDetails()
    {
        var lines = new List<string>();
        var log = new DownloaderLog(new AppSettings { LogDownloaderFullErrors = true, LogDownloaderFullOutput = true, LogDownloaderLeaveOutJson = false }, lines.Add);
        log.Start(true, null, "https://example.com/v");
        log.Finish(true, [Warning], new VideoData { Title = "A title" });
        lines.Should().HaveCount(2);
        lines[0].Should().Contain("[stdout] {").And.Contain("\"title\":\"A title\"");
        lines[1].Should().EndWith($"[stderr] {Warning}");
    }

    [Fact]
    public void Redact_ShouldHideAPasswordThatHoldsThePasswordOfAnotherLogin()
    {
        // In both orders: the logins are kept in no order
        var files = new[] { "blue-harbour", "my-blue-harbour-77", "blue-harbour-77" }.Select(p => LoginConfigFiles.Create("somebody", p)).ToList();
        try
        {
            LoginConfigFiles.RedactInUse("sent my-blue-harbour-77.").Should().Be("sent ***.");
        }
        finally
        {
            files.ForEach(LoginConfigFiles.Delete);
        }
    }

    [Fact]
    public void Log_ShouldHideAPasswordInUseByALogin()
    {
        var file = LoginConfigFiles.Create("somebody", "s3cret-pw");
        try
        {
            var lines = new List<string>();
            var log = new DownloaderLog(new AppSettings { LogDownloaderFullOutput = true, LogDownloaderFullErrors = true }, lines.Add);
            log.Start(false, null, "https://example.com/v");
            log.Observe(null)!.Report("[site] sent s3cret-pw");
            log.Track(null)!.Report(new DownloadProgress(DownloadState.Error, data: "ERROR: bad s3cret-pw"));
            string.Join("\n", lines).Should().Contain("sent ***").And.Contain("bad ***").And.NotContain("s3cret-pw");
        }
        finally
        {
            LoginConfigFiles.Delete(file);
        }
    }

    [Theory]
    [InlineData("Cookie: SID=abc123; HSID=abc124")]
    [InlineData("send: b'GET / HTTP/1.1\\r\\nHost: example.com\\r\\nCookie: SID=abc123; HSID=abc124\\r\\n'")]
    [InlineData("{\"cookies\": \"SID=\\\"abc123\\\"; Domain=.example.com\"}")]
    [InlineData("{\"http_headers\": {\"Authorization\": \"Bearer abc123\"}}")]
    [InlineData("https://rr1.googlevideo.com/videoplayback?expire=1&sig=abc123&lsig=abc124")]
    [InlineData("https://manifest.example.com/api/sig/abc123/file/index.m3u8")]
    [InlineData("https://cdn.example.com/a.mp4?token=abc123")]
    [InlineData("--extractor-args \"youtube:player_client=web;po_token=web.gvs+abc123\"")]
    [InlineData("--add-headers \"X-Api-Key: abc123\"")]
    [InlineData("--extractor-args \"youtube:po_token=web.gvs+abc123,mweb.player+abc124\"")]
    [InlineData("{\"access_token\": \"abc123\", \"token\":\"abc124\"}")]
    [InlineData("{\"visitorData\": \"abc123\", 'sessionId': 'abc124'}")]
    [InlineData("{\\\"token\\\":\\\"abc123\\\"}")]
    [InlineData("Authorization: abc123")]
    [InlineData("header: Authorization: abc123")]
    [InlineData("header: Set-Cookie: SID=abc123; Path=/")]
    [InlineData("[debug] Command-line config: ['--add-headers', 'Authorization: abc123', 'Cookie: SID=abc124']")]
    [InlineData("send: b'GET / HTTP/1.1\\r\\nAuthorization: abc123\\r\\n'")]
    [InlineData("ERROR: refused with Authorization: Bearer abc123")]
    [InlineData("{\"note\": \"Proxy-Authorization: Basic abc123\"}")]
    [InlineData("https://cdn.example.com/a.mp4?Policy=abc123&Key-Pair-Id=abc124")]
    [InlineData("{\"url\": \"https://a.example/x?a=1\\u0026sig=abc123\\u0026key=abc124\"}")]
    [InlineData("https://manifest.example.com/pot/abc123/x/lsig/abc124/index.m3u8")]
    [InlineData("--proxy socks5://me:abc123@127.0.0.1:1080")]
    public void Hide_ShouldHideCookiesTokensAndLogins(string text) =>
        YtDlpText.Hide(text).Should().Contain("***").And.NotContain("abc123").And.NotContain("abc124");

    [Theory]
    [InlineData(ProgressLine)]
    [InlineData(Destination)]
    [InlineData("[youtube] dQw4w9WgXcQ: Downloading webpage")]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PL1")]
    [InlineData("[Cookies] Extracting cookies from firefox")]
    [InlineData("/v/Cookies: the best recipe.mp4")]
    [InlineData("{\"title\":\"Cookies: how to bake\", \"id\": \"a\"}")]
    [InlineData("{\"title\": \"Cookie: the film\"}")]
    [InlineData("{\"title\": \"Authorization: how it works\"}")]
    [InlineData("C:\\v\\Key=Value.info.json")]
    [InlineData("[download] Destination: C:\\v\\Policy=Good pwd=x.mp4")]
    [InlineData("/home/me/pot/plants/a.mp4")]
    public void Hide_ShouldLeaveOrdinaryLines(string text) => YtDlpText.Hide(text).Should().Be(text);

    [Theory]
    [InlineData("a")]
    [InlineData("a-")]
    [InlineData("x-")]
    [InlineData("-x-key")]
    [InlineData("token")]
    [InlineData("https://a/sig/")]
    [InlineData("cookie:")]
    [InlineData("\\\"")]
    [InlineData(" ")]
    public void Hide_ShouldBeQuickOnLongLines(string repeated)
    {
        var text = string.Concat(System.Linq.Enumerable.Repeat(repeated, 256 * 1024 / repeated.Length));
        // A busy test computer can stall one run; text that is really slow is slow every time
        var fastest = TimeSpan.MaxValue;
        for (var run = 0; run < 3 && fastest >= TimeSpan.FromSeconds(4); run++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            YtDlpText.Hide(text);
            if (watch.Elapsed < fastest)
                fastest = watch.Elapsed;
        }

        fastest.Should().BeLessThan(TimeSpan.FromSeconds(4));
    }

    private static List<string> Terminal(AppSettings settings)
    {
        var item = new DownloadItem { Title = "T" };
        var terminal = new TerminalInstance();
        var attempt = item.BeginAttempt(terminal);
        var output = new DownloadOutput(terminal, attempt, attempt.RunId, settings);
        var shown = new List<string>();
        var before = string.Empty;
        void After(string line)
        {
            if (terminal.Output != before)
                shown.Add(line);
            before = terminal.Output;
        }
        foreach (var line in new[] { Arguments, ProgressLine, UnknownSize, Json, Destination })
        {
            output.Report(line);
            After(line);
        }
        output.ReportError(Warning);
        After(Warning);
        attempt.GetOutput().ReplaceLineEndings().Trim().Should().Be(terminal.Output.ReplaceLineEndings().Trim(), "the kept output is what the terminal showed");
        return shown;
    }

    private static List<string> Logged(AppSettings settings)
    {
        var lines = new List<string>();
        var log = new DownloaderLog(settings, lines.Add);
        log.Start(false, new OptionSet { Password = "hunter2" }, "https://example.com/v");
        var output = log.Observe(null);
        foreach (var line in new[] { Arguments, ProgressLine, UnknownSize, Json, Destination })
            output?.Report(line);
        log.Track(null)?.Report(new DownloadProgress(DownloadState.Error, data: Warning));
        log.Finish(true, [Warning]);
        return lines;
    }

    [Theory]
    [InlineData("1: [download]  45.0% of 10.00MiB at 1.00MiB/s ETA 00:05")]
    [InlineData("2: [download] 1.50MiB at 1.00MiB/s (00:00:03)")]
    public void NumberedProgress_OfTwoStreamsAtOnce_IsProgressToo(string line) => YtDlpText.IsProgress(line).Should().BeTrue();
}
