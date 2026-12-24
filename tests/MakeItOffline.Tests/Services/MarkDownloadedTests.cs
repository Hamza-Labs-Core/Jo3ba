using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;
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
    public async Task MarkAllAsync_MarksOnlyTargetChannelsUndownloadedVideos()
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
        var changed = await service.MarkAllAsync(new LibraryFilter { ChannelId = channelAId }, VideoMark.Downloaded, true);
        changed.Should().Be(2);

        await using var verify = await _factory.CreateDbContextAsync();
        var aVideos = await verify.Videos.Where(v => v.ChannelId == channelAId).ToListAsync();
        aVideos.Should().OnlyContain(v => v.Status == DownloadStatus.Complete && v.ErrorMessage == null);

        var bVideo = await verify.Videos.SingleAsync(v => v.ChannelId == channelBId);
        bVideo.Status.Should().Be(DownloadStatus.Queued);
    }

    [Fact]
    public async Task MarkAllAsync_ShouldMarkAPlaylistsVideosEitherWay_AndLeaveOthers()
    {
        int playlistId;
        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            var playlist = new Playlist { Name = "Lectures", Url = "https://example.com/playlist?list=PL1" };
            var inside = new Video { Title = "In", Url = "https://example.com/in", Status = DownloadStatus.Queued };
            var done = new Video { Title = "Done", Url = "https://example.com/done", Status = DownloadStatus.Complete, DownloadedAt = DateTime.UtcNow };
            var running = new Video { Title = "Running", Url = "https://example.com/running", Status = DownloadStatus.Downloading };
            var outside = new Video { Title = "Out", Url = "https://example.com/out", Status = DownloadStatus.Queued };
            ctx.AddRange(playlist, inside, done, running, outside);
            ctx.Set<PlaylistVideo>().AddRange(
                new PlaylistVideo { Playlist = playlist, Video = inside, Position = 1 },
                new PlaylistVideo { Playlist = playlist, Video = done, Position = 2 },
                new PlaylistVideo { Playlist = playlist, Video = running, Position = 3 });
            await ctx.SaveChangesAsync();
            playlistId = playlist.Id;
        }

        var service = new VideoStateService(_factory);

        (await service.MarkAllAsync(new LibraryFilter { PlaylistId = playlistId }, VideoMark.Downloaded, true)).Should().Be(1, "a running download keeps its state");
        await using (var verify = await _factory.CreateDbContextAsync())
        {
            (await verify.Videos.SingleAsync(v => v.Title == "In")).Status.Should().Be(DownloadStatus.Complete);
            (await verify.Videos.SingleAsync(v => v.Title == "Running")).Status.Should().Be(DownloadStatus.Downloading);
            (await verify.Videos.SingleAsync(v => v.Title == "Out")).Status.Should().Be(DownloadStatus.Queued);
        }

        (await service.MarkAllAsync(new LibraryFilter { PlaylistId = playlistId }, VideoMark.Downloaded, false)).Should().Be(2);
        await using (var verify = await _factory.CreateDbContextAsync())
        {
            var inPlaylist = await verify.Videos.Where(v => v.Title == "In" || v.Title == "Done").ToListAsync();
            inPlaylist.Should().OnlyContain(v => v.Status == DownloadStatus.Queued && v.DownloadedAt == null);
        }
    }

    [Fact]
    public async Task MarkAllAsync_NotDownloaded_ShouldOnlyTouchTheChannelsDownloadedVideos()
    {
        int channelId;
        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            var channel = new Channel { Name = "Channel", Url = "https://example.com/@c" };
            var other = new Channel { Name = "Other", Url = "https://example.com/@o" };
            ctx.Channels.AddRange(channel, other);
            await ctx.SaveChangesAsync();
            channelId = channel.Id;
            ctx.Videos.AddRange(
                new Video { Title = "C1", Url = "https://example.com/c1", ChannelId = channel.Id, Status = DownloadStatus.Complete, FilePath = "C:/v/c1.mp4" },
                new Video { Title = "C2", Url = "https://example.com/c2", ChannelId = channel.Id, Status = DownloadStatus.Failed },
                new Video { Title = "O1", Url = "https://example.com/o1", ChannelId = other.Id, Status = DownloadStatus.Complete });
            await ctx.SaveChangesAsync();
        }

        var changed = await new VideoStateService(_factory).MarkAllAsync(new LibraryFilter { ChannelId = channelId }, VideoMark.Downloaded, false);

        changed.Should().Be(1);
        await using var check = await _factory.CreateDbContextAsync();
        var c1 = await check.Videos.SingleAsync(v => v.Title == "C1");
        c1.Status.Should().Be(DownloadStatus.Queued);
        c1.FilePath.Should().BeNull("a video with a file is not offered for download");
        c1.UnlinkedFilePath.Should().Be("C:/v/c1.mp4", "the file stays on disk and is found again");
        (await check.Videos.SingleAsync(v => v.Title == "C2")).Status.Should().Be(DownloadStatus.Failed);
        (await check.Videos.SingleAsync(v => v.Title == "O1")).Status.Should().Be(DownloadStatus.Complete);
    }

    [Fact]
    public async Task MarkedNotDownloaded_ShouldBeDownloadableAgain_AndFindItsFileWhenMarkedDownloaded()
    {
        var file = Path.Combine(_tempDir, "kept.mp4");
        await File.WriteAllTextAsync(file, "video");
        int id;
        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            var channel = new Channel { Name = "C", Url = "https://example.com/@c", IsSubscribed = true };
            var video = new Video
            {
                Title = "Kept",
                Url = "https://www.youtube.com/watch?v=abcdefghijk",
                Channel = channel,
                Status = DownloadStatus.Complete,
                DownloadedAt = DateTime.UtcNow,
                FilePath = file,
                IsNew = true,
                IsArchived = true,
                IsMissing = true,
                MissingReason = "gone online"
            };
            ctx.Add(video);
            await ctx.SaveChangesAsync();
            id = video.Id;
        }

        var service = new VideoStateService(_factory);
        var repository = new MakeItOffline.Avalonia.Data.Repositories.VideoRepository(_factory);
        (await repository.GetSystemViewCountsAsync()).NotDownloaded.Should().Be(0);

        (await service.SetDownloadedAsync([id], downloaded: false)).Should().Be(1);

        (await repository.GetSystemViewCountsAsync()).NotDownloaded.Should().Be(1);
        (await repository.GetPendingCountsAsync(playlists: false)).Values.Should().Equal(1);
        File.Exists(file).Should().BeTrue();
        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            var video = await ctx.Videos.SingleAsync();
            video.ShowDownloadAction.Should().BeTrue();
            (video.IsNew, video.IsArchived, video.IsMissing).Should().Be((false, false, false), "as in Tartube");
            LibraryVideoRemover.FilesOf(video, null).Files.Should().Contain(file, "removing the video with its files still finds it");
        }

        (await service.SetDownloadedAsync([id], downloaded: true)).Should().Be(1);
        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            var video = await ctx.Videos.SingleAsync();
            (video.FilePath, video.UnlinkedFilePath).Should().Be((file, null));
            video.Status.Should().Be(DownloadStatus.Complete);
        }
    }

    [Fact]
    public async Task AVideoAnEarlierVersionMarked_CanBeMarkedAgain_AndARemovedFileIsNotRemembered()
    {
        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            ctx.Videos.AddRange(
                new Video { Title = "Old mark", Url = "https://example.com/1", Status = DownloadStatus.Queued, FilePath = "C:/v/1.mp4" },
                new Video { Title = "Running", Url = "https://example.com/2", Status = DownloadStatus.Downloading, FilePath = "C:/v/2.mp4" },
                new Video { Title = "Removed", Url = "https://example.com/3", Status = DownloadStatus.Complete, FilePath = "C:/v/3.mp4", FileRemovedAt = DateTime.UtcNow });
            await ctx.SaveChangesAsync();
        }

        (await new VideoStateService(_factory).SetDownloadedAsync([1, 2, 3], downloaded: false)).Should().Be(2);

        await using var check = await _factory.CreateDbContextAsync();
        var videos = await check.Videos.ToDictionaryAsync(v => v.Title);
        videos["Old mark"].FilePath.Should().BeNull();
        videos["Old mark"].UnlinkedFilePath.Should().Be("C:/v/1.mp4");
        videos["Running"].FilePath.Should().Be("C:/v/2.mp4");
        (videos["Removed"].FilePath, videos["Removed"].UnlinkedFilePath, videos["Removed"].FileRemovedAt).Should().Be((null, null, null));
    }

    [Fact]
    public async Task AScan_ShouldLinkTheFileAgain_AsTartubesRefreshDoes()
    {
        var file = Path.Combine(_tempDir, "Kept [abcdefghijk].mp4");
        await File.WriteAllTextAsync(file, "video");
        await using (var ctx = await _factory.CreateDbContextAsync())
        {
            ctx.Videos.Add(new Video { Title = "Kept", Url = "https://www.youtube.com/watch?v=abcdefghijk", Status = DownloadStatus.Queued, UnlinkedFilePath = file });
            await ctx.SaveChangesAsync();
            (await new FileScannerService(ctx).ScanAndMatchFilesAsync(_tempDir)).MatchedVideos.Should().Be(1);
        }

        await using var check = await _factory.CreateDbContextAsync();
        var video = await check.Videos.SingleAsync();
        (video.FilePath, video.UnlinkedFilePath, video.Status).Should().Be((file, null, DownloadStatus.Complete));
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
