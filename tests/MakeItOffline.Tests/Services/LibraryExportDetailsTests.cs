using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// What a video keeps when the library is exported and imported again: its clips, timestamps, slices, livestream and
/// missing state, and videos without a known address.
/// </summary>
public sealed class LibraryExportDetailsTests : IDisposable
{
    private readonly SqliteConnection _sourceConnection = TestDatabase.InMemory();
    private readonly SqliteConnection _targetConnection = TestDatabase.InMemory();
    private readonly TestDbContextFactory _source;
    private readonly TestDbContextFactory _target;
    private static readonly DateTime Day = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    public LibraryExportDetailsTests()
    {
        _source = Create(_sourceConnection);
        _target = Create(_targetConnection);
    }

    public void Dispose()
    {
        _sourceConnection.Dispose();
        _targetConnection.Dispose();
    }

    private static TestDbContextFactory Create(SqliteConnection connection)
    {
        connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(connection.ConnectionString).Options;
        using var context = new MakeItOfflineDbContext(options);
        context.Database.EnsureCreated();
        return new TestDbContextFactory(options);
    }

    private static LibraryExportService Service(TestDbContextFactory factory) => new(new VideoRepository(factory), new ChannelRepository(factory),
        new PlaylistRepository(factory), new TagRepository(factory), new CollectionRepository(factory), new ProfileRepository(factory),
        new AppSettings(), Mock.Of<ILoggerService>(), factory);

    private static Video Video(string id, string title) => new()
    {
        Url = id.Length == 0 ? "" : $"https://www.youtube.com/watch?v={id}",
        Title = title,
        Status = DownloadStatus.Queued,
        CreatedAt = Day
    };

    private async Task RoundTripAsync(ImportMergeStrategy strategy = ImportMergeStrategy.Skip)
    {
        await using var stream = new MemoryStream();
        await Service(_source).ExportLibraryToStreamAsync(stream, includeSettings: false);
        stream.Position = 0;
        var result = await Service(_target).ImportLibraryFromStreamAsync(stream, strategy);
        result.Success.Should().BeTrue(result.ErrorMessage);
    }

    [Fact]
    public async Task AClip_ShouldStillBelongToItsVideo_ThoughItIsListedFirst()
    {
        await using (var context = _source.CreateDbContext())
        {
            var clip = Video("aaaaaaaaaaa#clip=10-20", "Clip");
            var orphan = Video("bbbbbbbbbbb#clip=1-2", "Clip of a removed video");
            orphan.ClipOfVideoId = 4711;
            context.Videos.AddRange(clip, orphan);
            await context.SaveChangesAsync();
            var original = Video("aaaaaaaaaaa", "Original");
            context.Videos.Add(original);
            await context.SaveChangesAsync();
            clip.ClipOfVideoId = original.Id;
            await context.SaveChangesAsync();
        }

        // Other IDs than in the first library
        await using (var context = _target.CreateDbContext())
        {
            context.Videos.AddRange(Video("ccccccccccc", "One"), Video("ddddddddddd", "Two"));
            await context.SaveChangesAsync();
        }

        await RoundTripAsync();

        await using var check = _target.CreateDbContext();
        var videos = await check.Videos.ToDictionaryAsync(v => v.Title);
        videos["Clip"].ClipOfVideoId.Should().Be(videos["Original"].Id);
        videos["Clip of a removed video"].IsClip.Should().BeTrue("it stays in the Video clips view");
        videos["Clip of a removed video"].ClipOfVideoId.Should().NotBe(videos["Original"].Id);
        videos["Original"].IsClip.Should().BeFalse();
    }

