using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Models.Search;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;
using DownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// The Library's search: Relevance while searching, the advanced filters panel, and saved searches.
/// </summary>
public sealed class LibraryViewModelSearchTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly LibraryViewModel _viewModel;

    public LibraryViewModelSearchTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);

        var channel = new Channel { Name = "Talks", Url = "https://example.com/talks", ChannelId = "talks" };
        _context.Channels.Add(channel);
        _context.SaveChanges();
        for (var i = 1; i <= 6; i++)
        {
            _context.Videos.Add(new Video
            {
                Url = $"https://example.com/v{i}",
                Title = i % 2 == 0 ? $"Long talk {i}" : $"Short clip {i}",
                Uploader = i % 2 == 0 ? "Even uploader" : "Odd uploader",
                ChannelId = i <= 3 ? channel.Id : null,
                Duration = TimeSpan.FromMinutes(i * 10),
                Status = i == 6 ? DownloadStatus.Failed : DownloadStatus.Complete,
                CreatedAt = DateTime.UtcNow.AddHours(-i),
                DownloadedAt = DateTime.UtcNow.AddHours(-i)
            });
        }

        _context.SaveChanges();
        _viewModel = new LibraryViewModel(new VideoRepository(_contextFactory), _contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    private async Task LoadedAsync(int count)
    {
        // Waits out the pause after typing and every load it starts, so the count is the final one
        await TestWait.ForIdleAsync(_viewModel);
        _viewModel.TotalCount.Should().Be(count, $"{count} videos are listed");
    }

    [Fact]
    public async Task Search_ShouldSortByRelevanceAndClearingShouldBringTheSortBack()
    {
        await LoadedAsync(6);
        _viewModel.SelectedSort = VideoSortBy.Title;

        _viewModel.SearchQuery = "talk";

        _viewModel.SelectedSort.Should().Be(VideoSortBy.Relevance);
        _viewModel.HasSearchText.Should().BeTrue();
        await LoadedAsync(3);

        _viewModel.SearchQuery = string.Empty;

        _viewModel.SelectedSort.Should().Be(VideoSortBy.Title);
        _viewModel.HasSearchText.Should().BeFalse();
        await LoadedAsync(6);
    }

    [Fact]
    public async Task SortChosenDuringASearch_ShouldStayAfterIt()
    {
        await LoadedAsync(6);
        _viewModel.SearchQuery = "talk";
        _viewModel.SelectedSort = VideoSortBy.Duration;

        _viewModel.SearchQuery = string.Empty;

        _viewModel.SelectedSort.Should().Be(VideoSortBy.Duration);
    }

    [Fact]
    public async Task AdvancedFilters_ShouldNarrowTheListOnApplyAndResetShouldShowAll()
    {
        await LoadedAsync(6);

        _viewModel.Filters.Uploader = "even";
        _viewModel.Filters.MinDurationMinutes = 30;
        _viewModel.CurrentFilter.Uploader.Should().BeNull("nothing changes before Apply");

        _viewModel.Filters.ApplyCommand.Execute(null);

        _viewModel.Filters.ActiveCount.Should().Be(2);
        _viewModel.Filters.ButtonLabel.Should().Be("Filters (2)");
        await LoadedAsync(2);
        _viewModel.Videos.Select(v => v.Title).Should().BeEquivalentTo("Long talk 4", "Long talk 6");

        _viewModel.Filters.ResetCommand.Execute(null);

        _viewModel.Filters.ActiveCount.Should().Be(0);
        _viewModel.Filters.ButtonLabel.Should().Be("Filters");
        _viewModel.Filters.Uploader.Should().BeNull();
        await LoadedAsync(6);
    }

    [Fact]
    public async Task SaveSearch_ShouldKeepTheWholeFilterAndApplyingItShouldPutItBack()
    {
        await LoadedAsync(6);
        _viewModel.StatusFilter = DownloadStatus.Failed;
        _viewModel.SearchQuery = "talk";
        _viewModel.Filters.Uploader = "Even";
        _viewModel.Filters.ApplyCommand.Execute(null);
        await LoadedAsync(1);
        var expected = _viewModel.CurrentFilter;

        _viewModel.Filters.RequestSaveCommand.Execute(null);
        _viewModel.IsSavedSearchDialogOpen.Should().BeTrue();
        _viewModel.SavedSearchName = "Failed talks";
        await _viewModel.ConfirmSavedSearchNameCommand.ExecuteAsync(null);

        _viewModel.IsSavedSearchDialogOpen.Should().BeFalse();
        _viewModel.SavedSearches.Should().ContainSingle(s => s.Name == "Failed talks");

        // Everything cleared, then the saved search puts it back
        _viewModel.StatusFilter = null;
        _viewModel.SearchQuery = string.Empty;
        _viewModel.Filters.ResetCommand.Execute(null);
        await LoadedAsync(6);
        var restored = false;
        _viewModel.FiltersRestored += (_, _) => restored = true;

        await _viewModel.ApplySavedSearchCommand.ExecuteAsync(_viewModel.SavedSearches[0]);

        restored.Should().BeTrue();
        _viewModel.CurrentFilter.Should().Be(expected);
        await LoadedAsync(1);
        _viewModel.SavedSearches[0].UseCount.Should().Be(0, "the list is not reloaded on every use");
    }

    [Fact]
    public async Task SaveSearch_ShouldRefuseAnEmptyOrTakenName()
    {
        await LoadedAsync(6);
        _viewModel.RequestSaveSearchCommand.Execute(null);
        await _viewModel.ConfirmSavedSearchNameCommand.ExecuteAsync(null);
        _viewModel.HasSavedSearchNameError.Should().BeTrue();

        _viewModel.SavedSearchName = "Mine";
        await _viewModel.ConfirmSavedSearchNameCommand.ExecuteAsync(null);
        _viewModel.RequestSaveSearchCommand.Execute(null);
        _viewModel.SavedSearchName = "mine";
        await _viewModel.ConfirmSavedSearchNameCommand.ExecuteAsync(null);

        _viewModel.SavedSearchNameError.Should().Contain("already exists");
        _viewModel.SavedSearches.Should().ContainSingle();
    }

    [Fact]
    public async Task SavedSearch_ShouldBeRenamedPinnedAndDeleted()
    {
        await LoadedAsync(6);
        foreach (var name in new[] { "First", "Second" })
        {
            _viewModel.RequestSaveSearchCommand.Execute(null);
            _viewModel.SavedSearchName = name;
            await _viewModel.ConfirmSavedSearchNameCommand.ExecuteAsync(null);
        }

        var second = _viewModel.SavedSearches.Single(s => s.Name == "Second");
        await _viewModel.ToggleSavedSearchFavoriteCommand.ExecuteAsync(_viewModel.SavedSearches.Single(s => s.Name == "First"));
        _viewModel.SavedSearches[0].Name.Should().Be("First", "a pinned search comes first");
        _viewModel.SavedSearches[0].IsFavorite.Should().BeTrue();

        _viewModel.RequestRenameSavedSearchCommand.Execute(second);
        _viewModel.SavedSearchName.Should().Be("Second");
        _viewModel.SavedSearchName = "Renamed";
        await _viewModel.ConfirmSavedSearchNameCommand.ExecuteAsync(null);
        _viewModel.SavedSearches.Select(s => s.Name).Should().Equal("First", "Renamed");

        await _viewModel.DeleteSavedSearchCommand.ExecuteAsync(_viewModel.SavedSearches[1]);
        _viewModel.SavedSearches.Select(s => s.Name).Should().Equal("First");
    }

    [Fact]
    public async Task SavedSearchWithPartsThatNoLongerExist_ShouldApplyTheRestAndSaySo()
    {
        await LoadedAsync(6);
        var service = new MakeItOffline.Avalonia.Services.SavedSearchService(_contextFactory);
        var saved = await service.AddAsync(SavedLibrarySearch.Create("Gone", new LibraryFilter
        {
            ChannelId = 999,
            LibraryFolderId = 998,
            TagId = 997,
            SearchText = "talk"
        }));

        await _viewModel.ApplySavedSearchCommand.ExecuteAsync(saved);

        _viewModel.ActionResult.Should().Contain("Some parts of this search no longer exist");
        _viewModel.IsActionError.Should().BeFalse();
        _viewModel.CurrentFilter.ChannelId.Should().BeNull();
        _viewModel.CurrentFilter.LibraryFolderId.Should().BeNull();
        _viewModel.CurrentFilter.TagId.Should().BeNull();
        _viewModel.SearchQuery.Should().Be("talk");
        await LoadedAsync(3);
    }

    [Fact]
    public async Task SavedSearchOfAChannel_ShouldShowThatChannel()
    {
        await LoadedAsync(6);
        var channelId = _context.Channels.Single().Id;
        var service = new MakeItOffline.Avalonia.Services.SavedSearchService(_contextFactory);
        var saved = await service.AddAsync(SavedLibrarySearch.Create("Channel", new LibraryFilter { ChannelId = channelId }));

        await _viewModel.ApplySavedSearchCommand.ExecuteAsync(saved);

        _viewModel.SelectedChannel!.Id.Should().Be(channelId);
        _viewModel.HasActionResult.Should().BeFalse();
        await LoadedAsync(3);
    }

    /// <summary>Tags "lecture" on the two shortest long talks, and a collection with the first video.</summary>
    private (Tag Tag, Collection Collection) AddTagAndCollection()
    {
        var videos = _context.Videos.OrderBy(v => v.Id).ToList();
        var tag = new Tag { Name = "lecture", CreatedAt = DateTime.UtcNow };
        tag.Videos.Add(videos[1]);
        tag.Videos.Add(videos[3]);
        var collection = new Collection { Name = "Watch first", CreatedAt = DateTime.UtcNow };
        collection.Videos.Add(videos[1]);
        _context.Tags.Add(tag);
        _context.Collections.Add(collection);
        _context.SaveChanges();
        return (tag, collection);
    }

    [Fact]
    public async Task TagFilter_ShouldCountAsAnAdvancedFilterAndResetShouldClearIt()
    {
        var (tag, _) = AddTagAndCollection();
        await LoadedAsync(6);
        await _viewModel.LoadTagsAsync();

        _viewModel.SelectedTagFilter = _viewModel.AllTags.Single(t => t.Id == tag.Id);

        _viewModel.Filters.ActiveCount.Should().Be(1);
        _viewModel.Filters.ButtonLabel.Should().Be("Filters (1)");
        await LoadedAsync(2);

        _viewModel.Filters.ResetCommand.Execute(null);

        _viewModel.SelectedTagFilter.Should().BeNull();
        _viewModel.Filters.ActiveCount.Should().Be(0);
        await LoadedAsync(6);
    }

    [Fact]
    public async Task SavedSearchWithTagAndCollection_ShouldChooseThemInTheLibrary()
    {
        var (tag, collection) = AddTagAndCollection();
        await LoadedAsync(6);
        await _viewModel.LoadTagsAsync();
        await _viewModel.LoadCollectionsAsync();
        var service = new MakeItOffline.Avalonia.Services.SavedSearchService(_contextFactory);
        var saved = await service.AddAsync(SavedLibrarySearch.Create("Tagged", new LibraryFilter { TagId = tag.Id, CollectionId = collection.Id }));

        await _viewModel.ApplySavedSearchCommand.ExecuteAsync(saved);

        _viewModel.SelectedTagFilter!.Id.Should().Be(tag.Id);
        _viewModel.SelectedCollection!.Id.Should().Be(collection.Id);
        _viewModel.Filters.Restored.TagId.Should().BeNull("the tag is chosen in the Library, not kept aside");
        _viewModel.CurrentFilter.TagId.Should().Be(tag.Id);
        _viewModel.CurrentFilter.CollectionId.Should().Be(collection.Id);
        await LoadedAsync(1);

        // Saving again keeps both
        _viewModel.RequestSaveSearchCommand.Execute(null);
        _viewModel.SavedSearchName = "Tagged again";
        await _viewModel.ConfirmSavedSearchNameCommand.ExecuteAsync(null);
        var again = SavedLibrarySearch.ToFilter(_viewModel.SavedSearches.Single(s => s.Name == "Tagged again"));
        again.TagId.Should().Be(tag.Id);
        again.CollectionId.Should().Be(collection.Id);
    }
}
