using System;
using System.IO;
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

namespace MakeItOffline.Tests.Data;

/// <summary>
/// The Archived and Livestreams system views with their counts, and the <c>re:/pattern/</c> search, on a real database
/// with the search index.
/// </summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class ArchivedLivestreamsAndRegexTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"archive-live-regex-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    private DbContextOptions<MakeItOfflineDbContext> Options =>
        new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite($"Data Source={_path}").Options;

    private async Task<VideoRepository> RepositoryAsync()
    {
        await new DatabaseService(_path).InitializeAsync();
        return new VideoRepository(new TestDbContextFactory(Options));
    }

    private static Video Make(string title, VideoLiveStatus live = VideoLiveStatus.NotLive, string? uploader = null,
        string? description = null, int? channelId = null) => new()
        {
            Url = $"https://example.com/{Guid.NewGuid():N}",
            Title = title,
            Uploader = uploader,
            Description = description,
            Status = DownloadStatus.Queued,
            LiveStatus = live,
            ChannelId = channelId,
            CreatedAt = DateTime.UtcNow
        };

    private static LibraryFilter Show(LibraryShow show, LibraryFilter? filter = null) =>
        LibraryShowFilter.Apply(filter ?? new LibraryFilter(), show, DateTime.UtcNow);

    private static async Task<string[]> TitlesAsync(VideoRepository repository, LibraryFilter filter) =>
        (await repository.GetPageAsync(filter, VideoSortBy.Title, false, 0, 100)).Select(v => v.Title).ToArray();

    [Fact]
    public void ArchivedAndLivestreams_ShouldBeSystemViewsAfterMissing()
    {
        var views = SystemViewItem.CreateAll();

        views.Select(v => v.Show).Should().ContainInOrder(LibraryShow.Missing, LibraryShow.Livestreams, LibraryShow.Archived);
        views.Single(v => v.Show == LibraryShow.Archived).AutomationName.Should().Be("Archived view");
        views.Single(v => v.Show == LibraryShow.Livestreams).AutomationName.Should().Be("Livestreams view");
    }

    [Fact]
    public async Task Counts_ShouldIncludeArchivedAndLivestreamsAndMatchTheirLists()
    {
        var repository = await RepositoryAsync();
        var kept = await repository.AddAsync(Make("Kept one"));
        await repository.AddAsync(Make("Kept two"));
        await repository.AddAsync(Make("Upcoming show", VideoLiveStatus.Upcoming));
        await repository.AddAsync(Make("Live show", VideoLiveStatus.Live));
        await repository.AddAsync(Make("Ended show", VideoLiveStatus.WasLive));
        var archived = await repository.AddAsync(Make("Archived one"));
        (await repository.SetArchivedAsync([archived.Id, kept.Id], true)).Should().Be(2);

        var counts = await repository.GetSystemViewCountsAsync();

        counts.Archived.Should().Be(2);
        counts.Livestreams.Should().Be(2, "only upcoming and live streams are in the Livestreams view");
        counts.For(LibraryShow.Archived).Should().Be(await repository.CountAsync(Show(LibraryShow.Archived)));
        counts.For(LibraryShow.Livestreams).Should().Be(await repository.CountAsync(Show(LibraryShow.Livestreams)));
        (await TitlesAsync(repository, Show(LibraryShow.Archived))).Should().BeEquivalentTo("Archived one", "Kept one");
        (await TitlesAsync(repository, Show(LibraryShow.Livestreams))).Should().BeEquivalentTo("Upcoming show", "Live show");

        // With a search, the counts take the same path as the list
        var scoped = await repository.GetSystemViewCountsAsync(new LibraryFilter { SearchText = "show" });
        scoped.Livestreams.Should().Be(2);
        scoped.Archived.Should().Be(0);

        (await repository.SetArchivedAsync([kept.Id], false)).Should().Be(1);
        (await repository.GetSystemViewCountsAsync()).Archived.Should().Be(1);
    }

    [Fact]
    public async Task RegexSearch_ShouldMatchTitleUploaderOrDescriptionIgnoringCase()
    {
        var repository = await RepositoryAsync();
        await repository.AddAsync(Make("Episode 12 - Pilot"));
        await repository.AddAsync(Make("Episode twelve"));
        await repository.AddAsync(Make("Trailer", uploader: "Studio EP7"));
        await repository.AddAsync(Make("Notes", description: "see episode 3 for more"));

        (await TitlesAsync(repository, new LibraryFilter { SearchText = @"re:/episode \d+/" }))
            .Should().BeEquivalentTo("Episode 12 - Pilot", "Notes");
        (await TitlesAsync(repository, new LibraryFilter { SearchText = @"re:/ep\d$/" }))
            .Should().BeEquivalentTo("Trailer");
        (await repository.CountAsync(new LibraryFilter { SearchText = @"re:/episode \d+/" })).Should().Be(2);
    }

    [Fact]
    public async Task RegexSearch_ThatRunsOutOfTime_ShouldBeRemembered()
    {
        await (await RepositoryAsync()).AddAsync(Make("Episode 12"));
        await (await RepositoryAsync()).AddAsync(Make("Episode 13"));
        var filter = new LibraryFilter { SearchText = "re:/episode/" };

        var hurried = new VideoRepository(new TestDbContextFactory(Options)) { PatternScanLimit = TimeSpan.Zero };
        (await TitlesAsync(hurried, filter)).Should().HaveCount(1, "it stopped after the first video");
        hurried.WasSearchStopped(filter.SearchText).Should().BeTrue();
        hurried.WasSearchStopped("episode").Should().BeFalse();

        var patient = await RepositoryAsync();
        (await TitlesAsync(patient, filter)).Should().HaveCount(2);
        patient.WasSearchStopped(filter.SearchText).Should().BeFalse();
    }

    [Fact]
    public async Task RegexSearch_ShouldCombineWithWordsFieldsExclusionAndViews()
    {
        var repository = await RepositoryAsync();
        await repository.AddAsync(Make("Cats 2024 compilation", VideoLiveStatus.Live));
        await repository.AddAsync(Make("Cats 1999 compilation"));
        await repository.AddAsync(Make("Dogs 2024 compilation", description: "cats 2024 too"));

        (await TitlesAsync(repository, new LibraryFilter { SearchText = "cats re:/20\\d\\d/" }))
            .Should().BeEquivalentTo("Cats 2024 compilation", "Dogs 2024 compilation");
        (await TitlesAsync(repository, new LibraryFilter { SearchText = "title:re:/^cats 20/" }))
            .Should().BeEquivalentTo("Cats 2024 compilation");
        (await TitlesAsync(repository, new LibraryFilter { SearchText = "compilation -re:/^dogs/" }))
            .Should().BeEquivalentTo("Cats 2024 compilation", "Cats 1999 compilation");
        (await TitlesAsync(repository, Show(LibraryShow.Livestreams, new LibraryFilter { SearchText = "re:/20\\d\\d/" })))
            .Should().BeEquivalentTo("Cats 2024 compilation");
        (await repository.GetSystemViewCountsAsync(new LibraryFilter { SearchText = "re:/20\\d\\d/" }))
            .Should().Match<SystemViewCounts>(c => c.All == 2 && c.Livestreams == 1);
    }

    [Fact]
    public async Task InvalidRegex_ShouldNotFailTheSearchAndShouldRunTheRest()
    {
        var repository = await RepositoryAsync();
        await repository.AddAsync(Make("Alpha"));
        await repository.AddAsync(Make("Beta"));

        var filter = new LibraryFilter { SearchText = "alpha re:/(unclosed/" };

        (await TitlesAsync(repository, filter)).Should().Equal("Alpha");
        (await repository.CountAsync(filter)).Should().Be(1);
    }
}
