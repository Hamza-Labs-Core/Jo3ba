using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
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
/// Organising the Library: tags, collections, dropping onto library folders, and channels in library folders.
/// </summary>
public sealed class LibraryViewModelTagsAndCollectionsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly VideoRepository _videos;
    private readonly FolderRepository _folders;
    private readonly TagRepository _tags;
    private readonly CollectionRepository _collections;

    public LibraryViewModelTagsAndCollectionsTests()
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
        _tags = new TagRepository(_factory);
        _collections = new CollectionRepository(_factory);
    }

    public void Dispose() => _connection.Dispose();

    private async Task<Channel> SeedAsync()
    {
        await using var context = _factory.CreateDbContext();
        var channel = new Channel { Url = "https://example.com/c", Name = "Channel", CreatedAt = DateTime.UtcNow, DownloadFolder = "D:\\Channel" };
        context.Channels.Add(channel);
        await context.SaveChangesAsync();
        foreach (var (title, inChannel) in new[] { ("apple", true), ("banana", true), ("cherry", false), ("date", false) })
        {
            context.Videos.Add(new Video
            {
                Url = $"https://example.com/{title}",
                Title = title,
                ChannelId = inChannel ? channel.Id : null,
                Status = DownloadStatus.Complete,
                FilePath = $"D:\\Channel\\{title}.mp4",
                CreatedAt = DateTime.UtcNow
            });
        }

        await context.SaveChangesAsync();
        return channel;
    }

    private async Task<LibraryViewModel> CreateAsync(MakeItOffline.Avalonia.Models.AppSettings? settings = null)
    {
        var library = new LibraryViewModel(_videos, _factory, folderRepository: _folders, settings: settings,
            videoStateService: new VideoStateService(_factory), tagRepository: _tags, collectionRepository: _collections);
        await WaitAsync(library);
        return library;
    }

    private static Task WaitAsync(LibraryViewModel library) => TestWait.ForIdleAsync(library);

    private static string[] Shown(LibraryViewModel library) => library.Videos.Select(v => v.Title).Order().ToArray();

    private async Task<int> IdAsync(string title)
    {
        await using var context = _factory.CreateDbContext();
        return (await context.Videos.SingleAsync(v => v.Title == title)).Id;
    }

    private async Task<Tag> TagAsync(string name, params string[] titles)
    {
        var tag = await _tags.AddAsync(new Tag { Name = name });
        foreach (var title in titles)
            await _tags.AddTagToVideoAsync(tag.Id, await IdAsync(title));
        return tag;
    }

    [Fact]
    public async Task Tags_ShouldBeListedMostUsedFirstWithCounts()
    {
        await SeedAsync();
        await TagAsync("rare", "apple");
        await TagAsync("common", "apple", "banana", "cherry");
        var library = await CreateAsync();

        library.AllTags.Select(t => (t.Name, t.VideoCount)).Should().Equal(("common", 3), ("rare", 1));
        library.HasTags.Should().BeTrue();
    }

    [Fact]
    public async Task TagFilter_ShouldCombineWithTheChannelAndAllVideosShouldClearIt()
    {
        var channel = await SeedAsync();
        var tag = await TagAsync("fruit", "apple", "cherry");
        var library = await CreateAsync();

        library.FilterByTagCommand.Execute(tag);
        await WaitAsync(library);
        Shown(library).Should().Equal("apple", "cherry");
        library.IsTagsSectionOpen.Should().BeTrue();
        library.SourceName.Should().Be("#fruit");

        library.SelectedChannel = library.Channels.Single(c => c.Id == channel.Id);
        await WaitAsync(library);
        Shown(library).Should().Equal("apple");
        library.SelectedTagFilter.Should().NotBeNull("a tag combines with a channel");

        library.ClearChannelFilterCommand.Execute(null);
        await WaitAsync(library);
        library.SelectedTagFilter.Should().BeNull();
        Shown(library).Should().HaveCount(4);
    }

    [Fact]
    public async Task TagEditor_ShouldSaveEachChangeAndShowTheChipInTheRow()
    {
        await SeedAsync();
        var library = await CreateAsync();
        var apple = library.Videos.Single(v => v.Title == "apple");

        await library.EditTagsCommand.ExecuteAsync(apple);
        library.IsTagEditorOpen.Should().BeTrue();
        library.TagEditor!.SearchQuery = "lecture";
        await library.TagEditor.AddOrCreateFromSearchCommand.ExecuteAsync(null);
        await library.CloseTagEditorCommand.ExecuteAsync(null);
        await WaitAsync(library);

        library.IsTagEditorOpen.Should().BeFalse();
        library.Videos.Single(v => v.Title == "apple").Tags.Select(t => t.Name).Should().Equal("lecture");
        library.AllTags.Should().ContainSingle(t => t.Name == "lecture" && t.VideoCount == 1);
    }

    [Fact]
    public async Task TagEditorForTheSelection_ShouldTagEveryVideo()
    {
        await SeedAsync();
        var library = await CreateAsync();
        library.IsSelectionMode = true;
        library.SelectedVideos.Add(library.Videos.Single(v => v.Title == "apple"));
        library.SelectedVideos.Add(library.Videos.Single(v => v.Title == "date"));

        await library.EditTagsCommand.ExecuteAsync(null);
        library.TagEditorTitle.Should().Contain("2 videos");
        library.TagEditor!.SearchQuery = "keep";
        await library.TagEditor.AddOrCreateFromSearchCommand.ExecuteAsync(null);
        await library.CloseTagEditorCommand.ExecuteAsync(null);

        (await _tags.GetUsageCountsAsync()).Values.Should().Equal(2);
    }

    [Fact]
    public async Task ManageTags_ShouldOpenTheManagerAndRefreshAfterADelete()
    {
        await SeedAsync();
        await TagAsync("gone", "apple");
        var library = await CreateAsync();

        await library.ManageTagsCommand.ExecuteAsync(null);
        var manager = library.TagManager!;
        manager.SelectedTag = manager.Tags.Single();
        await TestWait.UntilAsync(() => manager.TagName == "gone", "the tag opens for editing");
        manager.RequestDeleteTagCommand.Execute(null);
        await manager.ConfirmDeleteTagCommand.ExecuteAsync(null);
        await WaitAsync(library);

        library.AllTags.Should().BeEmpty();
        (await _videos.CountAsync(new MakeItOffline.Avalonia.Models.LibraryFilter())).Should().Be(4, "deleting a tag keeps its videos");
        library.CloseTagManagerCommand.Execute(null);
        library.IsTagManagerOpen.Should().BeFalse();
    }

    [Fact]
    public async Task NewCollection_ShouldRefuseEmptyAndDuplicateNames()
    {
        await SeedAsync();
        var library = await CreateAsync();

        library.NewCollectionCommand.Execute(null);
        await library.SaveCollectionEditorCommand.ExecuteAsync(null);
        library.CollectionEditorError.Should().Contain("name");

        library.CollectionEditor!.Name = "Best talks";
        library.CollectionEditor.Description = "The good ones";
        await library.SaveCollectionEditorCommand.ExecuteAsync(null);
        library.IsCollectionEditorOpen.Should().BeFalse();
        library.Collections.Should().ContainSingle(c => c.Name == "Best talks" && c.Description == "The good ones");

        library.NewCollectionCommand.Execute(null);
        library.CollectionEditor!.Name = "best TALKS";
        await library.SaveCollectionEditorCommand.ExecuteAsync(null);
        library.CollectionEditorError.Should().Contain("already");
    }

    [Fact]
    public async Task Collection_ShouldCollectSelectedVideosAndShowThem()
    {
        var channel = await SeedAsync();
        var collection = await _collections.CreateAsync("Kids");
        var library = await CreateAsync();
        library.SelectedChannel = library.Channels.Single(c => c.Id == channel.Id);
        await WaitAsync(library);
        library.IsSelectionMode = true;
        library.SelectAllCommand.Execute(null);

        library.RequestAddToCollectionCommand.Execute(null);
        library.CollectionPickerTitle.Should().Be("Add 2 videos to:");
        library.PickedCollection = library.Collections.Single();
        await library.ConfirmAddToCollectionCommand.ExecuteAsync(null);
        library.ActionResult.Should().Contain("Added 2 videos");

        // The same videos again are not added twice
        library.RequestAddToCollectionCommand.Execute(library.Videos.Single(v => v.Title == "apple"));
        library.PickedCollection = library.Collections.Single();
        await library.ConfirmAddToCollectionCommand.ExecuteAsync(null);
        library.ActionResult.Should().Contain("already in it");
        (await _collections.GetVideoCountAsync(collection.Id)).Should().Be(2);

        library.SelectedCollection = library.Collections.Single();
        await WaitAsync(library);
        library.SelectedChannel.Should().BeNull("a collection replaces the channel");
        library.IsViewingCollection.Should().BeTrue();
        Shown(library).Should().Equal("apple", "banana");
        library.Collections.Single().VideoCount.Should().Be(2);

        await library.RemoveFromCollectionCommand.ExecuteAsync(library.Videos.Single(v => v.Title == "apple"));
        await WaitAsync(library);
        Shown(library).Should().Equal("banana");
    }

    [Fact]
    public async Task DeletingACollection_ShouldKeepItsVideos()
    {
        await SeedAsync();
        var collection = await _collections.CreateAsync("Temp");
        await _collections.AddVideoToCollectionAsync(collection.Id, await IdAsync("apple"));
        var library = await CreateAsync();
        library.SelectedCollection = library.Collections.Single();
        await WaitAsync(library);

        library.RequestDeleteCollectionCommand.Execute(library.Collections.Single());
        library.IsDeleteCollectionConfirmOpen.Should().BeTrue();
        await library.ConfirmDeleteCollectionCommand.ExecuteAsync(null);
        await WaitAsync(library);

        library.Collections.Should().BeEmpty();
        library.SelectedCollection.Should().BeNull();
        Shown(library).Should().HaveCount(4);
    }

    [Fact]
    public async Task RenamingACollection_ShouldKeepItsVideos()
    {
        await SeedAsync();
        var collection = await _collections.CreateAsync("Old");
        await _collections.AddVideoToCollectionAsync(collection.Id, await IdAsync("apple"));
        var library = await CreateAsync();

        library.RenameCollectionCommand.Execute(library.Collections.Single());
        library.CollectionEditorTitle.Should().Be("Rename collection");
        library.CollectionEditor!.Name = "New";
        library.CollectionEditorColor = library.CollectionColors[1];
        await library.SaveCollectionEditorCommand.ExecuteAsync(null);

        var renamed = library.Collections.Single();
        renamed.Name.Should().Be("New");
        renamed.Color.Should().Be(library.CollectionColors[1].Hex);
        renamed.VideoCount.Should().Be(1);
    }

    [Fact]
    public async Task DraggedVideo_ShouldCarryTheSelectionOnlyWhenItIsPartOfIt()
    {
        await SeedAsync();
        var library = await CreateAsync();
        var apple = library.Videos.Single(v => v.Title == "apple");
        var banana = library.Videos.Single(v => v.Title == "banana");
        var cherry = library.Videos.Single(v => v.Title == "cherry");

        library.GetDraggedVideoIds(apple).Should().Equal(apple.Id);

        library.IsSelectionMode = true;
        library.SelectedVideos.Add(apple);
        library.SelectedVideos.Add(banana);
        library.GetDraggedVideoIds(banana).Should().BeEquivalentTo([apple.Id, banana.Id]);
        library.GetDraggedVideoIds(cherry).Should().Equal(cherry.Id);
    }

    [Fact]
    public async Task DroppingVideosOnAFolder_ShouldAddThemWithoutMovingFiles()
    {
        await SeedAsync();
        var music = await _folders.AddAsync(new Folder { Name = "Music" });
        var library = await CreateAsync();
        await library.FolderTreeViewModel!.LoadFoldersCommand.ExecuteAsync(null);
        library.IsSelectionMode = true;
        library.SelectedVideos.Add(library.Videos.Single(v => v.Title == "apple"));
        library.SelectedVideos.Add(library.Videos.Single(v => v.Title == "cherry"));
        var ids = library.GetDraggedVideoIds(library.SelectedVideos[0]);

        await library.DropVideosOnLibraryFolderAsync(ids, library.FolderTreeViewModel.FindFolder(music.Id)!);

        library.ActionResult.Should().Contain("Added 2 videos").And.Contain("Files on disk were not moved");
        library.SelectedVideos.Should().BeEmpty();
        await using var context = _factory.CreateDbContext();
        (await context.Videos.Where(v => v.FolderId == music.Id).Select(v => v.Title).OrderBy(t => t).ToListAsync())
            .Should().Equal("apple", "cherry");
        (await context.Videos.Select(v => v.FilePath).ToListAsync()).Should().AllSatisfy(p => p.Should().StartWith("D:\\Channel\\"));
        library.FolderTreeViewModel.FindFolder(music.Id)!.VideoCount.Should().Be(2);
    }

    [Fact]
    public async Task DroppingVideosOnAFolder_ShouldAskFirst_WhileTheSettingIsOn()
    {
        await SeedAsync();
        var music = await _folders.AddAsync(new Folder { Name = "Music" });
        var library = await CreateAsync(new MakeItOffline.Avalonia.Models.AppSettings());
        await library.FolderTreeViewModel!.LoadFoldersCommand.ExecuteAsync(null);
        var folder = library.FolderTreeViewModel.FindFolder(music.Id)!;
        int[] ids = [library.Videos.Single(v => v.Title == "apple").Id, library.Videos.Single(v => v.Title == "cherry").Id];
        async Task<int> InMusicAsync()
        {
            await using var context = _factory.CreateDbContext();
            return await context.Videos.CountAsync(v => v.FolderId == music.Id);
        }

        await library.DropVideosOnLibraryFolderAsync(ids, folder);
        library.IsMoveVideosConfirmOpen.Should().BeTrue();
        library.VideosPendingMove!.Question.Should().Contain("2").And.Contain("Music");
        library.CancelMoveVideosCommand.Execute(null);
        library.IsMoveVideosConfirmOpen.Should().BeFalse();
        (await InMusicAsync()).Should().Be(0);

        await library.DropVideosOnLibraryFolderAsync(ids, folder);
        await library.ConfirmMoveVideosCommand.ExecuteAsync(null);
        library.IsMoveVideosConfirmOpen.Should().BeFalse();
        (await InMusicAsync()).Should().Be(2);
    }

    [Fact]
    public async Task DroppingAFolderOnItsSubfolder_ShouldShowWhyNot()
    {
        await SeedAsync();
        var music = await _folders.AddAsync(new Folder { Name = "Music" });
        var rock = await _folders.AddAsync(new Folder { Name = "Rock", ParentFolderId = music.Id });
        var library = await CreateAsync();
        await library.FolderTreeViewModel!.LoadFoldersCommand.ExecuteAsync(null);
        var tree = library.FolderTreeViewModel;

        await library.DropFolderOnLibraryFolderAsync(tree.FindFolder(music.Id)!, tree.FindFolder(rock.Id)!);

        library.IsActionError.Should().BeTrue();
        library.ActionResult.Should().Contain("own subfolder");
    }

    [Fact]
    public async Task ChannelInALibraryFolder_ShouldBeAddedFromItsMenuAndShowItsVideos()
    {
        var channel = await SeedAsync();
        var music = await _folders.AddAsync(new Folder { Name = "Music" });
        var library = await CreateAsync();
        await library.FolderTreeViewModel!.LoadFoldersCommand.ExecuteAsync(null);

        library.RequestAddChannelToLibraryFolderCommand.Execute(library.Channels.Single());
        library.IsLibraryFolderPickerOpen.Should().BeTrue();
        library.LibraryFolderPickerTitle.Should().Contain("Channel");
        library.PickedLibraryFolder = library.FolderTreeViewModel.FindFolder(music.Id);
        await library.ConfirmAddToLibraryFolderCommand.ExecuteAsync(null);

        library.ActionResult.Should().Contain("also ones downloaded later");
        library.Channels.Single().LibraryFolderId.Should().Be(music.Id);
        library.FolderTreeViewModel.FindFolder(music.Id)!.Sources.Should().ContainSingle(s => s.Name == "Channel");

        library.FolderTreeViewModel.SelectedFolder = library.FolderTreeViewModel.FindFolder(music.Id);
        await WaitAsync(library);
        Shown(library).Should().Equal("apple", "banana");

        // From the tree, the channel itself
        library.FolderTreeViewModel.SelectedNode = library.FolderTreeViewModel.FindFolder(music.Id)!.Sources.Single();
        await WaitAsync(library);
        library.SelectedChannel!.Id.Should().Be(channel.Id);

        await library.RemoveChannelFromLibraryFolderCommand.ExecuteAsync(library.Channels.Single());
        library.Channels.Single().LibraryFolderId.Should().BeNull();
        await using var context = _factory.CreateDbContext();
        (await context.Channels.SingleAsync()).DownloadFolder.Should().Be("D:\\Channel", "library folders never change where files go");
    }
}
