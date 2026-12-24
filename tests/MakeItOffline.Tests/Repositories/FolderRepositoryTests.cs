using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Fixtures;

namespace MakeItOffline.Tests.Repositories;

/// <summary>
/// Unit tests for FolderRepository
/// Uses in-memory SQLite database for isolation
/// </summary>
public class FolderRepositoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly FolderRepository _repository;

    public FolderRepositoryTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);

        _repository = new FolderRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Close();
        _connection.Dispose();
    }

    [Fact]
    public async Task AddAsync_ShouldCreateFolder()
    {
        // Arrange
        var folder = new Folder
        {
            Name = "Test Folder",
            Description = "Test Description",
            Color = "#FF5733"
        };

        // Act
        var result = await _repository.AddAsync(folder);

        // Assert
        Assert.NotEqual(0, result.Id);
        Assert.Equal("Test Folder", result.Name);
        Assert.Equal("Test Description", result.Description);
        Assert.Equal("#FF5733", result.Color);
    }

    [Fact]
    public async Task GetByIdAsync_ShouldReturnFolder()
    {
        // Arrange
        var folder = new Folder { Name = "Test" };
        await _repository.AddAsync(folder);

        // Act
        var result = await _repository.GetByIdAsync(folder.Id);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(folder.Id, result.Id);
        Assert.Equal("Test", result.Name);
    }

    [Fact]
    public async Task GetByIdAsync_NonExistent_ShouldReturnNull()
    {
        // Act
        var result = await _repository.GetByIdAsync(999);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task GetAllAsync_ShouldReturnAllFolders()
    {
        // Arrange
        await _repository.AddAsync(new Folder { Name = "Folder 1" });
        await _repository.AddAsync(new Folder { Name = "Folder 2" });
        await _repository.AddAsync(new Folder { Name = "Folder 3" });

        // Act
        var results = await _repository.GetAllAsync();

        // Assert
        Assert.Equal(3, results.Count());
    }

    [Fact]
    public async Task GetRootFoldersAsync_ShouldReturnOnlyRootFolders()
    {
        // Arrange
        var root1 = await _repository.AddAsync(new Folder { Name = "Root 1" });
        var root2 = await _repository.AddAsync(new Folder { Name = "Root 2" });
        await _repository.AddAsync(new Folder
        {
            Name = "Child",
            ParentFolderId = root1.Id
        });

        // Act
        var results = await _repository.GetRootFoldersAsync();

        // Assert
        Assert.Equal(2, results.Count());
        Assert.All(results, f => Assert.Null(f.ParentFolderId));
    }

    [Fact]
    public async Task GetChildFoldersAsync_ShouldReturnOnlyChildrenOfParent()
    {
        // Arrange
        var parent = await _repository.AddAsync(new Folder { Name = "Parent" });
        await _repository.AddAsync(new Folder
        {
            Name = "Child 1",
            ParentFolderId = parent.Id
        });
        await _repository.AddAsync(new Folder
        {
            Name = "Child 2",
            ParentFolderId = parent.Id
        });
        await _repository.AddAsync(new Folder { Name = "Other" });

        // Act
        var results = await _repository.GetChildFoldersAsync(parent.Id);

        // Assert
        Assert.Equal(2, results.Count());
        Assert.All(results, f => Assert.Equal(parent.Id, f.ParentFolderId));
    }

    [Fact]
    public async Task GetByNameAsync_ShouldReturnFolderWithMatchingName()
    {
        // Arrange
        var folder = await _repository.AddAsync(new Folder { Name = "UniqueFolder" });

        // Act
        var result = await _repository.GetByNameAsync("UniqueFolder");

        // Assert
        Assert.NotNull(result);
        Assert.Equal(folder.Id, result.Id);
        Assert.Equal("UniqueFolder", result.Name);
    }

    [Fact]
    public async Task GetByNameAsync_CaseInsensitive_ShouldWork()
    {
        // Arrange
        await _repository.AddAsync(new Folder { Name = "TestFolder" });

        // Act
        var result = await _repository.GetByNameAsync("testfolder");

        // Assert
        Assert.NotNull(result);
        Assert.Equal("TestFolder", result.Name);
    }

    [Fact]
    public async Task UpdateAsync_ShouldModifyFolder()
    {
        // Arrange
        var folder = await _repository.AddAsync(new Folder
        {
            Name = "Original",
            Description = "Original Description"
        });

        // Act
        folder.Name = "Updated";
        folder.Description = "Updated Description";
        folder.Color = "#00FF00";
        var result = await _repository.UpdateAsync(folder);

        // Assert
        var retrieved = await _repository.GetByIdAsync(folder.Id);
        Assert.Equal("Updated", retrieved!.Name);
        Assert.Equal("Updated Description", retrieved.Description);
        Assert.Equal("#00FF00", retrieved.Color);
        Assert.NotNull(retrieved.ModifiedAt);
    }

    [Fact]
    public async Task DeleteAsync_ShouldRemoveFolder()
    {
        // Arrange
        var folder = await _repository.AddAsync(new Folder { Name = "ToDelete" });

        // Act
        await _repository.DeleteAsync(folder.Id);

        // Assert
        var result = await _repository.GetByIdAsync(folder.Id);
        Assert.Null(result);
    }

    [Fact]
    public async Task DeleteAsync_WithChildren_MoveToParent_ShouldPreserveChildren()
    {
        // Arrange
        var parent = await _repository.AddAsync(new Folder { Name = "Grandparent" });
        var toDelete = await _repository.AddAsync(new Folder
        {
            Name = "Parent",
            ParentFolderId = parent.Id
        });
        var child = await _repository.AddAsync(new Folder
        {
            Name = "Child",
            ParentFolderId = toDelete.Id
        });

        // Act
        await _repository.DeleteAsync(toDelete.Id, null, false);

        // Assert
        var deletedFolder = await _repository.GetByIdAsync(toDelete.Id);
        Assert.Null(deletedFolder);

        var preservedChild = await _repository.GetByIdAsync(child.Id);
        Assert.NotNull(preservedChild);
        Assert.Equal(parent.Id, preservedChild.ParentFolderId);
    }

    [Fact]
    public async Task MoveAsync_ShouldChangeParent()
    {
        // Arrange
        var oldParent = await _repository.AddAsync(new Folder { Name = "Old Parent" });
        var newParent = await _repository.AddAsync(new Folder { Name = "New Parent" });
        var folder = await _repository.AddAsync(new Folder
        {
            Name = "Moving Folder",
            ParentFolderId = oldParent.Id
        });

        // Act
        await _repository.MoveAsync(folder.Id, newParent.Id);

        // Assert
        var result = await _repository.GetByIdAsync(folder.Id);
        Assert.Equal(newParent.Id, result!.ParentFolderId);
    }

    [Fact]
    public async Task MoveAsync_ToDescendant_ShouldThrowException()
    {
        // Arrange
        var parent = await _repository.AddAsync(new Folder { Name = "Parent" });
        var child = await _repository.AddAsync(new Folder
        {
            Name = "Child",
            ParentFolderId = parent.Id
        });

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _repository.MoveAsync(parent.Id, child.Id));
    }

    [Fact]
    public async Task ExistsAsync_ExistingFolder_ShouldReturnTrue()
    {
        // Arrange
        var folder = await _repository.AddAsync(new Folder { Name = "Exists" });

        // Act
        var result = await _repository.ExistsAsync(folder.Id);

        // Assert
        Assert.True(result);
    }

    [Fact]
    public async Task ExistsAsync_NonExistentFolder_ShouldReturnFalse()
    {
        // Act
        var result = await _repository.ExistsAsync(999);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task NameExistsAsync_ExistingName_ShouldReturnTrue()
    {
        // Arrange
        await _repository.AddAsync(new Folder { Name = "Duplicate" });

        // Act
        var result = await _repository.NameExistsAsync("Duplicate");

        // Assert
        Assert.True(result);
    }

    [Fact]
    public async Task NameExistsAsync_NonExistentName_ShouldReturnFalse()
    {
        // Act
        var result = await _repository.NameExistsAsync("NonExistent");

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task SearchAsync_ShouldFindMatchingFolders()
    {
        // Arrange
        await _repository.AddAsync(new Folder { Name = "Music Videos" });
        await _repository.AddAsync(new Folder { Name = "Classic Music" });
        await _repository.AddAsync(new Folder { Name = "Tutorials" });

        // Act
        var results = await _repository.SearchAsync("music");

        // Assert
        Assert.Equal(2, results.Count());
        Assert.All(results, f => Assert.Contains("music", f.Name.ToLower()));
    }
}
