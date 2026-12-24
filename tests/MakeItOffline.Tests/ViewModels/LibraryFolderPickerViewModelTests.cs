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
/// The library folder picker that Subscriptions uses for channels and playlists.
/// </summary>
public sealed class LibraryFolderPickerViewModelTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FolderRepository _folders;

    public LibraryFolderPickerViewModelTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
        {
            context.Database.EnsureCreated();
        }

        _folders = new FolderRepository(new TestDbContextFactory(options));
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task Picking_ShouldHandTheFolderOverAndClose()
    {
        var music = await _folders.AddAsync(new Folder { Name = "Music" });
        await _folders.AddAsync(new Folder { Name = "Rock", ParentFolderId = music.Id });
        var picker = new LibraryFolderPickerViewModel(_folders);
        FolderViewModel? chosen = null;
        var called = false;

        await picker.OpenAsync("Channel \"Band\"", null, f => { chosen = f; called = true; return Task.CompletedTask; });

        picker.IsOpen.Should().BeTrue();
        picker.Folders.Should().ContainSingle().Which.Children.Should().ContainSingle(f => f.Name == "Rock");
        picker.ConfirmCommand.CanExecute(null).Should().BeFalse("nothing is chosen yet");
        picker.RemoveFromFolderCommand.CanExecute(null).Should().BeFalse("it is in no folder");

        picker.PickedFolder = picker.Folders.Single();
        await picker.ConfirmCommand.ExecuteAsync(null);

        called.Should().BeTrue();
        chosen!.Id.Should().Be(music.Id);
        picker.IsOpen.Should().BeFalse();
    }

    [Fact]
    public async Task InAFolder_ShouldShowItChosen_AndCanBeTakenOut()
    {
        var music = await _folders.AddAsync(new Folder { Name = "Music" });
        var picker = new LibraryFolderPickerViewModel(_folders);
        FolderViewModel? chosen = new(new Folder { Name = "placeholder" });

        await picker.OpenAsync("Playlist \"Live\"", music.Id, f => { chosen = f; return Task.CompletedTask; });
        picker.PickedFolder!.Id.Should().Be(music.Id);
        await picker.RemoveFromFolderCommand.ExecuteAsync(null);

        chosen.Should().BeNull();
    }

    [Fact]
    public async Task MakeFolder_ShouldRefuseEmptyAndDuplicateNames_AndChooseTheNewOne()
    {
        await _folders.AddAsync(new Folder { Name = "Music" });
        var picker = new LibraryFolderPickerViewModel(_folders);
        await picker.OpenAsync("Channel \"Band\"", null, _ => Task.CompletedTask);

        await picker.CreateFolderCommand.ExecuteAsync(null);
        picker.HasError.Should().BeTrue();

        picker.NewFolderName = "music";
        await picker.CreateFolderCommand.ExecuteAsync(null);
        picker.Error.Should().Contain("already");

        picker.NewFolderName = "Science";
        await picker.CreateFolderCommand.ExecuteAsync(null);
        picker.HasError.Should().BeFalse();
        picker.PickedFolder!.Name.Should().Be("Science");
        picker.Folders.Should().HaveCount(2);

        picker.CancelCommand.Execute(null);
        picker.IsOpen.Should().BeFalse();
    }
}
