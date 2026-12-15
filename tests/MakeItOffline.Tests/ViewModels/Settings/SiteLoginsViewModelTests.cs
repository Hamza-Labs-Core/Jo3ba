using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Avalonia.Services.Secrets;
using MakeItOffline.Avalonia.ViewModels.Settings;
using MakeItOffline.Tests.Fixtures;
using MakeItOffline.Tests.Services.Secrets;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;
using MakeItOffline.Tests.Helpers;

namespace MakeItOffline.Tests.ViewModels.Settings;

public sealed class SiteLoginsViewModelTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly SiteCredentialRepository _repository;
    private readonly FakeOsSecretStore _os = new();
    private readonly CredentialService _credentials;
    private readonly SiteLoginsViewModel _viewModel;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", $"logins-{Guid.NewGuid():N}");

    public SiteLoginsViewModelTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>().UseSqlite(_connection).Options;
        using (var context = new MakeItOfflineDbContext(options))
            context.Database.EnsureCreated();
        _repository = new SiteCredentialRepository(new TestDbContextFactory(options));
        _credentials = new CredentialService(_repository, Mock.Of<ILoggerService>(),
            new SecretStore(_os, new FileKeyProtector(Path.Combine(_folder, "credentials.key"))));
        _viewModel = new SiteLoginsViewModel(_credentials,
            new CookiesFileFinder(CookiesFileFinder.DefaultFolders(Path.Combine(_folder, "home")), Mock.Of<ILoggerService>()));
    }

    public void Dispose()
    {
        _connection.Dispose();
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private async Task AddAsync(string site, string user = "me", string password = "pw1")
    {
        _viewModel.StartAdd(site);
        _viewModel.FormUsername = user;
        _viewModel.FormPassword = password;
        await _viewModel.SaveLoginCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task Add_WithAnAddress_ShouldStoreTheDomainAndClearThePassword()
    {
        await AddAsync("https://www.vimeo.com/12345");

        var row = _viewModel.Logins.Should().ContainSingle().Subject;
        row.Site.Should().Be("vimeo.com");
        row.Method.Should().Be("Password");
        _viewModel.FormPassword.Should().BeEmpty("the typed password is cleared once saved");
        _viewModel.IsFormOpen.Should().BeFalse();
        (await _repository.GetAllAsync()).Single().EncryptedPassword.Should().NotContain("pw1");
    }

    [Fact]
    public async Task Edit_WithoutAPassword_ShouldKeepTheOldOne()
    {
        await AddAsync("vimeo.com", "me", "old-password");
        _viewModel.EditLoginCommand.Execute(_viewModel.Logins.Single());
        _viewModel.FormPassword.Should().BeEmpty("the saved password is never shown again");

        _viewModel.FormUsername = "new-me";
        await _viewModel.SaveLoginCommand.ExecuteAsync(null);

        var saved = (await _repository.GetAllAsync()).Single();
        saved.Username.Should().Be("new-me");
        _credentials.DecryptPassword(saved.EncryptedPassword).Should().Be("old-password");
    }

    [Fact]
    public async Task Remove_ShouldDeleteTheLoginAndItsStoreItem()
    {
        await AddAsync("vimeo.com");

        await _viewModel.RemoveLoginCommand.ExecuteAsync(_viewModel.Logins.Single());

        _viewModel.Logins.Should().BeEmpty();
        _os.Items.Should().BeEmpty();
    }

    [Theory]
    [InlineData("", "me", "pw", "Enter the site")]
    [InlineData("not a site", "me", "pw", "is not a site address")]
    [InlineData("vimeo.com", "", "pw", "Enter the username")]
    [InlineData("vimeo.com", "me", "", "Enter the password")]
    public async Task Save_WithSomethingMissing_ShouldSayWhat(string site, string user, string password, string expected)
    {
        await AddAsync(site, user, password);

        _viewModel.FormError.Should().Contain(expected);
        _viewModel.IsFormOpen.Should().BeTrue();
        _viewModel.Logins.Should().BeEmpty();
    }

    [Fact]
    public async Task CookiesFile_ShouldNeedNoPassword()
    {
        _viewModel.StartAdd("example.com");
        _viewModel.UseCookiesFile = true;
        _viewModel.PickCookiesFileOverride = () => Task.FromResult<string?>("C:/cookies.txt");
        await _viewModel.BrowseCookiesFileCommand.ExecuteAsync(null);
        await _viewModel.SaveLoginCommand.ExecuteAsync(null);

        var row = _viewModel.Logins.Should().ContainSingle().Subject;
        row.Method.Should().Be("Cookies file");
        row.CookiesFile.Should().Be("C:/cookies.txt");
    }

    [Fact]
    public async Task TurningALoginOff_ShouldSaveIt()
    {
        await AddAsync("vimeo.com");

        _viewModel.Logins.Single().IsEnabled = false;

        // The switch saves in the background
        await TestWait.UntilAsync(async () => !(await _repository.GetAllAsync()).Single().IsEnabled, "the login is saved as off");
    }

    [Fact]
    public async Task AddingTheSameSiteTwice_ShouldBeRefused()
    {
        await AddAsync("vimeo.com");
        await AddAsync("https://vimeo.com/1");

        _viewModel.FormError.Should().Contain("already a login for vimeo.com");
    }

    [Fact]
    public void NeedsLogin_ShouldBeSetForAFailedDownloadThatNeedsALogin()
    {
        var item = new DownloadItem { Url = "https://example.com/v", Status = DownloadStatus.Failed, ErrorType = YtDlpErrorType.AuthRequired };

        item.NeedsLogin.Should().BeTrue();
        ErrorMessageProvider.DescribeYtDlpFailure(YtDlpErrorType.AuthRequired, "ERROR: login required")
            .Should().EndWith(ErrorMessageProvider.NeedsLoginText);
    }

    private string WriteCookiesFile(string name, params string[] domains)
    {
        var downloads = Path.Combine(_folder, "home", "Downloads");
        Directory.CreateDirectory(downloads);
        var path = Path.Combine(downloads, name);
        File.WriteAllLines(path, new[] { "# Netscape HTTP Cookie File" }
            .Concat(domains.Select(d => $".{d}\tTRUE\t/\tTRUE\t0\tSID\tabc")));
        return path;
    }

    [Fact]
    public async Task FindCookiesFile_ShouldFillTheFileWithTheSitesCookies()
    {
        WriteCookiesFile("other.txt", "vimeo.com");
        var youtube = WriteCookiesFile("youtube-cookies.txt", "youtube.com");
        File.SetLastWriteTimeUtc(youtube, DateTime.UtcNow.AddDays(-2));

        _viewModel.StartAdd("https://www.youtube.com/watch?v=1");
        await _viewModel.FindCookiesFileCommand.ExecuteAsync(null);

        _viewModel.FormCookiesFile.Should().Be(youtube, "it has cookies for the site, even though another file is newer");
        _viewModel.CookiesFileHint.Should().Contain("youtube-cookies.txt").And.Contain("Downloads").And.Contain("youtube.com");
    }

    [Fact]
    public async Task FindCookiesFile_WithNoFileForTheSite_ShouldSaySoAndLeaveTheFieldEmpty()
    {
        WriteCookiesFile("vimeo.txt", "vimeo.com");

        _viewModel.StartAdd("youtube.com");
        await _viewModel.FindCookiesFileCommand.ExecuteAsync(null);

        _viewModel.FormCookiesFile.Should().BeEmpty();
        _viewModel.CookiesFileHint.Should().Contain("none has cookies for youtube.com");
    }

    [Fact]
    public async Task FindCookiesFile_WithNoFileAtAll_ShouldSayWhereItLooked()
    {
        _viewModel.StartAdd("youtube.com");
        await _viewModel.FindCookiesFileCommand.ExecuteAsync(null);

        _viewModel.FormCookiesFile.Should().BeEmpty();
        _viewModel.CookiesFileHint.Should().Contain("No cookies file found in Downloads, Desktop, Documents");
    }

    [Fact]
    public async Task TickingUseCookiesFile_ShouldLookForOneRightAway()
    {
        var file = WriteCookiesFile("cookies.txt", "youtube.com");
        _viewModel.StartAdd("youtube.com");

        _viewModel.UseCookiesFile = true;

        await TestWait.UntilAsync(() => _viewModel.FormCookiesFile.Length > 0, "a cookies file is found");
        _viewModel.FormCookiesFile.Should().Be(file);
    }
}
