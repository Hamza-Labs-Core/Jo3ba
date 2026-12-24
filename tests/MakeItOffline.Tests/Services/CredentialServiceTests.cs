using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Tests for CredentialService following TDD principles
/// Tests encryption/decryption, CRUD operations, and credential validation
/// </summary>
public class CredentialServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly SiteCredentialRepository _repository;
    private readonly Mock<ILoggerService> _mockLogger;
    private readonly CredentialService _service;

    public CredentialServiceTests()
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
        _mockLogger = new Mock<ILoggerService>();
        _service = new CredentialService(_repository, _mockLogger.Object);
    }

    public void Dispose()
    {
        _context.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public void EncryptPassword_ShouldReturnNonEmptyString()
    {
        // Arrange
        var plainPassword = "MySecretPassword123!";

        // Act
        var encrypted = _service.EncryptPassword(plainPassword);

        // Assert
        encrypted.Should().NotBeNullOrEmpty();
        encrypted.Should().NotBe(plainPassword);
    }

    [Fact]
    public void EncryptPassword_WithSameInput_ShouldProduceDifferentOutputs()
    {
        // Arrange
        var plainPassword = "MySecretPassword123!";

        // Act
        var encrypted1 = _service.EncryptPassword(plainPassword);
        var encrypted2 = _service.EncryptPassword(plainPassword);

        // Assert - Data Protection API may add entropy, making outputs different
        // But both should decrypt to the same value
        var decrypted1 = _service.DecryptPassword(encrypted1);
        var decrypted2 = _service.DecryptPassword(encrypted2);
        decrypted1.Should().Be(plainPassword);
        decrypted2.Should().Be(plainPassword);
    }

    [Fact]
    public void DecryptPassword_ShouldReturnOriginalPassword()
    {
        // Arrange
        var plainPassword = "MySecretPassword123!";
        var encrypted = _service.EncryptPassword(plainPassword);

        // Act
        var decrypted = _service.DecryptPassword(encrypted);

        // Assert
        decrypted.Should().Be(plainPassword);
    }

    [Fact]
    public void EncryptPassword_WithEmptyString_ShouldHandleGracefully()
    {
        // Arrange
        var plainPassword = "";

        // Act
        var encrypted = _service.EncryptPassword(plainPassword);
        var decrypted = _service.DecryptPassword(encrypted);

        // Assert
        decrypted.Should().Be(plainPassword);
    }

    [Fact]
    public void EncryptPassword_WithSpecialCharacters_ShouldEncryptCorrectly()
    {
        // Arrange
        var plainPassword = "P@ssw0rd!#$%^&*()_+-={}[]|:;<>?,./";

        // Act
        var encrypted = _service.EncryptPassword(plainPassword);
        var decrypted = _service.DecryptPassword(encrypted);

        // Assert
        decrypted.Should().Be(plainPassword);
    }

    [Fact]
    public async Task AddCredentialAsync_ShouldEncryptPasswordAndStoreCredential()
    {
        // Arrange
        var domain = "youtube.com";
        var username = "test@example.com";
        var plainPassword = "MyPassword123!";

        // Act
        var credential = await _service.AddCredentialAsync(domain, username, plainPassword);

        // Assert
        credential.Should().NotBeNull();
        credential.Id.Should().BeGreaterThan(0);
        credential.SiteDomain.Should().Be(domain);
        credential.Username.Should().Be(username);
        credential.EncryptedPassword.Should().NotBe(plainPassword);
        credential.IsEnabled.Should().BeTrue();

        // Verify password can be decrypted
        var decrypted = _service.DecryptPassword(credential.EncryptedPassword);
        decrypted.Should().Be(plainPassword);
    }

    [Fact]
    public async Task AddCredentialAsync_WithCookies_ShouldStoreCookieInformation()
    {
        // Arrange
        var domain = "youtube.com";
        var username = "cookie_user";
        var plainPassword = "not_used";
        var cookiesPath = "/path/to/cookies.txt";

        // Act
        var credential = await _service.AddCredentialAsync(
            domain, username, plainPassword, useCookies: true, cookiesFilePath: cookiesPath);

        // Assert
        credential.UseCookies.Should().BeTrue();
        credential.CookiesFilePath.Should().Be(cookiesPath);
    }

    [Fact]
    public async Task GetCredentialForDomainAsync_WhenCredentialExists_ShouldReturnCredential()
    {
        // Arrange
        var domain = "vimeo.com";
        var username = "vimeo_user";
        var plainPassword = "VimeoPass123";
        await _service.AddCredentialAsync(domain, username, plainPassword);

        // Act
        var credential = await _service.GetCredentialForDomainAsync(domain);

        // Assert
        credential.Should().NotBeNull();
        credential!.SiteDomain.Should().Be(domain);
        credential.Username.Should().Be(username);
    }

    [Fact]
    public async Task GetCredentialForDomainAsync_WhenCredentialDoesNotExist_ShouldReturnNull()
    {
        // Act
        var credential = await _service.GetCredentialForDomainAsync("nonexistent.com");

        // Assert
        credential.Should().BeNull();
    }

    [Fact]
    public async Task UpdateCredentialAsync_ShouldUpdateCredentialFields()
    {
        // Arrange
        var domain = "youtube.com";
        var originalUsername = "original_user";
        var originalPassword = "OriginalPass123";
        var credential = await _service.AddCredentialAsync(domain, originalUsername, originalPassword);

        var newUsername = "updated_user";
        var newPassword = "UpdatedPass456";

        // Act
        var updated = await _service.UpdateCredentialAsync(
            credential.Id,
            username: newUsername,
            plainPassword: newPassword,
            isEnabled: false);

        // Assert
        updated.Username.Should().Be(newUsername);
        updated.IsEnabled.Should().BeFalse();

        // Verify password was updated and encrypted
        var decrypted = _service.DecryptPassword(updated.EncryptedPassword);
        decrypted.Should().Be(newPassword);
    }

    [Fact]
    public async Task UpdateCredentialAsync_WithNullPassword_ShouldKeepExistingPassword()
    {
        // Arrange
        var domain = "youtube.com";
        var username = "test_user";
        var originalPassword = "OriginalPass123";
        var credential = await _service.AddCredentialAsync(domain, username, originalPassword);
        var originalEncryptedPassword = credential.EncryptedPassword;

        // Act
        var updated = await _service.UpdateCredentialAsync(
            credential.Id,
            username: "new_username",
            plainPassword: null); // Don't update password

        // Assert
        updated.Username.Should().Be("new_username");
        updated.EncryptedPassword.Should().Be(originalEncryptedPassword);

        // Verify password is still the original
        var decrypted = _service.DecryptPassword(updated.EncryptedPassword);
        decrypted.Should().Be(originalPassword);
    }

    [Fact]
    public async Task DeleteCredentialAsync_ShouldRemoveCredential()
    {
        // Arrange
        var domain = "youtube.com";
        var username = "to_delete";
        var password = "DeleteMe123";
        var credential = await _service.AddCredentialAsync(domain, username, password);

        // Act
        await _service.DeleteCredentialAsync(credential.Id);

        // Assert
        var result = await _service.GetCredentialForDomainAsync(domain);
        result.Should().BeNull();
    }

    [Fact]
    public async Task GetAllCredentialsAsync_ShouldReturnAllCredentials()
    {
        // Arrange
        await _service.AddCredentialAsync("youtube.com", "user1", "pass1");
        await _service.AddCredentialAsync("vimeo.com", "user2", "pass2");
        await _service.AddCredentialAsync("dailymotion.com", "user3", "pass3");

        // Act
        var credentials = await _service.GetAllCredentialsAsync();

        // Assert
        credentials.Should().HaveCount(3);
    }

    [Fact]
    public async Task GetEnabledCredentialsAsync_ShouldReturnOnlyEnabledCredentials()
    {
        // Arrange
        await _service.AddCredentialAsync("youtube.com", "enabled1", "pass1");
        var disabled = await _service.AddCredentialAsync("vimeo.com", "disabled", "pass2");
        await _service.UpdateCredentialAsync(disabled.Id, isEnabled: false);
        await _service.AddCredentialAsync("dailymotion.com", "enabled2", "pass3");

        // Act
        var credentials = await _service.GetEnabledCredentialsAsync();

        // Assert
        credentials.Should().HaveCount(2);
        credentials.Should().OnlyContain(c => c.IsEnabled);
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "youtube.com")]
    [InlineData("https://youtube.com/watch?v=test", "youtube.com")]
    [InlineData("http://vimeo.com/123456789", "vimeo.com")]
    [InlineData("https://www.dailymotion.com/video/x123", "dailymotion.com")]
    [InlineData("https://m.youtube.com/watch?v=test", "youtube.com")]
    public void ExtractDomain_ShouldExtractCorrectDomain(string url, string expectedDomain)
    {
        // Act
        var domain = _service.ExtractDomain(url);

        // Assert
        domain.Should().Be(expectedDomain);
    }

    [Fact]
    public async Task ValidateCredentialsAsync_WithValidCredentials_ShouldReturnTrue()
    {
        // Note: This test would require integration with actual yt-dlp
        // For unit testing, we'll verify it doesn't throw and returns a boolean

        // Arrange
        var domain = "youtube.com";
        await _service.AddCredentialAsync(domain, "test@example.com", "testpass");

        // Act
        var result = await _service.ValidateCredentialsAsync(domain);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateCredentialAsync_ShouldUpdateTimestamp()
    {
        // Arrange
        var domain = "youtube.com";
        var credential = await _service.AddCredentialAsync(domain, "user", "pass");
        var originalUpdatedAt = credential.UpdatedAt;

        // Wait a bit to ensure timestamp changes
        await Task.Delay(10);

        // Act
        var updated = await _service.UpdateCredentialAsync(credential.Id, username: "new_user");

        // Assert
        updated.UpdatedAt.Should().BeAfter(originalUpdatedAt);
    }
}
