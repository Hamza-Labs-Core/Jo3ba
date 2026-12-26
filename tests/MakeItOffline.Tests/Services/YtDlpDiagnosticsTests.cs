using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Classifying what yt-dlp printed, using the lines of a real log (v0.3.49-beta) where downloads through VPN
/// routes failed after 20 to 30 minutes and were shown with a retried warning as their reason.
/// </summary>
public class YtDlpDiagnosticsTests
{
    private const string Url = "https://www.youtube.com/watch?v=wZDwbsrpICA";

    // Exact lines from the log
    internal const string HostUnreachableWarning =
        "WARNING: [youtube] ('[Errno 4] Host unreachable', Socks5Error(4, 'Host unreachable')). Retrying (1/3)...";
    internal const string PageReadTimeout =
        "SocksHTTPSConnectionPool(host='www.youtube.com', port=443): Read timed out. (read timeout=20.0)";
    internal const string JsChallengeWarning =
        "[jsc] Error solving 2 challenge requests using \"node\" provider: Failed to load player for JS challenge ... Read timed out";
    internal const string GaveUpError =
        "ERROR: [download] Got error: SocksHTTPSConnectionPool(host='rr2---...googlevideo.com'): Read timed out.. Giving up after 10 retries";
    internal const string SubtitlesRateLimited =
        "ERROR: Unable to download video subtitles for 'en': HTTP Error 429: Too Many Requests";

    [Theory]
    [InlineData("ERROR: [youtube] wZDwbsrpICA: Unable to download API page: " + PageReadTimeout)]
    [InlineData(GaveUpError)]
    [InlineData("ERROR: [youtube] wZDwbsrpICA: Unable to download webpage: ('[Errno 4] Host unreachable', Socks5Error(4, 'Host unreachable'))")]
    [InlineData("ERROR: [youtube] wZDwbsrpICA: Unable to download webpage: ('[Errno 5] Connection refused', Socks5Error(5, 'Connection refused'))")]
    [InlineData("ERROR: [youtube] wZDwbsrpICA: Unable to download webpage: ('[Errno 1] General SOCKS server failure', Socks5Error(1, 'General SOCKS server failure'))")]
    [InlineData("ERROR: [youtube] wZDwbsrpICA: Unable to download webpage: SocksHTTPSConnectionPool(host='www.youtube.com', port=443): Max retries exceeded (Caused by ConnectTimeoutError(SOCKSHTTPSConnection, 'Connection to www.youtube.com timed out. (connect timeout=20.0)'))")]
    [InlineData("ERROR: [youtube] wZDwbsrpICA: Unable to download webpage: Unable to connect to proxy (caused by ProxyError('Unable to connect to proxy'))")]
    public void ProxyFailures_AreVpnRouteUnavailable(string line)
    {
        DownloadService.ParseYtDlpError([line], Url).Should().Be(YtDlpErrorType.VpnRouteUnavailable);
        DownloadService.ShouldCycleRoute(Url, YtDlpErrorType.VpnRouteUnavailable).Should().BeTrue();
    }

    [Theory]
    [InlineData("ERROR: \r[download] Got error: SocksHTTPSConnectionPool(host='rr3---sn-a.googlevideo.com', port=443): Read timed out.. Giving up after 3 retries")]
    [InlineData("ERROR: ", "[download] Got error: SocksHTTPSConnectionPool(host='rr3---sn-a.googlevideo.com', port=443): Read timed out.. Giving up after 3 retries")]
    public void ADownloadThatGaveUp_ShouldKeepItsReason_WhenYtDlpBreaksTheLine(params string[] printed)
    {
        string[] output = ["WARNING: [youtube] Read timed out. Retrying (1/1)...", .. printed];

        YtDlpDiagnostics.FatalLine(output).Should().StartWith("ERROR: [download] Got error: SocksHTTPSConnectionPool");
        YtDlpDiagnostics.Warnings(output).Should().ContainSingle().Which.Should().StartWith("WARNING");
        DownloadService.ParseYtDlpError(output).Should().Be(YtDlpErrorType.VpnRouteUnavailable, "another route resumes the download");
    }

