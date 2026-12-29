using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using SponsorBlockMode = MakeItOffline.Avalonia.Models.SponsorBlockMode;
using SubtitleFormat = MakeItOffline.Avalonia.Models.SubtitleFormat;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Data;

[Collection(SqlitePoolCollection.Name)]
public sealed class SchemaRepairTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"schema-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private MakeItOfflineDbContext Open()
    {
        return new MakeItOfflineDbContext(new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite($"Data Source={_path}")
            .Options);
    }

    [Fact]
    public async Task Redownloads_UpgradeKeepsTheQueueAndCanRememberAnOldCopy()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var old = Open())
        {
            old.DownloadQueue.Add(new DownloadQueueItem { QueueId = Guid.NewGuid(), Url = "https://example.org/queued" });
            await old.SaveChangesAsync();
            await old.Database.ExecuteSqlRawAsync("""
                ALTER TABLE DownloadQueue DROP COLUMN IsRedownload;
                ALTER TABLE DownloadQueue DROP COLUMN CheckOnly;
                ALTER TABLE DownloadQueue DROP COLUMN LibraryFolderId;
                DROP TABLE RedownloadCopies;
                """);
        }

        await new DatabaseService(_path).InitializeAsync();
        await using var upgraded = Open();
        (await upgraded.DownloadQueue.SingleAsync()).IsRedownload.Should().BeFalse();
        (await upgraded.DownloadQueue.SingleAsync()).CheckOnly.Should().BeFalse();
        (await upgraded.DownloadQueue.SingleAsync()).LibraryFolderId.Should().BeNull();
        upgraded.RedownloadCopies.Add(new RedownloadCopy { VideoId = 7, SetAside = [new SetAsideFile("a.mp4", "a.mp4.old")] });
        await upgraded.SaveChangesAsync();
        (await upgraded.RedownloadCopies.AsNoTracking().SingleAsync()).SetAside.Should().Equal(new SetAsideFile("a.mp4", "a.mp4.old"));
    }

    [Fact]
    public async Task BatchLimits_UpgradeKeepsTheQueueAndCanSaveABatch()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var old = Open())
        {
            old.DownloadQueue.Add(new DownloadQueueItem { QueueId = Guid.NewGuid(), Url = "https://example.org/queued" });
            await old.SaveChangesAsync();
            await old.Database.ExecuteSqlRawAsync("""
                ALTER TABLE DownloadQueue DROP COLUMN BatchId;
                DROP TABLE DownloadBatches;
                """);
        }

        await new DatabaseService(_path).InitializeAsync();
        await using var upgraded = Open();
        (await upgraded.DownloadQueue.SingleAsync()).BatchId.Should().BeNull();
        var id = Guid.NewGuid();
        upgraded.DownloadBatches.Add(new DownloadBatchState { Id = id, MaxVideos = 2, StartedUtc = DateTime.UtcNow });
        await upgraded.SaveChangesAsync();
        (await upgraded.DownloadBatches.AsNoTracking().SingleAsync()).Id.Should().Be(id);
    }

    [Fact]
    public async Task DeletedVideos_UpgradeAddsTheTable()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var old = Open())
            await old.Database.ExecuteSqlRawAsync("DROP TABLE DeletedVideos;");

        await new DatabaseService(_path).InitializeAsync();
        await using var upgraded = Open();
        upgraded.DeletedVideos.Add(new DeletedVideo { Key = "dQw4w9WgXcQ", DeletedAt = DateTime.UtcNow });
        await upgraded.SaveChangesAsync();
        (await upgraded.DeletedVideos.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task CustomDownloadLeftOuts_UpgradeAddsTheTable_AndAVideosMarksGoWithIt()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var old = Open())
        {
            old.Videos.Add(new Video { Url = "https://example.com/1", Title = "Kept" });
            await old.SaveChangesAsync();
            await old.Database.ExecuteSqlRawAsync("DROP TABLE CustomDownloadLeftOuts;");
        }

        await new DatabaseService(_path).InitializeAsync();
        await using var upgraded = Open();
        var video = await upgraded.Videos.SingleAsync();
        upgraded.CustomDownloadLeftOuts.Add(new CustomDownloadLeftOut { CustomDownloadId = "set", VideoId = video.Id, Filters = "Only", LeftOutAt = DateTime.UtcNow });
        await upgraded.SaveChangesAsync();
        await upgraded.Videos.Where(v => v.Id == video.Id).ExecuteDeleteAsync();
        (await upgraded.CustomDownloadLeftOuts.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ScheduleCustomDownload_UpgradeKeepsExistingSchedules()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var old = Open())
        {
            old.ScheduledDownloads.Add(new ScheduledDownload { Name = "Nightly", Mode = ScheduleMode.CheckOnly, NextRunTime = DateTime.UtcNow });
            await old.SaveChangesAsync();
            await old.Database.ExecuteSqlRawAsync("ALTER TABLE ScheduledDownloads DROP COLUMN CustomDownloadId;");
        }

        await new DatabaseService(_path).InitializeAsync();
        await using var upgraded = Open();
        var schedule = await upgraded.ScheduledDownloads.SingleAsync();
        schedule.Mode.Should().Be(ScheduleMode.CheckOnly);
        schedule.CustomDownloadId.Should().BeNull();
    }

    [Fact]
    public async Task LibrarySwitches_UpgradeKeepsExistingVideosAndFoldersEnabled()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var old = Open())
        {
            old.Channels.Add(new Channel { Name = "Existing channel", Url = "https://example.org/channel" });
            old.Videos.Add(new Video { Title = "Existing video", Url = "https://example.org/video", Folder = new Folder { Name = "Existing folder" } });
            await old.SaveChangesAsync();
            await old.Database.ExecuteSqlRawAsync("""
                DROP INDEX IF EXISTS IX_Videos_Pending;
                ALTER TABLE Videos DROP COLUMN DontCheck;
                ALTER TABLE Videos DROP COLUMN DontDownload;
                ALTER TABLE Folders DROP COLUMN DontCheck;
                ALTER TABLE Folders DROP COLUMN DontDownload;
                ALTER TABLE Videos DROP COLUMN AlwaysSimulate;
                ALTER TABLE Folders DROP COLUMN AlwaysSimulate;
                ALTER TABLE Channels DROP COLUMN AlwaysSimulate;
                ALTER TABLE Playlists DROP COLUMN AlwaysSimulate;
                ALTER TABLE Videos DROP COLUMN TemporaryEntry;
                ALTER TABLE Videos DROP COLUMN FileAddedAt;
                ALTER TABLE Videos DROP COLUMN UploadDateFromFile;
                ALTER TABLE Videos DROP COLUMN TartubeMarksAt;
                ALTER TABLE Videos DROP COLUMN MarkedNotDownloadedAt;
                DROP INDEX IF EXISTS IX_Videos_OtherTitle;
                ALTER TABLE Videos DROP COLUMN OtherTitle;
                ALTER TABLE Folders DROP COLUMN DontAddVideos;
                ALTER TABLE Channels DROP COLUMN DontAddVideos;
                ALTER TABLE Playlists DROP COLUMN DontAddVideos;
                ALTER TABLE DownloadQueue DROP COLUMN UnlistedChannelId;
                ALTER TABLE DownloadQueue DROP COLUMN UnlistedPlaylistId;
                ALTER TABLE DownloadQueue DROP COLUMN UnlistedPosition;
                DROP TABLE UnlistedDownloads;
                DROP TABLE UnlistedLeftOuts;
                """);
        }

        await new DatabaseService(_path).InitializeAsync();
        await using var upgraded = Open();
        var video = await upgraded.Videos.Include(v => v.Folder).SingleAsync();
        video.DontCheck.Should().BeFalse();
        video.DontDownload.Should().BeFalse();
        video.Folder!.DontCheck.Should().BeFalse();
        video.Folder.DontDownload.Should().BeFalse();
        video.AlwaysSimulate.Should().BeFalse();
        video.TemporaryEntry.Should().Be(TemporaryEntry.None);
        video.UploadDateFromFile.Should().BeFalse();
        video.OtherTitle.Should().BeNull();
        (video.FileAddedAt, video.TartubeMarksAt, video.MarkedNotDownloadedAt).Should().Be((null, null, null));
        video.Folder.AlwaysSimulate.Should().BeFalse();
        var channel = await upgraded.Channels.SingleAsync();
        channel.AlwaysSimulate.Should().BeFalse();
        channel.DontAddVideos.Should().BeFalse();
        video.Folder.DontAddVideos.Should().BeFalse();
        (await upgraded.Playlists.CountAsync(p => p.DontAddVideos)).Should().Be(0);
        (await upgraded.DownloadQueue.CountAsync(q => q.UnlistedChannelId != null || q.UnlistedPlaylistId != null || q.UnlistedPosition != 0)).Should().Be(0);
        upgraded.UnlistedDownloads.Add(new UnlistedDownload { Url = "https://example.org/video", Channel = channel });
        upgraded.UnlistedLeftOuts.Add(new UnlistedLeftOut { CustomDownloadId = "set", Url = "https://example.org/video", Filters = "Only", LeftOutAt = DateTime.UtcNow });
        await upgraded.SaveChangesAsync();
    }

    [Fact]
    public async Task ClassicDownload_UpgradesOldQueueAndProfilesWithoutChangingDefaults()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var db = Open())
        {
            db.DownloadProfiles.Add(new DownloadProfile { Name = "Old" });
            db.DownloadQueue.Add(new DownloadQueueItem { Url = "https://example.org/old", QueueId = Guid.NewGuid() });
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync("""
                DELETE FROM __EFMigrationsHistory WHERE MigrationId = '20261211000000_AddClassicDownloads';
                ALTER TABLE DownloadQueue DROP COLUMN SkipLibrary;
                ALTER TABLE DownloadQueue DROP COLUMN SaveFolder;
                ALTER TABLE DownloadQueue DROP COLUMN OutputFilePath;
                ALTER TABLE DownloadProfiles DROP COLUMN ExternalDownloader;
                ALTER TABLE DownloadProfiles DROP COLUMN ExternalDownloaderArgs;
                ALTER TABLE DownloadProfiles DROP COLUMN Aria2Path;
                ALTER TABLE DownloadProfiles DROP COLUMN StreamlinkPath;
                ALTER TABLE DownloadProfiles DROP COLUMN ThumbnailPlacement;
                ALTER TABLE DownloadProfiles DROP COLUMN DescriptionPlacement;
                ALTER TABLE DownloadProfiles DROP COLUMN InfoJsonPlacement;
                ALTER TABLE DownloadProfiles DROP COLUMN SubtitlePlacement;
                """);
        }
        await new DatabaseService(_path).InitializeAsync();
        await using var upgraded = Open();
        var row = await upgraded.DownloadQueue.SingleAsync();
        row.SkipLibrary.Should().BeFalse();
        row.OutputFilePath.Should().BeNull();
        row.SaveFolder.Should().BeNull();
        var profile = await upgraded.DownloadProfiles.SingleAsync(p => p.Name == "Old");
        profile.ExternalDownloader.Should().BeNull();
        profile.ExternalDownloaderArgs.Should().BeNull();
        profile.ThumbnailPlacement.Should().BeNull();
        profile.SubtitlePlacement.Should().BeNull();
    }

    [Fact]
    public async Task NewDatabase_ShouldHaveEveryTableAndColumnOfTheModel()
    {
        await new DatabaseService(_path).InitializeAsync();

        await using var context = Open();
        foreach (var entity in context.Model.GetEntityTypes().Where(e => e.GetTableName() != null))
        {
            var columns = string.Join(", ", entity.GetProperties().Select(p => $"\"{p.GetColumnName()}\""));
            var sql = $"SELECT {columns} FROM \"{entity.GetTableName()}\" LIMIT 1";
            var read = () => context.Database.ExecuteSqlRawAsync(sql);
            await read.Should().NotThrowAsync(entity.DisplayName());
        }
    }

    [Fact]
    public async Task NewDatabase_ShouldStoreAndReturnAVideo()
    {
        await new DatabaseService(_path).InitializeAsync();

        await using (var context = Open())
        {
            context.Videos.Add(new Video
            {
                Url = "https://example.com/new",
                Title = "New",
                Status = DownloadStatus.Queued,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        await using var other = Open();
        (await other.Videos.Include(v => v.Tags).SingleAsync()).Title.Should().Be("New");
    }

    [Fact]
    public async Task ExistingDatabase_ShouldKeepItsDataAndAcceptASecondRepair()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var context = Open())
        {
            context.Channels.Add(new Channel { Url = "https://example.com/c", Name = "Kept", CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE Channels DROP COLUMN ThumbnailFilePath");
        }

        await new DatabaseService(_path).InitializeAsync();
        await new DatabaseService(_path).InitializeAsync();

        await using var other = Open();
        var channel = await other.Channels.SingleAsync();
        channel.Name.Should().Be("Kept");
        channel.ThumbnailFilePath.Should().BeNull();
    }

    [Fact]
    public async Task OldProfiles_ShouldFollowSettingsForSubtitlesAndSponsorBlockAfterTheRepair()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var context = Open())
        {
            context.DownloadProfiles.Add(new DownloadProfile { Name = "Old profile", VideoQuality = "720", SubtitleLanguages = "fr" });
            await context.SaveChangesAsync();
            await context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE DownloadProfiles DROP COLUMN SubtitleMode; ALTER TABLE DownloadProfiles DROP COLUMN SubtitleFormat; ALTER TABLE DownloadProfiles DROP COLUMN SponsorBlockMode");
        }

        await new DatabaseService(_path).InitializeAsync();

        await using var other = Open();
        var profile = await other.DownloadProfiles.SingleAsync(p => p.Name == "Old profile");
        profile.SubtitleMode.Should().Be(ProfileSubtitleMode.Settings);
        profile.SubtitleFormat.Should().BeNull();
        profile.SponsorBlockMode.Should().BeNull();
        profile.SubtitleLanguages.Should().Be("fr");

        profile.SubtitleMode = ProfileSubtitleMode.Custom;
        profile.SubtitleFormat = SubtitleFormat.VTT;
        profile.SponsorBlockMode = SponsorBlockMode.Remove;
        await other.SaveChangesAsync();
        await using var third = Open();
        var saved = await third.DownloadProfiles.SingleAsync(p => p.Name == "Old profile");
        saved.SubtitleFormat.Should().Be(SubtitleFormat.VTT);
        saved.SponsorBlockMode.Should().Be(SponsorBlockMode.Remove);
    }

    [Fact]
    public async Task OldProfiles_ShouldKeepWholeVideosAfterTheChapterColumnsAreAdded()
    {
        await new DatabaseService(_path).InitializeAsync();
        await using (var context = Open())
        {
            context.DownloadProfiles.Add(new DownloadProfile { Name = "Old chapters", VideoQuality = "720" });
            await context.SaveChangesAsync();
            await context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE DownloadProfiles DROP COLUMN SplitChapters; ALTER TABLE DownloadProfiles DROP COLUMN RemoveChapters");
        }

        await new DatabaseService(_path).InitializeAsync();

        await using var other = Open();
        var profile = await other.DownloadProfiles.SingleAsync(p => p.Name == "Old chapters");
        profile.SplitChapters.Should().BeFalse();
        profile.RemoveChapters.Should().BeNull();

        profile.SplitChapters = true;
        profile.RemoveChapters = "(?i)intro";
        await other.SaveChangesAsync();
        await using var third = Open();
        var saved = await third.DownloadProfiles.SingleAsync(p => p.Name == "Old chapters");
        saved.SplitChapters.Should().BeTrue();
        saved.RemoveChapters.Should().Be("(?i)intro");
    }

    [Fact]
    public async Task FindMissingParts_ShouldListWhatWouldBeAddedWithoutAddingIt()
    {
        await new DatabaseService(_path).InitializeAsync();
        SqliteConnection.ClearAllPools();
        await using (var connection = new SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var drop = connection.CreateCommand();
            drop.CommandText = "ALTER TABLE Channels DROP COLUMN DownloadFolder; DROP TABLE VpnServers;";
            await drop.ExecuteNonQueryAsync();
        }

        await using (var connection = new SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            await connection.OpenAsync();
            using var model = MakeItOfflineDbContext.CreateModelOnly();

            var parts = await SchemaRepair.FindMissingPartsAsync(model, connection);

            parts.Select(p => p.Description).Should().Contain("column Channels.DownloadFolder");
            parts.Should().Contain(p => p.Table == "VpnServers" && p.Sql.StartsWith("CREATE TABLE"));
            parts.Should().NotContain(p => p.Table == "VpnServers" && p.Sql.StartsWith("ALTER TABLE"),
                "a new table comes with its columns");
            (await SchemaRepair.FindMissingPartsAsync(model, connection)).Should().HaveCount(parts.Count, "nothing was added");
        }

        await new DatabaseService(_path).InitializeAsync();
        SqliteConnection.ClearAllPools();
        await using (var connection = new SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            await connection.OpenAsync();
            using var model = MakeItOfflineDbContext.CreateModelOnly();
            (await SchemaRepair.FindMissingPartsAsync(model, connection)).Should().BeEmpty("the repair added them");
        }
    }
}
