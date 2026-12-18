using System;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Settings → Downloads → "Advanced: failed downloads" (Tartube issues 735 and 795): how often a failed download is
/// retried, the waits before each retry and after a failure.
/// </summary>
public sealed class FailedDownloadRetriesTests
{
    [Fact]
    public void Defaults_ShouldKeepThreeAttemptsFiveSecondsApartAndNoOtherWaits()
    {
        var pacing = new DownloadPacing();

        FailedDownloadRetries.Attempts(pacing).Should().Be(3);
        FailedDownloadRetries.Attempts(null).Should().Be(3);
        FailedDownloadRetries.WaitBeforeRetry(pacing, 1, YtDlpErrorType.NetworkError).Should().Be(TimeSpan.FromSeconds(5));
        FailedDownloadRetries.WaitBeforeRetry(pacing, 2, YtDlpErrorType.NetworkError).Should().Be(TimeSpan.FromSeconds(10));
        FailedDownloadRetries.WaitBeforeRetry(pacing, 1, YtDlpErrorType.RateLimited).Should().Be(TimeSpan.FromSeconds(5));
        FailedDownloadRetries.RateLimitWait(pacing, YtDlpErrorType.RateLimited).Should().BeNull();
        FailedDownloadRetries.WaitAfterFailure(pacing).Should().Be(TimeSpan.Zero);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5, 6)]
    [InlineData(-3, 1)]
    [InlineData(500, DownloadPacing.MaxRetriesLimit + 1)]
    public void Attempts_ShouldBeTheFirstOnePlusTheRetries_InRange(int retries, int attempts)
    {
        FailedDownloadRetries.Attempts(new DownloadPacing { MaxRetries = retries }).Should().Be(attempts);
    }

    [Fact]
    public void WaitBeforeRetry_ShouldDoubleForEachRetry_AndNeverPassTheLongestWait()
    {
        var pacing = new DownloadPacing { RetryWaitSeconds = 30 };

        FailedDownloadRetries.WaitBeforeRetry(pacing, 1, YtDlpErrorType.Unknown).Should().Be(TimeSpan.FromSeconds(30));
        FailedDownloadRetries.WaitBeforeRetry(pacing, 3, YtDlpErrorType.Unknown).Should().Be(TimeSpan.FromSeconds(120));
        FailedDownloadRetries.WaitBeforeRetry(pacing, 30, YtDlpErrorType.Unknown).Should().Be(FailedDownloadRetries.LongestWait);
    }

    [Fact]
    public void WaitBeforeRetry_AfterARateLimit_ShouldUseTheMinutesSetForIt()
    {
        var pacing = new DownloadPacing { RetryWaitSeconds = 5, RateLimitWaitMinutes = 15 };

        FailedDownloadRetries.WaitBeforeRetry(pacing, 1, YtDlpErrorType.RateLimited).Should().Be(TimeSpan.FromMinutes(15));
        FailedDownloadRetries.WaitBeforeRetry(pacing, 2, YtDlpErrorType.RateLimited).Should().Be(TimeSpan.FromMinutes(30));
        // Other errors keep the usual wait
        FailedDownloadRetries.WaitBeforeRetry(pacing, 1, YtDlpErrorType.NetworkError).Should().Be(TimeSpan.FromSeconds(5));
        // A test's own first wait does not shorten a rate limit's
        FailedDownloadRetries.WaitBeforeRetry(pacing, 1, YtDlpErrorType.RateLimited, TimeSpan.FromMilliseconds(10))
            .Should().Be(TimeSpan.FromMinutes(15));
        FailedDownloadRetries.WaitBeforeRetry(pacing, 1, YtDlpErrorType.NetworkError, TimeSpan.FromMilliseconds(10))
            .Should().Be(TimeSpan.FromMilliseconds(10));
    }

    [Fact]
    public void Waits_OutOfRange_ShouldBeBroughtIntoRange()
    {
        var pacing = new DownloadPacing { RetryWaitSeconds = -5, RateLimitWaitMinutes = 99999, WaitAfterFailedSeconds = 99999 };

        FailedDownloadRetries.WaitBeforeRetry(pacing, 1, YtDlpErrorType.Unknown).Should().Be(TimeSpan.Zero);
        FailedDownloadRetries.RateLimitWait(pacing, YtDlpErrorType.RateLimited)
            .Should().Be(TimeSpan.FromMinutes(DownloadPacing.MaxRateLimitWaitMinutes));
        FailedDownloadRetries.WaitAfterFailure(pacing).Should().Be(TimeSpan.FromSeconds(DownloadPacing.MaxWaitSeconds));
    }

    [Theory]
    [InlineData(1, "1 second")]
    [InlineData(5, "5 seconds")]
    [InlineData(60, "60 seconds")]
    [InlineData(900, "15 minutes")]
    [InlineData(5400, "90 minutes")]
    [InlineData(9000, "2.5 hours")]
    public void Describe_ShouldSayTheWaitInPlainWords(int seconds, string expected)
    {
        FailedDownloadRetries.Describe(TimeSpan.FromSeconds(seconds)).Should().Be(expected);
    }
}