    [Fact]
    public void ADownloadThatGaveUpWithoutARoute_ShouldBeANetworkError_WhenYtDlpBreaksTheLine() =>
        DownloadService.ParseYtDlpError(["ERROR: \r[download] Got error: HTTPSConnectionPool(host='rr3---sn-a.googlevideo.com', port=443): Read timed out. Giving up after 10 retries"])
            .Should().Be(YtDlpErrorType.NetworkError);

    [Fact]
    public void AProgressLineAfterABareError_ShouldNotBecomeTheError() =>
        YtDlpDiagnostics.FatalLine(["ERROR: ", "[download]  42.0% of 100.00MiB"]).Should().Be("ERROR:");

    [Fact]
    public void TheSameSocksErrors_AreClassifiedTheSameWithOrWithoutWarningsAround()
    {
        var alone = DownloadService.ParseYtDlpError([GaveUpError], Url);
        var withWarnings = DownloadService.ParseYtDlpError([HostUnreachableWarning, JsChallengeWarning, GaveUpError], Url);
        var warningsOnly = DownloadService.ParseYtDlpError([HostUnreachableWarning, HostUnreachableWarning.Replace("(1/3)", "(2/3)")], Url);

        alone.Should().Be(YtDlpErrorType.VpnRouteUnavailable);
        withWarnings.Should().Be(alone);
        // A warning is about a request yt-dlp retried: with no ERROR line, warnings decide nothing
        warningsOnly.Should().NotBe(YtDlpErrorType.VpnRouteUnavailable);
    }

    [Fact]
    public void TheFatalLine_DecidesNotTheFirstWarning()
    {
        // The stored Error= text began with the Host unreachable warning; the real failure was at the bottom
        string[] output =
        [
            HostUnreachableWarning,
            "WARNING: [youtube] " + JsChallengeWarning,
            "[download] Destination: C:\\Videos\\Talk.f401.mp4",
            GaveUpError
        ];

        YtDlpDiagnostics.FatalLine(output).Should().Be(GaveUpError);
        YtDlpDiagnostics.Warnings(output).Should().Contain(HostUnreachableWarning).And.NotContain(GaveUpError);
    }

    [Fact]
    public void AnHttpErrorAfterSocksWarnings_IsNotAProxyFailure()
    {
        string[] output =
        [
            "WARNING: [youtube] Host unreachable",
            "ERROR: unable to download video data: HTTP Error 416: Requested range not satisfiable"
        ];

        DownloadService.ParseYtDlpError(output, "https://example.com/v").Should().NotBe(YtDlpErrorType.VpnRouteUnavailable);
    }

    [Fact]
    public void JsChallengeTimeout_AloneIsANetworkError()
    {
        DownloadService.ParseYtDlpError([JsChallengeWarning], Url).Should().Be(YtDlpErrorType.NetworkError);
    }

    [Fact]
    public void SubtitleRateLimit_IsASideFileError_AndOnlyDecidesWhenNothingElseFailed()
    {
        YtDlpDiagnostics.IsSideFileError(SubtitlesRateLimited).Should().BeTrue();
        YtDlpDiagnostics.OnlySideFileErrors([HostUnreachableWarning, SubtitlesRateLimited]).Should().BeTrue();
        YtDlpDiagnostics.OnlySideFileErrors([SubtitlesRateLimited, GaveUpError]).Should().BeFalse();

        DownloadService.ParseYtDlpError([SubtitlesRateLimited, GaveUpError], Url).Should().Be(YtDlpErrorType.VpnRouteUnavailable);
        YtDlpDiagnostics.FatalLine([SubtitlesRateLimited, GaveUpError]).Should().Be(GaveUpError);
    }

    [Theory]
    [InlineData("ERROR: Unable to download video subtitles for 'en': HTTP Error 429: Too Many Requests", true)]
    [InlineData("WARNING: Unable to download thumbnail \"https://i.ytimg.com/vi/x/maxresdefault.webp\": HTTP Error 404: Not Found", true)]
    [InlineData("ERROR: Cannot write video description file C:\\Videos\\Talk.description", true)]
    [InlineData("ERROR: [download] Got error: HTTP Error 403: Forbidden", false)]
    [InlineData(GaveUpError, false)]
    public void IsSideFileError_RecognisesCompanionFiles(string line, bool expected)
    {
        YtDlpDiagnostics.IsSideFileError(line).Should().Be(expected);
    }

