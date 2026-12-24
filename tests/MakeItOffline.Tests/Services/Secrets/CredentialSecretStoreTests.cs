using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Secrets;
using MakeItOffline.Tests.Fixtures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace MakeItOffline.Tests.Services.Secrets;

/// <summary>
/// The credential service on top of the secret store: old values are moved, deleting removes the item, and the
/// password never reaches the log.
/// </summary>
public sealed class CredentialSecretStoreTests : IDisposable
{
    private const string Password = "Pa55-w0rd-never-logged";

    private readonly SqliteConnection _connection;
    private readonly TestDbContextFactory _factory;
    private readonly SiteCredentialRepository _repository;
    private readonly List<string> _logged = [];
    private readonly Mock<ILoggerService> _logger = new();
    private readonly FakeOsSecretStore _os = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"cred-{Guid.NewGuid():N}");
    private readonly CredentialService _service;

    public CredentialSecretStoreTests()
    {
        _connection = TestDatabase.InMemory();
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection.ConnectionString).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _factory = new TestDbContextFactory(options);
        _repository = new SiteCredentialRepository(_factory);

        void Capture(string message, object[] args) => _logged.Add(message + " " + string.Join(" ", args.Select(a => a?.ToString())));
        _logger.Setup(l => l.LogInformation(It.IsAny<string>(), It.IsAny<object[]>())).Callback<string, object[]>(Capture);
        _logger.Setup(l => l.LogDebug(It.IsAny<string>(), It.IsAny<object[]>())).Callback<string, object[]>(Capture);
        _logger.Setup(l => l.LogWarning(It.IsAny<string>(), It.IsAny<object[]>())).Callback<string, object[]>(Capture);
        _logger.Setup(l => l.LogError(It.IsAny<string>(), It.IsAny<object[]>())).Callback<string, object[]>(Capture);

        _service = new CredentialService(_repository, _logger.Object,
            new SecretStore(_os, new FileKeyProtector(Path.Combine(_folder, "credentials.key"))));
    }

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Add_ShouldKeepThePasswordInTheStoreAndOnlyAReferenceInTheDatabase()
    {
        var added = await _service.AddCredentialAsync("example.com", "me", Password);

        added.EncryptedPassword.Should().StartWith("keychain:").And.NotContain(Password);
        _os.Items.Values.Should().Contain(Password);
        _service.DecryptPassword(added.EncryptedPassword).Should().Be(Password);
        _logged.Should().NotContain(l => l.Contains(Password));
    }

    [Fact]
    public async Task MigrateLegacy_ShouldMoveOldValuesAndSaveThem()
    {
        await _repository.AddAsync(new SiteCredential
        {
            SiteDomain = "old.example",
            Username = "me",
            EncryptedPassword = LegacyCredentialCipher.Encrypt(Password, Environment.MachineName, Environment.UserName)
        });

        var moved = await _service.MigrateLegacyPasswordsAsync();

        moved.Should().Be(1);
        var saved = (await _repository.GetAllAsync()).Single();
        saved.EncryptedPassword.Should().StartWith("keychain:");
        _service.DecryptPassword(saved.EncryptedPassword).Should().Be(Password);
        (await _service.MigrateLegacyPasswordsAsync()).Should().Be(0, "it runs once");
        _logged.Should().NotContain(l => l.Contains(Password));
    }

    [Fact]
    public async Task MigrateLegacy_AValueFromAnotherComputer_ShouldBeLeftForReentry()
    {
        await _repository.AddAsync(new SiteCredential
        {
            SiteDomain = "other.example",
            Username = "me",
            EncryptedPassword = LegacyCredentialCipher.Encrypt(Password, "OTHER-PC", "someone")
        });

        (await _service.MigrateLegacyPasswordsAsync()).Should().Be(0);

        var saved = (await _repository.GetAllAsync()).Single();
        _service.CanReadPassword(saved).Should().BeFalse("it must be entered again");
    }

    [Fact]
    public async Task Delete_ShouldRemoveTheStoreItem()
    {
        var added = await _service.AddCredentialAsync("example.com", "me", Password);

        await _service.DeleteCredentialAsync(added.Id);

        _os.Items.Should().BeEmpty();
        (await _repository.GetAllAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Update_WithANewPassword_ShouldReplaceTheStoreItem()
    {
        var added = await _service.AddCredentialAsync("example.com", "me", Password);

        var updated = await _service.UpdateCredentialAsync(added.Id, plainPassword: "new one");

        _os.Items.Values.Should().ContainSingle().Which.Should().Be("new one");
        _service.DecryptPassword(updated.EncryptedPassword).Should().Be("new one");
    }

    [Fact]
    public async Task GetCredentialForDomain_ShouldServeSubdomains()
    {
        await _service.AddCredentialAsync("example.com", "me", Password);

        (await _service.GetCredentialForDomainAsync("videos.example.com")).Should().NotBeNull();
        (await _service.GetCredentialForDomainAsync("example.org")).Should().BeNull();
    }

    [Theory]
    [InlineData("https://www.Example.com/watch?v=1", "example.com")]
    [InlineData("example.com", "example.com")]
    [InlineData("m.youtube.com", "youtube.com")]
    [InlineData("not a site", "")]
    public void ExtractDomain_ShouldAcceptAddressesAndBareDomains(string input, string expected)
    {
        _service.ExtractDomain(input).Should().Be(expected);
    }
}
