using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Performance;

/// <summary>The Add Download duplicate check stays under 100 ms in a library of 10,000 videos.</summary>
public sealed class DuplicateCheckPerformanceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;

    public DuplicateCheckPerformanceTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using var context = new MakeItOfflineDbContext(options);
        context.Database.EnsureCreated();
        context.Videos.AddRange(Enumerable.Range(0, 10_000).Select(i => new Video
        {
            Url = $"https://www.youtube.com/watch?v=v{i:0000000000}",
            Title = $"Video {i}",
            Status = DownloadStatus.Complete,
            CreatedAt = DateTime.UtcNow
        }));
        context.SaveChanges();
        _factory = new TestDbContextFactory(options);
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task CheckForDuplicates_In10000Videos_ShouldTakeUnder100Milliseconds()
    {
        var service = new DuplicateDetectionService(new VideoRepository(_factory), Mock.Of<IHashService>(), Mock.Of<ILoggerService>());
        await service.CheckForDuplicatesAsync("https://youtu.be/v0000000001"); // warm up EF

        var watch = Stopwatch.StartNew();
        var result = await service.CheckForDuplicatesAsync("https://youtu.be/v0000009999");
        watch.Stop();

        result.Matches.Should().ContainSingle();
        watch.ElapsedMilliseconds.Should().BeLessThan(100);
    }
}
