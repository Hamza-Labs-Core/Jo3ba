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
        text.Should().Contain("<string>com.makeitoffline.app</string>")
            .And.Contain("Make &amp; Offline.app")
            .And.Contain("<key>RunAtLoad</key>");

        StartupRegistrationService.ApplyMacLaunchAgent(dir, enable: false, exe).Should().BeTrue();
        File.Exists(file).Should().BeFalse();
    }
}
