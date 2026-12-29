using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels.Settings;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

[Collection(SqlitePoolCollection.Name)]
public sealed class DatabaseMaintenanceServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"mio-db-maint-{Guid.NewGuid():N}");
    private readonly string _dbPath;
    private readonly IDbContextFactory<MakeItOfflineDbContext> _factory;

    public DatabaseMaintenanceServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "library.db");
        _factory = new TestDbContextFactory($"Data Source={_dbPath}");
        using var ctx = _factory.CreateDbContext();
        ctx.Database.EnsureCreated();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task CheckIntegrityAsync_OnHealthyDatabase_ReturnsHealthyWithZeroIssues()
    {
        var service = new DatabaseMaintenanceService(_factory, LoggerService.ForContext<DatabaseMaintenanceServiceTests>());

        var report = await service.CheckIntegrityAsync();

        report.IsHealthy.Should().BeTrue();
        report.IntegrityMessages.Should().ContainSingle().Which.Should().Be("ok");
        report.ForeignKeyIssues.Should().Be(0);
        report.OrphanedLinks.Should().Be(0);
        report.DatabaseBytes.Should().BeGreaterThan(0);
        report.ElapsedMilliseconds.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task CheckAndTidy_DetectsAndCleansOrphanedLinksAndDanglingReferences()
    {
        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            var video = new Video
            {
                Title = "Sample Video",
                Url = "https://example.com/watch?v=vid001"
            };
            ctx.Videos.Add(video);
            await ctx.SaveChangesAsync();

            // Inject dangling ChannelId/FolderId and orphaned join rows with foreign keys disabled
            await ctx.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;");
            await ctx.Database.ExecuteSqlRawAsync("UPDATE Videos SET ChannelId = 9999, FolderId = 8888 WHERE Id = {0};", video.Id);
            await ctx.Database.ExecuteSqlRawAsync(
                "INSERT INTO PlaylistVideos (PlaylistId, VideoId, Position, AddedAt) VALUES (7777, {0}, 0, '2026-01-01');",
                video.Id);
            await ctx.Database.ExecuteSqlRawAsync(
                "INSERT INTO VideoTag (TagId, VideoId) VALUES (6666, {0});",
                video.Id);
            await ctx.Database.ExecuteSqlRawAsync(
                "INSERT INTO CollectionVideo (CollectionId, VideoId) VALUES (5555, {0});",
                video.Id);
            await ctx.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;");
        }

        var service = new DatabaseMaintenanceService(_factory, LoggerService.ForContext<DatabaseMaintenanceServiceTests>());

        var before = await service.CheckIntegrityAsync();
        before.IsHealthy.Should().BeFalse();
        before.OrphanedLinks.Should().Be(5);
        before.ForeignKeyIssues.Should().BeGreaterThan(0);

        var tidy = await service.TidyAndVacuumAsync();
        tidy.OrphanedRowsRemoved.Should().Be(5);
        tidy.BytesAfter.Should().BeGreaterThan(0);

        var after = await service.CheckIntegrityAsync();
        after.IsHealthy.Should().BeTrue();
        after.OrphanedLinks.Should().Be(0);
        after.ForeignKeyIssues.Should().Be(0);
        after.ReclaimableBytes.Should().Be(0);

        await using var verify = await _factory.CreateDbContextAsync();
        var reloaded = await verify.Videos.SingleAsync(v => v.Url == "https://example.com/watch?v=vid001");
        reloaded.ChannelId.Should().BeNull();
        reloaded.FolderId.Should().BeNull();
    }

    [Fact]
    public async Task Tidy_RepairsEveryBrokenReferenceTheCheckReports()
    {
        int videoId;
        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            var video = new Video { Title = "Talk", Url = "https://example.com/watch?v=vid002" };
            ctx.Videos.Add(video);
            ctx.Playlists.Add(new Playlist { Name = "Talks", Url = "https://example.com/list", DownloadFolder = "x" });
            ctx.Folders.Add(new Folder { Name = "Physics" });
            ctx.ScheduledDownloads.Add(new ScheduledDownload { Name = "Nightly", Targets = [new ScheduledDownloadTarget { Playlist = ctx.Playlists.Local.Single() }] });
            await ctx.SaveChangesAsync();
            videoId = video.Id;
            await ctx.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;");
            await ctx.Database.ExecuteSqlRawAsync("UPDATE Playlists SET ChannelId = 9999;");
            await ctx.Database.ExecuteSqlRawAsync("UPDATE Folders SET ParentFolderId = 9999;");
            await ctx.Database.ExecuteSqlRawAsync("UPDATE ScheduledDownloadTargets SET PlaylistId = 9999;");
            await ctx.Database.ExecuteSqlRawAsync(
                "INSERT INTO VideoCommentTexts (VideoId, Text, CommentCount, IndexedAt) VALUES (9999, 'x', 1, '2026-01-01');");
            await ctx.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = ON;");
        }

        var service = new DatabaseMaintenanceService(_factory, LoggerService.ForContext<DatabaseMaintenanceServiceTests>());
        (await service.CheckIntegrityAsync()).ForeignKeyIssues.Should().Be(4);

        await service.TidyAndVacuumAsync();

        (await service.CheckIntegrityAsync()).IsHealthy.Should().BeTrue();
        await using var after = await _factory.CreateDbContextAsync();
        (await after.Playlists.SingleAsync()).ChannelId.Should().BeNull("the playlist stays");
        (await after.Folders.SingleAsync()).ParentFolderId.Should().BeNull("the folder stays, at the top");
        (await after.VideoCommentTexts.CountAsync()).Should().Be(0, "a row that needs its video goes with it");
        (await after.ScheduledDownloadTargets.CountAsync()).Should().Be(0, "removing a playlist takes it out of its schedules");
        (await after.ScheduledDownloads.CountAsync()).Should().Be(1);
        (await after.Videos.SingleAsync()).Id.Should().Be(videoId);
    }

    [Fact]
    public async Task TidyAndVacuumAsync_ReclaimsFreedPagesAfterBulkDeletion()
    {
        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            var payload = new string('x', 4096);
            for (var i = 0; i < 60; i++)
            {
                ctx.Videos.Add(new Video
                {
                    Title = $"Bulk Video {i}",
                    Url = $"https://example.com/v/{i}",
                    Description = payload
                });
            }

            await ctx.SaveChangesAsync();
            ctx.Videos.RemoveRange(ctx.Videos);
            await ctx.SaveChangesAsync();
        }

        var service = new DatabaseMaintenanceService(_factory, LoggerService.ForContext<DatabaseMaintenanceServiceTests>());
        var before = await service.CheckIntegrityAsync();
        before.ReclaimableBytes.Should().BeGreaterThan(0);

        var tidy = await service.TidyAndVacuumAsync();
        tidy.BytesAfter.Should().BeLessThan(tidy.BytesBefore);
        tidy.BytesReclaimed.Should().BeGreaterThan(0);

        var after = await service.CheckIntegrityAsync();
        after.ReclaimableBytes.Should().Be(0);
    }

    [Fact]
    public async Task ViewModel_CheckAndTidy_UpdatesStatusAndHandlesErrors()
    {
        var vm = new DatabaseMaintenanceViewModel(
            check: () => Task.FromResult(new DatabaseIntegrityReport(
                IsHealthy: true,
                IntegrityMessages: ["ok"],
                ForeignKeyIssues: 0,
                OrphanedLinks: 0,
                DatabaseBytes: 2 * 1024 * 1024,
                ReclaimableBytes: 0,
                ElapsedMilliseconds: 12)),
            tidy: () => Task.FromResult(new DatabaseTidyResult(
                OrphanedRowsRemoved: 3,
                BytesBefore: 4 * 1024 * 1024,
                BytesAfter: 2 * 1024 * 1024,
                BytesReclaimed: 2 * 1024 * 1024,
                ElapsedMilliseconds: 45)));

        await vm.CheckDatabaseCommand.ExecuteAsync(null);
        vm.IsError.Should().BeFalse();
        vm.StatusText.Should().Contain("healthy").And.Contain("12 ms");

        await vm.TidyDatabaseCommand.ExecuteAsync(null);
        vm.IsError.Should().BeFalse();
        vm.StatusText.Should().Contain("3").And.Contain("reclaimed").And.Contain("45 ms");

        var failingVm = new DatabaseMaintenanceViewModel(
            check: () => Task.FromException<DatabaseIntegrityReport>(new IOException("database is locked")),
            tidy: () => Task.FromException<DatabaseTidyResult>(new IOException("disk full")));

        await failingVm.CheckDatabaseCommand.ExecuteAsync(null);
        failingVm.IsError.Should().BeTrue();
        failingVm.StatusText.Should().Contain("database is locked");

        await failingVm.TidyDatabaseCommand.ExecuteAsync(null);
        failingVm.IsError.Should().BeTrue();
        failingVm.StatusText.Should().Contain("disk full");
    }

    [Theory]
    [InlineData(0, "Checks leave out no deleted videos.")]
    [InlineData(3, "The next check can find the deleted videos again: 3.")]
    public async Task ViewModel_FindDeletedAgain_SaysHowMany(int count, string expected)
    {
        var vm = new DatabaseMaintenanceViewModel(null!, null!, forgetDeleted: () => Task.FromResult(count));

        await vm.FindDeletedAgainCommand.ExecuteAsync(null);

        vm.StatusText.Should().Be(expected);
        vm.IsError.Should().BeFalse();
        vm.IsBusy.Should().BeFalse();
    }

    private sealed class TestDbContextFactory(string connectionString) : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
                .UseSqlite(connectionString)
                .Options;
            return new MakeItOfflineDbContext(options);
        }
    }
}
