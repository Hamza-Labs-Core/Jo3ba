using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MakeItOffline.Tests.Performance;

/// <summary>
/// How fast the library opens and searches with many videos. These measure the machine as much as the code, so they
/// live here, where CI does not run them; LibraryViewModelTests checks what the library shows.
/// </summary>
public sealed class LibraryViewModelTimingTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly VideoRepository _repository;

    public LibraryViewModelTimingTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);
        _repository = new VideoRepository(_contextFactory);
    }

    [Fact]
    public async Task PagedLoading_With1000Videos_ShouldBeEfficient()
    {
        var videos = new List<Video>();
        for (var i = 0; i < 1000; i++)
        {
            videos.Add(new Video
            {
                Url = $"https://example.com/video{i}",
                Title = $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow.AddHours(-i)
            });
        }
        _context.Videos.AddRange(videos);
        await _context.SaveChangesAsync();

        var timer = Stopwatch.StartNew();
        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);
        timer.Stop();

        viewModel.Videos.Should().HaveCount(25);
        timer.Elapsed.TotalMilliseconds.Should().BeLessThan(2000);
    }

    [Fact]
    public async Task Search_WithLargeDataset_ShouldReturnQuickly()
    {
        for (var i = 0; i < 500; i++)
        {
            await _repository.AddAsync(new Video
            {
                Url = $"https://example.com/video{i}",
                Title = i % 10 == 0 ? $"Tutorial {i}" : $"Video {i}",
                Status = DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow
            });
        }

        var viewModel = new LibraryViewModel(_repository, _contextFactory);
        await TestWait.ForIdleAsync(viewModel);

        // Includes the 300 ms pause the library waits for the user to stop typing
        var timer = Stopwatch.StartNew();
        viewModel.SearchQuery = "Tutorial";
        await TestWait.ForIdleAsync(viewModel);
        timer.Stop();

        viewModel.TotalCount.Should().Be(50);
        timer.Elapsed.TotalMilliseconds.Should().BeLessThan(5000);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }
}
