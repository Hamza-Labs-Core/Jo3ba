using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Background checks run on a fake clock: time moves only when a test moves it, so no test sleeps.
/// </summary>
public class BackgroundPollingServiceTests : IDisposable
{
    private readonly Mock<ISubscriptionService> _subscriptions = new();
    private readonly AppSettings _settings = new() { SubscriptionPollingIntervalMinutes = 30 };
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero));
    private readonly BackgroundPollingService _service;
    private int _checks;

    public BackgroundPollingServiceTests()
    {
        _subscriptions
            .Setup(s => s.CheckAllSubscriptionsForNewVideosAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                _checks++;
                return Array.Empty<Video>();
            });
        _service = new BackgroundPollingService(_subscriptions.Object, _settings, timeProvider: _clock);
    }

    public void Dispose()
    {
        _service.Dispose();
    }

    private async Task StartAsync()
    {
        _service.Start();
        if (_service.CurrentCheck != null)
            await _service.CurrentCheck;
    }

    private static string English(string key) => key switch
    {
        "Subscriptions.NextCheckAt" => "Next check at {0}",
        "Subscriptions.BackgroundChecksOff" => "Background checks are off",
        "Subscriptions.CheckingNow" => "Checking subscriptions now",
        _ => key
    };

    [Fact]
    public void GetPollingIntervalMinutes_ShouldReturnConfiguredInterval()
    {
        _service.GetPollingIntervalMinutes().Should().Be(30);
    }

    [Fact]
    public async Task Start_ShouldCheckAtOnceAndPlanTheNextCheck()
    {
        await StartAsync();

        _checks.Should().Be(1);
        _service.IsRunning.Should().BeTrue();
        _service.NextCheckAt.Should().Be(_clock.GetUtcNow().AddMinutes(30));
    }

    [Fact]
    public async Task TheInterval_ShouldRunOneCheckEachTime()
    {
        await StartAsync();

        _clock.Advance(TimeSpan.FromMinutes(29));
        _checks.Should().Be(1);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await _service.CurrentCheck!;
        _checks.Should().Be(2);

        _clock.Advance(TimeSpan.FromMinutes(30));
        await _service.CurrentCheck!;
        _checks.Should().Be(3);
        _service.NextCheckAt.Should().Be(_clock.GetUtcNow().AddMinutes(30));
    }

    [Fact]
    public async Task ChangingTheInterval_ShouldPlanTheNextCheckFromNow()
    {
        await StartAsync();
        _clock.Advance(TimeSpan.FromMinutes(20));

        _settings.SubscriptionPollingIntervalMinutes = 60;

        _service.NextCheckAt.Should().Be(_clock.GetUtcNow().AddMinutes(60));
        // The check the old interval planned, 10 minutes from now, does not run
        _clock.Advance(TimeSpan.FromMinutes(59));
        _checks.Should().Be(1);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await _service.CurrentCheck!;
        _checks.Should().Be(2);
    }

    [Fact]
    public async Task AShorterInterval_ShouldApplyWithoutARestart()
    {
        _settings.SubscriptionPollingIntervalMinutes = 1440;
        await StartAsync();

        _service.UpdatePollingInterval(15);

        _settings.SubscriptionPollingIntervalMinutes.Should().Be(15);
        _clock.Advance(TimeSpan.FromMinutes(15));
        await _service.CurrentCheck!;
        _checks.Should().Be(2);
    }

    [Fact]
    public async Task ChangingTheIntervalManyTimes_ShouldKeepOneTimer()
    {
        await StartAsync();

        for (var minutes = 5; minutes <= 60; minutes += 5)
            _settings.SubscriptionPollingIntervalMinutes = minutes;

        _clock.Advance(TimeSpan.FromHours(1));
        await _service.CurrentCheck!;
        _checks.Should().Be(2, "only the last interval counts, and it runs once");
    }

    [Fact]
    public async Task TurningOff_ShouldStopTheChecks()
    {
        await StartAsync();

        _settings.SubscriptionBackgroundChecks = false;

        _service.NextCheckAt.Should().BeNull();
        _clock.Advance(TimeSpan.FromDays(2));
        _checks.Should().Be(1);
        _service.DescribeNextCheck(English).Should().Be("Background checks are off");
    }

    [Fact]
    public async Task TurningOn_ShouldPlanTheNextCheckFromNowWithoutCheckingAtOnce()
    {
        _settings.SubscriptionBackgroundChecks = false;
        await StartAsync();
        _checks.Should().Be(0, "nothing is checked at start when background checks are off");
        _service.NextCheckAt.Should().BeNull();
        _clock.Advance(TimeSpan.FromHours(3));

        _settings.SubscriptionBackgroundChecks = true;

        _checks.Should().Be(0);
        _service.NextCheckAt.Should().Be(_clock.GetUtcNow().AddMinutes(30));
        _clock.Advance(TimeSpan.FromMinutes(30));
        await _service.CurrentCheck!;
        _checks.Should().Be(1);
    }

    [Fact]
    public async Task ChangesDuringACheck_ShouldPlanTheNextCheckWhenItEnds()
    {
        var running = new TaskCompletionSource<IEnumerable<Video>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _subscriptions.Setup(s => s.CheckAllSubscriptionsForNewVideosAsync(It.IsAny<CancellationToken>())).Returns(() =>
        {
            _checks++;
            entered.TrySetResult();
            return running.Task;
        });
        _service.Start();
        await entered.Task;
        _service.IsChecking.Should().BeTrue();

        _settings.SubscriptionPollingIntervalMinutes = 10;
        _service.NextCheckAt.Should().BeNull();
        _service.DescribeNextCheck(English).Should().Be("Checking subscriptions now");
        _clock.Advance(TimeSpan.FromHours(2));
        _checks.Should().Be(1, "a second check never starts while one runs");

        running.SetResult(Array.Empty<Video>());
        await _service.CurrentCheck!;

        _service.IsChecking.Should().BeFalse();
        _service.NextCheckAt.Should().Be(_clock.GetUtcNow().AddMinutes(10));
    }

    [Fact]
    public async Task StopCheck_ShouldEndTheRunningCheck_AndPlanTheNextOne()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _subscriptions.Setup(s => s.CheckAllSubscriptionsForNewVideosAsync(It.IsAny<CancellationToken>())).Returns(async (CancellationToken stop) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, stop);
            return Array.Empty<Video>();
        });
        _service.Start();
        await entered.Task;

        _service.StopCheck();
        await _service.CurrentCheck!.WaitAsync(TimeSpan.FromSeconds(20));

        _service.IsChecking.Should().BeFalse();
        _service.NextCheckAt.Should().Be(_clock.GetUtcNow().AddMinutes(30));
    }

    [Fact]
    public async Task AFailedCheck_ShouldStillPlanTheNextOne()
    {
        _subscriptions.Setup(s => s.CheckAllSubscriptionsForNewVideosAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("offline"));

        await StartAsync();

        _service.IsChecking.Should().BeFalse();
        _service.NextCheckAt.Should().Be(_clock.GetUtcNow().AddMinutes(30));
    }

    [Fact]
    public async Task AnIntervalBelowTheMinimum_ShouldWaitTheMinimum()
    {
        _settings.SubscriptionPollingIntervalMinutes = 0;

        await StartAsync();

        _service.NextCheckAt.Should().Be(_clock.GetUtcNow().AddMinutes(BackgroundPollingService.MinimumIntervalMinutes));
    }

    [Fact]
    public async Task Stop_ShouldPlanNoCheck_EvenWhenTheSettingsChange()
    {
        await StartAsync();

        _service.Stop();
        _settings.SubscriptionPollingIntervalMinutes = 5;

        _service.IsRunning.Should().BeFalse();
        _service.NextCheckAt.Should().BeNull();
        _clock.Advance(TimeSpan.FromDays(1));
        _checks.Should().Be(1);
        _service.DescribeNextCheck(English).Should().BeEmpty();
    }

    [Fact]
    public async Task Start_WhenAlreadyRunning_ShouldNotCheckAgain()
    {
        await StartAsync();

        _service.Start();

        _checks.Should().Be(1);
    }

    [Fact]
    public async Task Dispose_ShouldStopAndIgnoreLaterChanges()
    {
        await StartAsync();

        _service.Dispose();
        _settings.SubscriptionPollingIntervalMinutes = 5;
        _service.Start();

        _service.IsRunning.Should().BeFalse();
        _service.NextCheckAt.Should().BeNull();
    }

    [Fact]
    public async Task NextCheckChanged_ShouldBeRaisedWhenTheSettingsChange()
    {
        await StartAsync();
        var raised = 0;
        _service.NextCheckChanged += (_, _) => raised++;

        _settings.SubscriptionPollingIntervalMinutes = 45;
        _settings.SubscriptionBackgroundChecks = false;

        raised.Should().Be(2);
    }

    [Fact]
    public async Task DescribeNextCheck_ShouldShowTheTimeOfTheNextCheck()
    {
        await StartAsync();

        var expected = _clock.GetUtcNow().AddMinutes(30).ToString("t", CultureInfo.CurrentCulture);
        _service.DescribeNextCheck(English).Should().Be($"Next check at {expected}");
    }

    [Fact]
    public async Task DescribeNextCheck_ShouldShowTheDate_WhenTheNextCheckIsNotToday()
    {
        _clock.SetUtcNow(new DateTimeOffset(2026, 12, 16, 23, 0, 0, TimeSpan.Zero));
        _settings.SubscriptionPollingIntervalMinutes = 120;

        await StartAsync();

        var expected = new DateTimeOffset(2026, 12, 17, 1, 0, 0, TimeSpan.Zero).ToString("g", CultureInfo.CurrentCulture);
        _service.DescribeNextCheck(English).Should().Be($"Next check at {expected}");
    }

    [Fact]
    public void BackgroundChecks_DefaultToOn_AndResetWithTheSubscriptionsSection()
    {
        var settings = new AppSettings();
        settings.SubscriptionBackgroundChecks.Should().BeTrue();

        settings.SubscriptionBackgroundChecks = false;
        settings.SubscriptionPollingIntervalMinutes = 90;
        SettingsDefaults.Reset(settings, SettingsSection.Subscriptions);

        settings.SubscriptionBackgroundChecks.Should().BeTrue();
        settings.SubscriptionPollingIntervalMinutes.Should().Be(30);
    }

    [Fact]
    public void BackgroundChecksOff_ShouldBeSavedAndReadBack()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new AppSettings { SubscriptionBackgroundChecks = false });

        System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!.SubscriptionBackgroundChecks.Should().BeFalse();
        System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")!.SubscriptionBackgroundChecks.Should().BeTrue(
            "settings saved before the switch existed keep background checks on");
    }

    [Fact]
    public async Task CheckAllSubscriptionsAsync_ShouldCallSubscriptionService()
    {
        await _service.CheckAllSubscriptionsAsync();

        _subscriptions.Verify(s => s.CheckAllSubscriptionsForNewVideosAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CheckAllSubscriptionsAsync_WhenServiceThrows_ShouldRethrow()
    {
        _subscriptions.Setup(s => s.CheckAllSubscriptionsForNewVideosAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new Exception("Test error"));

        await Assert.ThrowsAsync<Exception>(() => _service.CheckAllSubscriptionsAsync());
    }
}
