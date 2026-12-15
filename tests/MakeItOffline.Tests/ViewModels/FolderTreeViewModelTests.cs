using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.ViewModels;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// The Library's library folders: made, renamed and deleted through the dialogs, counted, and chosen.
/// </summary>
public sealed class FolderTreeViewModelTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly FolderRepository _repository;

    public FolderTreeViewModelTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _factory = new TestDbContextFactory(options);
        _repository = new FolderRepository(_factory);
    }

    public void Dispose() => _connection.Dispose();

    private async Task<FolderTreeViewModel> CreateAsync()
    {
        var tree = new FolderTreeViewModel(_repository);
        await tree.LoadFoldersCommand.ExecuteAsync(null);
        return tree;
    }

    private async Task<Folder> AddFolderAsync(string name, int? parentId = null)
        => await _repository.AddAsync(new Folder { Name = name, ParentFolderId = parentId });

    private async Task<int> AddVideoAsync(string title, int? folderId)
    {
        await using var context = _factory.CreateDbContext();
        var video = new Video { Url = $"https://example.com/{title}", Title = title, FolderId = folderId, CreatedAt = DateTime.UtcNow };
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video.Id;
    }

    private async Task<int?> FolderOfAsync(int videoId)
    {
        await using var context = _factory.CreateDbContext();
        return (await context.Videos.AsNoTracking().SingleAsync(v => v.Id == videoId)).FolderId;
    }

    [Fact]
    public async Task NewLibraryFolder_ShouldAskForItsName()
    {
        var tree = await CreateAsync();

        await tree.CreateFolderCommand.ExecuteAsync(null);
        tree.IsFolderEditorOpen.Should().BeTrue();
        tree.FolderEditor!.IsEditMode.Should().BeFalse();
        tree.FolderEditor.FolderName = "Music";
        await tree.SaveFolderEditorCommand.ExecuteAsync(null);

        tree.IsFolderEditorOpen.Should().BeFalse();
        tree.RootFolders.Select(f => f.Name).Should().Equal("Music");
        tree.SelectedFolder!.Name.Should().Be("Music");
        (await _repository.GetAllAsync()).Should().ContainSingle(f => f.Name == "Music");
    }

    [Fact]
    public async Task NewSubfolder_ShouldGoInsideItsParent()
    {
        var music = await AddFolderAsync("Music");
        var tree = await CreateAsync();

        await tree.CreateFolderCommand.ExecuteAsync(music.Id);
        tree.FolderEditor!.FolderName = "Rock";
        await tree.SaveFolderEditorCommand.ExecuteAsync(null);

        tree.FindFolder(music.Id)!.Children.Select(c => c.Name).Should().Equal("Rock");
        (await _repository.GetChildFoldersAsync(music.Id)).Should().ContainSingle(f => f.Name == "Rock");
    }

    [Fact]
    public async Task EmptyOrDuplicateName_ShouldKeepTheDialogOpen()
    {
        await AddFolderAsync("Music");
        var tree = await CreateAsync();

        await tree.CreateFolderCommand.ExecuteAsync(null);
        tree.FolderEditor!.FolderName = "  ";
        await tree.SaveFolderEditorCommand.ExecuteAsync(null);
        tree.IsFolderEditorOpen.Should().BeTrue();
        tree.FolderEditor.HasValidationError.Should().BeTrue();

        tree.FolderEditor.FolderName = "music";
        await tree.SaveFolderEditorCommand.ExecuteAsync(null);
        tree.IsFolderEditorOpen.Should().BeTrue();
        tree.FolderEditor.ValidationMessage.Should().Contain("already");

        await tree.CancelFolderEditorCommand.ExecuteAsync(null);
        tree.IsFolderEditorOpen.Should().BeFalse();
        (await _repository.GetAllAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task Rename_ShouldChangeTheName()
    {
        var music = await AddFolderAsync("Music");
        var tree = await CreateAsync();
        var folder = tree.FindFolder(music.Id)!;

        await tree.RenameFolderCommand.ExecuteAsync(folder);
        tree.FolderEditor!.IsEditMode.Should().BeTrue();
        tree.FolderEditor.FolderName.Should().Be("Music");
        tree.FolderEditor.FolderName = "Songs";
        await tree.SaveFolderEditorCommand.ExecuteAsync(null);

        tree.IsFolderEditorOpen.Should().BeFalse();
        tree.FindFolder(music.Id)!.Name.Should().Be("Songs");
        (await _repository.GetByIdAsync(music.Id))!.Name.Should().Be("Songs");
    }

    [Fact]
    public async Task DeleteWithMoveToParent_ShouldKeepTheVideosInTheParent()
    {
        var music = await AddFolderAsync("Music");
        var rock = await AddFolderAsync("Rock", music.Id);
        var punk = await AddFolderAsync("Punk", rock.Id);
        var video = await AddVideoAsync("song", rock.Id);
        var tree = await CreateAsync();

        await tree.RequestDeleteFolderCommand.ExecuteAsync(tree.FindFolder(rock.Id));
        tree.IsDeleteFolderConfirmOpen.Should().BeTrue();
        tree.CanMoveVideosToParent.Should().BeTrue();
        tree.MoveVideosToParent = true;
        await tree.ConfirmDeleteFolderCommand.ExecuteAsync(null);

        tree.IsDeleteFolderConfirmOpen.Should().BeFalse();
        (await FolderOfAsync(video)).Should().Be(music.Id);
        (await _repository.GetByIdAsync(rock.Id)).Should().BeNull();
        (await _repository.GetByIdAsync(punk.Id))!.ParentFolderId.Should().Be(music.Id, "subfolders are kept and move up");
        tree.FindFolder(music.Id)!.Children.Select(c => c.Name).Should().Equal("Punk");
    }

    [Fact]
    public async Task DeleteLeavingVideosUnsorted_ShouldKeepTheVideos()
    {
        var music = await AddFolderAsync("Music");
        var video = await AddVideoAsync("song", music.Id);
        var tree = await CreateAsync();

        await tree.RequestDeleteFolderCommand.ExecuteAsync(tree.FindFolder(music.Id));
        tree.CanMoveVideosToParent.Should().BeFalse("a top folder has no parent");
        await tree.ConfirmDeleteFolderCommand.ExecuteAsync(null);

        (await FolderOfAsync(video)).Should().BeNull();
        tree.RootFolders.Should().BeEmpty();
        await using var context = _factory.CreateDbContext();
        context.Videos.Should().ContainSingle("only the library folder is deleted, never videos");
    }

    [Fact]
    public async Task CancelDelete_ShouldKeepTheFolder()
    {
        var music = await AddFolderAsync("Music");
        var tree = await CreateAsync();

        await tree.RequestDeleteFolderCommand.ExecuteAsync(tree.FindFolder(music.Id));
        tree.CancelDeleteFolderCommand.Execute(null);

        tree.IsDeleteFolderConfirmOpen.Should().BeFalse();
        (await _repository.GetByIdAsync(music.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task Selecting_ShouldTellTheLibrary()
    {
        var music = await AddFolderAsync("Music");
        var tree = await CreateAsync();
        var chosen = new List<int?>();
        tree.SelectedFolderChanged += (_, folder) => chosen.Add(folder?.Id);

        tree.SelectedFolder = tree.FindFolder(music.Id);
        tree.SelectedFolder = null;

        chosen.Should().Equal(music.Id, null);
    }

    [Fact]
    public async Task Counts_ShouldIncludeSubfolders()
    {
        var music = await AddFolderAsync("Music");
        var rock = await AddFolderAsync("Rock", music.Id);
        await AddVideoAsync("one", music.Id);
        await AddVideoAsync("two", rock.Id);
        await AddVideoAsync("three", rock.Id);
        await AddVideoAsync("unsorted", null);

        var tree = await CreateAsync();

        tree.FindFolder(music.Id)!.VideoCount.Should().Be(3);
        tree.FindFolder(rock.Id)!.VideoCount.Should().Be(2);

        await AddVideoAsync("four", rock.Id);
        await tree.RefreshCountsAsync();
        tree.FindFolder(music.Id)!.VideoCount.Should().Be(4);
    }

    [Fact]
    public async Task ExpandingAFolder_ShouldBeRemembered()
    {
        var music = await AddFolderAsync("Music");
        await AddFolderAsync("Rock", music.Id);
        var tree = await CreateAsync();

        tree.FindFolder(music.Id)!.IsExpanded = true;

        // Saved in the background
        await TestWait.UntilAsync(async () => (await _repository.GetByIdAsync(music.Id))!.IsExpanded, "the expanded folder is saved");

        var again = await CreateAsync();
        again.FindFolder(music.Id)!.IsExpanded.Should().BeTrue();
    }
}
