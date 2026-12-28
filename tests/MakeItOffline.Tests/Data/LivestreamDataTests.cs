using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Data;

/// <summary>
/// What livestreams and metadata refresh keep: the new columns, the Livestreams filter, the single-row live status
/// update, the metadata update and the settings.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class LivestreamDataTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"livestream-{Guid.NewGuid():N}.db");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", "LivestreamData", Guid.NewGuid().ToString("N"));

    public LivestreamDataTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, true);
    }

    private DbContextOptions<MakeItOfflineDbContext> Options =>
        new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_path}").Options;

    private async Task<VideoRepository> RepositoryAsync()
    {
        await new DatabaseService(_path).InitializeAsync();
        return new VideoRepository(new TestDbContextFactory(Options));
    }

    private static Video Stream(string id, VideoLiveStatus status, DateTime? startsAt = null) => new()
    {
        Url = $"https://www.youtube.com/watch?v={id}",
        Title = $"Video {id}",
        Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Queued,
        LiveStatus = status,
        LiveStartsAt = startsAt,
        CreatedAt = DateTime.UtcNow
    };

    [Fact]
    public async Task OldDatabase_ShouldGainTheLiveColumnsAndReadExistingVideosAsNotLive()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var context = new MakeItOfflineDbContext(Options))
        {
            context.Videos.Add(Stream("old0000001", VideoLiveStatus.NotLive));
            await context.SaveChangesAsync();
            await context.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS IX_Videos_Pending");
            await context.Database.ExecuteSqlRawAsync("DROP INDEX IF EXISTS IX_Videos_SystemViews");
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Videos DROP COLUMN LiveStatus");
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Videos DROP COLUMN LiveStartsAt");
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Videos DROP COLUMN LiveStatusChangedAt");
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Videos DROP COLUMN LiveRecording");
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE DownloadQueue DROP COLUMN IsLiveRecording");
        }

        SqliteConnection.ClearAllPools();
        await new DatabaseService(_path).InitializeAsync();

        await using var other = new MakeItOfflineDbContext(Options);
        var video = await other.Videos.SingleAsync();
        video.LiveStatus.Should().Be(VideoLiveStatus.NotLive);
        video.LiveStartsAt.Should().BeNull();
        video.LiveRecording.Should().Be(LiveRecordingState.None);
        (await other.DownloadQueue.CountAsync(q => q.IsLiveRecording)).Should().Be(0);
    }

    [Fact]
    public async Task LivestreamsFilter_ShouldListOnlyUpcomingAndLiveVideos()
    {
        var repository = await RepositoryAsync();
        await repository.AddAsync(Stream("upcoming001", VideoLiveStatus.Upcoming));
        await repository.AddAsync(Stream("livenow0001", VideoLiveStatus.Live));
        await repository.AddAsync(Stream("waslive0001", VideoLiveStatus.WasLive));
        await repository.AddAsync(Stream("normal00001", VideoLiveStatus.NotLive));

        var filter = new LibraryFilter { LivestreamsOnly = true };
        var page = await repository.GetPageAsync(filter, VideoSortBy.Title, false, 0, 50);

        page.Select(v => v.Title).Should().BeEquivalentTo("Video upcoming001", "Video livenow0001");
        (await repository.CountAsync(filter)).Should().Be(2);
        filter.IsEmpty.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateLiveStatus_ShouldWriteOnlyTheLiveColumnsAndTellWhetherItChanged()
    {
        var repository = await RepositoryAsync();
        var start = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);
        var video = await repository.AddAsync(Stream("upcoming002", VideoLiveStatus.Upcoming, start));

        (await repository.UpdateLiveStatusAsync(video.Id, VideoLiveStatus.Upcoming, null)).Changed.Should().BeFalse();
        (await repository.UpdateLiveStatusAsync(video.Id, VideoLiveStatus.WasLive, null)).Changed.Should().BeTrue();

        var saved = (await repository.GetByIdAsync(video.Id))!;
        saved.LiveStatus.Should().Be(VideoLiveStatus.WasLive);
        saved.LiveStartsAt.Should().Be(start, "an update without a start time keeps the one there");
        saved.LiveStatusChangedAt.Should().NotBeNull();
        saved.Title.Should().Be("Video upcoming002");
    }

    [Fact]
    public async Task WatchedLivestreams_ShouldBeUpcomingLiveOrProcessingTheNearestStartFirst()
    {
        var repository = await RepositoryAsync();
        var now = DateTime.UtcNow;
        await repository.AddAsync(Stream("upcoming-late", VideoLiveStatus.Upcoming, now.AddHours(5)));
        await repository.AddAsync(Stream("upcoming-soon", VideoLiveStatus.Upcoming, now.AddHours(1)));
        await repository.AddAsync(Stream("postlive001", VideoLiveStatus.PostLive));
        await repository.AddAsync(Stream("waslive0002", VideoLiveStatus.WasLive));
        await repository.AddAsync(Stream("normal00002", VideoLiveStatus.NotLive));

        var watched = await repository.GetWatchedLivestreamsAsync(50);

        watched.Select(v => v.Title).Should().Equal("Video postlive001", "Video upcoming-soon", "Video upcoming-late");
        (await repository.GetWatchedLivestreamsAsync(1)).Should().ContainSingle();
    }

    [Theory]
    [InlineData(VideoLiveStatus.Live)]
    [InlineData(VideoLiveStatus.PostLive)]
    public async Task WatchedLivestreams_WithoutAStartTime_ShouldNotWaitBehindStreamsStillToCome(VideoLiveStatus status)
    {
        var repository = await RepositoryAsync();
        var now = DateTime.UtcNow;
        for (var i = 0; i < 3; i++)
            await repository.AddAsync(Stream($"upcoming-{i}", VideoLiveStatus.Upcoming, now.AddDays(i + 1)));
        await repository.AddAsync(Stream("starting001", VideoLiveStatus.Upcoming, now.AddMinutes(-1)));
        await repository.AddAsync(Stream("unknown0001", VideoLiveStatus.Upcoming));
        await repository.AddAsync(Stream("running0001", status));

        (await repository.GetWatchedLivestreamsAsync(3)).Select(v => v.Title)
            .Should().Equal("Video starting001", "Video running0001", "Video upcoming-0");
    }

    [Fact]
    public async Task UpdateMetadata_ShouldReplaceTheSideFilesAndKeepTheFileAndStatus()
    {
        var repository = await RepositoryAsync();
        var file = Path.Combine(_folder, "Old title.mp4");
        var oldThumb = Path.Combine(_folder, "old.jpg");
        var newThumb = Path.Combine(_folder, "Old title.jpg");
        var info = Path.Combine(_folder, "Old title.info.json");
        foreach (var path in new[] { file, oldThumb, newThumb, info })
            await File.WriteAllTextAsync(path, "x");
        var video = Stream("refresh0001", VideoLiveStatus.NotLive);
        video.FilePath = file;
        video.ThumbnailFilePath = oldThumb;
        video.Status = MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete;
        video = await repository.AddAsync(video);

        await repository.UpdateMetadataAsync(video.Id, new VideoMetadataUpdate
        {
            Title = "New title",
            ViewCount = 42,
            CompanionFiles = [newThumb, info]
        });

        var saved = (await repository.GetByIdAsync(video.Id))!;
        saved.Title.Should().Be("New title");
        saved.ViewCount.Should().Be(42);
        saved.FilePath.Should().Be(file);
        saved.Status.Should().Be(MakeItOffline.Avalonia.Models.Data.DownloadStatus.Complete);
        saved.ThumbnailFilePath.Should().Be(newThumb);
        saved.InfoJsonPath.Should().Be(info);
    }

    [Fact]
    public void CompanionFiles_ReplaceShouldReplaceARecordedThumbnailAndKeepShouldKeepIt()
    {
        var oldThumb = Path.Combine(_folder, "old.jpg");
        var newThumb = Path.Combine(_folder, "Talk.jpg");
        File.WriteAllText(oldThumb, "x");
        File.WriteAllText(newThumb, "x");
        var video = new Video { Url = "u", Title = "Talk", FilePath = Path.Combine(_folder, "Talk.mp4"), ThumbnailFilePath = oldThumb };

        CompanionFiles.Record(video, [newThumb], replace: false);
        video.ThumbnailFilePath.Should().Be(oldThumb);

        CompanionFiles.Record(video, [newThumb], replace: true);
        video.ThumbnailFilePath.Should().Be(newThumb);
    }

    [Fact]
    public void KeptLiveRecording_ShouldBelongToItsVideoForTheMover()
    {
        MisplacedVideoMover.OwnerName("Talk (live recording).ts", name => name == "Talk").Should().Be("Talk");
        MisplacedVideoMover.OwnerName("Talk (live recording) 2.ts", name => name == "Talk").Should().Be("Talk");
        MisplacedVideoMover.IsCompanionExtension("Talk (live recording).ts").Should().BeTrue();
        MisplacedVideoMover.OwnerName("Other (live recording).ts", name => name == "Talk").Should().BeNull();
    }

    [Fact]
    public void LivestreamSettings_ShouldHaveTheirDefaults()
    {
        var settings = new LivestreamSettings();

        settings.Watch.Should().BeTrue();
        settings.CheckIntervalMinutes.Should().Be(5);
        settings.NotifyOnStart.Should().BeTrue();
        settings.OpenInBrowserOnStart.Should().BeFalse();
        settings.NotifyOnEnd.Should().BeTrue();
        settings.GiveUpHours.Should().Be(24);
        settings.AutoRecord.Should().Be(AutoRecordMode.AutoDownloadChannels);
        settings.RecordFromStart.Should().BeTrue();
        settings.MaxConcurrentRecordings.Should().Be(2);
        settings.InactivityMinutes.Should().Be(3);
        settings.WhenStreamEnds.Should().Be(StreamEndAction.Automatic);
    }

    [Fact]
    public async Task LivestreamSettings_ShouldBeSavedAndReadAndOldFilesShouldGetTheDefaults()
    {
        var file = Path.Combine(_folder, "settings.json");
        var service = new SettingsService(file);
        var settings = new AppSettings();
        settings.Livestreams.CheckIntervalMinutes = 1;
        settings.Livestreams.InactivityMinutes = 1.4;
        settings.Livestreams.OpenInBrowserOnStart = true;
        settings.Livestreams.AutoRecord = AutoRecordMode.AllChannels;
        settings.Livestreams.WhenStreamEnds = StreamEndAction.DownloadIfInterrupted;
        await service.SaveSettingsAsync(settings);

        var read = await new SettingsService(file).LoadSettingsAsync();
        read.Livestreams.CheckIntervalMinutes.Should().Be(1);
        read.Livestreams.InactivityMinutes.Should().Be(1.4);
        read.Livestreams.OpenInBrowserOnStart.Should().BeTrue();
        read.Livestreams.AutoRecord.Should().Be(AutoRecordMode.AllChannels);
        read.Livestreams.WhenStreamEnds.Should().Be(StreamEndAction.DownloadIfInterrupted);
        (await File.ReadAllTextAsync(file)).Should().Contain("AllChannels", "the choice is saved by name");

        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new { DownloadFolder = _folder }));
        (await new SettingsService(file).LoadSettingsAsync()).Livestreams.Watch.Should().BeTrue();
    }

    [Fact]
    public void LivestreamOptions_ShouldWriteTheChoicesIntoTheSettings()
    {
        var settings = new LivestreamSettings();
        var options = new LivestreamOptions(settings);

        options.SelectedAutoRecordMode.Should().Be(LivestreamOptions.RecordAutoDownloadLabel);
        options.SelectedAutoRecordMode = LivestreamOptions.RecordOffLabel;
        options.SelectedEndAction = LivestreamOptions.EndInterruptedLabel;

        settings.AutoRecord.Should().Be(AutoRecordMode.Off);
        settings.WhenStreamEnds.Should().Be(StreamEndAction.DownloadIfInterrupted);
        options.SelectedEndAction.Should().Be(LivestreamOptions.EndInterruptedLabel);
    }
}
