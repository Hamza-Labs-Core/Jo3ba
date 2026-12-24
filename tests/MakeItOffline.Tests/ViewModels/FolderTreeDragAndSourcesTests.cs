using System;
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

namespace MakeItOffline.Tests.ViewModels;

/// <summary>
/// The library folder tree: folders nested by dragging (never into their own subfolders), and the channels and
/// playlists shown inside folders, counted with their videos.
/// </summary>
public sealed class FolderTreeDragAndSourcesTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly FolderRepository _repository;

    public FolderTreeDragAndSourcesTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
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

    private async Task<Channel> AddChannelAsync(string name, int videos)
    {
        await using var context = _factory.CreateDbContext();
        var channel = new Channel { Url = $"https://example.com/{name}", Name = name, CreatedAt = DateTime.UtcNow };
        context.Channels.Add(channel);
        await context.SaveChangesAsync();
        for (var i = 0; i < videos; i++)
        {
            context.Videos.Add(new Video { Url = $"https://example.com/{name}/{i}", Title = $"{name} {i}", ChannelId = channel.Id, CreatedAt = DateTime.UtcNow });
        }

        await context.SaveChangesAsync();
        return channel;
    }

    [Fact]
    public async Task FolderOntoItsOwnSubfolder_ShouldBeRefusedWithAReason()
    {
        var music = await AddFolderAsync("Music");
        var rock = await AddFolderAsync("Rock", music.Id);
        await AddFolderAsync("Classic", rock.Id);
        var tree = await CreateAsync();
        var musicVm = tree.FindFolder(music.Id)!;
        var classicVm = tree.GetAllFolders().Single(f => f.Name == "Classic");

        FolderTreeViewModel.WhyFolderCannotMove(musicVm, classicVm).Should().Contain("own subfolder");
        FolderTreeViewModel.WhyFolderCannotMove(musicVm, musicVm).Should().Contain("inside itself");
        FolderTreeViewModel.WhyFolderCannotMove(classicVm, musicVm).Should().BeNull();

        var (message, refused) = await tree.NestFolderAsync(musicVm, classicVm);

        refused.Should().BeTrue();
        message.Should().Contain("Music");
        (await _repository.GetByIdAsync(music.Id))!.ParentFolderId.Should().BeNull("nothing was moved");
    }

    [Fact]
    public async Task FolderOntoAnother_ShouldNestIt()
    {
        var music = await AddFolderAsync("Music");
        var science = await AddFolderAsync("Science");
        var tree = await CreateAsync();
        var changed = 0;
        tree.ContentChanged += (_, _) => changed++;

        var (message, refused) = await tree.NestFolderAsync(tree.FindFolder(science.Id)!, tree.FindFolder(music.Id)!);

        refused.Should().BeFalse();
        message.Should().Contain("into \"Music\"").And.Contain("Files on disk were not moved");
        (await _repository.GetByIdAsync(science.Id))!.ParentFolderId.Should().Be(music.Id);
        tree.RootFolders.Should().ContainSingle().Which.Children.Should().ContainSingle(f => f.Name == "Science");
        changed.Should().Be(1);
    }

    [Fact]
    public async Task FolderOntoAParentWithTheSameName_ShouldBeRefused()
    {
        var music = await AddFolderAsync("Music");
        await AddFolderAsync("Live", music.Id);
        var otherLive = await AddFolderAsync("Live");
        var tree = await CreateAsync();

        var (message, refused) = await tree.NestFolderAsync(tree.FindFolder(otherLive.Id)!, tree.FindFolder(music.Id)!);

        refused.Should().BeTrue();
        message.Should().Contain("already has");
    }

    [Fact]
    public async Task ChannelInAFolder_ShouldShowUnderItsSubfoldersAndCountItsVideos()
    {
        var music = await AddFolderAsync("Music");
        var rock = await AddFolderAsync("Rock", music.Id);
        var band = await AddChannelAsync("Band", 3);
        var solo = await AddChannelAsync("Solo", 2);
        await _repository.SetChannelLibraryFolderAsync(band.Id, music.Id);
        await _repository.SetChannelLibraryFolderAsync(solo.Id, rock.Id);

        var tree = await CreateAsync();
        var musicVm = tree.FindFolder(music.Id)!;

        musicVm.Items.Should().HaveCount(2);
        musicVm.Items[0].Should().BeOfType<FolderViewModel>().Which.Name.Should().Be("Rock");
        musicVm.Items[1].Should().BeOfType<LibraryFolderSourceViewModel>().Which.Name.Should().Be("Band");
        musicVm.VideoCount.Should().Be(5, "its own channel and the channel of its subfolder");
        tree.FindFolder(rock.Id)!.VideoCount.Should().Be(2);
    }

    [Fact]
    public async Task ChoosingAChannelInTheTree_ShouldAskToShowIt()
    {
        var music = await AddFolderAsync("Music");
        var band = await AddChannelAsync("Band", 1);
        await _repository.SetChannelLibraryFolderAsync(band.Id, music.Id);
        var tree = await CreateAsync();
        LibraryFolderSourceViewModel? chosen = null;
        tree.SourceChosen += (_, source) => chosen = source;

        tree.SelectedNode = tree.FindFolder(music.Id)!.Sources.Single();

        chosen!.Id.Should().Be(band.Id);
        chosen.IsChannel.Should().BeTrue();

        tree.SelectedNode = tree.FindFolder(music.Id);
        tree.SelectedFolder!.Id.Should().Be(music.Id);
    }

    [Fact]
    public async Task RemovingAChannelFromItsFolder_ShouldKeepTheChannelAndRecount()
    {
        var music = await AddFolderAsync("Music");
        var band = await AddChannelAsync("Band", 2);
        await _repository.SetChannelLibraryFolderAsync(band.Id, music.Id);
        var tree = await CreateAsync();

        await tree.RemoveSourceCommand.ExecuteAsync(tree.FindFolder(music.Id)!.Sources.Single());

        tree.FindFolder(music.Id)!.Sources.Should().BeEmpty();
        tree.FindFolder(music.Id)!.VideoCount.Should().Be(0);
        await using var context = _factory.CreateDbContext();
        (await context.Channels.SingleAsync()).LibraryFolderId.Should().BeNull();
        (await context.Videos.CountAsync()).Should().Be(2);
    }
}
