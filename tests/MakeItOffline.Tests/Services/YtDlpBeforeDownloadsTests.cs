using System;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>Settings → Tools → Update yt-dlp before downloads.</summary>
public class YtDlpBeforeDownloadsTests
{
    private DateTime _now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private int _updates;

    private YtDlpBeforeDownloads Create(Func<Task<bool>> update) => new(() =>
    {
        _updates++;
        return update();
    }, new Mock<ILoggerService>().Object, () => _now);

    [Fact]
    public async Task On_ShouldUpdateFirst_AndDownloadsWaitUntilItIsDone()
    {
        var done = new TaskCompletionSource<bool>();
        var before = Create(() => done.Task);

        before.MustWait(enabled: true, idle: true).Should().BeTrue();
        before.MustWait(enabled: true, idle: true).Should().BeTrue("the update still runs");
        done.SetResult(true);
        await TestWait.ForAsync(before.Running);

        before.MustWait(enabled: true, idle: true).Should().BeFalse();
        _updates.Should().Be(1);
    }

    [Fact]
    public async Task ItShouldUpdateAtMostOnceAnHour()
    {
        var before = Create(() => Task.FromResult(true));
        before.MustWait(true, true).Should().BeTrue();
        await TestWait.ForAsync(before.Running);

        _now += TimeSpan.FromMinutes(59);
        before.MustWait(true, true).Should().BeFalse();
        _now += TimeSpan.FromMinutes(2);
        before.MustWait(true, true).Should().BeTrue();
        await TestWait.ForAsync(before.Running);
        _updates.Should().Be(2);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void OffOrWhileSomethingDownloads_ShouldNotUpdate(bool enabled, bool idle)
    {
        var before = Create(() => Task.FromResult(true));

        before.MustWait(enabled, idle).Should().BeFalse();
        _updates.Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUpdateThatFails_ShouldLetDownloadsStart(bool throws)
    {
        var before = Create(() => throws ? throw new InvalidOperationException("no network") : Task.FromResult(false));

        before.MustWait(true, true).Should().BeTrue();
        await TestWait.ForAsync(before.Running);

        before.MustWait(true, true).Should().BeFalse();
    }

    [Fact]
    public void AnUpdateThatHangs_ShouldNotHoldDownloadsForLong()
    {
        var before = Create(() => new TaskCompletionSource<bool>().Task);
        before.MustWait(true, true).Should().BeTrue();

        _now += YtDlpBeforeDownloads.LongestWait;

        before.MustWait(true, true).Should().BeFalse();
        before.MustWait(true, true).Should().BeFalse("a second update does not start beside the first");
    }
}
