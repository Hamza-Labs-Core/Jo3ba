using System;
using System.Text.Json;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using Xunit;

namespace MakeItOffline.Tests.Models;

/// <summary>
/// The speed limit and the other limits at set hours (Tartube's alternative limits: alt_bandwidth, alt_num_worker,
/// alt_start_time, alt_stop_time and alt_day_string).
/// </summary>
public class BandwidthSettingsTests
{
    // 17 December 2026 is a Thursday
    private static DateTime Thursday(int hour, int minute = 0) => new(2026, 12, 17, hour, minute, 0);

    private static DateTime Saturday(int hour, int minute = 0) => new(2026, 12, 19, hour, minute, 0);

    private static BandwidthSettings Timed(TimeSpan start, TimeSpan end, TimedLimitDays days = TimedLimitDays.EveryDay) => new()
    {
        LimitEnabled = true,
        LimitKbps = 2048,
        TimedLimitsEnabled = true,
        ScheduleStart = start,
        ScheduleEnd = end,
        ScheduleDays = days,
        TimedLimitSpeed = true,
        TimedLimitKbps = 256
    };

    [Fact]
    public void Constructor_ShouldInitializeWithDefaults()
    {
        var settings = new BandwidthSettings();

        settings.LimitEnabled.Should().BeFalse();
        settings.LimitKbps.Should().Be(1024);
        settings.LimitIsForAllDownloads.Should().BeFalse("saved settings without the choice keep the limit for each download");
        settings.ScheduleEnabled.Should().BeFalse();
        settings.TimedLimitsEnabled.Should().BeFalse();
        settings.ScheduleStart.Should().Be(TimeSpan.Zero);
        settings.ScheduleEnd.Should().Be(TimeSpan.Zero);
        settings.ScheduleDays.Should().Be(TimedLimitDays.EveryDay);
        settings.TimedLimitSpeed.Should().BeTrue();
        settings.TimedLimitKbps.Should().Be(512);
        settings.TimedMaxConcurrentDownloads.Should().BeNull();
    }

    [Fact]
    public void ToYtDlpOptions_WhenDisabled_ShouldReturnEmptyList() =>
        new BandwidthSettings { LimitEnabled = false }.ToYtDlpOptions(Thursday(12)).Should().BeEmpty();

    [Fact]
    public void ToYtDlpOptions_WhenEnabled_ShouldReturnLimitRate() =>
        new BandwidthSettings { LimitEnabled = true, LimitKbps = 2048 }.ToYtDlpOptions(Thursday(12))
            .Should().Equal("--limit-rate", "2048K");

    [Fact]
    public void ToYtDlpOptions_ForEachDownload_ShouldGiveEachTheWholeLimit() =>
        new BandwidthSettings { LimitEnabled = true, LimitKbps = 2048 }.ToYtDlpOptions(Thursday(12), 4)
            .Should().Equal(new[] { "--limit-rate", "2048K" }, "saved settings keep the limit for each download");

    [Theory]
    [InlineData(2048, 4, "512K")]
    [InlineData(1000, 3, "333K")]
    [InlineData(2048, 1, "2048K")]
    [InlineData(2, 32, "1K")]
    public void ToYtDlpOptions_ForAllDownloads_ShouldDivideTheLimit(int kbps, int atOnce, string expected) =>
        new BandwidthSettings { LimitEnabled = true, LimitKbps = kbps, LimitIsForAllDownloads = true }
            .ToYtDlpOptions(Thursday(12), atOnce).Should().Equal("--limit-rate", expected);

    [Fact]
    public void ToYtDlpOptions_ForAllDownloads_ShouldDivideTheTimedLimitByTheTimedNumber()
    {
        var settings = Timed(TimeSpan.FromHours(9), TimeSpan.FromHours(17));
        settings.LimitIsForAllDownloads = true;
        settings.TimedMaxConcurrentDownloads = 2;

        settings.ToYtDlpOptions(Thursday(12), 4).Should().Equal("--limit-rate", "128K");
        settings.ToYtDlpOptions(Thursday(20), 4).Should().Equal("--limit-rate", "512K");
        settings.TimedMaxConcurrentDownloads = null;
        settings.ToYtDlpOptions(Thursday(12), 4).Should().Equal("--limit-rate", "64K");
    }

