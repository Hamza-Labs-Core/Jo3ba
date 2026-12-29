using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>Finished downloads show in the open Library without Refresh, and nothing the user has open changes.</summary>
public sealed class LibraryFinishedDownloadsTests : IDisposable
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly PageReads _reads = new();

    public LibraryFinishedDownloadsTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString).AddInterceptors(_reads).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
    }

    public void Dispose() => _connection.Dispose();

    /// <summary>Counts how often a page of videos is read.</summary>
    private sealed class PageReads : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public override ValueTask<InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, CommandEventData eventData,
            InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("\"Videos\"") && command.CommandText.Contains("LIMIT") && command.CommandText.Contains("OFFSET"))
                Interlocked.Increment(ref _count);
            return new(result);
        }
    }

    private static string Url(int number) => $"https://example.com/{number:000}";

    /// <summary>Adds the numbered videos as downloaded; a higher number is newer, so it comes first in the list.</summary>
    private async Task AddAsync(int first, int count)
    {
        await using var context = _factory.CreateDbContext();
        context.Videos.AddRange(Enumerable.Range(first, count).Select(n => new Video
        {
            Url = Url(n),
            Title = $"video {n:000}",
            Status = DownloadStatus.Complete,
            FilePath = $"{n}.mp4",
            DownloadedAt = Start.AddMinutes(n),
            CreatedAt = Start.AddMinutes(n)
        }));
        await context.SaveChangesAsync();
    }

    private async Task<LibraryViewModel> OpenAsync(AppSettings? settings = null)
    {
        var library = new LibraryViewModel(new VideoRepository(_factory), _factory, settings: settings,
            folderRepository: new FolderRepository(_factory), videoStateService: new VideoStateService(_factory));
        await TestWait.ForIdleAsync(library);
        return library;
    }

    private static int[] Shown(LibraryViewModel library) => library.Videos.Select(v => int.Parse(v.Title[^3..])).ToArray();

    private static int[] Down(int from, int to) => Enumerable.Range(to, from - to + 1).Reverse().ToArray();

    [Fact]
    public async Task EmptyLibrary_ShowsTheFinishedDownload_InTheListAndTheHeader()
    {
        var library = await OpenAsync();
        library.TotalCount.Should().Be(0);

        await AddAsync(1, 1);
        await library.RefreshCompletedDownloadAsync(Url(1));
        await TestWait.ForIdleAsync(library);

        Shown(library).Should().Equal(1);
        library.TotalCount.Should().Be(1);
        library.HasVideos.Should().BeTrue();
        library.SystemViewCounts.All.Should().Be(1);
    }

    [Fact]
    public async Task VideoFoundByACheck_ShowsWithoutRefresh_WhereTheSortPutsIt()
    {
        await AddAsync(1, 3);
        var library = await OpenAsync(new AppSettings { LibrarySort = VideoSortBy.UploadDate });
        await using (var context = _factory.CreateDbContext())
        {
            context.Videos.Add(new Video
            {
                Url = Url(9),
                Title = "video 009",
                Status = DownloadStatus.Queued,
                ListedDate = Start,
                FoundAt = Start,
                CreatedAt = Start
            });
            await context.SaveChangesAsync();
        }

        await library.ShowFoundVideosAsync();
        await TestWait.ForIdleAsync(library);

        library.Videos.Should().HaveCount(4);
        library.Videos[0].Title.Should().Be("video 009", "it is the only one with an upload date");
        library.TotalCount.Should().Be(4);
        library.SystemViewCounts.All.Should().Be(4);
    }

    [Fact]
    public async Task ChosenSort_IsKeptForTheNextStart_ButNotTheOneOfASearch()
    {
        await AddAsync(1, 3);
        var settings = new AppSettings();
        var library = await OpenAsync(settings);
        library.SelectedSort = VideoSortBy.UploadDate;
        library.SortDescending = false;
        await TestWait.ForIdleAsync(library);
        library.SearchQuery = "video";
        await TestWait.ForIdleAsync(library);
        library.SelectedSort.Should().Be(VideoSortBy.Relevance);

        var next = await OpenAsync(settings);

        next.SelectedSort.Should().Be(VideoSortBy.UploadDate);
        next.SortDescending.Should().BeFalse();
    }

    [Fact]
    public async Task APlaylist_HasASortOfItsOwn_AndTheLibrarysComesBack()
    {
        await AddAsync(1, 3);
        Playlist playlist;
        await using (var context = _factory.CreateDbContext())
        {
            playlist = new Playlist { Url = "https://example.com/list", Name = "List", CreatedAt = Start };
            var videos = context.Videos.OrderBy(v => v.Id).ToList();
            foreach (var (index, position) in new[] { (1, 0), (2, 1), (0, 2) })
                context.PlaylistVideos.Add(new PlaylistVideo { Playlist = playlist, Video = videos[index], Position = position, AddedAt = Start });
            await context.SaveChangesAsync();
        }

        var settings = new AppSettings { LibrarySort = VideoSortBy.Title, LibrarySortDescending = false };
        var library = await OpenAsync(settings);
        async Task ShowAsync(Playlist? shown)
        {
            library.PlaylistFilter = shown;
            await library.RefreshCommand.ExecuteAsync(null);
            await TestWait.ForIdleAsync(library);
        }

        await ShowAsync(playlist);
        (library.SelectedSort, library.IsPlaylistShown).Should().Be((VideoSortBy.PlaylistOrder, true));
        Shown(library).Should().Equal(2, 3, 1);

        library.SelectedSort = VideoSortBy.Title;
        library.SortDescending = true;
        await TestWait.ForIdleAsync(library);
        Shown(library).Should().Equal(3, 2, 1);

        await ShowAsync(null);
        (library.SelectedSort, library.SortDescending).Should().Be((VideoSortBy.Title, false), "the Library keeps its own");
        (settings.LibrarySort, settings.LibrarySortDescending).Should().Be((VideoSortBy.Title, false));

        // Opened during a search: relevance stays, and the playlist's sort comes when the search ends
        library.SearchQuery = "video";
        await TestWait.ForIdleAsync(library);
        await ShowAsync(playlist);
        library.SelectedSort.Should().Be(VideoSortBy.Relevance);
        library.SearchQuery = "";
        await TestWait.ForIdleAsync(library);
        (library.SelectedSort, library.SortDescending).Should().Be((VideoSortBy.Title, true));
    }

    [Theory]
    [InlineData(VideoSortBy.UploadDate)]
    [InlineData(VideoSortBy.Duration)]
    public async Task APlaylist_WithoutAChosenSort_KeepsItsOwnOrder(VideoSortBy library)
    {
        var shown = await OpenAsync(new AppSettings { LibrarySort = library });
        shown.PlaylistFilter = new Playlist { Id = 5, Name = "List", Url = "https://example.com/list" };
        shown.SelectedSort.Should().Be(VideoSortBy.PlaylistOrder);
        shown.SortDescending.Should().BeFalse();
    }

    [Fact]
    public async Task ANewLibrary_OpensByUploadDate_NewestFirst()
    {
        var library = await OpenAsync(new AppSettings());
        (library.SelectedSort, library.SortDescending).Should().Be((VideoSortBy.UploadDate, true));
    }

    [Fact]
    public async Task FinishedDownload_KeepsRowsPageSelectionInspectorAndRename_AndDoesNotScroll()
    {
        await AddAsync(1, 60);
        var library = await OpenAsync();
        library.GoToNextPageCommand.Execute(null);
        await TestWait.ForIdleAsync(library);
        Shown(library).Should().Equal(Down(35, 11));
        var chosen = library.Videos[4];
        var ticked = library.Videos[6];
        library.SelectedVideo = chosen;
        library.IsSelectionMode = true;
        library.SelectedVideos.Add(ticked);
        library.RenameVideoCommand.Execute(chosen);
        library.RenameDialog.NewName = "typed so far";
        var scrolledToTop = false;
        library.PageLoaded += (_, _) => scrolledToTop = true;

        await AddAsync(61, 2);
        await library.RefreshCompletedDownloadAsync(Url(61));
        await library.RefreshCompletedDownloadAsync(Url(62));
        await TestWait.ForIdleAsync(library);

        library.CurrentPage.Should().Be(2);
        Shown(library).Should().Equal(Down(37, 13));
        library.TotalCount.Should().Be(62);
        library.SelectedVideo.Should().BeSameAs(chosen);
        library.InspectorVideo.Should().BeSameAs(chosen);
        library.Videos.Should().Contain(chosen).And.Contain(ticked, "rows that stay are not replaced");
        library.SelectedVideos.Should().Equal(ticked);
        library.RenameDialog.IsOpen.Should().BeTrue();
        library.RenameDialog.NewName.Should().Be("typed so far");
        scrolledToTop.Should().BeFalse("the view goes to the top when a page is loaded");
    }

    [Fact]
    public async Task ChosenVideoPushedOffThePage_StaysChosen()
    {
        await AddAsync(1, 30);
        var library = await OpenAsync();
        var chosen = library.Videos[^1];
        library.SelectedVideo = chosen;

        await AddAsync(31, 1);
        await library.RefreshCompletedDownloadAsync(Url(31));
        await TestWait.ForIdleAsync(library);

        library.SelectedVideo.Should().BeSameAs(chosen);
        Shown(library).Should().Equal([.. Down(31, 7), 6]);
    }

    [Fact]
    public async Task ManyFinishedDownloads_AreReadTogether()
    {
        var library = await OpenAsync();
        await AddAsync(1, 300);
        var before = _reads.Count;

        for (var i = 1; i <= 300; i++)
            await library.RefreshCompletedDownloadAsync(Url(i));
        await TestWait.ForIdleAsync(library);

        library.TotalCount.Should().Be(300);
        Shown(library).Should().Equal(Down(300, 276));
        (_reads.Count - before).Should().BeInRange(1, 10, "at most one reading a second, not one for each video");
    }

    [Fact]
    public async Task HiddenLibrary_ReadsNothingUntilItIsOpened()
    {
        var library = await OpenAsync();
        library.IsShown = false;
        await AddAsync(1, 3);
        var before = _reads.Count;

        await library.RefreshCompletedDownloadAsync(Url(1));
        await Task.Delay(1500);

        _reads.Count.Should().Be(before);
        library.Videos.Should().BeEmpty();

        library.IsShown = true;
        await TestWait.ForIdleAsync(library);

        Shown(library).Should().Equal(3, 2, 1);
        library.TotalCount.Should().Be(3);

        // Opening it again has nothing to add
        before = _reads.Count;
        library.IsShown = false;
        library.IsShown = true;
        await TestWait.ForIdleAsync(library);
        _reads.Count.Should().Be(before);
    }

    [Fact]
    public async Task TypedSearch_IsKept_AndOnlyMatchingDownloadsAreAdded()
    {
        await AddAsync(1, 3);
        var library = await OpenAsync();
        library.SearchQuery = "video 00";
        await TestWait.ForIdleAsync(library);

        await AddAsync(4, 1);
        await AddAsync(111, 1);
        await library.RefreshCompletedDownloadAsync(Url(4));
        await library.RefreshCompletedDownloadAsync(Url(111));
        await TestWait.ForIdleAsync(library);

        library.SearchQuery.Should().Be("video 00");
        Shown(library).Should().BeEquivalentTo([1, 2, 3, 4]);
        library.TotalCount.Should().Be(4);
    }

    [Fact]
    public async Task ContinuousScroll_KeepsTheLoadedChunksAndLoadsTheRest()
    {
        await AddAsync(1, 60);
        var library = await OpenAsync(new AppSettings { ContinuousScrollMode = true });
        await library.LoadNextChunkAsync();
        Shown(library).Should().Equal(Down(60, 11));

        await AddAsync(61, 2);
        await library.RefreshCompletedDownloadAsync(Url(62));
        await TestWait.ForIdleAsync(library);

        Shown(library).Should().Equal(Down(62, 11));
        library.LoadedCount.Should().Be(52);
        library.HasMoreChunks.Should().BeTrue();
        await library.LoadNextChunkAsync();
        Shown(library).Should().Equal(Down(62, 1));
        library.HasMoreChunks.Should().BeFalse();
    }

    /// <summary>Adds a video that is not downloaded yet, so it has no date and comes last.</summary>
    private async Task AddWaitingAsync(params int[] numbers)
    {
        await using var context = _factory.CreateDbContext();
        context.Videos.AddRange(numbers.Select(n => new Video { Url = Url(n), Title = $"video {n:000}", Status = DownloadStatus.Queued, CreatedAt = Start }));
        await context.SaveChangesAsync();
    }

    private async Task FinishAsync(LibraryViewModel library, int number)
    {
        await using (var context = _factory.CreateDbContext())
        {
            var video = await context.Videos.SingleAsync(v => v.Url == Url(number));
            (video.Status, video.FilePath, video.DownloadedAt) = (DownloadStatus.Complete, $"{number}.mp4", Start.AddMinutes(number));
            await context.SaveChangesAsync();
        }

        await library.RefreshCompletedDownloadAsync(Url(number));
    }

    [Fact]
    public async Task DownloadShownWhileItRan_GoesToItsPlaceWhenItFinishes()
    {
        await AddAsync(1, 5);
        await AddWaitingAsync(90);
        var library = await OpenAsync(new AppSettings { LibrarySort = VideoSortBy.DateDownloaded });
        Shown(library).Should().Equal(5, 4, 3, 2, 1, 90);
        library.SelectedVideo = library.Videos[^1];
        library.SelectedVideos.Add(library.Videos[^1]);

        await FinishAsync(library, 90);
        await TestWait.ForIdleAsync(library);

        Shown(library).Should().Equal(90, 5, 4, 3, 2, 1);
        library.Videos[0].FilePath.Should().Be("90.mp4");
        library.SelectedVideo.Should().BeSameAs(library.Videos[0]);
        library.SelectedVideos.Should().ContainSingle().Which.Should().BeSameAs(library.Videos[0]);
    }

    [Theory]
    [InlineData(LibraryShow.NotDownloaded)]
    [InlineData(LibraryShow.Queued)]
    [InlineData(LibraryShow.Missing)]
    public async Task ViewADownloadLeaves_DropsItInPlace_AndKeepsTheChosenVideo(LibraryShow show)
    {
        await AddWaitingAsync(1, 2, 3, 4);
        await using (var context = _factory.CreateDbContext())
            await context.Videos.ExecuteUpdateAsync(s => s.SetProperty(v => v.IsMissing, true));
        var library = await OpenAsync();
        library.ChooseShow(show);
        await TestWait.ForIdleAsync(library);
        library.Videos.Should().HaveCount(4);
        var chosen = library.Videos.Single(v => v.Url == Url(4));
        library.SelectedVideo = chosen;
        var loads = 0;
        library.PageLoaded += (_, _) => loads++;
        var before = _reads.Count;

        await using (var context = _factory.CreateDbContext())
            await context.Videos.Where(v => v.Url == Url(1) || v.Url == Url(2)).ExecuteUpdateAsync(s => s.SetProperty(v => v.IsMissing, false));
        await FinishAsync(library, 1);
        await FinishAsync(library, 2);
        await TestWait.ForIdleAsync(library);

        Shown(library).Should().BeEquivalentTo([3, 4]);
        library.TotalCount.Should().Be(2);
        library.SelectedVideo.Should().BeSameAs(chosen);
        loads.Should().Be(0, "a loaded page scrolls to the top");
        (_reads.Count - before).Should().Be(1, "both are read together");

        // The chosen one finishes itself: it stays open, as it is now
        await using (var context = _factory.CreateDbContext())
            await context.Videos.Where(v => v.Url == Url(4)).ExecuteUpdateAsync(s => s.SetProperty(v => v.IsMissing, false));
        await FinishAsync(library, 4);
        await TestWait.ForIdleAsync(library);
        library.TotalCount.Should().Be(1);
        library.SelectedVideo!.FilePath.Should().Be("4.mp4");

        // Nothing is read while another page is shown
        library.IsShown = false;
        before = _reads.Count;
        await FinishAsync(library, 3);
        await TestWait.ForIdleAsync(library);
        _reads.Count.Should().Be(before);
    }

    [Fact]
    public async Task OpeningTheLibraryDuringThePause_AddsAtOnce()
    {
        var library = await OpenAsync();
        library.GatherTime = TimeSpan.FromMinutes(5);
        await AddAsync(1, 1);
        await library.RefreshCompletedDownloadAsync(Url(1));
        library.Videos.Should().BeEmpty();

        library.IsShown = false;
        library.IsShown = true;

        await TestWait.UntilAsync(() => library.Videos.Count == 1, "the download is added without the pause");
    }

    [Fact]
    public async Task ManyRowsAddedTogether_CutTheGalleryRowsOnce()
    {
        await AddAsync(1, 5);
        var library = await OpenAsync();
        library.SetGalleryWidth(800);
        var changes = 0;
        library.GalleryRows.CollectionChanged += (_, _) => changes++;

        await AddAsync(6, 15);
        await library.RefreshCompletedDownloadAsync(Url(20));
        await TestWait.ForIdleAsync(library);

        library.GalleryRows.SelectMany(r => r.Videos).Should().Equal(library.Videos);
        library.Videos.Should().HaveCount(20);
        changes.Should().Be(1);
    }
}
