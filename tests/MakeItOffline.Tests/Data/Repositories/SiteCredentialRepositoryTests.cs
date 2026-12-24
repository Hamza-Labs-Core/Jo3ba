using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Tests.Fixtures;
using Xunit;

namespace MakeItOffline.Tests.Data.Repositories;

/// <summary>
/// Tests for SiteCredentialRepository following TDD principles
/// Tests database operations for site authentication credentials
/// </summary>
public class SiteCredentialRepositoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly SiteCredentialRepository _repository;

    public SiteCredentialRepositoryTests()
    {
        // Create in-memory database for testing
        _connection = TestDatabase.InMemory();
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);

        _repository = new SiteCredentialRepository(_contextFactory);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task AddAsync_ShouldAddCredentialToDatabase()
    {
        // Arrange
        var credential = new SiteCredential
        {
            SiteDomain = "youtube.com",
            Username = "test@example.com",
            EncryptedPassword = "encrypted_password_123",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        // Act
        var result = await _repository.AddAsync(credential);

        // Assert
        result.Id.Should().BeGreaterThan(0);
        result.SiteDomain.Should().Be("youtube.com");
        result.Username.Should().Be("test@example.com");
        result.EncryptedPassword.Should().Be("encrypted_password_123");
        result.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task GetByIdAsync_WhenCredentialExists_ShouldReturnCredential()
    {
        // Arrange
        var credential = new SiteCredential
        {
            SiteDomain = "vimeo.com",
            Username = "vimeo_user",
            EncryptedPassword = "encrypted_vimeo_pass",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(credential);

        // Act
        var result = await _repository.GetByIdAsync(credential.Id);

        // Assert
        result.Should().NotBeNull();
        result!.Id.Should().Be(credential.Id);
        result.SiteDomain.Should().Be("vimeo.com");
        result.Username.Should().Be("vimeo_user");
    }

    [Fact]
    public async Task GetByIdAsync_WhenCredentialDoesNotExist_ShouldReturnNull()
    {
        // Act
        var result = await _repository.GetByIdAsync(999);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task GetByDomainAsync_WhenCredentialExists_ShouldReturnCredential()
    {
        // Arrange
        var credential = new SiteCredential
        {
            SiteDomain = "dailymotion.com",
            Username = "daily_user",
            EncryptedPassword = "encrypted_daily_pass",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(credential);

        // Act
        var result = await _repository.GetByDomainAsync("dailymotion.com");

        // Assert
        result.Should().NotBeNull();
        result!.SiteDomain.Should().Be("dailymotion.com");
        result.Username.Should().Be("daily_user");
    }

    [Fact]
    public async Task GetByDomainAsync_WhenCredentialDoesNotExist_ShouldReturnNull()
    {
        // Act
        var result = await _repository.GetByDomainAsync("nonexistent.com");

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task GetByDomainAsync_WhenMultipleCredentialsExist_ShouldReturnFirstEnabled()
    {
        // Arrange
        var disabled = new SiteCredential
        {
            SiteDomain = "youtube.com",
            Username = "disabled_user",
            EncryptedPassword = "encrypted_disabled",
            IsEnabled = false,
            CreatedAt = DateTime.UtcNow.AddDays(-2),
            UpdatedAt = DateTime.UtcNow.AddDays(-2)
        };
        var enabled = new SiteCredential
        {
            SiteDomain = "youtube.com",
            Username = "enabled_user",
            EncryptedPassword = "encrypted_enabled",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow.AddDays(-1),
            UpdatedAt = DateTime.UtcNow.AddDays(-1)
        };
        await _repository.AddAsync(disabled);
        await _repository.AddAsync(enabled);

        // Act
        var result = await _repository.GetByDomainAsync("youtube.com");

        // Assert
        result.Should().NotBeNull();
        result!.Username.Should().Be("enabled_user");
        result.IsEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task GetAllAsync_ShouldReturnAllCredentials()
    {
        // Arrange
        var credential1 = new SiteCredential
        {
            SiteDomain = "youtube.com",
            Username = "user1",
            EncryptedPassword = "pass1",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var credential2 = new SiteCredential
        {
            SiteDomain = "vimeo.com",
            Username = "user2",
            EncryptedPassword = "pass2",
            IsEnabled = false,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(credential1);
        await _repository.AddAsync(credential2);

        // Act
        var results = await _repository.GetAllAsync();

        // Assert
        results.Should().HaveCount(2);
        results.Should().Contain(c => c.SiteDomain == "youtube.com");
        results.Should().Contain(c => c.SiteDomain == "vimeo.com");
    }

    [Fact]
    public async Task GetEnabledAsync_ShouldReturnOnlyEnabledCredentials()
    {
        // Arrange
        var enabled1 = new SiteCredential
        {
            SiteDomain = "youtube.com",
            Username = "enabled1",
            EncryptedPassword = "pass1",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var disabled = new SiteCredential
        {
            SiteDomain = "vimeo.com",
            Username = "disabled",
            EncryptedPassword = "pass2",
            IsEnabled = false,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var enabled2 = new SiteCredential
        {
            SiteDomain = "dailymotion.com",
            Username = "enabled2",
            EncryptedPassword = "pass3",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(enabled1);
        await _repository.AddAsync(disabled);
        await _repository.AddAsync(enabled2);

        // Act
        var results = await _repository.GetEnabledAsync();

        // Assert
        results.Should().HaveCount(2);
        results.Should().OnlyContain(c => c.IsEnabled);
        results.Should().Contain(c => c.SiteDomain == "youtube.com");
        results.Should().Contain(c => c.SiteDomain == "dailymotion.com");
    }

    [Fact]
    public async Task UpdateAsync_ShouldUpdateCredentialInDatabase()
    {
        // Arrange
        var credential = new SiteCredential
        {
            SiteDomain = "youtube.com",
            Username = "original_user",
            EncryptedPassword = "original_pass",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(credential);

        // Modify credential
        credential.Username = "updated_user";
        credential.EncryptedPassword = "updated_pass";
        credential.IsEnabled = false;
        credential.UpdatedAt = DateTime.UtcNow;

        // Act
        var result = await _repository.UpdateAsync(credential);

        // Assert
        result.Username.Should().Be("updated_user");
        result.EncryptedPassword.Should().Be("updated_pass");
        result.IsEnabled.Should().BeFalse();

        // Verify in database
        var dbCredential = await _repository.GetByIdAsync(credential.Id);
        dbCredential.Should().NotBeNull();
        dbCredential!.Username.Should().Be("updated_user");
        dbCredential.EncryptedPassword.Should().Be("updated_pass");
    }

    [Fact]
    public async Task DeleteAsync_ShouldRemoveCredentialFromDatabase()
    {
        // Arrange
        var credential = new SiteCredential
        {
            SiteDomain = "youtube.com",
            Username = "to_delete",
            EncryptedPassword = "delete_pass",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(credential);

        // Act
        await _repository.DeleteAsync(credential.Id);

        // Assert
        var result = await _repository.GetByIdAsync(credential.Id);
        result.Should().BeNull();
    }

    [Fact]
    public async Task DeleteAsync_WhenCredentialDoesNotExist_ShouldNotThrow()
    {
        // Act & Assert
        var act = async () => await _repository.DeleteAsync(999);
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task ExistsForDomainAsync_WhenCredentialExists_ShouldReturnTrue()
    {
        // Arrange
        var credential = new SiteCredential
        {
            SiteDomain = "youtube.com",
            Username = "test_user",
            EncryptedPassword = "test_pass",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        await _repository.AddAsync(credential);

        // Act
        var result = await _repository.ExistsForDomainAsync("youtube.com");

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task ExistsForDomainAsync_WhenCredentialDoesNotExist_ShouldReturnFalse()
    {
        // Act
        var result = await _repository.ExistsForDomainAsync("nonexistent.com");

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task AddAsync_WithCookieSettings_ShouldStoreCookieInformation()
    {
        // Arrange
        var credential = new SiteCredential
        {
            SiteDomain = "youtube.com",
            Username = "cookie_user",
            EncryptedPassword = "not_used_with_cookies",
            UseCookies = true,
            CookiesFilePath = "/path/to/cookies.txt",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        // Act
        var result = await _repository.AddAsync(credential);

        // Assert
        result.UseCookies.Should().BeTrue();
        result.CookiesFilePath.Should().Be("/path/to/cookies.txt");

        // Verify in database
        var dbCredential = await _repository.GetByIdAsync(result.Id);
        dbCredential.Should().NotBeNull();
        dbCredential!.UseCookies.Should().BeTrue();
        dbCredential.CookiesFilePath.Should().Be("/path/to/cookies.txt");
    }
}
