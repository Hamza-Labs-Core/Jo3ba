using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.Services;

[Collection(SqlitePoolCollection.Name)]
public sealed class MarkDownloadedTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"mio-mark-dl-{Guid.NewGuid():N}");
    private readonly IDbContextFactory<MakeItOfflineDbContext> _factory;

    public MarkDownloadedTests()
    {
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "library.db");
        _factory = new TestDbContextFactory($"Data Source={dbPath}");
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
    public async Task SetDownloadedAsync_TogglesStatusAndTimestampsWithoutTouchingFiles()
    {
        int queuedId;
        int failedId;
        int alreadyCompleteId;

        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            var queued = new Video { Title = "Queued", Url = "https://example.com/1", Status = DownloadStatus.Queued };
            var failed = new Video
            {
                Title = "Failed",
                Url = "https://example.com/2",
                Status = DownloadStatus.Failed,
                ErrorMessage = "HTTP 403"
            };
            var complete = new Video
            {
                Title = "Already Complete",
                Url = "https://example.com/3",
                Status = DownloadStatus.Complete,
                DownloadedAt = DateTime.UtcNow.AddDays(-2)
            };
            ctx.Videos.AddRange(queued, failed, complete);
            await ctx.SaveChangesAsync();
            queuedId = queued.Id;
            failedId = failed.Id;
            alreadyCompleteId = complete.Id;
        }

        var service = new VideoStateService(_factory);

        var marked = await service.SetDownloadedAsync([queuedId, failedId, alreadyCompleteId], downloaded: true);
        marked.Should().Be(2);

        await using (var verify = await _factory.CreateDbContextAsync())
        {
            var videos = await verify.Videos.OrderBy(v => v.Id).ToListAsync();
            videos.Should().OnlyContain(v => v.Status == DownloadStatus.Complete && v.IsDownloaded);
            videos.Single(v => v.Id == queuedId).DownloadedAt.Should().NotBeNull();
            videos.Single(v => v.Id == failedId).ErrorMessage.Should().BeNull();
        }

        var unmarked = await service.SetDownloadedAsync([queuedId], downloaded: false);
        unmarked.Should().Be(1);

        await using (var verify2 = await _factory.CreateDbContextAsync())
        {
            var v1 = await verify2.Videos.SingleAsync(v => v.Id == queuedId);
            v1.Status.Should().Be(DownloadStatus.Queued);
            v1.IsDownloaded.Should().BeFalse();
            v1.DownloadedAt.Should().BeNull();
        }
    }

    [Fact]
    public async Task MarkChannelDownloadedAsync_MarksOnlyTargetChannelsUndownloadedVideos()
    {
        int channelAId;
        int channelBId;

        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            var channelA = new Channel { Name = "Channel A", Url = "https://example.com/@a" };
            var channelB = new Channel { Name = "Channel B", Url = "https://example.com/@b" };
            ctx.Channels.AddRange(channelA, channelB);
            await ctx.SaveChangesAsync();
            channelAId = channelA.Id;
            channelBId = channelB.Id;

            ctx.Videos.AddRange(
                new Video { Title = "A1", Url = "https://example.com/a1", ChannelId = channelAId, Status = DownloadStatus.Queued },
                new Video { Title = "A2", Url = "https://example.com/a2", ChannelId = channelAId, Status = DownloadStatus.Failed, ErrorMessage = "timeout" },
                new Video { Title = "A3", Url = "https://example.com/a3", ChannelId = channelAId, Status = DownloadStatus.Complete, DownloadedAt = DateTime.UtcNow.AddDays(-1) },
                new Video { Title = "B1", Url = "https://example.com/b1", ChannelId = channelBId, Status = DownloadStatus.Queued });
            await ctx.SaveChangesAsync();
        }

        var service = new VideoStateService(_factory);
        var changed = await service.MarkChannelDownloadedAsync(channelAId);
        changed.Should().Be(2);

        await using var verify = await _factory.CreateDbContextAsync();
        var aVideos = await verify.Videos.Where(v => v.ChannelId == channelAId).ToListAsync();
        aVideos.Should().OnlyContain(v => v.Status == DownloadStatus.Complete && v.ErrorMessage == null);

        var bVideo = await verify.Videos.SingleAsync(v => v.ChannelId == channelBId);
        bVideo.Status.Should().Be(DownloadStatus.Queued);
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
