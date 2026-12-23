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
    private readonly SqliteConnection _sourceConnection = new("DataSource=:memory:");
    private readonly SqliteConnection _targetConnection = new("DataSource=:memory:");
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
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(connection).Options;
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
}