    [Fact]
    public void ToYtDlpOptions_InsideTheTimedHours_UsesTheSecondSpeed()
    {
        var settings = Timed(new TimeSpan(9, 0, 0), new TimeSpan(17, 0, 0));

        settings.ToYtDlpOptions(Thursday(12)).Should().Equal("--limit-rate", "256K");
        settings.ToYtDlpOptions(Thursday(8, 59)).Should().Equal("--limit-rate", "2048K");
        settings.ToYtDlpOptions(Thursday(17)).Should().Equal(new[] { "--limit-rate", "2048K" }, "the end is not part of the hours");
    }

    [Fact]
    public void TimedHours_WithoutTheirSpeed_RunAtFullSpeed()
    {
        var settings = Timed(new TimeSpan(9, 0, 0), new TimeSpan(17, 0, 0));
        settings.TimedLimitSpeed = false;

        settings.ToYtDlpOptions(Thursday(12)).Should().BeEmpty();
        settings.SpeedLimitKbpsAt(Thursday(20)).Should().Be(2048);
    }

    [Fact]
    public void TimedHours_LimitTheSpeed_EvenWhenTheUsualLimitIsOff()
    {
        var settings = Timed(new TimeSpan(9, 0, 0), new TimeSpan(17, 0, 0));
        settings.LimitEnabled = false;

        settings.SpeedLimitKbpsAt(Thursday(12)).Should().Be(256);
        settings.SpeedLimitKbpsAt(Thursday(20)).Should().BeNull();
    }

    [Fact]
    public void TimedHours_AcrossMidnight_BelongToTheDayTheyStart()
    {
        // Saturdays from 23:00 to 07:00: Saturday night and early Sunday morning, not early Saturday morning
        var settings = Timed(new TimeSpan(23, 0, 0), new TimeSpan(7, 0, 0), TimedLimitDays.Saturday);

        settings.IsInTimedPeriod(Saturday(23, 30)).Should().BeTrue();
        settings.IsInTimedPeriod(Saturday(23, 30).AddHours(6)).Should().BeTrue("06:30 on Sunday ends Saturday's hours");
        settings.IsInTimedPeriod(Saturday(6, 30)).Should().BeFalse("Friday night is not chosen");
        settings.IsInTimedPeriod(Saturday(12)).Should().BeFalse();
    }

    [Theory]
    [InlineData(TimedLimitDays.EveryDay, true, true)]
    [InlineData(TimedLimitDays.Weekdays, true, false)]
    [InlineData(TimedLimitDays.Weekends, false, true)]
    [InlineData(TimedLimitDays.Thursday, true, false)]
    [InlineData(TimedLimitDays.Saturday, false, true)]
    [InlineData(TimedLimitDays.Monday, false, false)]
    public void TimedHours_ApplyOnTheChosenDays(TimedLimitDays days, bool thursday, bool saturday)
    {
        var settings = Timed(new TimeSpan(9, 0, 0), new TimeSpan(17, 0, 0), days);

        settings.IsInTimedPeriod(Thursday(12)).Should().Be(thursday);
        settings.IsInTimedPeriod(Saturday(12)).Should().Be(saturday);
    }

    [Fact]
    public void TimedHours_WithTheSameStartAndEnd_AreTheWholeDay()
    {
        var settings = Timed(TimeSpan.Zero, TimeSpan.Zero, TimedLimitDays.Weekends);

        settings.IsInTimedPeriod(Saturday(0)).Should().BeTrue();
        settings.IsInTimedPeriod(Saturday(23, 59)).Should().BeTrue();
        settings.IsInTimedPeriod(Thursday(12)).Should().BeFalse();
    }

    [Fact]
    public void TimedHours_WhenOff_NeverApply()
    {
        var settings = Timed(TimeSpan.Zero, TimeSpan.Zero);
        settings.TimedLimitsEnabled = false;

        settings.IsInTimedPeriod(Thursday(12)).Should().BeFalse();
        settings.SpeedLimitKbpsAt(Thursday(12)).Should().Be(2048);
    }

