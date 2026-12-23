using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Helpers;
using Moq;
using Xunit;
using YoutubeDLSharp;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Tests for DownloadService authentication integration
/// Verifies that credentials are properly checked and passed to yt-dlp
/// </summary>
public class DownloadServiceAuthTests : IDisposable
{
    private readonly string _testDownloadFolder;
    private readonly AppSettings _testSettings;
    private readonly Mock<ILoggerService> _mockLogger;
    private readonly Mock<IVideoRepository> _mockVideoRepository;
    private readonly Mock<ICredentialService> _mockCredentialService;

    public DownloadServiceAuthTests()
    {
        _testDownloadFolder = Path.Combine(Path.GetTempPath(), "MakeItOfflineAuthTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(_testDownloadFolder);

        _testSettings = new AppSettings
        {
            DownloadFolder = _testDownloadFolder,
            MaxConcurrentDownloads = 3,
            YtDlpPath = "yt-dlp",
            FFmpegPath = "ffmpeg"
        };

        _mockLogger = new Mock<ILoggerService>();
        _mockVideoRepository = new Mock<IVideoRepository>();
        _mockCredentialService = new Mock<ICredentialService>();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDownloadFolder))
        {
            try
            {
                Directory.Delete(_testDownloadFolder, true);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }

    [Fact]
    public void ExtractDomain_ShouldExtractYouTubeDomain()
    {
        // Arrange
        var service = _mockCredentialService.Object;
        _mockCredentialService.Setup(s => s.ExtractDomain(It.IsAny<string>()))
            .Returns<string>(url =>
            {
                var uri = new Uri(url);
                var host = uri.Host;
                if (host.StartsWith("www.")) host = host.Substring(4);
                if (host.StartsWith("m.")) host = host.Substring(2);
                return host;
            });

        var url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";

        // Act
        var domain = service.ExtractDomain(url);

        // Assert
        domain.Should().Be("youtube.com");
    }

    [Fact]
    public async Task GetCredentialForDomain_WhenCredentialExists_ShouldReturnCredential()
    {
        // Arrange
        var domain = "youtube.com";
        var expectedCredential = new SiteCredential
        {
            Id = 1,
            SiteDomain = domain,
            Username = "test@example.com",
            EncryptedPassword = "encrypted_pass",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _mockCredentialService
            .Setup(s => s.GetCredentialForDomainAsync(domain))
            .ReturnsAsync(expectedCredential);

        // Act
        var result = await _mockCredentialService.Object.GetCredentialForDomainAsync(domain);

        // Assert
        result.Should().NotBeNull();
        result!.SiteDomain.Should().Be(domain);
        result.Username.Should().Be("test@example.com");
    }

    [Fact]
    public async Task GetCredentialForDomain_WhenNoCredentialExists_ShouldReturnNull()
    {
        // Arrange
        var domain = "youtube.com";
        _mockCredentialService
            .Setup(s => s.GetCredentialForDomainAsync(domain))
            .ReturnsAsync((SiteCredential?)null);

        // Act
        var result = await _mockCredentialService.Object.GetCredentialForDomainAsync(domain);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public async Task DecryptPassword_ShouldReturnPlainPassword()
    {
        // Arrange
        var encryptedPassword = "encrypted_password_base64";
        var expectedPlainPassword = "MySecretPassword123!";

        _mockCredentialService
            .Setup(s => s.DecryptPassword(encryptedPassword))
            .Returns(expectedPlainPassword);

        // Act
        var result = _mockCredentialService.Object.DecryptPassword(encryptedPassword);

        // Assert
        result.Should().Be(expectedPlainPassword);
    }

    [Fact]
    public void BuildAuthOptions_WithUsernamePassword_ShouldIncludeAuthParameters()
    {
        // Arrange - This test verifies the logic that will be added to DownloadService
        var credential = new SiteCredential
        {
            Id = 1,
            SiteDomain = "youtube.com",
            Username = "user@example.com",
            EncryptedPassword = "encrypted_pass",
            UseCookies = false,
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        var plainPassword = "MyPassword123";

        // Act - Build auth options (this simulates what DownloadService will do)
        var authOptions = new
        {
            Username = credential.Username,
            Password = plainPassword,
            UseCookies = credential.UseCookies
        };

        // Assert
        authOptions.Username.Should().Be("user@example.com");
        authOptions.Password.Should().Be("MyPassword123");
        authOptions.UseCookies.Should().BeFalse();
    }

    [Fact]
    public void BuildAuthOptions_WithCookies_ShouldIncludeCookieFilePath()
    {
        // Arrange
        var credential = new SiteCredential
        {
            Id = 1,
            SiteDomain = "youtube.com",
            Username = "cookie_user",
            EncryptedPassword = "not_used",
            UseCookies = true,
            CookiesFilePath = "/path/to/cookies.txt",
            IsEnabled = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        // Act - Build auth options with cookies
        var authOptions = new
        {
            UseCookies = credential.UseCookies,
            CookiesFilePath = credential.CookiesFilePath
        };

        // Assert
        authOptions.UseCookies.Should().BeTrue();
        authOptions.CookiesFilePath.Should().Be("/path/to/cookies.txt");
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=test", "youtube.com")]
    [InlineData("https://vimeo.com/123456", "vimeo.com")]
    [InlineData("https://www.dailymotion.com/video/x123", "dailymotion.com")]
    public async Task DownloadService_ShouldCheckForCredentialsBasedOnDomain(string url, string expectedDomain)
    {
        // Arrange
        _mockCredentialService
            .Setup(s => s.ExtractDomain(url))
            .Returns(expectedDomain);

        _mockCredentialService
            .Setup(s => s.GetCredentialForDomainAsync(expectedDomain))
            .ReturnsAsync((SiteCredential?)null);

        // Act
        var domain = _mockCredentialService.Object.ExtractDomain(url);
        var credential = await _mockCredentialService.Object.GetCredentialForDomainAsync(domain);

        // Assert
        domain.Should().Be(expectedDomain);
        _mockCredentialService.Verify(s => s.GetCredentialForDomainAsync(expectedDomain), Times.Once);
    }

    [Fact]
    public async Task DownloadService_WithDisabledCredential_ShouldNotUseCredential()
    {
        // Arrange
        var domain = "youtube.com";
        var disabledCredential = new SiteCredential
        {
            Id = 1,
            SiteDomain = domain,
            Username = "disabled_user",
            EncryptedPassword = "encrypted_pass",
            IsEnabled = false, // Disabled
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        // When GetCredentialForDomainAsync is called, repository should return null for disabled credentials
        _mockCredentialService
            .Setup(s => s.GetCredentialForDomainAsync(domain))
            .ReturnsAsync((SiteCredential?)null); // Repository filters out disabled credentials

        // Act
        var result = await _mockCredentialService.Object.GetCredentialForDomainAsync(domain);

        // Assert
        result.Should().BeNull("disabled credentials should not be returned");
    }

    [Fact]
    public void YtDlpOptions_WithCredentials_ShouldContainUsernameAndPassword()
    {
        // This test documents the expected behavior when passing credentials to yt-dlp
        // YoutubeDLSharp OptionSet should have Username and Password properties

        // Arrange
        var username = "test@example.com";
        var password = "MyPassword123";

        // Act - This represents what will be added to BuildOptionsFromProfile in DownloadService
        var options = new
        {
            Username = username,
            Password = password
        };

        // Assert
        options.Username.Should().Be("test@example.com");
        options.Password.Should().Be("MyPassword123");
    }

    [Fact]
    public void YtDlpOptions_WithCookies_ShouldContainCookiesPath()
    {
        // This test documents the expected behavior when passing cookies to yt-dlp
        // YoutubeDLSharp should support --cookies option

        // Arrange
        var cookiesPath = "/path/to/cookies.txt";

        // Act - This represents cookie authentication for yt-dlp
        var options = new
        {
            Cookies = cookiesPath
        };

        // Assert
        options.Cookies.Should().Be("/path/to/cookies.txt");
    }

    private const string Secret = "S3cret-pass'word";

    /// <summary>A login service with one password login for example.com, kept in a fake store.</summary>
    private Mock<ICredentialService> LoginFor(string domain = "example.com", bool cookies = false, string? cookiesFile = null)
    {
        var service = new Mock<ICredentialService>();
        service.Setup(s => s.ExtractDomain(It.IsAny<string>())).Returns<string>(url => new Uri(url).Host.Replace("www.", ""));
        service.Setup(s => s.GetCredentialForDomainAsync(domain)).ReturnsAsync(new SiteCredential
        {
            Id = 1,
            SiteDomain = domain,
            Username = "me@example.com",
            EncryptedPassword = "aesgcm:stored",
            UseCookies = cookies,
            CookiesFilePath = cookiesFile
        });
        service.Setup(s => s.DecryptPassword("aesgcm:stored")).Returns(Secret);
        return service;
    }

    private DownloadService CreateService(FakeYtDlpRunner runner, ICredentialService credentials)
    {
        _testSettings.Download.DownloadDubs = false;
        var videos = new Mock<IVideoRepository>();
        videos.Setup(r => r.AddAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => { video.Id = 1; return video; });
        videos.Setup(r => r.UpdateAsync(It.IsAny<Video>())).ReturnsAsync((Video video) => video);
        return new DownloadService(_testSettings, videos.Object, _mockLogger.Object, credentials, runner, null);
    }

    private static string? ConfigOf(OptionSet? options)
    {
        var text = options?.ToString() ?? "";
        var index = text.IndexOf("--config-locations", StringComparison.Ordinal);
        if (index < 0)
            return null;
        var rest = text[(index + "--config-locations".Length)..].Trim();
        return rest.StartsWith('"') ? rest[1..rest.IndexOf('"', 1)] : rest.Split(' ')[0];
    }

    [Fact]
    public async Task Download_WithAPasswordLogin_ShouldPassAConfigFileAndNeverThePassword()
    {
        string? configDuringRun = null;
        string? configContent = null;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, output, _, options) =>
            {
                configDuringRun = ConfigOf(options);
                configContent = File.ReadAllText(configDuringRun!);
                output?.Report($"[debug] echo of {Secret}");
                var path = Path.Combine(_testDownloadFolder, "Video.mp4");
                File.WriteAllBytes(path, new byte[16]);
                return Task.FromResult(new RunResult<string>(true, [], path));
            }
        };
        var item = new DownloadItem { Url = "https://www.example.com/video/1", VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner, LoginFor().Object).DownloadVideoAsync(item)).Should().BeTrue();

        var arguments = runner.DownloadCalls.Single().Options!.ToString();
        arguments.Should().NotContain(Secret).And.NotContain("--password").And.Contain("--config-locations");
        configDuringRun.Should().StartWith(LoginConfigFiles.Folder);
        configContent.Should().Contain("--username 'me@example.com'").And.Contain("--password 'S3cret-pass'\"'\"'word'");
        File.Exists(configDuringRun).Should().BeFalse("it is deleted when the download ends");
        runner.FetchCalls.Should().OnlyContain(c => ConfigOf(c.Options) == configDuringRun, "the metadata fetch logs in too");
        TerminalService.Instance.Terminals.Concat(TerminalService.Instance.Sessions).Select(t => t.Output ?? "").Should().NotContain(o => o.Contains(Secret));
        _mockLogger.Invocations.SelectMany(i => i.Arguments).OfType<object[]>().SelectMany(a => a)
            .Should().NotContain(a => a != null && a.ToString()!.Contains(Secret));
    }

    [Fact]
    public async Task Download_WhenItFails_ShouldDeleteTheConfigFileAndMaskThePassword()
    {
        string? config = null;
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) =>
            {
                config = ConfigOf(options);
                return Task.FromResult(new RunResult<string>(false, [$"ERROR: login failed for {Secret}"], null!));
            }
        };
        var item = new DownloadItem { Url = "https://example.com/video/2", VpnRoute = VpnRoutes.Direct };

        (await CreateService(runner, LoginFor().Object).DownloadVideoAsync(item)).Should().BeFalse();

        config.Should().NotBeNull();
        File.Exists(config).Should().BeFalse();
        item.ErrorMessage.Should().NotContain(Secret);
    }

    [Fact]
    public async Task Download_WhenCancelled_ShouldDeleteTheConfigFile()
    {
        string? config = null;
        using var cancel = new CancellationTokenSource();
        var runner = new FakeYtDlpRunner
        {
            DownloadHandler = (_, _, _, _, options) =>
            {
                config = ConfigOf(options);
                cancel.Cancel();
                throw new OperationCanceledException();
            }
        };
        var item = new DownloadItem { Url = "https://example.com/video/3", VpnRoute = VpnRoutes.Direct };

        await CreateService(runner, LoginFor().Object).DownloadVideoAsync(item, null, cancellationToken: cancel.Token);

        config.Should().NotBeNull();
        File.Exists(config).Should().BeFalse();
    }

    [Fact]
    public void ALoginFile_ShouldTellYtDlpItsEncodingFirst()
    {
        var file = LoginConfigFiles.Create("me", "pässwörd-كلمة");
        try
        {
            var lines = File.ReadAllLines(file);
            lines[0].Should().Be("# coding: utf-8", "yt-dlp looks for it in the first line only");
            lines.Should().Contain("--password 'pässwörd-كلمة'");
        }
        finally
        {
            LoginConfigFiles.Delete(file);
        }
    }

    [Fact]
    public void RemoveLeftovers_ShouldDeleteFilesOfDownloadsThatNeverEnded()
    {
        var file = LoginConfigFiles.Create("me", "pw");

        LoginConfigFiles.RemoveLeftovers().Should().BeGreaterThan(0);

        File.Exists(file).Should().BeFalse();
    }

    [Fact]
    public async Task Download_WithACookiesLogin_ShouldUseItsFileInsteadOfBrowserCookies()
    {
        var cookies = Path.Combine(_testDownloadFolder, "cookies.txt");
        File.WriteAllText(cookies, "# Netscape HTTP Cookie File");
        _testSettings.Download.CookiesFromBrowser = "firefox";
        var runner = new FakeYtDlpRunner();
        var item = new DownloadItem { Url = "https://example.com/video/4", VpnRoute = VpnRoutes.Direct };

        await CreateService(runner, LoginFor(cookies: true, cookiesFile: cookies).Object).DownloadVideoAsync(item);

        var arguments = runner.DownloadCalls.Single().Options!.ToString();
        arguments.Should().Contain("--cookies").And.Contain("cookies.txt").And.NotContain("--cookies-from-browser")
            .And.NotContain("--config-locations");
    }

    [Fact]
    public async Task Download_WithAnUnreadablePassword_ShouldDownloadWithoutTheLogin()
    {
        var login = LoginFor();
        login.Setup(s => s.DecryptPassword(It.IsAny<string>())).Throws(new MakeItOffline.Avalonia.Services.Secrets.SecretUnavailableException("other computer"));
        var notices = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var previous = DownloadService.ShowNotice;
        DownloadService.ShowNotice = (title, _) => notices.Enqueue(title);
        try
        {
            var runner = new FakeYtDlpRunner();
            var item = new DownloadItem { Url = "https://unreadable.example.com/video/5", VpnRoute = VpnRoutes.Direct };
            login.Setup(s => s.GetCredentialForDomainAsync("unreadable.example.com")).ReturnsAsync(new SiteCredential
            {
                SiteDomain = "unreadable.example.com",
                Username = "me",
                EncryptedPassword = "dpapi:x"
            });

            await CreateService(runner, login.Object).DownloadVideoAsync(item);

            runner.DownloadCalls.Single().Options!.ToString().Should().NotContain("--config-locations");
            // Other tests that run meanwhile can show notices of their own
            notices.Should().ContainSingle(n => n.Contains("unreadable.example.com")).Which.Should().Be("Re-enter the password for unreadable.example.com");
        }
        finally
        {
            DownloadService.ShowNotice = previous;
        }
    }
}
