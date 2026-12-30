using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Import;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Import;
using MakeItOffline.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Services.Import;

/// <summary>Tartube's custom downloads (downloads.CustomDLManager) in an import of its database. Needs Python 3 on the path.</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class TartubeCustomDownloadImportTests
{
    private const string Library = """
        band = container(Channel, 10, 'Band', source='https://www.youtube.com/@band')
        slow = custom('Slow', dl_by_video_flag=True, dl_precede_flag=True, delay_flag=True, delay_min=0.5, delay_max=2)
        same = custom('Same as usual')
        schedule('Runs slow', 'custom_real', 'repeat', custom_dl_uid=slow.uid)
        schedule('Runs usual', 'custom_real', 'repeat', custom_dl_uid=same.uid)
        schedule('Runs general', 'custom_real', 'repeat')
        schedule('Runs gone', 'custom_real', 'repeat', custom_dl_uid=99)
        """;

    [Fact]
    public async Task CustomDownloads_ShouldBeSavedInSettings_AndRunByTheirSchedules()
    {
        using var tartube = new TartubeTestDatabase(TartubeScript.Of(Library));
        var settings = new SettingsService(Path.Combine(tartube.Downloads, "..", "settings.json"));
        settings.Settings.CustomDownloads.Add(new CustomDownload { Name = "Mine" });
        tartube.Settings = settings;

        (await tartube.PreviewAsync()).TotalCustomDownloads.Should().Be(1);
        var result = await tartube.ImportAsync();

        result.ImportedCustomDownloads.Should().Be(1);
        settings.Settings.CustomDownloads.Select(c => c.Name).Should().Equal("Mine", "Slow");
        var slow = settings.Settings.CustomDownloads[1];
        slow.Should().BeEquivalentTo(new { CheckFirst = true, MinWaitSeconds = 30, MaxWaitSeconds = 120, ProfileId = (int?)null });
        new SettingsService(Path.Combine(tartube.Downloads, "..", "settings.json")).Settings.CustomDownloads.Should().HaveCount(2, "they are on disk");

        await using var context = tartube.Factory.CreateDbContext();
        var schedules = await context.ScheduledDownloads.ToDictionaryAsync(s => s.Name);
        schedules["Runs slow"].Should().BeEquivalentTo(new { Mode = ScheduleMode.CustomDownload, CustomDownloadId = slow.Id, IsEnabled = false });
        schedules.Values.Where(s => s.Name != "Runs slow").Should().HaveCount(3)
            .And.OnlyContain(s => s.Mode == ScheduleMode.CheckAndDownload && s.CustomDownloadId == null);
        result.Warnings.Where(w => w.Contains("custom download")).Should().ContainSingle().Which.Should().Contain("Runs gone");

        (await tartube.ImportAsync()).ImportedCustomDownloads.Should().Be(0);
        settings.Settings.CustomDownloads.Should().HaveCount(2);
    }

    [Fact]
    public async Task SwitchedOff_ShouldLeaveSettingsAlone()
    {
        using var tartube = new TartubeTestDatabase(TartubeScript.Of(Library));
        var settings = new SettingsService(Path.Combine(tartube.Downloads, "..", "settings.json"));
        tartube.Settings = settings;

        var result = await tartube.ImportAsync(o => o.ImportCustomDownloads = false);

        settings.Settings.CustomDownloads.Should().BeEmpty();
        result.ImportedSchedules.Should().Be(4);
    }

    [Fact]
    public async Task DamagedCustomDownloads_ShouldNotStopTheImport()
    {
        using var tartube = new TartubeTestDatabase(TartubeScript.Of(Library + "\n" + """
            custom('Odd', dl_by_video_flag=True, dl_if_subs_list=7, delay_flag=True, delay_max='x', split_flag=3)
            custom(None, uid='x')
            customs['bad'] = 5
            """));
        tartube.Settings = new SettingsService(Path.Combine(tartube.Downloads, "..", "settings.json"));

        (await tartube.ImportAsync()).NewCustomDownloads.Select(c => c.Name).Should().Equal("Slow", "Odd");
    }

    [Fact]
    public void Filters_ShouldBeTakenOver_OnlyWhereTartubeUsesThem()
    {
        var source = new TartubeCustomDownload
        {
            Name = "Subs",
            ByVideo = true,
            CheckFirst = true,
            OnlyWithSubtitles = true,
            SubtitleLanguages = ["en", "ar"],
            Split = true,
            Slice = true
        };
        var (set, leftOut) = TartubeImportService.ToCustomDownload(source);
        set.Should().BeEquivalentTo(new { OnlyWithSubtitles = true, SubtitleLanguages = "en, ar", SplitIntoClips = true });
        leftOut.Should().BeEmpty("Tartube ignores slices of videos it splits");

        source.CheckFirst = false;
        TartubeImportService.ToCustomDownload(source).Set.OnlyWithSubtitles.Should().BeFalse("it needs the check");

        source.ByVideo = false;
        source.DivertMode = "other";
        source.Delay = true;
        var ignored = TartubeImportService.ToCustomDownload(source);
        ignored.Set.Should().BeEquivalentTo(new { SplitIntoClips = false, CheckFirst = true, MinWaitSeconds = (int?)null });
        ignored.LeftOut.Should().BeEquivalentTo("divert", "delay");
    }

    [Theory]
    [InlineData(true, true, false, false, CustomDownloadLivestreams.Skip)]
    [InlineData(true, false, false, false, CustomDownloadLivestreams.SkipBroadcasting)]
    [InlineData(false, true, false, false, CustomDownloadLivestreams.SkipFinished)]
    [InlineData(false, false, true, true, CustomDownloadLivestreams.Only)]
    [InlineData(false, true, true, false, CustomDownloadLivestreams.OnlyBroadcasting)]
    [InlineData(true, false, false, true, CustomDownloadLivestreams.OnlyFinished)]
    [InlineData(false, false, false, false, CustomDownloadLivestreams.All)]
    public void Livestreams_ShouldBeTheSameChoice(bool skipLive, bool skipFinished, bool onlyLive, bool onlyFinished, CustomDownloadLivestreams expected) =>
        TartubeImportService.ToCustomDownload(new TartubeCustomDownload
        {
            ByVideo = true,
            SkipBroadcasting = skipLive,
            SkipFinished = skipFinished,
            OnlyBroadcasting = onlyLive,
            OnlyFinished = onlyFinished
        }).Set.Livestreams.Should().Be(expected);

    [Fact]
    public void AWaitWithoutALeast_ShouldAlwaysBeTheGreatest_AndNeverOverAnHour()
    {
        var source = new TartubeCustomDownload { ByVideo = true, Delay = true, DelayMin = 0, DelayMax = 5 };
        TartubeImportService.ToCustomDownload(source).Set.Should().BeEquivalentTo(new { MinWaitSeconds = 300, MaxWaitSeconds = 300 });

        source.DelayMax = 500;
        var set = TartubeImportService.ToCustomDownload(source).Set;
        set.MaxWaitSeconds.Should().Be(CustomDownload.LongestWaitSeconds);
        set.Name = "x";
        CustomDownloads.Problem(set).Should().BeNull();
    }
}
