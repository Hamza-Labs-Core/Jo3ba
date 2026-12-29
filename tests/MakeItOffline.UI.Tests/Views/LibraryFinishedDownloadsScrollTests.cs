using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Avalonia.Views;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.UI.Tests.Views;

/// <summary>A finished download that is added above what the user reads does not move it.</summary>
public sealed class LibraryFinishedDownloadsScrollTests : IDisposable
{
    private readonly SqliteConnection _connection = new($"Data Source=finished-{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
    private readonly Factory _factory;

    public LibraryFinishedDownloadsScrollTests()
    {
        _connection.Open();
        _factory = new Factory(new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options);
        using var context = _factory.CreateDbContext();
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private sealed class Factory(DbContextOptions<MakeItOfflineDbContext> options) : IDbContextFactory<MakeItOfflineDbContext>
    {
        public MakeItOfflineDbContext CreateDbContext() => new(options);
    }

    private async Task AddAsync(int first, int count)
    {
        await using var context = _factory.CreateDbContext();
        context.Videos.AddRange(Enumerable.Range(first, count).Select(n => new Video
        {
            Url = $"https://example.com/{n}",
            Title = $"video {n:000}",
            Status = DownloadStatus.Complete,
            DownloadedAt = DateTime.UtcNow.AddMinutes(n - 1000),
            CreatedAt = DateTime.UtcNow
        }));
        await context.SaveChangesAsync();
    }

    private static async Task SettleAsync(LibraryViewModel library)
    {
        for (var i = 0; i < 400 && library.IsBusy; i++)
            await Task.Delay(25);
        library.IsBusy.Should().BeFalse();
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
    }

    /// <summary>The first video of the row at the top edge, and how far that row is from it.</summary>
    private static (string Title, double Y) TopRow(ItemsControl rows, ScrollViewer scroll) => rows.GetRealizedContainers()
        .Select(c => (Row: c.DataContext, c.TranslatePoint(default, scroll)!.Value.Y, c.Bounds.Height))
        .Where(r => r.Y + r.Height > 0)
        .OrderBy(r => r.Y)
        .Select(r => ((r.Row as Video ?? ((GalleryRow)r.Row!).Videos[0]).Title, r.Y)).First();

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rows_StayUnderTheEyes_AndTheNewOneShowsAtTheTop(bool gallery)
    {
        await AddAsync(1, 100);
        var library = new LibraryViewModel(new VideoRepository(_factory), _factory, folderRepository: new FolderRepository(_factory)) { PageSize = 100, SelectedSort = VideoSortBy.DateDownloaded };
        if (gallery)
            library.SetGridViewModeCommand.Execute(null);
        var view = new LibraryView { DataContext = library };
        var window = new Window { Width = 1400, Height = 900, Content = view };
        window.Show();
        try
        {
            await SettleAsync(library);
            var rows = view.FindControl<ItemsControl>(gallery ? "GalleryRowsControl" : "VideoListBox")!;
            var scroll = gallery
                ? view.FindControl<ScrollViewer>("GalleryScrollViewer")!
                : (ScrollViewer)((ListBox)rows).Scroll!;

            // At the top the new video shows at once, also with a video chosen further down
            library.SelectedVideo = library.Videos[30];
            await SettleAsync(library);
            scroll.Offset = default;
            await SettleAsync(library);
            await AddAsync(101, 1);
            await library.RefreshCompletedDownloadAsync("https://example.com/101");
            await SettleAsync(library);
            scroll.Offset.Y.Should().Be(0);
            TopRow(rows, scroll).Title.Should().Be("video 101");

            library.SelectedVideo = library.Videos[30];
            await SettleAsync(library);
            scroll.Offset = new Vector(0, scroll.Extent.Height / 3);
            await SettleAsync(library);
            var before = TopRow(rows, scroll);
            var chosen = library.SelectedVideo;
            chosen.Should().NotBeNull();

            // As many as fill whole rows of the gallery, so that its cards keep their columns
            var added = library.GalleryColumns * 3;
            await AddAsync(102, added);
            await library.RefreshCompletedDownloadAsync($"https://example.com/{101 + added}");
            await SettleAsync(library);

            library.Videos[0].Title.Should().Be($"video {101 + added}");
            var after = TopRow(rows, scroll);
            after.Title.Should().Be(before.Title);
            after.Y.Should().BeApproximately(before.Y, 1);
            library.SelectedVideo.Should().BeSameAs(chosen);
        }
        finally
        {
            window.Close();
        }
    }

    private async Task WithViewAsync(bool gallery, Func<LibraryViewModel, LibraryView, Window, ItemsControl, Task> check)
    {
        await AddAsync(1, 100);
        var library = new LibraryViewModel(new VideoRepository(_factory), _factory, folderRepository: new FolderRepository(_factory)) { PageSize = 100, SelectedSort = VideoSortBy.DateDownloaded };
        library.GatherTime = TimeSpan.FromMilliseconds(20);
        if (gallery)
            library.SetGridViewModeCommand.Execute(null);
        var view = new LibraryView { DataContext = library };
        var window = new Window { Width = 1400, Height = 900, Content = view };
        window.Show();
        try
        {
            await SettleAsync(library);
            var rows = view.FindControl<ItemsControl>(gallery ? "GalleryRowsControl" : "VideoListBox")!;
            var scroll = gallery ? view.FindControl<ScrollViewer>("GalleryScrollViewer")! : (ScrollViewer)((ListBox)rows).Scroll!;
            scroll.Offset = new Vector(0, scroll.Extent.Height / 3);
            await SettleAsync(library);
            await check(library, view, window, rows);
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task RunAsync(int milliseconds = 300)
    {
        for (var i = 0; i < milliseconds / 20; i++)
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AfterPlayback_OnlyTheRowChanges_AndTheListStaysInPlace(bool gallery) => WithViewAsync(gallery, async (library, view, _, rows) =>
    {
        var scroll = gallery ? view.FindControl<ScrollViewer>("GalleryScrollViewer")! : (ScrollViewer)((ListBox)rows).Scroll!;
        var before = TopRow(rows, scroll);
        var place = scroll.Offset;
        place.Y.Should().BeGreaterThan(0);
        // Played, then scrolled away from it
        library.SelectedVideo = library.Videos[0];
        await SettleAsync(library);
        scroll.Offset = place;
        await SettleAsync(library);
        var playedId = library.Videos[0].Id;
        await using (var context = _factory.CreateDbContext())
        {
            context.WatchHistories.Add(new WatchHistory { VideoId = playedId, IsWatched = true, PercentComplete = 100, LastWatchedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }
        var others = library.Videos.Skip(1).ToList();
        var smallest = library.Videos.Count;
        library.Videos.CollectionChanged += (_, _) => smallest = Math.Min(smallest, library.Videos.Count);

        await library.UpdatePlayedRowsAsync();
        await SettleAsync(library);

        smallest.Should().Be(100, "the list is never emptied");
        library.Videos[0].IsWatched.Should().BeTrue();
        library.SelectedVideo.Should().BeSameAs(library.Videos[0]);
        library.Videos.Skip(1).Should().Equal(others);
        scroll.Offset.Y.Should().BeApproximately(place.Y, 1);
        TopRow(rows, scroll).Title.Should().Be(before.Title);
    });

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task AfterMarking_TheListStaysInPlace(bool gallery, bool allRows) => WithViewAsync(gallery, async (library, view, _, rows) =>
    {
        var scroll = gallery ? view.FindControl<ScrollViewer>("GalleryScrollViewer")! : (ScrollViewer)((ListBox)rows).Scroll!;
        var top = TopRow(rows, scroll);
        var before = library.Videos.Single(v => v.Title == top.Title);
        scroll.Offset.Y.Should().BeGreaterThan(0);
        await using (var context = _factory.CreateDbContext())
        {
            context.WatchHistories.Add(new WatchHistory { VideoId = before.Id, IsWatched = true, PercentComplete = 100, LastWatchedAt = DateTime.UtcNow });
            await context.SaveChangesAsync();
        }

        var smallest = library.Videos.Count;
        library.Videos.CollectionChanged += (_, _) => smallest = Math.Min(smallest, library.Videos.Count);

        await library.UpdateRowsAsync(allRows ? null : [before.Id]);
        await SettleAsync(library);

        smallest.Should().Be(100, "the list is never emptied");
        library.Videos.Single(v => v.Id == before.Id).IsWatched.Should().BeTrue();
        // What is on screen, not the offset: the list only estimates the height of the rows above
        var after = TopRow(rows, scroll);
        after.Title.Should().Be(top.Title);
        after.Y.Should().BeApproximately(top.Y, 1);
    });

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task OpenMenu_StaysOpen_AndTheDownloadIsAddedWhenItCloses(bool gallery) => WithViewAsync(gallery, async (library, _, window, rows) =>
    {
        var owner = rows.GetVisualDescendants().OfType<Control>().Where(c => c.ContextMenu != null)
            .First(c => c.TranslatePoint(default, window) is { } p && p.Y is > 250 and < 600);
        var menu = owner.ContextMenu!;
        menu.Open(owner);
        await RunAsync(100);
        menu.IsOpen.Should().BeTrue();

        await AddAsync(101, 1);
        await library.RefreshCompletedDownloadAsync("https://example.com/101");
        await RunAsync();
        menu.IsOpen.Should().BeTrue("a finished download does not close the menu");
        library.Videos.Should().HaveCount(100).And.NotContain(v => v.Title == "video 101");

        menu.Close();
        await RunAsync();
        await SettleAsync(library);
        library.Videos[0].Title.Should().Be("video 101");
    });

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ButtonHeldDown_KeepsItsClick(bool gallery) => WithViewAsync(gallery, async (library, _, window, rows) =>
    {
        // The middle of a visible button that really gets the pointer
        var (button, at) = rows.GetVisualDescendants().OfType<Button>()
            .Where(b => b is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
            .Select(b => (b, p: b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), window)!.Value))
            .First(x => x.p.Y is > 250 and < 850 && window.InputHitTest(x.p) is Visual hit && x.b.IsVisualAncestorOf(hit));
        var clicks = 0;
        button.Command = null;
        button.Click += (_, e) =>
        {
            clicks++;
            e.Handled = true;
        };

        window.MouseDown(at, MouseButton.Left);
        await AddAsync(101, 1);
        await library.RefreshCompletedDownloadAsync("https://example.com/101");
        await RunAsync();
        library.Videos.Should().NotContain(v => v.Title == "video 101");
        window.MouseUp(at, MouseButton.Left);
        clicks.Should().Be(1);

        await RunAsync();
        await SettleAsync(library);
        library.Videos[0].Title.Should().Be("video 101");
    });

    [AvaloniaFact]
    public Task FinishedRowAtTheTopEdge_GoesUp_AndTheRowsUnderItStay() => WithViewAsync(false, async (library, _, _, rows) =>
    {
        var scroll = (ScrollViewer)((ListBox)rows).Scroll!;
        var first = TopRow(rows, scroll).Title;
        var next = library.Videos[library.Videos.ToList().FindIndex(v => v.Title == first) + 1];
        double YOf(Video video) => rows.ContainerFromItem(video)!.TranslatePoint(default, scroll)!.Value.Y;
        var before = YOf(next);

        await using (var context = _factory.CreateDbContext())
            await context.Videos.Where(v => v.Title == first).ExecuteUpdateAsync(s => s.SetProperty(v => v.DownloadedAt, DateTime.UtcNow));
        await library.RefreshCompletedDownloadAsync(library.Videos.Single(v => v.Title == first).Url);
        await SettleAsync(library);

        library.Videos[0].Title.Should().Be(first);
        YOf(next).Should().BeApproximately(before, 1);
    });
}
