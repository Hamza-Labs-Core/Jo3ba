using System;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.Data;

/// <summary>A check reads the downloaded videos of a list in groups, and saves the order of the list in groups.</summary>
public sealed class KnownDownloadsTests : IDisposable
{
    private readonly SqliteConnection _connection = TestDatabase.InMemory();
    private readonly Counter _commands = new();
    private readonly TestDbContextFactory _factory;
    private readonly VideoRepository _videos;

    public KnownDownloadsTests()
    {
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString).AddInterceptors(_commands).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _videos = new VideoRepository(_factory);
    }

    public void Dispose() => _connection.Dispose();

    private static string Id(int i) => $"v{i:0000000000}";

    private static string Url(int i) => "https://www.youtube.com/watch?v=" + Id(i);

    private async Task AddAsync(int count, Action<Video, int>? change = null)
    {
        await using var context = _factory.CreateDbContext();
        for (var i = 0; i < count; i++)
        {
            var video = new Video { Url = Url(i), Title = $"Video {i}", Status = DownloadStatus.Complete, CreatedAt = DateTime.UtcNow };
            change?.Invoke(video, i);
            context.Videos.Add(video);
        }

        await context.SaveChangesAsync();
    }

    private static SubscriptionFileCheck Check(int count) => new() { Listed = Enumerable.Range(0, count).Select(Url).ToList() };

    [Fact]
    public async Task DownloadedVideos_ShouldBeReadInGroups()
    {
        await AddAsync(450);
        var check = Check(450);
        _commands.Count = 0;

        for (var i = 0; i < 450; i++)
            (await _videos.CheckSubscriptionEntryAsync(Id(i), false, check, Url(i)))!.Title.Should().Be($"Video {i}");

        _commands.Count.Should().BeLessThan(20);
    }

    [Fact]
    public async Task AVideoDownloadedDuringTheCheck_ShouldNotBeTakenForOneToDownload()
    {
        await AddAsync(3, (video, i) => video.Status = i == 2 ? DownloadStatus.Queued : DownloadStatus.Complete);
        var check = Check(3);
        await _videos.CheckSubscriptionEntryAsync(Id(0), false, check, Url(0));
        await using (var context = _factory.CreateDbContext())
            await context.Videos.ExecuteUpdateAsync(set => set.SetProperty(v => v.Status, DownloadStatus.Complete));

        (await _videos.CheckSubscriptionEntryAsync(Id(2), false, check, Url(2)))!.IsDownloaded.Should().BeTrue();
    }

    [Fact]
    public async Task AGroupThatIsOldOrWasUsed_ShouldBeReadAgain()
    {
        await AddAsync(3);
        var check = Check(3);
        async Task<string> TitleAsync(int i) => (await _videos.CheckSubscriptionEntryAsync(Id(i), false, check, Url(i)))!.Title;
        await TitleAsync(0);
        await using (var context = _factory.CreateDbContext())
            await context.Videos.ExecuteUpdateAsync(set => set.SetProperty(v => v.Title, "Renamed"));

        (await TitleAsync(0)).Should().Be("Renamed", "an address listed twice is looked up again");
        check.Known.MaxAge = TimeSpan.Zero;
        (await TitleAsync(1)).Should().Be("Renamed", "the check may have waited for a site since");
    }

    [Fact]
    public async Task AnAddressStoredTwice_ShouldGiveTheDownloadedVideo()
    {
        await AddAsync(2, (video, i) =>
        {
            video.Url = Url(0);
            video.Status = i == 0 ? DownloadStatus.Queued : DownloadStatus.Complete;
        });

        (await _videos.CheckSubscriptionEntryAsync(Id(0), false, Check(2), Url(0)))!.Title.Should().Be("Video 1");
    }

    [Fact]
    public async Task TheOrderOfALongList_ShouldBeSavedInGroups()
    {
        var file = new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        await AddAsync(450, (video, i) =>
        {
            video.UploadDate = i is < 2 or 449 ? file : null;
            video.UploadDateFromFile = i < 2;
        });
        int[] ids;
        await using (var context = _factory.CreateDbContext())
            ids = await context.Videos.OrderBy(v => v.Id).Select(v => v.Id).ToArrayAsync();
        var listed = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        _commands.Count = 0;

        var changed = await _videos.SaveListOrderAsync([ids.Select((id, i) => new ListedVideo(id, i == 1 ? null : listed)).ToList()]);

        changed.Should().Be(450);
        _commands.Count.Should().BeLessThan(10);
        await using var after = _factory.CreateDbContext();
        var videos = await after.Videos.OrderBy(v => v.Id).ToListAsync();
        videos.Should().OnlyContain(v => v.ListRank != null);
        videos.Select(v => v.ListRank).Should().OnlyHaveUniqueItems();
        videos[0].UploadDate.Should().BeNull("the list knows better than the date of the file");
        videos[0].UploadDateFromFile.Should().BeFalse();
        videos[0].ListedDate.Should().Be(listed);
        videos[1].UploadDate.Should().Be(file, "the list gave no date");
        videos[1].UploadDateFromFile.Should().BeTrue();
        videos[449].UploadDate.Should().Be(file, "a date from the site stays");
        videos[449].ListedDate.Should().BeNull();
        // Stored like the dates EF writes, or sorting them as text would go wrong
        (await after.Videos.CountAsync(v => v.ListedDate == listed)).Should().Be(448);
        var place = await after.Database.SqlQueryRaw<string>("SELECT typeof(ListedDate) || typeof(ListRank) || typeof(CreatedAt) AS Value FROM Videos").Distinct().ToListAsync();
        place.Should().BeEquivalentTo("textintegertext", "nullintegertext");
    }

    private sealed class Counter : DbCommandInterceptor
    {
        public int Count;

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }
}
