using System;
using System.IO;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Guards against tests touching the developer's real application data.
/// </summary>
public class AppPathsTests
{
    private static readonly string RealRoaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static readonly string RealLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string DataRoot => Environment.GetEnvironmentVariable(AppPaths.DataRootVariable)!;

    [Fact]
    public void Roots_WhenDataRootIsSet_ShouldBeInsideDataRoot()
    {
        DataRoot.Should().NotBeNullOrWhiteSpace();
        AppPaths.RoamingRoot.Should().Be(Path.Combine(DataRoot, "Roaming"));
        AppPaths.LocalRoot.Should().Be(Path.Combine(DataRoot, "Local"));
    }

    [Fact]
    public void DefaultDownloadFolder_WhenDataRootIsSet_ShouldNotBeTheRealVideosFolder()
    {
        AppPaths.VideosRoot.Should().Be(Path.Combine(DataRoot, "Videos"));
        AppPaths.DefaultDownloadFolder.Should().Be(Path.Combine(DataRoot, "Videos", "Jo3ba"));
        new MakeItOffline.Avalonia.Models.AppSettings().DownloadFolder.Should().Be(AppPaths.DefaultDownloadFolder);
    }

    [Fact]
    public void SettingsService_DefaultPath_ShouldNotBeRealUserSettings()
    {
        var path = new SettingsService().GetSettingsPath();

        path.Should().StartWith(DataRoot);
        path.Should().NotBe(Path.Combine(RealRoaming, "Jo3ba", "settings.json"));
    }

    [Fact]
    public void DatabasePath_ShouldNotBeRealUserDatabase()
    {
        var path = MakeItOfflineDbContext.DatabasePath;

        path.Should().StartWith(DataRoot);
        path.Should().NotBe(Path.Combine(RealLocal, "Jo3ba", "jo3ba.db"));
    }
}
