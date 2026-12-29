using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class SettingsServiceTests : IDisposable
{
    private readonly string _testSettingsPath;

    public SettingsServiceTests()
    {
        // Create a temporary directory for test settings
        var tempDir = Path.Combine(Path.GetTempPath(), "MakeItOfflineTests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempDir);

        // Every test uses its own settings file; the real user settings are never touched
        _testSettingsPath = Path.Combine(tempDir, AppPaths.FolderName, "settings.json");

        // Create the test directory structure
        Directory.CreateDirectory(Path.GetDirectoryName(_testSettingsPath)!);
    }

    public void Dispose()
    {
        // Clean up test directory
        var testDir = Path.GetDirectoryName(Path.GetDirectoryName(_testSettingsPath)!);
        if (Directory.Exists(testDir))
        {
            try
            {
                Directory.Delete(testDir, true);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }

    [Theory]
    // The first sort of older versions, never chosen or never changed
    [InlineData("DateDownloaded", true, "UploadDate", null)]
    // Choices stay; a playlist followed these two of them
    [InlineData("DateDownloaded", false, "DateDownloaded", null)]
    [InlineData("Title", true, "Title", null)]
    [InlineData("UploadDate", true, "UploadDate", "UploadDate")]
    public async Task LoadSettings_OfAnOlderVersion_ShouldOpenTheLibraryByUploadDate_Once(string sort, bool descending, string expected, string? playlists)
    {
        static MakeItOffline.Avalonia.Data.Repositories.VideoSortBy Sort(string name) =>
            Enum.Parse<MakeItOffline.Avalonia.Data.Repositories.VideoSortBy>(name);
        var service = new SettingsService(_testSettingsPath);
        await service.SaveSettingsAsync(new AppSettings { LibrarySort = Sort(sort), LibrarySortDescending = descending });
        var file = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(_testSettingsPath))!.AsObject();
        var flag = file.Single(p => p.Key.Equals(nameof(AppSettings.LibrarySortDefaultApplied), StringComparison.OrdinalIgnoreCase)).Key;
        file.Remove(flag);
        await File.WriteAllTextAsync(_testSettingsPath, file.ToJsonString());

        var loaded = await service.LoadSettingsAsync();

        loaded.LibrarySort.Should().Be(Sort(expected));
        loaded.LibrarySortDescending.Should().Be(descending);
        loaded.PlaylistSort.Should().Be(playlists == null ? null : Sort(playlists));

        // Chosen again afterwards, it stays
        loaded.LibrarySort = MakeItOffline.Avalonia.Data.Repositories.VideoSortBy.DateDownloaded;
        loaded.LibrarySortDescending = true;
        await service.SaveSettingsAsync(loaded);
        (await service.LoadSettingsAsync()).LibrarySort.Should().Be(MakeItOffline.Avalonia.Data.Repositories.VideoSortBy.DateDownloaded);
    }

    [Fact]
    public async Task LoadSettingsAsync_WhenFileDoesNotExist_ShouldReturnDefaults()
    {
        // Arrange
        var service = new SettingsService(_testSettingsPath);

        // Ensure file doesn't exist
        var settingsPath = service.GetSettingsPath();
        if (File.Exists(settingsPath))
        {
            File.Delete(settingsPath);
        }

        // Act
        var settings = await service.LoadSettingsAsync();

        // Assert
        settings.Should().NotBeNull();
        settings.MaxConcurrentDownloads.Should().Be(3);
        settings.PreferredQuality.Should().Be("best");
        settings.AutomaticallyDownloadSubtitles.Should().BeFalse();
        settings.DarkMode.Should().BeTrue();
        settings.YtDlpPath.Should().Be("yt-dlp");
        settings.FFmpegPath.Should().Be("ffmpeg");
    }

    [Fact]
    public async Task SettingsWithOneBoxForBothLists_ShouldKeepItsArgumentsForSubtitlesToo_Once()
    {
        await File.WriteAllTextAsync(_testSettingsPath, """{"Download":{"FormatListingArguments":"--geo-bypass"}}""");
        var service = new SettingsService(_testSettingsPath);

        var settings = await service.LoadSettingsAsync();
        settings.Download.SubtitleListingArguments.Should().Be("--geo-bypass");

        settings.Download.SubtitleListingArguments = null;
        await service.SaveSettingsAsync(settings);
        (await service.LoadSettingsAsync()).Download.SubtitleListingArguments.Should().BeEmpty("an emptied box stays empty");
    }

    [Fact]
    public async Task LoadSettingsAsync_WhenFileExists_ShouldLoadSettings()
    {
        // Arrange
        var service = new SettingsService(_testSettingsPath);
        var expectedSettings = new AppSettings
        {
            MaxConcurrentDownloads = 5,
            PreferredQuality = "1080p",
            AutomaticallyDownloadSubtitles = true,
            DarkMode = false,
            YtDlpPath = "/custom/path/yt-dlp",
            FFmpegPath = "/custom/path/ffmpeg"
        };

        await service.SaveSettingsAsync(expectedSettings);

        // Act
        var loadedSettings = await service.LoadSettingsAsync();

        // Assert
        loadedSettings.Should().NotBeNull();
        loadedSettings.MaxConcurrentDownloads.Should().Be(5);
        loadedSettings.PreferredQuality.Should().Be("1080p");
        loadedSettings.AutomaticallyDownloadSubtitles.Should().BeTrue();
        loadedSettings.DarkMode.Should().BeFalse();
        loadedSettings.YtDlpPath.Should().Be("/custom/path/yt-dlp");
        loadedSettings.FFmpegPath.Should().Be("/custom/path/ffmpeg");
    }

    [Fact]
    public async Task SaveSettingsAsync_ShouldPersistSettingsToFile()
    {
        // Arrange
        var service = new SettingsService(_testSettingsPath);
        var settings = new AppSettings
        {
            MaxConcurrentDownloads = 10,
            PreferredQuality = "720p",
            AutomaticallyDownloadSubtitles = true
        };

        // Act
        await service.SaveSettingsAsync(settings);

        // Assert
        var settingsPath = service.GetSettingsPath();
        File.Exists(settingsPath).Should().BeTrue();

        var fileContent = await File.ReadAllTextAsync(settingsPath);
        fileContent.Should().Contain("\"MaxConcurrentDownloads\": 10");
        fileContent.Should().Contain("\"PreferredQuality\": \"720p\"");
        fileContent.Should().Contain("\"AutomaticallyDownloadSubtitles\": true");
    }

    [Fact]
    public async Task SaveSettingsAsync_WhenDirectoryDoesNotExist_ShouldCreateDirectory()
    {
        // Arrange
        var service = new SettingsService(_testSettingsPath);
        var settingsPath = service.GetSettingsPath();
        var directory = Path.GetDirectoryName(settingsPath)!;

        // Ensure directory doesn't exist
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, true);
        }

        var settings = new AppSettings();

        // Act
        await service.SaveSettingsAsync(settings);

        // Assert
        Directory.Exists(directory).Should().BeTrue();
        File.Exists(settingsPath).Should().BeTrue();
    }

    [Fact]
    public async Task ResetToDefaultsAsync_ShouldSaveDefaultSettings()
    {
        // Arrange
        var service = new SettingsService(_testSettingsPath);

        // First save custom settings
        var customSettings = new AppSettings
        {
            MaxConcurrentDownloads = 20,
            PreferredQuality = "4K",
            DarkMode = false
        };
        await service.SaveSettingsAsync(customSettings);

        // Act
        await service.ResetToDefaultsAsync();

        // Assert
        var loadedSettings = await service.LoadSettingsAsync();
        loadedSettings.MaxConcurrentDownloads.Should().Be(3);
        loadedSettings.PreferredQuality.Should().Be("best");
        loadedSettings.DarkMode.Should().BeTrue();
    }

    [Fact]
    public async Task LoadSettingsAsync_WhenFileIsCorrupted_ShouldReturnDefaults()
    {
        // Arrange
        var service = new SettingsService(_testSettingsPath);
        var settingsPath = service.GetSettingsPath();

        // Write invalid JSON
        await File.WriteAllTextAsync(settingsPath, "{ invalid json content }");

        // Act
        var settings = await service.LoadSettingsAsync();

        // Assert
        settings.Should().NotBeNull();
        settings.MaxConcurrentDownloads.Should().Be(3); // Default value
    }

    [Fact]
    public void GetSettingsPath_ShouldReturnValidPath()
    {
        // Arrange
        var service = new SettingsService(_testSettingsPath);

        // Act
        var path = service.GetSettingsPath();

        // Assert
        path.Should().NotBeNullOrEmpty();
        path.Should().EndWith("settings.json");
        path.Should().Contain(AppPaths.FolderName);
    }

    [Fact]
    public void LoadSettings_WithoutBackupSettings_ShouldUseTheDefaults()
    {
        File.WriteAllText(_testSettingsPath, """{ "MaxConcurrentDownloads": 4 }""");

        var settings = new SettingsService(_testSettingsPath).Settings;

        settings.MaxConcurrentDownloads.Should().Be(4);
        settings.Backup.Mode.Should().Be(BackupMode.KeepOne);
        settings.Backup.KeepCount.Should().Be(BackupSettings.DefaultKeepCount);
    }

    [Theory]
    [InlineData("""{ "YtDlpPath": "C:/tools/ytdl.exe" }""", false)]
    [InlineData("""{ "YtDlpPath": "/opt/run.sh" }""", false)]
    [InlineData("""{ "YtDlpPath": "youtube-dl" }""", true)]
    [InlineData("""{ "YtDlpPath": "yt-dlp" }""", true)]
    [InlineData("""{ "YtDlpPath": "/opt/run.sh", "FilterYtDlpOptions": true }""", true)]
    [InlineData("{}", true)]
    public async Task ADownloaderThatWasTakenForYtDlp_ShouldKeepItsOptionsAfterTheUpdate(string saved, bool filtered)
    {
        File.WriteAllText(_testSettingsPath, saved);

        var service = new SettingsService(_testSettingsPath);

        service.Settings.FilterYtDlpOptions.Should().Be(filtered);
        (await service.LoadSettingsAsync()).FilterYtDlpOptions.Should().Be(filtered);
        await service.SaveSettingsAsync(service.Settings);
        new SettingsService(_testSettingsPath).Settings.FilterYtDlpOptions.Should().Be(filtered);
    }

    [Fact]
    public async Task SaveSettings_ShouldKeepTheBackupModeByName()
    {
        var service = new SettingsService(_testSettingsPath);
        service.Settings.Backup.Mode = BackupMode.Daily;
        service.Settings.Backup.KeepCount = 9;

        await service.SaveSettingsAsync(service.Settings);

        File.ReadAllText(_testSettingsPath).Should().Contain("\"Daily\"");
        var reloaded = new SettingsService(_testSettingsPath).Settings;
        reloaded.Backup.Mode.Should().Be(BackupMode.Daily);
        reloaded.Backup.KeepCount.Should().Be(9);
        System.Text.Json.JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_testSettingsPath))!.Backup.Mode
            .Should().Be(BackupMode.Daily, "the test harness reads the file without options");
    }

    [Fact]
    public async Task SponsorBlock_ShouldRoundTripAndDefaultToOff()
    {
        var service = new SettingsService(_testSettingsPath);
        var defaults = await service.LoadSettingsAsync();
        defaults.Download.SponsorBlockMode.Should().Be(SponsorBlockMode.Off);
        defaults.Download.SponsorBlockCategories.Should().Equal("sponsor", "selfpromo", "interaction");

        var settings = new AppSettings();
        settings.Download.SponsorBlockMode = SponsorBlockMode.Remove;
        settings.Download.SponsorBlockCategories = ["sponsor", "intro"];
        settings.Download.SponsorBlockApiUrl = "https://sponsor.example.org";
        await service.SaveSettingsAsync(settings);

        File.ReadAllText(service.GetSettingsPath()).Should().Contain("\"Remove\"", "the mode is saved by name");
        var loaded = await new SettingsService(_testSettingsPath).LoadSettingsAsync();
        loaded.Download.SponsorBlockMode.Should().Be(SponsorBlockMode.Remove);
        loaded.Download.SponsorBlockCategories.Should().Equal("sponsor", "intro");
        loaded.Download.SponsorBlockApiUrl.Should().Be("https://sponsor.example.org");
        loaded.Download.Clone().SponsorBlockCategories.Should().Equal("sponsor", "intro");
    }

    private SettingsService ServiceWith(string fixture)
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Settings", fixture), _testSettingsPath, overwrite: true);
        return new SettingsService(_testSettingsPath);
    }

    [Fact]
    public async Task OldDefaultFile_ShouldStillSaveEveryCreatorMadeSubtitle()
    {
        var service = ServiceWith("v0.3.17-default.json");

        foreach (var settings in new[] { service.Settings, service.LoadSettings(), await service.LoadSettingsAsync() })
        {
            settings.Subtitle.AutoDownload.Should().BeTrue();
            settings.Subtitle.ToYtDlpOptions().Should().Equal("--write-subs", "--sub-langs", "all,-live_chat");
        }
    }

    [Fact]
    public async Task OldFileWithSubtitlesOff_ShouldKeepThemOff()
    {
        var service = ServiceWith("v0.3.17-subtitles-off.json");

        (await service.LoadSettingsAsync()).Subtitle.ToYtDlpOptions().Should().BeEmpty();
        service.Settings.Subtitle.AutoDownload.Should().BeFalse();
    }

    [Fact]
    public async Task OldFileWithAutoDownload_ShouldKeepItsLanguagesAndFormat()
    {
        var settings = await ServiceWith("v0.3.17-auto-download.json").LoadSettingsAsync();

        settings.Subtitle.PreferredLanguages.Should().Equal("ar", "en");
        settings.Subtitle.Format.Should().Be(SubtitleFormat.VTT);
        settings.Subtitle.ToYtDlpOptions().Should().Equal("--write-subs", "--write-auto-subs", "--sub-langs", "ar,en",
            "--sub-format", "vtt/best", "--embed-subs");
    }

    [Fact]
    public async Task SavingWithSubtitlesOff_ShouldKeepThemOffAfterTheNextStart()
    {
        var service = ServiceWith("v0.3.17-default.json");
        service.Settings.Subtitle.AutoDownload = false;

        await service.SaveSettingsAsync(service.Settings);

        var reread = new SettingsService(_testSettingsPath).Settings;
        reread.Subtitle.AutoDownload.Should().BeFalse();
        reread.Download.WriteSubtitles.Should().BeFalse("older builds read the same choice");
    }
}
