using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>Tartube's scheduled downloads (media.Scheduled) in an import of its database. Needs Python 3 on the path.</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class TartubeScheduleImportTests
{
    private const string Library = """
        music = container(Folder, 1, 'Music')
        band = container(Channel, 10, 'Band', music, source='https://www.youtube.com/@band')
        talks = container(Playlist, 20, 'Talks', source='https://www.youtube.com/playlist?list=talks')
        """;

    [Fact]
    public async Task Schedules_ShouldBeImportedSwitchedOff_WithTheirTargetsTimesAndLimits()
    {
        using var tartube = new TartubeTestDatabase(TartubeScript.Of(Library + "\n" + """
            schedule('Everything', 'sim', 'repeat', wait_value=3, wait_unit='days', join_mode='priority', ignore_limits_flag=True)
            schedule('Chosen', 'real', 'start_after', wait_value=30, wait_unit='minutes', all_flag=False, media_list=[1, 10, 20, 999],
                exclusive_flag=True, shutdown_flag=True, autostop_time_flag=True, autostop_time_value=2, autostop_videos_flag=True,
                autostop_videos_value=5, autostop_size_flag=True, scheduled_num_worker_apply_flag=True, scheduled_bandwidth_apply_flag=True)
            schedule('Times', 'custom_real', 'timetable',
                timetable_list=[['weekdays', '08:00'], ['saturday', '08:00'], ['every_day', '21:30'], ['someday', '10:00'], ['monday', 'noon']])
            schedule('Gone', 'real', 'repeat', all_flag=False, media_list=[999])
            """));

        (await tartube.PreviewAsync()).TotalSchedules.Should().Be(4);
        var result = await tartube.ImportAsync();

        result.ImportedSchedules.Should().Be(4);
        result.SkippedSchedules.Should().Be(1);
        result.Warnings.Should().Contain(w => w.Contains("Gone")).And.Contain(w => w.Contains("Times") && w.Contains("custom download"));
        await using var context = tartube.Factory.CreateDbContext();
        var schedules = await context.ScheduledDownloads.Include(s => s.Targets).ToDictionaryAsync(s => s.Name);
        schedules.Keys.Should().BeEquivalentTo("Everything", "Chosen", "Times (08:00)", "Times (21:30)");
        schedules.Values.Should().OnlyContain(s => !s.IsEnabled);

        schedules["Everything"].Should().BeEquivalentTo(new
        {
            TargetKind = ScheduleTargetKind.All,
            Mode = ScheduleMode.CheckOnly,
            ScheduleType = ScheduleType.Interval,
            IntervalMinutes = 3 * 1440,
            Priority = SchedulePriority.High,
            SkipWhenBusy = false,
            ReadWholeList = true,
            LimitVideos = (int?)null,
            SpeedLimitKbps = (int?)null
        });
        var chosen = schedules["Chosen"];
        chosen.Should().BeEquivalentTo(new
        {
            TargetKind = ScheduleTargetKind.Chosen,
            Mode = ScheduleMode.CheckAndDownload,
            ScheduleType = ScheduleType.AtStartup,
            StartDelayMinutes = 30,
            NextRunTime = ScheduledDownload.NotByTheClock,
            SkipWhenBusy = true,
            Exclusive = true,
            QuitWhenFinished = true,
            LimitMinutes = (int?)120,
            LimitVideos = (int?)5,
            LimitMegabytes = (int?)1024,
            MaxDownloadsAtOnce = (int?)2,
            SpeedLimitKbps = (int?)500
        });
        chosen.ChosenTargets.Should().BeEquivalentTo(new (int?, int?)[]
            { ((await context.Channels.SingleAsync()).Id, null), (null, (await context.Playlists.SingleAsync()).Id) });
        chosen.ChosenFolders.Should().Equal((await context.Folders.SingleAsync()).Id);

        var morning = schedules["Times (08:00)"];
        morning.ScheduleType.Should().Be(ScheduleType.Weekly);
        morning.Weekdays.Should().Be((ScheduleWeekdays)127 & ~ScheduleWeekdays.Sunday);
        morning.LocalNextRunTime.Hour.Should().Be(8);
        var evening = schedules["Times (21:30)"];
        evening.ScheduleType.Should().Be(ScheduleType.Daily);
        evening.LocalNextRunTime.TimeOfDay.Should().Be(new System.TimeSpan(21, 30, 0));
    }

    [Fact]
    public async Task ImportingAgain_ShouldLeaveTheSchedulesAsTheyAre()
    {
        using var tartube = new TartubeTestDatabase(TartubeScript.Of(Library + "\nschedule('Nightly', 'real', 'repeat')"));
        await tartube.ImportAsync();
        await using (var context = tartube.Factory.CreateDbContext())
        {
            var schedule = await context.ScheduledDownloads.SingleAsync();
            (schedule.IsEnabled, schedule.IntervalMinutes) = (true, 45);
            await context.SaveChangesAsync();
        }

        var again = await tartube.ImportAsync();

        again.ImportedSchedules.Should().Be(0);
        await using var after = tartube.Factory.CreateDbContext();
        (await after.ScheduledDownloads.SingleAsync()).Should().BeEquivalentTo(new { IsEnabled = true, IntervalMinutes = 45 });
    }

    [Fact]
    public async Task SwitchedOffOrDamagedSchedules_ShouldNotStopTheImport()
    {
        using var tartube = new TartubeTestDatabase(TartubeScript.Of(Library + "\n" + """
            schedule('Odd', 'real', 'repeat', wait_value='x', wait_unit=7, timetable_list=[3, ['monday']], media_list='none', join_mode=None)
            scheduled.append(5)
            """));

        (await tartube.ImportAsync(o => o.ImportSchedules = false)).ImportedSchedules.Should().Be(0);
        (await tartube.ImportAsync()).ImportedSchedules.Should().Be(1);

        await using var context = tartube.Factory.CreateDbContext();
        (await context.ScheduledDownloads.SingleAsync()).IntervalMinutes.Should().Be(120, "Tartube's own default");
        (await context.Channels.CountAsync()).Should().Be(1);
    }
}
