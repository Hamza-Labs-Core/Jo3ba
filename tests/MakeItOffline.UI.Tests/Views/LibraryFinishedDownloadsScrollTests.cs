using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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
        var library = new LibraryViewModel(new VideoRepository(_factory), _factory, folderRepository: new FolderRepository(_factory)) { PageSize = 100 };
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
}
