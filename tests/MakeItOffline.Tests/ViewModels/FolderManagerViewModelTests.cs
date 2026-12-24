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
/// The name dialog of a library folder: what it refuses.
/// </summary>
public sealed class FolderManagerViewModelTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FolderRepository _repository;

    public FolderManagerViewModelTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _repository = new FolderRepository(new TestDbContextFactory(options));
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task EmptyName_ShouldBeRefused()
    {
        var editor = new FolderManagerViewModel(_repository);
        await editor.InitializeForCreateAsync();

        editor.FolderName = "   ";
        (await editor.SaveAsync()).Should().BeFalse();

        editor.HasValidationError.Should().BeTrue();
        (await _repository.GetAllAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task DuplicateSiblingName_ShouldBeRefusedWhenMadeOrRenamed()
    {
        var music = await _repository.AddAsync(new Folder { Name = "Music" });
        var talks = await _repository.AddAsync(new Folder { Name = "Talks" });

        var create = new FolderManagerViewModel(_repository);
        await create.InitializeForCreateAsync();
        create.FolderName = "MUSIC";
        (await create.SaveAsync()).Should().BeFalse();

        var rename = new FolderManagerViewModel(_repository);
        await rename.InitializeForEditAsync(talks.Id);
        rename.FolderName = "Music";
        (await rename.SaveAsync()).Should().BeFalse();
        rename.ValidationMessage.Should().Contain("already");

        // The same name is fine inside another folder, and a folder keeps its own name
        var inside = new FolderManagerViewModel(_repository);
        await inside.InitializeForCreateAsync(music.Id);
        inside.FolderName = "Music";
        (await inside.SaveAsync()).Should().BeTrue();

        var same = new FolderManagerViewModel(_repository);
        await same.InitializeForEditAsync(music.Id);
        (await same.SaveAsync()).Should().BeTrue();
    }

    [Fact]
    public async Task Folder_ShouldNotGoInsideItsOwnSubfolder()
    {
        var music = await _repository.AddAsync(new Folder { Name = "Music" });
        var rock = await _repository.AddAsync(new Folder { Name = "Rock", ParentFolderId = music.Id });

        var editor = new FolderManagerViewModel(_repository);
        await editor.InitializeForEditAsync(music.Id);
        editor.AvailableParents.Select(p => p.Name).Should().NotContain(["Music", "Rock"]);

        editor.ParentFolder = new FolderViewModel(rock);
        (await editor.SaveAsync()).Should().BeFalse();

        editor.HasValidationError.Should().BeTrue();
        (await _repository.GetByIdAsync(music.Id))!.ParentFolderId.Should().BeNull();
    }

    [Fact]
    public async Task Rename_ShouldReturnTheSavedFolder()
    {
        var music = await _repository.AddAsync(new Folder { Name = "Music" });
        var editor = new FolderManagerViewModel(_repository);
        await editor.InitializeForEditAsync(music.Id);

        editor.FolderName = "  Songs  ";
        (await editor.SaveAsync()).Should().BeTrue();

        editor.SavedFolderId.Should().Be(music.Id);
        (await _repository.GetByIdAsync(music.Id))!.Name.Should().Be("Songs", "spaces around the name are dropped");
    }
}