    [Fact]
    public async Task TheDetailsOfAVideo_ShouldComeBack()
    {
        await using (var context = _source.CreateDbContext())
        {
            var video = Video("aaaaaaaaaaa", "Stream");
            video.Timestamps = """[{"Start":"0:10","Title":"Intro"}]""";
            video.Slices = """[{"Start":"0:20","Title":"Ad"}]""";
            video.LiveStatus = VideoLiveStatus.Upcoming;
            video.LiveStartsAt = Day.AddDays(1);
            video.LiveStatusChangedAt = Day;
            video.LiveRecordOverride = true;
            video.IsMissing = true;
            video.MissingDetectedAt = Day;
            video.MissingReason = "Private video";
            video.FileRemovedAt = Day.AddDays(2);
            video.WarningMessage = "No subtitles";
            video.VpnRoute = "wg:home";
            video.UnlinkedFilePath = "C:/Videos/stream.mp4";
            context.Videos.Add(video);
            await context.SaveChangesAsync();
        }

        await RoundTripAsync();

        await using var check = _target.CreateDbContext();
        var back = await check.Videos.SingleAsync();
        back.Timestamps.Should().Contain("Intro");
        back.Slices.Should().Contain("Ad");
        back.LiveStatus.Should().Be(VideoLiveStatus.Upcoming);
        back.LiveStartsAt.Should().Be(Day.AddDays(1));
        back.LiveStatusChangedAt.Should().Be(Day);
        back.LiveRecordOverride.Should().BeTrue();
        back.LiveAlarmOverride.Should().BeNull();
        back.IsMissing.Should().BeTrue();
        back.MissingDetectedAt.Should().Be(Day);
        back.MissingReason.Should().Be("Private video");
        back.FileRemovedAt.Should().Be(Day.AddDays(2));
        back.WarningMessage.Should().Be("No subtitles");
        back.VpnRoute.Should().Be("wg:home");
        back.UnlinkedFilePath.Should().Be("C:/Videos/stream.mp4");
    }

    [Fact]
    public async Task VideosWithoutAnAddress_ShouldEachComeBackOnce_WithTheirTagPlaylistAndCollection()
    {
        await using (var context = _source.CreateDbContext())
        {
            var tag = new Tag { Name = "Home" };
            var playlist = new Playlist { Url = "https://www.youtube.com/playlist?list=PL1", Name = "Mix", CreatedAt = Day };
            var collection = new Collection { Name = "Best" };
            foreach (var name in new[] { "Birthday", "Holiday" })
            {
                var video = Video("", name);
                video.FilePath = $"C:/Videos/{name}.mp4";
                video.Status = DownloadStatus.Complete;
                context.Videos.Add(video);
                if (name != "Holiday")
                    continue;
                video.Tags.Add(tag);
                collection.Videos.Add(video);
                context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = video, Position = 1 });
            }

