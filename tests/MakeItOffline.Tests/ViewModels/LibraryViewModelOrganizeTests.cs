using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using LibraryFilter = MakeItOffline.Avalonia.Models.LibraryFilter;
using WatchStateFilter = MakeItOffline.Avalonia.Models.WatchStateFilter;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// Combined filters, library folders and watched states in the Library.
/// </summary>
public sealed class LibraryViewModelOrganizeTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoRepository _videos;
    private readonly FolderRepository _folders;
    private Channel _channel = null!;

    public LibraryViewModelOrganizeTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _factory = new TestDbContextFactory(options);
        _videos = new VideoRepository(_factory);
        _folders = new FolderRepository(_factory);
    }

    public void Dispose() => _connection.Dispose();

    private async Task SeedAsync()
    {
        await using var context = _factory.CreateDbContext();
        _channel = new Channel { Url = "https://example.com/c", Name = "Channel", CreatedAt = DateTime.UtcNow };
        context.Channels.Add(_channel);
        await context.SaveChangesAsync();

        foreach (var (title, inChannel, status) in new[]
                 {
                     ("apple failed", true, DownloadStatus.Failed),
                     ("apple done", true, DownloadStatus.Complete),
                     ("banana failed", true, DownloadStatus.Failed),
                     ("apple other", false, DownloadStatus.Failed)
                 })
        {
            context.Videos.Add(new Video
            {
                Url = $"https://example.com/{title.Replace(' ', '-')}",
                Title = title,
                ChannelId = inChannel ? _channel.Id : null,
                Status = status,
                CreatedAt = DateTime.UtcNow
            });
        }

        await context.SaveChangesAsync();
    }

    private async Task<LibraryViewModel> CreateAsync()
    {
        var library = new LibraryViewModel(_videos, _factory, folderRepository: _folders, videoStateService: new VideoStateService(_factory));
        await WaitAsync(library);
        return library;
    }

    private static Task WaitAsync(LibraryViewModel library) => TestWait.ForIdleAsync(library);

    private static string[] Shown(LibraryViewModel library) => library.Videos.Select(v => v.Title).Order().ToArray();

    private async Task<int> VideoIdAsync(string title)
    {
        await using var context = _factory.CreateDbContext();
        return (await context.Videos.SingleAsync(v => v.Title == title)).Id;
    }

    [Fact]
    public async Task ChoosingAChannel_ShouldKeepTheShowChoiceAndSearch()
    {
        await SeedAsync();
        var library = await CreateAsync();

        library.StatusFilter = DownloadStatus.Failed;
        library.SearchQuery = "apple";
        await WaitAsync(library);
        Shown(library).Should().Equal("apple failed", "apple other");

        library.SelectedChannel = library.Channels.Single();
        await WaitAsync(library);

        library.StatusFilter.Should().Be(DownloadStatus.Failed);
        library.SearchQuery.Should().Be("apple");
        Shown(library).Should().Equal("apple failed");
        library.TotalCount.Should().Be(1);
    }

    [Fact]
    public async Task AllVideos_ShouldClearOnlyTheSource()
    {
        await SeedAsync();
        var library = await CreateAsync();
        library.StatusFilter = DownloadStatus.Failed;
        library.SelectedChannel = library.Channels.Single();
        await WaitAsync(library);

        library.ClearChannelFilterCommand.Execute(null);
        await WaitAsync(library);

        library.SelectedChannel.Should().BeNull();
        library.StatusFilter.Should().Be(DownloadStatus.Failed);
        Shown(library).Should().Equal("apple failed", "apple other", "banana failed");
    }

    [Fact]
    public async Task OpeningAChannelFromSubscriptions_ShouldShowAllItsVideos()
    {
        await SeedAsync();
        var library = await CreateAsync();
        library.StatusFilter = DownloadStatus.Complete;
        library.WatchFilter = WatchStateFilter.Watched;
        library.SearchQuery = "nothing";
        await WaitAsync(library);

        await library.SetChannelFilterAsync(_channel.Id);
        await WaitAsync(library);

        library.WatchFilter.Should().Be(WatchStateFilter.Any);
        Shown(library).Should().Equal("apple done", "apple failed", "banana failed");
    }

    [Fact]
    public async Task ChoosingALibraryFolder_ShouldShowItsVideosAndCombineWithShow()
    {
        await SeedAsync();
        var music = await _folders.AddAsync(new Folder { Name = "Music" });
        var rock = await _folders.AddAsync(new Folder { Name = "Rock", ParentFolderId = music.Id });
        await using (var context = _factory.CreateDbContext())
        {
            await context.Videos.Where(v => v.Title == "apple done").ExecuteUpdateAsync(s => s.SetProperty(v => v.FolderId, music.Id));
            await context.Videos.Where(v => v.Title == "banana failed").ExecuteUpdateAsync(s => s.SetProperty(v => v.FolderId, rock.Id));
        }

        var library = await CreateAsync();
        library.FolderTreeViewModel!.SelectedFolder = library.FolderTreeViewModel.FindFolder(music.Id);
        await WaitAsync(library);

        library.SelectedLibraryFolder!.Name.Should().Be("Music");
        library.IsFilteredBySource.Should().BeTrue();
        Shown(library).Should().Equal("apple done", "banana failed");

        library.IncludeSubfolders = false;
        await WaitAsync(library);
        Shown(library).Should().Equal("apple done");

        library.IncludeSubfolders = true;
        library.StatusFilter = DownloadStatus.Failed;
        await library.ApplyFilterCommand.ExecuteAsync(null);
        await WaitAsync(library);
        Shown(library).Should().Equal("banana failed");

        library.ClearChannelFilterCommand.Execute(null);
        await WaitAsync(library);
        library.SelectedLibraryFolder.Should().BeNull();
        library.FolderTreeViewModel.SelectedFolder.Should().BeNull();
        Shown(library).Should().Equal("apple failed", "apple other", "banana failed");
    }

    [Fact]
    public async Task RenamingTheChosenLibraryFolder_ShouldShowItsNewName()
    {
        await SeedAsync();
        var music = await _folders.AddAsync(new Folder { Name = "Music" });
        var library = await CreateAsync();
        var tree = library.FolderTreeViewModel!;
        tree.SelectedFolder = tree.FindFolder(music.Id);
        await WaitAsync(library);

        await tree.RenameFolderCommand.ExecuteAsync(tree.SelectedFolder);
        tree.FolderEditor!.FolderName = "Songs";
        await tree.SaveFolderEditorCommand.ExecuteAsync(null);
        await WaitAsync(library);

        library.SourceName.Should().Be("Songs");
        library.SelectedLibraryFolder!.Id.Should().Be(music.Id);
    }

    [Fact]
    public async Task DeletingTheChosenLibraryFolder_ShouldShowAllVideos()
    {
        await SeedAsync();
        var music = await _folders.AddAsync(new Folder { Name = "Music" });
        var library = await CreateAsync();
        var tree = library.FolderTreeViewModel!;
        tree.SelectedFolder = tree.FindFolder(music.Id);
        await WaitAsync(library);
        library.Videos.Should().BeEmpty();

        await tree.RequestDeleteFolderCommand.ExecuteAsync(tree.SelectedFolder);
        await tree.ConfirmDeleteFolderCommand.ExecuteAsync(null);
        await WaitAsync(library);

        library.SelectedLibraryFolder.Should().BeNull();
        library.IsFilteredBySource.Should().BeFalse();
        library.Videos.Should().HaveCount(4);
    }

    [Fact]
    public async Task ChoosingAChannel_ShouldLeaveTheLibraryFolder()
    {
        await SeedAsync();
        var music = await _folders.AddAsync(new Folder { Name = "Music" });
        var library = await CreateAsync();
        library.FolderTreeViewModel!.SelectedFolder = library.FolderTreeViewModel.FindFolder(music.Id);
        await WaitAsync(library);

        library.SelectedChannel = library.Channels.Single();
        await WaitAsync(library);

        library.SelectedLibraryFolder.Should().BeNull();
        Shown(library).Should().HaveCount(3);
    }

    [Fact]
    public async Task AddToLibraryFolder_ShouldFileTheChosenVideosAndCountThem()
    {
        await SeedAsync();
        var music = await _folders.AddAsync(new Folder { Name = "Music" });
        var library = await CreateAsync();
        library.IsSelectionMode = true;
        library.SelectedVideos.Add(library.Videos.Single(v => v.Title == "apple done"));
        library.SelectedVideos.Add(library.Videos.Single(v => v.Title == "apple other"));

        library.RequestAddToLibraryFolderCommand.Execute(null);
        library.IsLibraryFolderPickerOpen.Should().BeTrue();
        library.FolderTreeViewModel!.RootFolders.Should().ContainSingle();
        library.PickedLibraryFolder = library.FolderTreeViewModel.FindFolder(music.Id);
        await library.ConfirmAddToLibraryFolderCommand.ExecuteAsync(null);

        library.IsLibraryFolderPickerOpen.Should().BeFalse();
        library.ActionResult.Should().Contain("2 videos").And.Contain("Music").And.Contain("not moved");
        library.FolderTreeViewModel.FindFolder(music.Id)!.VideoCount.Should().Be(2);
        await using (var context = _factory.CreateDbContext())
        {
            context.Videos.Where(v => v.FolderId == music.Id).Select(v => v.Title).Order().Should().Equal("apple done", "apple other");
        }

        // One video, from its menu
        var banana = library.Videos.Single(v => v.Title == "banana failed");
        library.RequestAddToLibraryFolderCommand.Execute(banana);
        library.PickedLibraryFolder = library.FolderTreeViewModel.FindFolder(music.Id);
        await library.ConfirmAddToLibraryFolderCommand.ExecuteAsync(null);
        library.FolderTreeViewModel.FindFolder(music.Id)!.VideoCount.Should().Be(3);

        await WaitAsync(library);
        var filed = library.Videos.Single(v => v.Title == "apple done");
        await library.RemoveFromLibraryFolderCommand.ExecuteAsync(filed);
        library.FolderTreeViewModel.FindFolder(music.Id)!.VideoCount.Should().Be(2);
        await using (var context = _factory.CreateDbContext())
        {
            (await context.Videos.SingleAsync(v => v.Title == "apple done")).FolderId.Should().BeNull();
        }
    }

    [Fact]
    public async Task AddToLibraryFolder_WithoutAFolderChosen_ShouldDoNothing()
    {
        await SeedAsync();
        var library = await CreateAsync();
        library.RequestAddToLibraryFolderCommand.Execute(library.Videos.First());

        library.ConfirmAddToLibraryFolderCommand.CanExecute(null).Should().BeFalse();
        library.CancelAddToLibraryFolderCommand.Execute(null);
        library.IsLibraryFolderPickerOpen.Should().BeFalse();
    }

    [Fact]
    public async Task MarkWatched_ShouldShowTheMarkAndFilter()
    {
        await SeedAsync();
        var library = await CreateAsync();
        var apple = library.Videos.Single(v => v.Title == "apple done");

        await library.MarkWatchedCommand.ExecuteAsync(apple);
        await WaitAsync(library);
        library.Videos.Single(v => v.Title == "apple done").IsWatched.Should().BeTrue();

        library.WatchFilter = WatchStateFilter.Watched;
        await library.ApplyFilterCommand.ExecuteAsync(null);
        await WaitAsync(library);
        Shown(library).Should().Equal("apple done");

        library.WatchFilter = WatchStateFilter.Unwatched;
        await library.ApplyFilterCommand.ExecuteAsync(null);
        await WaitAsync(library);
        Shown(library).Should().NotContain("apple done").And.HaveCount(3);

        library.WatchFilter = WatchStateFilter.Any;
        await library.ApplyFilterCommand.ExecuteAsync(null);
        await WaitAsync(library);
        await library.MarkUnwatchedCommand.ExecuteAsync(library.Videos.Single(v => v.Title == "apple done"));
        await WaitAsync(library);
        library.Videos.Single(v => v.Title == "apple done").IsWatched.Should().BeFalse();
    }

    [Fact]
    public async Task MarkWatched_WithoutAVideo_ShouldMarkTheSelection()
    {
        await SeedAsync();
        var library = await CreateAsync();
        library.IsSelectionMode = true;
        foreach (var video in library.Videos.Where(v => v.Title.StartsWith("apple")).ToList())
            library.SelectedVideos.Add(video);

        await library.MarkWatchedCommand.ExecuteAsync(null);

        library.ActionResult.Should().Contain("3 videos");
        await using var context = _factory.CreateDbContext();
        context.WatchHistories.Count(w => w.IsWatched).Should().Be(3);
    }
}
