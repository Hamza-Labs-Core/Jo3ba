using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Services;

public sealed class MissingVideoTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoRepository _repository;
    private readonly VideoStateService _stateService;

    public MissingVideoTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _factory = new TestDbContextFactory(options);
        _repository = new VideoRepository(_factory);
        _stateService = new VideoStateService(_factory);
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task Backfill_RepairsOldFailuresAndPlaceholdersOnceAndKeepsOtherFailuresPending()
    {
        await using var context = _factory.CreateDbContext();
        var channel = new Channel { Name = "Lessons", Url = "lessons", IsSubscribed = true };
        context.Videos.AddRange(
            new Video { Channel = channel, Title = "Removed", Url = "gone", Status = DownloadStatus.Failed, ErrorMessage = "[VideoUnavailable] Removed" },
            new Video { Channel = channel, Title = "[Deleted video]", Url = "deleted" },
            new Video { Channel = channel, Title = "[Private video]", Url = "private" },
            new Video { Channel = channel, Title = "Temporary", Url = "retry", Status = DownloadStatus.Failed, ErrorMessage = "[NetworkError] Timeout" },
            new Video { Channel = channel, Title = "Login", Url = "login", Status = DownloadStatus.Failed, ErrorMessage = "[AuthRequired] Private video" },
            new Video { Channel = channel, Title = "[Deleted video]", Url = "saved", Status = DownloadStatus.Complete });
        await context.SaveChangesAsync();

        (await VideoRepository.BackfillUnavailableAsync(context)).Should().Be(3);
        (await VideoRepository.BackfillUnavailableAsync(context)).Should().Be(0);

        var missing = await context.Videos.AsNoTracking().Where(v => v.IsMissing).ToListAsync();
        missing.Select(v => v.Url).Should().BeEquivalentTo("gone", "deleted", "private");
        missing.Should().OnlyContain(v => v.MissingDetectedAt != null && v.MissingReason == MissingVideoDetector.UnavailableOnlineReason);
        (await _repository.GetPendingCountsAsync(false))[channel.Id].Should().Be(2);
        (await _repository.GetPendingDownloadsAsync(null, null)).Select(v => v.Url).Should().BeEquivalentTo("retry", "login");
    }

    [Theory]
    [InlineData("ERROR: [youtube] abc: Video unavailable. This video has been removed by the uploader", true)]
    [InlineData("Private video. Sign in if you've been granted access to this video", true)]
    [InlineData("This video is no longer available due to a copyright claim", true)]
    [InlineData("The YouTube account associated with this video has been terminated", true)]
    [InlineData("Network timeout connecting to server", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsUnavailableError_ClassifiesUploaderRemovedErrors(string? error, bool expected)
    {
        MissingVideoDetector.IsUnavailableError(error).Should().Be(expected);
    }

    [Fact]
    public void Audit_DetectsMissingFilesUnavailableErrorsAndRestoredFilesInParallel()
    {
        var existingPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\videos\present.mp4",
            @"C:\videos\restored.mp4"
        };

        var videos = new List<Video>
        {
            new() { Id = 1, Url = "u1", Title = "Present", Status = DownloadStatus.Complete, FilePath = @"C:\videos\present.mp4", CreatedAt = DateTime.UtcNow },
            new() { Id = 2, Url = "u2", Title = "Vanished", Status = DownloadStatus.Complete, FilePath = @"C:\videos\gone.mp4", CreatedAt = DateTime.UtcNow },
            new() { Id = 3, Url = "u3", Title = "AutoDeleted", Status = DownloadStatus.Complete, FilePath = @"C:\videos\auto.mp4", FileRemovedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow },
            new() { Id = 4, Url = "u4", Title = "Restored", Status = DownloadStatus.Complete, FilePath = @"C:\videos\restored.mp4", IsMissing = true, MissingReason = MissingVideoDetector.MissingOnDiskReason, CreatedAt = DateTime.UtcNow },
            new() { Id = 5, Url = "u5", Title = "DeletedOnline", Status = DownloadStatus.Failed, ErrorMessage = "ERROR: Video unavailable", CreatedAt = DateTime.UtcNow },
            new() { Id = 6, Url = "u6", Title = "TransientFailure", Status = DownloadStatus.Failed, ErrorMessage = "HTTP Error 503", CreatedAt = DateTime.UtcNow }
        };

        var audit = MissingVideoDetector.Audit(videos, existingPaths.Contains);

        audit.CheckedLocalFiles.Should().Be(3);
        audit.MissingOnDiskIds.Should().Equal(2);
        audit.UnavailableOnlineIds.Should().Equal(5);
        audit.RestoredOnDiskIds.Should().Equal(4);
    }

    [Fact]
    public async Task ScanMissingVideosAsync_UpdatesDatabaseAndMatchesMissingSystemView()
    {
        await using (var context = _factory.CreateDbContext())
        {
            context.Videos.AddRange(
                new Video { Url = "https://example.com/1", Title = "Present", Status = DownloadStatus.Complete, FilePath = "/keep.mp4", CreatedAt = DateTime.UtcNow },
                new Video { Url = "https://example.com/2", Title = "Gone", Status = DownloadStatus.Complete, FilePath = "/gone.mp4", CreatedAt = DateTime.UtcNow },
                new Video { Url = "https://example.com/3", Title = "RemovedOnline", Status = DownloadStatus.Failed, ErrorMessage = "Private video", CreatedAt = DateTime.UtcNow },
                new Video { Url = "https://example.com/4", Title = "Back", Status = DownloadStatus.Complete, FilePath = "/back.mp4", IsMissing = true, MissingReason = MissingVideoDetector.MissingOnDiskReason, CreatedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        var existing = new HashSet<string>(StringComparer.Ordinal) { "/keep.mp4", "/back.mp4" };
        var audit = await _stateService.ScanMissingVideosAsync(existing.Contains);

        audit.MissingOnDiskIds.Should().HaveCount(1);
        audit.UnavailableOnlineIds.Should().HaveCount(1);
        audit.RestoredOnDiskIds.Should().HaveCount(1);

        var counts = await _repository.GetSystemViewCountsAsync();
        counts.Missing.Should().Be(2);

        var missingFilter = LibraryShowFilter.Apply(new LibraryFilter(), LibraryShow.Missing, DateTime.UtcNow);
        var missingVideos = await _repository.GetPageAsync(missingFilter, VideoSortBy.Title, false, 0, 50);
        missingVideos.Select(v => v.Title).Should().Equal("Gone", "RemovedOnline");
    }

    [Fact]
    public async Task SetMissingAsync_MarksAndClearsMissingVideos()
    {
        int videoId;
        await using (var context = _factory.CreateDbContext())
        {
            var video = new Video { Url = "https://example.com/v", Title = "Manual", Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
            context.Videos.Add(video);
            await context.SaveChangesAsync();
            videoId = video.Id;
        }

        (await _stateService.SetMissingAsync([videoId], true, "Uploader removed")).Should().Be(1);
        (await _repository.GetSystemViewCountsAsync()).Missing.Should().Be(1);

        (await _stateService.SetMissingAsync([videoId], false)).Should().Be(1);
        (await _repository.GetSystemViewCountsAsync()).Missing.Should().Be(0);
    }

    [Fact]
    public async Task LibraryViewModel_ShowsMissingSystemViewAndTogglesMissingMark()
    {
        int videoId;
        await using (var context = _factory.CreateDbContext())
        {
            var video = new Video { Url = "https://example.com/m", Title = "Vanished", Status = DownloadStatus.Complete, IsMissing = true, MissingReason = "File not found on disk", CreatedAt = DateTime.UtcNow };
            context.Videos.Add(video);
            await context.SaveChangesAsync();
            videoId = video.Id;
        }

        var vm = new LibraryViewModel(_repository, _factory, folderRepository: new FolderRepository(_factory), videoStateService: _stateService);
        await Task.Delay(300);
        for (var i = 0; i < 100 && vm.IsLoading; i++)
            await Task.Delay(20);

        vm.SystemViews.Should().Contain(v => v.Show == LibraryShow.Missing && v.Count == 1);

        vm.ShowSystemViewCommand.Execute(LibraryShow.Missing);
        await Task.Delay(200);
        for (var i = 0; i < 100 && vm.IsLoading; i++)
            await Task.Delay(20);

        vm.IsMissingView.Should().BeTrue();
        vm.Videos.Select(v => v.Id).Should().Equal(videoId);

        await vm.ClearMissingCommand.ExecuteAsync(vm.Videos.Single());
        vm.Videos.Should().BeEmpty();
        vm.SystemViewCounts.Missing.Should().Be(0);
    }
}
