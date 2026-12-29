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
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>After playback only the played rows change; the list is not loaded again.</summary>
public sealed class LibraryPlayedRowsTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;

    public LibraryPlayedRowsTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    public void Dispose() => _connection.Dispose();

    private async Task<LibraryViewModel> OpenAsync(int videos, bool continuous, LibraryShow show = LibraryShow.All)
    {
        await using (var context = _factory.CreateDbContext())
        {
            context.Videos.AddRange(Enumerable.Range(1, videos).Select(n => new Video
            {
                Url = $"https://example.com/{n}",
                Title = $"video {n:000}",
                Status = DownloadStatus.Complete,
                FilePath = $"{n}.mp4",
                IsNew = true,
                NewSince = Start,
                DownloadedAt = Start.AddMinutes(-n),
                CreatedAt = Start.AddMinutes(-n)
            }));
            await context.SaveChangesAsync();
        }

        var library = new LibraryViewModel(new VideoRepository(_factory), _factory,
            settings: new AppSettings { ContinuousScrollMode = continuous, LibrarySort = VideoSortBy.DateDownloaded },
            folderRepository: new FolderRepository(_factory), videoStateService: new VideoStateService(_factory));
        await TestWait.ForIdleAsync(library);
        library.PageSize = 50;
        await TestWait.ForIdleAsync(library);
        if (show != LibraryShow.All)
            library.ChooseShow(show);
        await TestWait.ForIdleAsync(library);
        return library;
    }

    private Task WatchAsync(params int[] ids) => new VideoStateService(_factory).SetWatchedAsync(ids, true);

    [Fact]
    public async Task ScrolledList_KeepsAllItsRows_AndShowsTheWatchedMark()
    {
        var library = await OpenAsync(170, continuous: true);
        await library.LoadNextChunkAsync();
        await library.LoadNextChunkAsync();
        library.Videos.Should().HaveCount(150);
        var before = library.Videos.ToList();
        library.SelectedVideos.Add(before[120]);
        var reloaded = 0;
        library.PageLoaded += (_, _) => reloaded++;

        await WatchAsync(before[120].Id);
        await library.UpdatePlayedRowsAsync();

        reloaded.Should().Be(0);
        library.Videos.Select(v => v.Id).Should().Equal(before.Select(v => v.Id));
        library.Videos[120].IsWatched.Should().BeTrue();
        library.SelectedVideos.Should().Equal(library.Videos[120]);
        library.Videos.Where((_, i) => i != 120).Should().Equal(before.Where((_, i) => i != 120));
    }

    [Fact]
    public async Task WatchedVideo_StaysInNew_CountsChange_AndScrollingOnSkipsNothing()
    {
        var library = await OpenAsync(120, continuous: true, show: LibraryShow.New);
        library.Videos.Should().HaveCount(50);
        library.SystemViewCounts.New.Should().Be(120);

        await WatchAsync(library.Videos[3].Id, library.Videos[4].Id);
        await library.UpdatePlayedRowsAsync();

        library.Videos.Should().HaveCount(50);
        library.Videos[3].IsWatched.Should().BeTrue();
        library.Videos[3].IsNew.Should().BeFalse();
        library.SystemViewCounts.New.Should().Be(118);

        while (library.CanLoadMoreChunks)
            await library.LoadNextChunkAsync();
        library.Videos.Select(v => v.Title).Should().Equal(Enumerable.Range(1, 120).Select(n => $"video {n:000}"));
    }

    [Fact]
    public async Task TheOnlyNewVideo_StaysVisible_UntilTheViewIsLoadedAgain()
    {
        var library = await OpenAsync(1, continuous: false, show: LibraryShow.New);
        await WatchAsync(library.Videos[0].Id);

        await library.UpdatePlayedRowsAsync();
        library.Videos.Should().ContainSingle().Which.IsWatched.Should().BeTrue();
        library.HasVideos.Should().BeTrue();

        await library.RefreshCurrentPageAsync();
        library.Videos.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MarkingAVideo_ChangesOnlyItsRow_AndKeepsTheRest(bool continuous)
    {
        var library = await OpenAsync(170, continuous);
        if (continuous)
            await library.LoadNextChunkAsync();
        else
            await library.GoToNextPageCommand.ExecuteAsync(null);
        var before = library.Videos.ToList();
        library.SelectedVideo = before[30];
        library.SelectedVideos.Add(before[7]);
        var reloaded = 0;
        library.PageLoaded += (_, _) => reloaded++;

        await library.MarkWatchedCommand.ExecuteAsync(before[30]);

        reloaded.Should().Be(0);
        library.Videos.Select(v => v.Id).Should().Equal(before.Select(v => v.Id));
        library.Videos[30].IsWatched.Should().BeTrue();
        library.SelectedVideo.Should().BeSameAs(library.Videos[30]);
        library.SelectedVideos.Should().Equal(before[7]);
        library.Videos.Where((_, i) => i != 30).Should().Equal(before.Where((_, i) => i != 30));
        library.CurrentPage.Should().Be(continuous ? 1 : 2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MarkingVideosWatched_InNew_TakesThemOutAndFillsTheListUp(bool continuous)
    {
        var library = await OpenAsync(120, continuous, LibraryShow.New);
        library.SelectedVideo = library.Videos[3];
        library.SelectedVideos.Add(library.Videos[3]);
        library.SelectedVideos.Add(library.Videos[4]);
        var reloaded = 0;
        library.PageLoaded += (_, _) => reloaded++;

        await library.MarkWatchedCommand.ExecuteAsync(null);

        reloaded.Should().Be(0);
        library.SelectedVideos.Should().BeEmpty();
        library.SelectedVideo.Should().BeNull();
        library.TotalCount.Should().Be(118);
        library.SystemViewCounts.New.Should().Be(118);
        library.Videos.Select(v => v.Title).Should().Equal(
            Enumerable.Range(1, 52).Except([4, 5]).Select(n => $"video {n:000}"));

        while (library.CanLoadMoreChunks)
            await library.LoadNextChunkAsync();
        library.Videos.Should().OnlyHaveUniqueItems(v => v.Id);
        if (continuous)
            library.Videos.Should().HaveCount(118);
    }

    [Fact]
    public async Task MarkingTheLastVideoOfAPage_LeavesNoEmptyPage()
    {
        var library = await OpenAsync(51, continuous: false, show: LibraryShow.New);
        await library.GoToNextPageCommand.ExecuteAsync(null);
        library.Videos.Should().ContainSingle();

        await library.MarkWatchedCommand.ExecuteAsync(library.Videos[0]);

        library.CurrentPage.Should().Be(1);
        library.TotalPages.Should().Be(1);
        library.CanGoNext.Should().BeFalse();
        library.Videos.Should().HaveCount(50);
    }

    [Fact]
    public async Task MarkingWhileAnotherPageIsShown_ChangesTheRowWhenTheLibraryIsOpened()
    {
        var library = await OpenAsync(20, continuous: false);
        library.IsShown = false;
        await WatchAsync(library.Videos[2].Id);
        await library.UpdateRowsAsync();
        library.Videos[2].IsWatched.Should().BeFalse();

        library.IsShown = true;
        await TestWait.UntilAsync(() => library.Videos[2].IsWatched);
        library.Videos.Should().HaveCount(20);
    }

    [Fact]
    public async Task NothingPlayed_ChangesNoRow()
    {
        var library = await OpenAsync(20, continuous: false);
        var changes = 0;
        library.Videos.CollectionChanged += (_, _) => changes++;

        await library.UpdatePlayedRowsAsync();

        changes.Should().Be(0);
    }
}
