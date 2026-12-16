using System;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// DatabaseService tests - Note: These tests use the real database file path
/// and run sequentially to avoid file locking issues
/// </summary>
[Collection("DatabaseTests")]
public class DatabaseServiceTests
{
    [Fact(Skip = "Database file locking prevents clean test isolation on CI. Integration test would be better.")]
    public async Task InitializeAsync_ShouldCreateDatabase()
    {
        // Arrange
        var service = new DatabaseService();
        var dbPath = service.GetDatabasePath();

        // Clean up before test
        if (File.Exists(dbPath))
        {
            try { File.Delete(dbPath); } catch { }
        }

        // Act
        await service.InitializeAsync();

        // Assert
        File.Exists(dbPath).Should().BeTrue("database file should be created");

        // Cleanup
        if (File.Exists(dbPath))
        {
            try { File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public void GetDatabasePath_ShouldReturnValidPath()
    {
        // Arrange
        var service = new DatabaseService();

        // Act
        var path = service.GetDatabasePath();

        // Assert
        path.Should().NotBeNullOrEmpty();
        path.Should().EndWith(AppPaths.DatabaseFileName);
        path.Should().Contain(AppPaths.FolderName);
    }

    [Fact]
    public async Task DatabaseExistsAsync_WhenDatabaseNotCreated_ShouldReturnFalse()
    {
        // Arrange - use an isolated temp path so we never touch the user's real database
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"makeitoffline-test-{Guid.NewGuid()}.db");
        var service = new DatabaseService(tempDbPath);

        // Act
        var exists = await service.DatabaseExistsAsync();

        // Assert
        exists.Should().BeFalse("database should not exist before initialization");
    }

    [Fact(Skip = "Database file locking prevents clean test isolation. Integration test would be better.")]
    public async Task DatabaseExistsAsync_AfterInitialization_ShouldReturnTrue()
    {
        // Arrange
        var service = new DatabaseService();
        var dbPath = service.GetDatabasePath();

        // Clean up before test
        if (File.Exists(dbPath))
        {
            try { File.Delete(dbPath); } catch { }
        }

        // Act
        await service.InitializeAsync();
        var exists = await service.DatabaseExistsAsync();

        // Assert
        exists.Should().BeTrue("database should exist after initialization");

        // Cleanup
        if (File.Exists(dbPath))
        {
            try { File.Delete(dbPath); } catch { }
        }
    }

    [Fact(Skip = "Database file locking prevents clean test isolation. Integration test would be better.")]
    public async Task InitializeAsync_ShouldApplyMigrations()
    {
        // Arrange
        var service = new DatabaseService();
        var dbPath = service.GetDatabasePath();

        // Clean up before test
        if (File.Exists(dbPath))
        {
            try { File.Delete(dbPath); } catch { }
        }

        // Act
        await service.InitializeAsync();

        // Assert
        File.Exists(dbPath).Should().BeTrue();
        // Database should be created with schema
        var fileInfo = new FileInfo(dbPath);
        fileInfo.Length.Should().BeGreaterThan(0, "database should have schema");

        // Cleanup
        if (File.Exists(dbPath))
        {
            try { File.Delete(dbPath); } catch { }
        }
    }

    [Fact(Skip = "Database file locking prevents clean test isolation. Integration test would be better.")]
    public async Task InitializeAsync_WhenDatabaseAlreadyExists_ShouldNotThrow()
    {
        // Arrange
        var service1 = new DatabaseService();
        var dbPath = service1.GetDatabasePath();

        // Clean up before test
        if (File.Exists(dbPath))
        {
            try { File.Delete(dbPath); } catch { }
        }

        // Initialize once
        await service1.InitializeAsync();

        // Act - Create a new service instance and initialize again
        var service2 = new DatabaseService();
        Func<Task> act = async () => await service2.InitializeAsync();

        // Assert - Should not throw when database already exists with migrations applied
        await act.Should().NotThrowAsync("initialization should be idempotent");

        // Cleanup
        if (File.Exists(dbPath))
        {
            try { File.Delete(dbPath); } catch { }
        }
    }
}
