using System;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using Xunit;

namespace MakeItOffline.Tests.Models;

/// <summary>The Recent view's days (LI5) and the card sizes of the gallery (LI27).</summary>
public sealed class RecentViewAndCardSizeTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(14)]
    [InlineData(365)]
    public void RecentDays_ShouldGoBackThatManyDays(int days)
    {
        LibraryShowFilter.RecentSince(Now, days).Should().Be(Now.AddDays(-days));
    }

    [Fact]
    public void RecentDays_ShouldBeCapped()
    {
        LibraryShowFilter.RecentSince(Now, 10_000).Should().Be(Now.AddDays(-LibraryShowFilter.MaxRecentDays));
    }

    [Fact]
    public void ZeroDays_ShouldShowWhatTheLatestDownloadSessionGot()
    {
        var session = Now.AddHours(-3);

        LibraryShowFilter.RecentSince(Now, 0, session).Should().Be(session);
        LibraryShowFilter.RecentSince(Now, 0, null).Should().Be(Now, "before any session nothing is recent");
        LibraryShowFilter.RecentSince(Now, 0, Now.AddDays(1)).Should().Be(Now, "a session start in the future (a clock moved back) is not trusted");
    }

    [Fact]
    public void Recent_ShouldFilterFromTheStartGiven()
    {
        var since = Now.AddDays(-3);

        var filter = LibraryShowFilter.Apply(new LibraryFilter(), LibraryShow.Recent, Now, since);

        filter.RecentSince.Should().Be(since);
        LibraryShowFilter.Apply(new LibraryFilter(), LibraryShow.Recent, Now).RecentSince
            .Should().Be(Now.AddDays(-LibraryShowFilter.DefaultRecentDays));
    }

    [Fact]
    public void RecentTip_ShouldSayTheDays_OrTheSession()
    {
        LibraryShowFilter.RecentTip(3).Should().Contain("3");
        LibraryShowFilter.RecentTip(0).Should().Be(Loc.T("SystemViewItem.DownloadedSinceSession"));
        SystemViewItem.CreateAll(5).Single(v => v.Show == LibraryShow.Recent).Tip.Should().Be(LibraryShowFilter.RecentTip(5));
    }

    [Fact]
    public void Session_ShouldStartWithTheFirstDownload_AndEndWhenTheQueueIsIdle()
    {
        var settings = new AppSettings();
        var sessions = new DownloadSessionTracker(settings);

        sessions.DownloadStarting(Now).Should().BeTrue();
        sessions.DownloadStarting(Now.AddMinutes(5)).Should().BeFalse("the next download is in the same session");
        settings.LastDownloadSessionStartedAt.Should().Be(Now);
        sessions.IsOpen.Should().BeTrue();

        sessions.QueueIdle();
        sessions.IsOpen.Should().BeFalse();
        sessions.DownloadStarting(Now.AddHours(1)).Should().BeTrue();
        settings.LastDownloadSessionStartedAt.Should().Be(Now.AddHours(1));
    }

    [Fact]
    public void Session_ShouldAlsoStartWithACheck_AndLastUntilTheLastCheckAndDownload()
    {
        var settings = new AppSettings();
        var sessions = new DownloadSessionTracker(settings);

        var all = sessions.CheckStarting(Now);
        settings.LastDownloadSessionStartedAt.Should().Be(Now, "a check empties the Recent view, like in Tartube");

        // The channels of "Check all" one after another, and a download of what the first one found
        sessions.CheckStarting(Now.AddMinutes(1)).Dispose();
        sessions.CheckStarting(Now.AddMinutes(2)).Dispose();
        sessions.DownloadStarting(Now.AddMinutes(3)).Should().BeFalse();
        all.Dispose();
        all.Dispose();
        settings.LastDownloadSessionStartedAt.Should().Be(Now);
        sessions.IsOpen.Should().BeTrue("the download still runs");

        sessions.QueueIdle();
        sessions.IsOpen.Should().BeFalse();
        using (sessions.CheckStarting(Now.AddHours(1)))
            settings.LastDownloadSessionStartedAt.Should().Be(Now.AddHours(1));
    }

    [Fact]
    public void WhatACheckQueued_ShouldBeDownloadedInItsSession()
    {
        var settings = new AppSettings();
        var sessions = new DownloadSessionTracker(settings) { DownloadsWaiting = () => true };

        sessions.CheckStarting(Now).Dispose();

        sessions.DownloadStarting(Now.AddSeconds(5)).Should().BeFalse("otherwise Recent would lose what the check found");
        settings.LastDownloadSessionStartedAt.Should().Be(Now);
    }

    [Fact]
    public void CardSizes_ShouldGrowInTartubesOrder_SmallBeingJo3basUsualCard()
    {
        var scales = Enum.GetValues<CardSize>().Select(CardSizes.Scale).ToList();

        scales.Should().BeInAscendingOrder();
        scales.Should().OnlyHaveUniqueItems();
        CardSizes.Scale(CardSize.Small).Should().Be(1.0);
        new AppSettings().LibraryCardSize.Should().Be(CardSize.Small);
        new AppSettings().RecentViewDays.Should().Be(LibraryShowFilter.DefaultRecentDays);
    }
}
