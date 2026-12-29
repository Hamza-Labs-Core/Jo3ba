using System;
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
using MakeItOffline.Tests.Helpers;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// The Show choice, the system views of the sidebar, and new / watch later / bookmark marks in the Library.
/// </summary>
public sealed class LibraryViewModelStatesTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private Channel _channel = null!;

    public LibraryViewModelStatesTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _factory = new TestDbContextFactory(options);
    }

    public void Dispose() => _connection.Dispose();

    /// <summary>fresh (channel, new), later (channel, watch later), plain (no channel), failed (channel, failed).</summary>
    private async Task SeedAsync()
    {
        await using var context = _factory.CreateDbContext();
        _channel = new Channel { Url = "https://example.com/c", Name = "Channel", CreatedAt = DateTime.UtcNow };
        context.Channels.Add(_channel);
        await context.SaveChangesAsync();

        context.Videos.AddRange(
            new Video { Url = "https://example.com/fresh", Title = "fresh", ChannelId = _channel.Id, Status = DownloadStatus.Complete, IsNew = true, NewSince = DateTime.UtcNow, CreatedAt = DateTime.UtcNow },
            new Video { Url = "https://example.com/later", Title = "later", ChannelId = _channel.Id, Status = DownloadStatus.Complete, IsWatchLater = true, WatchLaterSince = DateTime.UtcNow, CreatedAt = DateTime.UtcNow },
            new Video { Url = "https://example.com/plain", Title = "plain", Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow },
            new Video { Url = "https://example.com/failed", Title = "failed", ChannelId = _channel.Id, Status = DownloadStatus.Failed, CreatedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
    }

    private async Task<LibraryViewModel> CreateAsync(VideoRepository? repository = null)
    {
        var library = new LibraryViewModel(repository ?? new VideoRepository(_factory), _factory, folderRepository: new FolderRepository(_factory),
            videoStateService: new VideoStateService(_factory));
        await WaitAsync(library);
        return library;
    }

    private static Task WaitAsync(LibraryViewModel library) => TestWait.ForIdleAsync(library);

    private static string[] Shown(LibraryViewModel library) => library.Videos.Select(v => v.Title).Order().ToArray();

    [Fact]
    public async Task CompletedDownload_ReplacesVisibleRowAndUpdatesInspectorWithoutLosingSelections()
    {
        await SeedAsync();
        var library = await CreateAsync();
        var pending = library.Videos.Single(v => v.Title == "failed");
        pending.ShowDownloadAction.Should().BeTrue();
        library.SelectedVideo = pending;
        library.SelectedVideos.Add(pending);
        await using var context = _factory.CreateDbContext();
        var saved = await context.Videos.SingleAsync(v => v.Id == pending.Id);
        saved.Status = DownloadStatus.Complete;
        saved.FilePath = "finished.mp4";
        await context.SaveChangesAsync();

        await library.RefreshCompletedDownloadAsync(pending.Url);

        var completed = library.Videos.Single(v => v.Id == pending.Id);
        completed.ShowDownloadAction.Should().BeFalse();
        completed.FilePath.Should().Be("finished.mp4");
        library.SelectedVideo.Should().BeSameAs(completed);
        library.SelectedVideos.Should().ContainSingle().Which.Should().BeSameAs(completed);
    }

    [Fact]
    public async Task MarkAsNew_OfOneVideo_ShouldMarkOnlyThatVideo()
    {
        await SeedAsync();
        var library = await CreateAsync();

        await library.MarkNewCommand.ExecuteAsync(library.Videos.Single(v => v.Title == "plain"));

        await using var context = _factory.CreateDbContext();
        (await context.Videos.Where(v => v.IsNew).Select(v => v.Title).OrderBy(t => t).ToListAsync()).Should().Equal("fresh", "plain");
    }

    [Fact]
    public async Task SystemViews_ShouldBeCountedOnLoad()
    {
        await SeedAsync();
        var library = await CreateAsync();

        library.SystemViews.Select(v => v.Name).Should().Equal(
            "All videos", "Not downloaded", "New", "Continue watching", "Watch later", "Bookmarks", "Favorites", "Unwatched", "Recent", "Unsorted", "Missing", "Livestreams", "Archived", "Video clips", "Temporary");
        library.SystemViews.Single(v => v.Show == LibraryShow.All).Count.Should().Be(4);
        library.SystemViews.Single(v => v.Show == LibraryShow.NotDownloaded).Count.Should().Be(1);
        library.SystemViews.Single(v => v.Show == LibraryShow.New).Count.Should().Be(1);
        library.SystemViews.Single(v => v.Show == LibraryShow.WatchLater).Count.Should().Be(1);
        library.SystemViews.Single(v => v.Show == LibraryShow.Unsorted).Count.Should().Be(1);
        library.SystemViews.Single(v => v.Show == LibraryShow.All).IsSelected.Should().BeTrue();
        library.NewCountsByChannel.Should().ContainKey(_channel.Id).WhoseValue.Should().Be(1);
    }

    [Fact]
    public async Task RegexSearchThatStopped_ShouldSaySo_UntilAnotherSearch()
    {
        await SeedAsync();
        var library = await CreateAsync(new VideoRepository(_factory) { PatternScanLimit = TimeSpan.Zero });

        library.SearchQuery = "re:/e/";
        await WaitAsync(library);

        library.SearchError.Should().Be(Loc.F("Library.RegexSearchStopped", 10));

        library.SearchQuery = "later";
        await WaitAsync(library);

        library.HasSearchError.Should().BeFalse();
    }

    [Fact]
    public async Task InvalidRegexInTheSearchBox_ShouldShowAMessageUntilItIsFixed()
    {
        await SeedAsync();
        var library = await CreateAsync();

        library.SearchQuery = "re:/(later/";
        await WaitAsync(library);

        library.HasSearchError.Should().BeTrue();
        library.SearchError.Should().Contain("is not valid");

        library.SearchQuery = "re:/^later$/";
        await WaitAsync(library);

        library.HasSearchError.Should().BeFalse();
        library.SearchError.Should().BeNull();
        Shown(library).Should().Equal("later");
    }

    [Fact]
    public async Task SystemView_ShouldKeepChannelAndSearchForBothRowsAndCounts()
    {
        await SeedAsync();
        var library = await CreateAsync();
        library.SelectedChannel = library.Channels.Single();
        library.SearchQuery = "e";
        await WaitAsync(library);

        library.ShowSystemViewCommand.Execute(LibraryShow.WatchLater);
        await WaitAsync(library);

        library.Show.Should().Be(LibraryShow.WatchLater);
        library.SelectedChannel!.Id.Should().Be(_channel.Id);
        library.SystemViewCounts.All.Should().Be(3);
        library.SystemViewCounts.Unsorted.Should().Be(0);
        library.SystemViewCounts.NotDownloaded.Should().Be(1);
        library.SearchQuery.Should().Be("e");
        Shown(library).Should().Equal("later");
        library.SystemViews.Single(v => v.IsSelected).Show.Should().Be(LibraryShow.WatchLater);

        library.ShowSystemViewCommand.Execute(LibraryShow.NotDownloaded);
        await WaitAsync(library);
        Shown(library).Should().Equal("failed");
        library.SystemViewCounts.All.Should().Be(3);
    }

    [Fact]
    public async Task ShowChoice_ShouldSetTheOlderFiltersToo()
    {
        await SeedAsync();
        var library = await CreateAsync();

        library.ChooseShow(LibraryShow.Failed);
        await WaitAsync(library);
        library.StatusFilter.Should().Be(DownloadStatus.Failed);
        Shown(library).Should().Equal("failed");

        library.ChooseShow(LibraryShow.New);
        await WaitAsync(library);
        library.StatusFilter.Should().BeNull("one Show choice at a time");
        Shown(library).Should().Equal("fresh");
        library.CanMarkAllNotNew.Should().BeTrue();
    }

    [Fact]
    public async Task ChoosingTheSameShowAgain_ShouldClearFiltersSetAnotherWay()
    {
        await SeedAsync();
        var library = await CreateAsync();
        library.IsFavoritesFilter = true;

        library.ChooseShow(LibraryShow.All);
        await WaitAsync(library);

        library.IsFavoritesFilter.Should().BeFalse();
        Shown(library).Should().HaveCount(4);
    }

    [Fact]
    public async Task ShowLivestreams_ShouldShowOnlyLivestreamsAndAnotherChoiceShouldClearIt()
    {
        await SeedAsync();
        await using (var context = _factory.CreateDbContext())
        {
            var video = await context.Videos.SingleAsync(v => v.Title == "plain");
            video.LiveStatus = VideoLiveStatus.Upcoming;
            await context.SaveChangesAsync();
        }

        var library = await CreateAsync();

        library.ChooseShow(LibraryShow.Livestreams);
        await WaitAsync(library);
        library.IsLivestreamsFilter.Should().BeTrue();
        library.CurrentFilter.LivestreamsOnly.Should().BeTrue();
        Shown(library).Should().Equal("plain");

        library.ChooseShow(LibraryShow.Archived);
        await WaitAsync(library);
        library.IsLivestreamsFilter.Should().BeFalse("one Show choice at a time");
        library.IsArchivedFilter.Should().BeTrue();
        library.CurrentFilter.LivestreamsOnly.Should().BeFalse();
        library.CurrentFilter.ArchivedOnly.Should().BeTrue();
        Shown(library).Should().BeEmpty("nothing is archived");
    }

    [Fact]
    public async Task OpeningAChannelFromSubscriptions_ShouldResetShow()
    {
        await SeedAsync();
        var library = await CreateAsync();
        library.ChooseShow(LibraryShow.New);
        await WaitAsync(library);

        await library.SetChannelFilterAsync(_channel.Id);
        await WaitAsync(library);

        library.Show.Should().Be(LibraryShow.All);
        Shown(library).Should().Equal("failed", "fresh", "later");
    }

    [Fact]
    public async Task MarkAllNotNew_ShouldEmptyTheNewView()
    {
        await SeedAsync();
        var library = await CreateAsync();
        library.ChooseShow(LibraryShow.New);
        await WaitAsync(library);

        await library.MarkAllNotNewCommand.ExecuteAsync(null);
        await WaitAsync(library);

        library.Videos.Should().BeEmpty();
        library.SystemViews.Single(v => v.Show == LibraryShow.New).Count.Should().Be(0);
        library.CanMarkAllNotNew.Should().BeFalse();
        library.ActionResult.Should().Be("Marked 1 video as not new.");
    }

    [Fact]
    public async Task WatchLaterAndBookmark_ShouldBeSetFromTheMenuAndCounted()
    {
        await SeedAsync();
        var library = await CreateAsync();
        var plain = library.Videos.Single(v => v.Title == "plain");

        await library.AddToWatchLaterCommand.ExecuteAsync(plain);
        await WaitAsync(library);
        library.ActionResult.Should().Be("Added \"plain\" to watch later.");
        library.Videos.Single(v => v.Title == "plain").IsWatchLater.Should().BeTrue();
        library.Videos.Single(v => v.Title == "plain").Status.Should().Be(DownloadStatus.Complete);

        await library.BookmarkCommand.ExecuteAsync(library.Videos.Single(v => v.Title == "plain"));
        await WaitAsync(library);
        library.SystemViews.Single(v => v.Show == LibraryShow.Bookmarks).Count.Should().Be(1);
        library.SystemViews.Single(v => v.Show == LibraryShow.WatchLater).Count.Should().Be(2);

        await library.RemoveBookmarkCommand.ExecuteAsync(library.Videos.Single(v => v.Title == "plain"));
        await library.RemoveFromWatchLaterCommand.ExecuteAsync(library.Videos.Single(v => v.Title == "plain"));
        await WaitAsync(library);
        library.Videos.Single(v => v.Title == "plain").IsBookmarked.Should().BeFalse();
        library.Videos.Single(v => v.Title == "plain").IsWatchLater.Should().BeFalse();
    }

    [Fact]
    public async Task Marks_WithoutAVideo_ShouldChangeTheSelection()
    {
        await SeedAsync();
        var library = await CreateAsync();
        library.SelectedVideos.Add(library.Videos.Single(v => v.Title == "fresh"));
        library.SelectedVideos.Add(library.Videos.Single(v => v.Title == "plain"));

        await library.MarkNotNewCommand.ExecuteAsync(null);
        await WaitAsync(library);

        library.SelectedVideos.Should().BeEmpty();
        library.ActionResult.Should().Be("Marked 2 videos as not new. 1 changed.");
        library.Videos.Should().OnlyContain(v => !v.IsNew);
    }

    [Fact]
    public async Task MarkingWatched_ShouldRemoveFromNewAndWatchLater()
    {
        await SeedAsync();
        var library = await CreateAsync();

        await library.MarkWatchedCommand.ExecuteAsync(library.Videos.Single(v => v.Title == "fresh"));
        await library.MarkWatchedCommand.ExecuteAsync(library.Videos.Single(v => v.Title == "later"));
        await WaitAsync(library);

        library.SystemViews.Single(v => v.Show == LibraryShow.New).Count.Should().Be(0);
        library.SystemViews.Single(v => v.Show == LibraryShow.WatchLater).Count.Should().Be(0);
    }
}
