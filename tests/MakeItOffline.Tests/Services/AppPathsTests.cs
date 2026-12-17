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

    private static Func<string, string?> Env(params (string Name, string Value)[] values) =>
        name => Array.Find(values, v => v.Name == name).Value;

    [Fact]
    public void SystemFolder_OnLinuxWithoutTheFolderYet_FollowsXdg()
    {
        // .NET can answer "" for ~/.local/share or ~/.config that are not there yet
        var local = Environment.SpecialFolder.LocalApplicationData;
        var roaming = Environment.SpecialFolder.ApplicationData;

        AppPaths.SystemFolder(local, "", Env(("HOME", "/home/u")), windows: false, mac: false)
            .Should().Be(Path.Combine("/home/u", ".local", "share"));
        AppPaths.SystemFolder(roaming, "", Env(("HOME", "/home/u")), windows: false, mac: false)
            .Should().Be(Path.Combine("/home/u", ".config"));
        AppPaths.SystemFolder(local, "", Env(("HOME", "/home/u"), ("XDG_DATA_HOME", "/data/xdg")), windows: false, mac: false)
            .Should().Be("/data/xdg");
        AppPaths.SystemFolder(roaming, null, Env(("HOME", "/home/u"), ("XDG_CONFIG_HOME", "/cfg/xdg")), windows: false, mac: false)
            .Should().Be("/cfg/xdg");
        AppPaths.SystemFolder(local, "", Env(("HOME", "/Users/u")), windows: false, mac: true)
            .Should().Be(Path.Combine("/Users/u", "Library", "Application Support"));
        AppPaths.SystemFolder(Environment.SpecialFolder.UserProfile, "", Env(("HOME", "/home/u")), windows: false, mac: false)
            .Should().Be("/home/u");
    }

    [Fact]
    public void SystemFolder_IgnoresRelativeXdgPathsAndKeepsWhatDotNetReports()
    {
        var local = Environment.SpecialFolder.LocalApplicationData;

        AppPaths.SystemFolder(local, "", Env(("HOME", "/home/u"), ("XDG_DATA_HOME", "relative/data")), windows: false, mac: false)
            .Should().Be(Path.Combine("/home/u", ".local", "share"), "the XDG rules ignore relative paths");
        AppPaths.SystemFolder(local, "/home/u/.local/share", Env(("XDG_DATA_HOME", "/elsewhere")), windows: false, mac: false)
            .Should().Be("/home/u/.local/share");
        AppPaths.SystemFolder(local, "", Env(), windows: false, mac: false).Should().BeEmpty("without a home folder nothing can be made up");
        AppPaths.SystemFolder(local, "", Env(("HOME", "/home/u")), windows: true, mac: false).Should().BeEmpty();
    }

    [Fact]
    public void LockKey_ForAnEmptyRoot_DoesNotThrow()
    {
        // The start (and the updater) take locks named after the local root before anything is logged
        var key = () => DataFolderRename.LockKey(string.Empty);

        key.Should().NotThrow();
        DataFolderRename.LockKey(string.Empty).Should().Be(DataFolderRename.LockKey(string.Empty));
        UpdateHealth.UpdaterLockName(string.Empty).Should().StartWith("Jo3ba-updater-");
    }

    [Fact]
    public void EnsureRoots_CreatesTheRootsWhenTheyAreMissing()
    {
        // Under the test data root, never the user's folders
        AppPaths.LocalRoot.Should().StartWith(DataRoot);
        AppPaths.EnsureRoots().Should().BeNull();

        Directory.Exists(AppPaths.LocalRoot).Should().BeTrue();
        Directory.Exists(AppPaths.RoamingRoot).Should().BeTrue();
    }
}