    [Fact]
    public void MaxDownloadsAt_UsesTheTimedNumber_OnlyDuringTheHours()
    {
        var settings = Timed(new TimeSpan(1, 0, 0), new TimeSpan(6, 0, 0));
        settings.TimedMaxConcurrentDownloads = 6;

        settings.MaxDownloadsAt(2, Thursday(3)).Should().Be(6);
        settings.MaxDownloadsAt(2, Thursday(12)).Should().Be(2);

        settings.TimedMaxConcurrentDownloads = null;
        settings.MaxDownloadsAt(2, Thursday(3)).Should().Be(2, "empty keeps the usual number");

        settings.TimedMaxConcurrentDownloads = 50;
        settings.MaxDownloadsAt(2, Thursday(3)).Should().Be(BandwidthSettings.MaxDownloadsAtOnce);
    }

    [Fact]
    public void UpgradeLegacySchedule_MovesTheOldHoursToTheTimedLimits()
    {
        // Before: the limit applied only between 22:00 and 06:00, with full speed outside
        var settings = new BandwidthSettings
        {
            LimitEnabled = true,
            LimitKbps = 300,
            ScheduleEnabled = true,
            ScheduleStart = new TimeSpan(22, 0, 0),
            ScheduleEnd = new TimeSpan(6, 0, 0)
        };

        settings.UpgradeLegacySchedule().Should().BeTrue();

        settings.ScheduleEnabled.Should().BeFalse();
        settings.LimitEnabled.Should().BeFalse();
        settings.TimedLimitsEnabled.Should().BeTrue();
        settings.TimedLimitSpeed.Should().BeTrue();
        settings.TimedLimitKbps.Should().Be(300);
        settings.SpeedLimitKbpsAt(Thursday(23)).Should().Be(300);
        settings.SpeedLimitKbpsAt(Thursday(12)).Should().BeNull("outside the hours downloads still run at full speed");
        settings.UpgradeLegacySchedule().Should().BeFalse("it is moved once");
    }

    [Fact]
    public void UpgradeLegacySchedule_WithTheLimitOff_OnlyTurnsTheOldSwitchOff()
    {
        var settings = new BandwidthSettings { ScheduleEnabled = true };

        settings.UpgradeLegacySchedule().Should().BeTrue();

        settings.ScheduleEnabled.Should().BeFalse();
        settings.TimedLimitsEnabled.Should().BeFalse();
        settings.LimitEnabled.Should().BeFalse();
    }

    [Fact]
    public void OldSettingsFile_IsReadAndUpgraded()
    {
        const string json = """{"LimitEnabled":true,"LimitKbps":700,"ScheduleEnabled":true,"ScheduleStart":"08:00:00","ScheduleEnd":"18:00:00"}""";

        var settings = JsonSerializer.Deserialize<BandwidthSettings>(json)!;
        settings.UpgradeLegacySchedule();

        settings.IsInTimedPeriod(Thursday(9)).Should().BeTrue();
        settings.SpeedLimitKbpsAt(Thursday(9)).Should().Be(700);
        settings.SpeedLimitKbpsAt(Thursday(19)).Should().BeNull();
    }

    [Fact]
    public void GetDescription_SaysTheUsualAndTheTimedLimits()
    {
        new BandwidthSettings().GetDescription().Should().Be("Bandwidth limiting disabled");
        new BandwidthSettings { LimitEnabled = true, LimitKbps = 1536 }.GetDescription().Should().Be("Limited to 1.5 MB/s");

        var timed = Timed(new TimeSpan(22, 0, 0), new TimeSpan(6, 0, 0), TimedLimitDays.Weekdays);
        timed.TimedMaxConcurrentDownloads = 4;
        timed.GetDescription().Should().Be("Limited to 2.0 MB/s; 22:00 to 06:00 (Weekdays): 256.0 KB/s, 4 at once");
    }

    [Fact]
    public void Clone_CopiesEveryValue()
    {
        var original = Timed(new TimeSpan(9, 0, 0), new TimeSpan(17, 0, 0), TimedLimitDays.Friday);
        original.TimedMaxConcurrentDownloads = 3;
        original.LimitIsForAllDownloads = true;
        original.TimedLimitSpeed = false;

        var clone = original.Clone();

        clone.Should().NotBeSameAs(original);
        clone.Should().BeEquivalentTo(original);
        clone.TimedLimitKbps = 1;
        original.TimedLimitKbps.Should().Be(256);
    }
}