    [Fact]
    public void DescribeSideFileProblems_SaysWhatIsMissingInPlainWords()
    {
        YtDlpDiagnostics.DescribeSideFileProblems([HostUnreachableWarning, SubtitlesRateLimited])
            .Should().Equal("subtitles for 'en' couldn't be downloaded (HTTP 429)");
    }

    [Fact]
    public void DescribeProxyFailure_NamesTheRouteTheStageTheRetriesAndTheKeptBytes()
    {
        var text = YtDlpDiagnostics.DescribeProxyFailure(GaveUpError, "Proton 1", 229L * 1024 * 1024);

        text.Should().Be("Connection through VPN route Proton 1 timed out while downloading the video (gave up after 10 retries). 229 MB kept for resume.");
    }

    [Fact]
    public void DescribeProxyFailure_ForTheVideoPage()
    {
        YtDlpDiagnostics.DescribeProxyFailure("ERROR: [youtube] wZDwbsrpICA: Unable to download webpage: ('[Errno 4] Host unreachable', Socks5Error(4, 'Host unreachable'))", "Proton 3")
            .Should().Be("Connection through VPN route Proton 3 could not reach the site (host unreachable) while loading the video page.");
    }

    [Fact]
    public void GaveUpAfter_ReadsTheRetryCount()
    {
        YtDlpDiagnostics.GaveUpAfter(GaveUpError).Should().Be(10);
        YtDlpDiagnostics.GaveUpAfter(HostUnreachableWarning).Should().BeNull();
    }

    [Fact]
    public void Clean_DropsColourCodesAndSplitsJoinedLines()
    {
        YtDlpDiagnostics.Clean(["\u001b[0;31mERROR:\u001b[0m boom", "a\nb", "  "]).Should().Equal("ERROR: boom", "a", "b");
        YtDlpDiagnostics.FatalErrors(["\u001b[0;31mERROR:\u001b[0m boom"]).Single().Should().Be("ERROR: boom");
    }

    [Fact]
    public void OfSeveralErrors_OnlyTheFatalOneIsClassified()
    {
        // An early SOCKS error was retried; what ended the run is that the video is private
        string[] output =
        [
            "ERROR: [youtube] wZDwbsrpICA: Unable to download webpage: ('[Errno 4] Host unreachable', Socks5Error(4, 'Host unreachable'))",
            "ERROR: [youtube] wZDwbsrpICA: Private video. Sign in if you've been granted access to this video"
        ];

        DownloadService.ParseYtDlpError(output, Url).Should().NotBe(YtDlpErrorType.VpnRouteUnavailable);
        DownloadService.ParseYtDlpError(output.Reverse().ToArray(), Url).Should().Be(YtDlpErrorType.VpnRouteUnavailable);
    }

    [Theory]
    [InlineData("ERROR: [download] Got error: SocksHTTPSConnectionPool(host='rr2---sn.googlevideo.com', port=443): HTTP Error 403: Forbidden")]
    [InlineData("ERROR: [youtube] wZDwbsrpICA: SOCKSHTTPSConnection returned HTTP Error 404: Not Found")]
    public void AConnectionPoolNameAlone_IsNotAProxyFailure(string line)
    {
        YtDlpDiagnostics.IsProxyFailure(line).Should().BeFalse();
        DownloadService.ParseYtDlpError([line], Url).Should().NotBe(YtDlpErrorType.VpnRouteUnavailable);
    }

    [Fact]
    public void WithoutAnErrorLine_OnlyLinesThatAreNotWarningsAreClassified()
    {
        string[] output =
        [
            HostUnreachableWarning,
            "Traceback (most recent call last): ConnectionResetError: [WinError 10054] An existing connection was forcibly closed (socks5 tunnel connection reset)"
        ];

        DownloadService.ParseYtDlpError(output, Url).Should().Be(YtDlpErrorType.VpnRouteUnavailable);
        YtDlpDiagnostics.IsProxyRunFailure([HostUnreachableWarning]).Should().BeFalse();
        YtDlpDiagnostics.NonWarnings(output).Should().ContainSingle().Which.Should().StartWith("Traceback");
    }
}
