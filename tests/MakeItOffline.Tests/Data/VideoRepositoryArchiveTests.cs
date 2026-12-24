using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;

namespace MakeItOffline.Tests.Data;

/// <summary>Archiving videos keeps them: a flag and its date, files never move (issue plan 02, story 11).</summary>
public sealed class VideoRepositoryArchiveTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoRepository _repository;

    public VideoRepositoryArchiveTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _repository = new VideoRepository(_factory);
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task SetArchived_ShouldSetAndClearTheFlagAndItsDateForManyVideos()
    {
        var ids = await SeedAsync(4);

        (await _repository.SetArchivedAsync([ids[0], ids[1], ids[2]], true)).Should().Be(3);
        (await _repository.SetArchivedAsync([ids[0]], true)).Should().Be(0, "it is archived already");

        await using (var context = _factory.CreateDbContext())
        {
            var videos = await context.Videos.OrderBy(v => v.Id).ToListAsync();
            videos.Take(3).Should().OnlyContain(v => v.IsArchived && v.ArchivedAt != null);
            videos[3].IsArchived.Should().BeFalse();
            videos.Should().OnlyContain(v => v.FilePath == $"C:/videos/{v.Title}.mp4", "files do not move");
        }

        (await _repository.SetArchivedAsync([ids[1], ids[2]], false)).Should().Be(2);
        await using (var context = _factory.CreateDbContext())
        {
            var videos = await context.Videos.OrderBy(v => v.Id).ToListAsync();
            videos[0].IsArchived.Should().BeTrue();
            videos.Skip(1).Should().OnlyContain(v => !v.IsArchived && v.ArchivedAt == null);
        }
    }

    [Fact]
    public async Task ArchivedFilter_ShouldListOnlyArchivedVideos()
    {
        var ids = await SeedAsync(3);
        await _repository.SetArchivedAsync([ids[1]], true);

        var filter = new LibraryFilter { ArchivedOnly = true };
        var page = await _repository.GetPageAsync(filter, VideoSortBy.Title, false, 0, 50);
        (await _repository.CountAsync(filter)).Should().Be(1);

        page.Should().ContainSingle().Which.Id.Should().Be(ids[1]);
        filter.IsEmpty.Should().BeFalse();
    }

    private async Task<int[]> SeedAsync(int count)
    {
        await using var context = _factory.CreateDbContext();
        var videos = Enumerable.Range(1, count).Select(i => new Video
        {
            Url = $"https://www.youtube.com/watch?v=arch{i:0000000}",
            Title = $"Video {i}",
            FilePath = $"C:/videos/Video {i}.mp4",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        }).ToList();
        context.Videos.AddRange(videos);
        await context.SaveChangesAsync();
        return videos.Select(v => v.Id).ToArray();
    }
}
