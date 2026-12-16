using System;
using System.IO;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public sealed class StartupRegistrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"mio-startup-test-{Guid.NewGuid():N}");

    public StartupRegistrationTests() => Directory.CreateDirectory(_tempDir);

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
    public void WindowSettings_StartWithSystem_DefaultsFalse_AndResetsWithGeneralSection()
    {
        var settings = new AppSettings();
        settings.Window.StartWithSystem.Should().BeFalse();

        settings.Window.StartWithSystem = true;
        SettingsDefaults.Reset(settings, SettingsSection.General);

        settings.Window.StartWithSystem.Should().BeFalse();
    }

    [Fact]
    public void LinuxAutostart_CreatesAndRemovesDesktopEntry()
    {
        var dir = Path.Combine(_tempDir, "autostart");
        var exe = "/opt/make it offline/MakeItOffline";

        StartupRegistrationService.ApplyLinuxAutostart(dir, enable: true, exe).Should().BeTrue();
        var file = Path.Combine(dir, StartupRegistrationService.LinuxDesktopFileName);
        File.Exists(file).Should().BeTrue();
        var text = File.ReadAllText(file);
        text.Should().Contain("[Desktop Entry]")
            .And.Contain("Name=Jo3ba")
            .And.Contain($"Exec=\"{exe}\"")
            .And.Contain("Icon=/opt/make it offline/jo3ba.png")
            .And.Contain("X-GNOME-Autostart-enabled=true");

        StartupRegistrationService.ApplyLinuxAutostart(dir, enable: false, exe).Should().BeTrue();
        File.Exists(file).Should().BeFalse();
    }

    [Fact]
    public void MacLaunchAgent_CreatesEscapedPlistAndRemovesIt()
    {
        var dir = Path.Combine(_tempDir, "LaunchAgents");
        var exe = "/Applications/Make & Offline.app/Contents/MacOS/MakeItOffline";

        StartupRegistrationService.ApplyMacLaunchAgent(dir, enable: true, exe).Should().BeTrue();
        var file = Path.Combine(dir, StartupRegistrationService.MacPlistFileName);
        File.Exists(file).Should().BeTrue();
        var text = File.ReadAllText(file);
        StartupRegistrationService.MacPlistFileName.Should().Be("com.jo3ba.app.plist");
        text.Should().Contain("<string>com.jo3ba.app</string>")
            .And.Contain("Make &amp; Offline.app")
            .And.Contain("<key>RunAtLoad</key>");

        StartupRegistrationService.ApplyMacLaunchAgent(dir, enable: false, exe).Should().BeTrue();
        File.Exists(file).Should().BeFalse();
    }

    [Fact]
    public void LinuxAutostart_RemovesTheEntryFromBeforeTheRename()
    {
        var dir = Path.Combine(_tempDir, "autostart");
        Directory.CreateDirectory(dir);
        var legacy = Path.Combine(dir, StartupRegistrationService.LegacyLinuxDesktopFileName);
        File.WriteAllText(legacy, "[Desktop Entry]\nExec=\"/opt/app/MakeItOffline.Avalonia\"\n");

        StartupRegistrationService.ApplyLinuxAutostart(dir, enable: true, "/opt/app/Jo3ba").Should().BeTrue();

        File.Exists(legacy).Should().BeFalse();
        StartupRegistrationService.LinuxDesktopFileName.Should().Be("jo3ba.desktop");
        File.ReadAllText(Path.Combine(dir, StartupRegistrationService.LinuxDesktopFileName)).Should().Contain("Exec=\"/opt/app/Jo3ba\"");
    }

    [Fact]
    public void MacLaunchAgent_RemovesTheEntryFromBeforeTheRename_EvenWhenTurnedOff()
    {
        var dir = Path.Combine(_tempDir, "LaunchAgents");
        Directory.CreateDirectory(dir);
        var legacy = Path.Combine(dir, StartupRegistrationService.LegacyMacPlistFileName);
        File.WriteAllText(legacy, "<plist/>");

        StartupRegistrationService.ApplyMacLaunchAgent(dir, enable: false, "/Applications/Jo3ba").Should().BeTrue();

        File.Exists(legacy).Should().BeFalse();
        File.Exists(Path.Combine(dir, StartupRegistrationService.MacPlistFileName)).Should().BeFalse();
    }

    [Fact]
    public void LinuxAutostart_WhenTheNewEntryCannotBeWritten_KeepsTheEntryFromBeforeTheRename()
    {
        var dir = Path.Combine(_tempDir, "autostart-blocked");
        Directory.CreateDirectory(dir);
        var legacy = Path.Combine(dir, StartupRegistrationService.LegacyLinuxDesktopFileName);
        File.WriteAllText(legacy, "[Desktop Entry]\nExec=\"/opt/app/MakeItOffline.Avalonia\"\n");

        // A folder in the place of the new entry: it cannot be written
        Directory.CreateDirectory(Path.Combine(dir, StartupRegistrationService.LinuxDesktopFileName));

        StartupRegistrationService.ApplyLinuxAutostart(dir, enable: true, "/opt/app/Jo3ba").Should().BeFalse();

        File.Exists(legacy).Should().BeTrue("the app still starts at login through the old entry");
    }

    [Fact]
    public void ReplaceEntry_RemovesTheOldEntryOnlyAfterTheNewOneIsChecked()
    {
        var removed = 0;

        StartupRegistrationService.ReplaceEntry(() => true, () => false, () => removed++).Should().BeFalse();
        StartupRegistrationService.ReplaceEntry(() => false, () => true, () => removed++).Should().BeFalse();
        StartupRegistrationService.ReplaceEntry(() => throw new IOException("denied"), () => true, () => removed++).Should().BeFalse();
        removed.Should().Be(0);

        StartupRegistrationService.ReplaceEntry(() => true, () => true, () => removed++).Should().BeTrue();
        removed.Should().Be(1);
    }

    [Fact]
    public void CompleteRename_RemovesTheOldProgramOnlyAfterTheEntryIsChecked()
    {
        var install = Directory.CreateDirectory(Path.Combine(_tempDir, "install")).FullName;
        var jo3ba = Path.Combine(install, "Jo3ba.exe");
        var old = Path.Combine(install, "MakeItOffline.Avalonia.exe");
        File.WriteAllText(jo3ba, "new");
        File.WriteAllText(old, "old");
        var calls = new System.Collections.Generic.List<(bool Enable, string Exe)>();

        // The entry could not be written or checked: the old program stays, so its login entry still works
        StartupRegistrationService.CompleteRename(true, jo3ba, (enable, exe) => { calls.Add((enable, exe)); return false; }).Should().BeFalse();
        File.Exists(old).Should().BeTrue();

        StartupRegistrationService.CompleteRename(true, jo3ba, (enable, exe) => { calls.Add((enable, exe)); return true; }).Should().BeTrue();
        File.Exists(old).Should().BeFalse();
        File.Exists(jo3ba).Should().BeTrue();
        calls.Should().Equal((true, jo3ba), (true, jo3ba));
    }

    [Fact]
    public void CompleteRename_WithStartWithTheSystemOff_RemovesTheEntriesThenTheOldProgram()
    {
        var install = Directory.CreateDirectory(Path.Combine(_tempDir, "install-off")).FullName;
        var jo3ba = Path.Combine(install, "Jo3ba");
        var old = Path.Combine(install, "MakeItOffline.Avalonia");
        File.WriteAllText(old, "old");
        var calls = new System.Collections.Generic.List<bool>();

        StartupRegistrationService.CompleteRename(false, jo3ba, (enable, _) => { calls.Add(enable); return true; }).Should().BeTrue();

        calls.Should().Equal(false);
        File.Exists(old).Should().BeFalse();

        // Nothing left to do: the entries are not touched again at every start
        StartupRegistrationService.CompleteRename(false, jo3ba, (enable, _) => { calls.Add(enable); return true; }).Should().BeTrue();
        calls.Should().Equal(false);
    }

    [Fact]
    public void CompleteRename_RunningUnderTheOldName_ChangesNothing()
    {
        var install = Directory.CreateDirectory(Path.Combine(_tempDir, "install-old")).FullName;
        var old = Path.Combine(install, "MakeItOffline.Avalonia.exe");
        File.WriteAllText(old, "old");

        StartupRegistrationService.CompleteRename(true, old, (_, _) => throw new InvalidOperationException("not called")).Should().BeFalse();

        File.Exists(old).Should().BeTrue();
    }

    [Theory]
    [InlineData("MakeItOffline.Avalonia")]
    [InlineData("MakeItOffline.Avalonia.exe")]
    [InlineData("MAKEITOFFLINE.AVALONIA.EXE")]
    [InlineData("/opt/jo3ba/MakeItOffline.Avalonia")]
    [InlineData("/Applications/Jo3ba.app/Contents/MacOS/MakeItOffline.Avalonia")]
    public void IsLegacyExecutable_KnowsTheOldProgramOnEverySystem(string path)
    {
        AppUpdateService.IsLegacyExecutable(path).Should().BeTrue();
    }

    [Theory]
    [InlineData("Jo3ba")]
    [InlineData("Jo3ba.exe")]
    [InlineData("/opt/jo3ba/Jo3ba")]
    [InlineData("MakeItOffline")]
    [InlineData("MakeItOffline.exe")]
    [InlineData("MakeItOffline.Avalonia.dll")]
    [InlineData("MakeItOffline.Avalonia.Cli")]
    [InlineData("")]
    [InlineData(null)]
    public void IsLegacyExecutable_TakesNoOtherProgramForIt(string? path)
    {
        AppUpdateService.IsLegacyExecutable(path).Should().BeFalse();
    }

    [Fact]
    public void CompleteRename_RunningUnderTheOldNameOnLinuxOrMac_NeverRemovesItself()
    {
        // The Linux and macOS program has no .exe: MakeItOffline.Avalonia must not be read as MakeItOffline
        var install = Directory.CreateDirectory(Path.Combine(_tempDir, "install-old-unix")).FullName;
        var old = Path.Combine(install, "MakeItOffline.Avalonia");
        File.WriteAllText(old, "old");
        File.WriteAllText(Path.Combine(install, "Jo3ba"), "new");

        StartupRegistrationService.CompleteRename(true, old, (_, _) => throw new InvalidOperationException("not called")).Should().BeFalse();
        StartupRegistrationService.CompleteRename(false, old, (_, _) => throw new InvalidOperationException("not called")).Should().BeFalse();

        File.Exists(old).Should().BeTrue();
    }

    [Fact]
    public void CompleteRename_WhileAnUpdateCanStillBeRolledBack_KeepsTheOldProgram()
    {
        // A rollback starts the old program again, so it stays until a start after the update
        var install = Directory.CreateDirectory(Path.Combine(_tempDir, "install-pending")).FullName;
        var jo3ba = Path.Combine(install, "Jo3ba");
        var old = Path.Combine(install, "MakeItOffline.Avalonia");
        File.WriteAllText(jo3ba, "new");
        File.WriteAllText(old, "old");

        StartupRegistrationService.CompleteRename(true, jo3ba, (_, _) => throw new InvalidOperationException("not called"), updatePending: true)
            .Should().BeFalse();
        File.Exists(old).Should().BeTrue();

        StartupRegistrationService.CompleteRename(true, jo3ba, (_, _) => true, updatePending: false).Should().BeTrue();
        File.Exists(old).Should().BeFalse();
        File.Exists(jo3ba).Should().BeTrue();
    }
}
