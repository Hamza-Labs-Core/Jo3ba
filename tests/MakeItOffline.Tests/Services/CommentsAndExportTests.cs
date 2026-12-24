using System;
using System.IO;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public sealed class CommentsAndExportTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"mio-comments-test-{Guid.NewGuid():N}");

    public CommentsAndExportTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void DownloadSettings_WriteComments_DefaultsFalse_AndResetsWithDownloadsSection()
    {
        var settings = new AppSettings();
        settings.Download.WriteComments.Should().BeFalse();

        settings.Download.WriteComments = true;
        settings.Download.StoreComments = true;
        settings.Download.CheckComments = true;
        SettingsDefaults.Reset(settings, SettingsSection.Downloads);

        settings.Download.WriteComments.Should().BeFalse();
        settings.Download.StoreComments.Should().BeFalse();
        settings.Download.CheckComments.Should().BeFalse();
    }

    [Fact]
    public void BuildOptionsFromProfile_IncludesWriteCommentsOnlyWhenEnabled()
    {
        var settingsOff = new AppSettings { DownloadFolder = _tempDir };
        settingsOff.Download.WriteComments = false;
        var offService = CreateDownloadService(settingsOff);
        var offOptions = offService.BuildOptionsFromProfile(profile: null, url: null);
        offOptions.ToString().Should().NotContain("--write-comments");

        var settingsOn = new AppSettings { DownloadFolder = _tempDir };
        settingsOn.Download.WriteComments = true;
        settingsOn.Download.WriteInfoJson = false;
        var onService = CreateDownloadService(settingsOn);
        var onOptions = onService.BuildOptionsFromProfile(profile: null, url: null);
        onOptions.ToString().Should().Contain("--write-comments");
        onOptions.WriteInfoJson.Should().BeTrue("yt-dlp writes comments into the .info.json file");
    }

    private static DownloadService CreateDownloadService(AppSettings settings)
    {
        var repo = new Moq.Mock<MakeItOffline.Avalonia.Data.Repositories.IVideoRepository>();
        var logger = LoggerService.ForContext<CommentsAndExportTests>();
        return new DownloadService(settings, repo.Object, logger);
    }
}