            context.Collections.Add(collection);
            await context.SaveChangesAsync();
        }

        await RoundTripAsync();
        await RoundTripAsync(ImportMergeStrategy.Merge);

        await using var check = _target.CreateDbContext();
        var videos = await check.Videos.Include(v => v.Tags).Include(v => v.Collections).Include(v => v.PlaylistVideos).ToListAsync();
        videos.Select(v => v.Title).Should().BeEquivalentTo("Birthday", "Holiday");
        var holiday = videos.Single(v => v.Title == "Holiday");
        holiday.Url.Should().BeEmpty();
        holiday.FilePath.Should().Be("C:/Videos/Holiday.mp4");
        holiday.Tags.Should().ContainSingle(t => t.Name == "Home");
        holiday.Collections.Should().ContainSingle(c => c.Name == "Best");
        holiday.PlaylistVideos.Should().ContainSingle();
        videos.Single(v => v.Title == "Birthday").Tags.Should().BeEmpty();
    }

    [Theory]
    [InlineData(ImportMergeStrategy.Merge)]
    [InlineData(ImportMergeStrategy.Overwrite)]
    public async Task AFileOfAnOlderVersion_ShouldNotClearWhatItDoesNotHold(ImportMergeStrategy strategy)
    {
        await using (var context = _target.CreateDbContext())
        {
            var video = Video("aaaaaaaaaaa", "Mine");
            video.Timestamps = "[]";
            video.VpnRoute = "wg:home";
            video.LiveStatus = VideoLiveStatus.WasLive;
            video.IsMissing = true;
            video.ClipOfVideoId = 5;
            video.ViewCount = 10;
            context.Videos.Add(video);
            await context.SaveChangesAsync();
        }

        await using var stream = new MemoryStream("""
            { "Metadata": { "Version": "2.0" },
              "Videos": [ { "Url": "https://www.youtube.com/watch?v=aaaaaaaaaaa", "Title": "Mine", "ViewCount": 11 } ] }
            """u8.ToArray());
        (await Service(_target).ImportLibraryFromStreamAsync(stream, strategy)).Success.Should().BeTrue();

        await using var check = _target.CreateDbContext();
        var kept = await check.Videos.SingleAsync();
        kept.ViewCount.Should().Be(11);
        kept.Timestamps.Should().Be("[]");
        kept.VpnRoute.Should().Be("wg:home");
        kept.LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        kept.IsMissing.Should().BeTrue();
        kept.ClipOfVideoId.Should().Be(5);
    }

    private async Task<Video> MergedAsync(Action<Video> source, Action<Video> target)
    {
        var from = Video("aaaaaaaaaaa", "Talk");
        source(from);
        await using (var context = _source.CreateDbContext())
        {
            context.Videos.Add(from);
            await context.SaveChangesAsync();
        }

        var to = Video("aaaaaaaaaaa", "Talk");
        target(to);
        await using (var context = _target.CreateDbContext())
        {
            context.Videos.Add(to);
            await context.SaveChangesAsync();
        }

        await RoundTripAsync(ImportMergeStrategy.Merge);
        await using var check = _target.CreateDbContext();
        return await check.Videos.AsNoTracking().SingleAsync();
    }

    private static void HasFile(Video video) => (video.FilePath, video.Status, video.DownloadedAt, video.FileSizeBytes) = ("C:/Videos/Talk.mp4", DownloadStatus.Complete, Day, 7);

    private static void IsMarked(Video video) => (video.UnlinkedFilePath, video.Status) = ("C:/Videos/Mine.mp4", DownloadStatus.Queued);

    [Fact]
    public async Task AMerge_ShouldKeepADownloadedVideoDownloaded()
    {
        foreach (var status in new[] { DownloadStatus.Queued, DownloadStatus.Downloading, DownloadStatus.Failed })
        {
            await using (var context = _source.CreateDbContext())
                await context.Videos.ExecuteDeleteAsync();
            await using (var context = _target.CreateDbContext())
                await context.Videos.ExecuteDeleteAsync();

            (await MergedAsync(v => v.Status = status, HasFile)).Should().BeEquivalentTo(new { FilePath = "C:/Videos/Talk.mp4", Status = DownloadStatus.Complete });
        }
    }

    [Fact]
    public async Task AMerge_ShouldTakeTheFileWithTheStatus() =>
        (await MergedAsync(HasFile, _ => { })).Should().BeEquivalentTo(new
        {
            FilePath = "C:/Videos/Talk.mp4",
            Status = DownloadStatus.Complete,
            DownloadedAt = Day,
            FileSizeBytes = 7L
        });

    [Fact]
    public async Task AMerge_ShouldLeaveAVideoMarkedAsNotDownloadedSo() =>
        (await MergedAsync(HasFile, IsMarked)).Should().BeEquivalentTo(new
        {
            FilePath = (string?)null,
            UnlinkedFilePath = "C:/Videos/Mine.mp4",
            Status = DownloadStatus.Queued,
            DownloadedAt = (DateTime?)null
        });

    [Fact]
    public async Task AMerge_ShouldNotCallAMarkedVideoOfTheFileNotDownloaded_WhenTheLibraryHasIt() =>
        (await MergedAsync(IsMarked, HasFile)).Should().BeEquivalentTo(new
        {
            FilePath = "C:/Videos/Talk.mp4",
            UnlinkedFilePath = (string?)null,
            Status = DownloadStatus.Complete
        });

    [Fact]
    public async Task ImportingAPartOfAFile_ShouldOnlyAddToTheTargetsOfASchedule()
    {
        foreach (var (factory, names) in new[] { (_source, new[] { "A", "B" }), (_target, new[] { "B", "C" }) })
        {
            await using var context = factory.CreateDbContext();
            var schedule = new ScheduledDownload { Name = "Nightly", NextRunTime = DateTime.UtcNow.AddDays(1) };
            foreach (var name in names)
                schedule.Targets.Add(new ScheduledDownloadTarget { Channel = new Channel { Name = name, Url = $"https://www.youtube.com/@{name}", CreatedAt = Day } });
            context.ScheduledDownloads.Add(schedule);
            await context.SaveChangesAsync();
        }

        var file = System.IO.Path.GetTempFileName();
        try
        {
            await using (var stream = File.Create(file))
                await Service(_source).ExportLibraryToStreamAsync(stream, includeSettings: false);
            var selection = new MakeItOffline.Avalonia.Services.Import.ImportSelection(new HashSet<string> { "channel:https://www.youtube.com/@A" }, true);
            (await Service(_target).ImportLibraryAsync(file, ImportMergeStrategy.Merge, selection)).Success.Should().BeTrue();
        }
        finally
        {
            File.Delete(file);
        }

        await using var check = _target.CreateDbContext();
        (await check.ScheduledDownloads.SelectMany(s => s.Targets).Select(t => t.Channel!.Name).ToListAsync()).Should().BeEquivalentTo("A", "B", "C");
    }
}
