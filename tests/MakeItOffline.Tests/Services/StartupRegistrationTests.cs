using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

    /// <summary>
    /// The login after an update by the updater, step by step, with a Linux autostart folder in a temporary folder:
    /// the session that the updater started moves the login entry and removes the old program once the update is
    /// done, so the next login starts Jo3ba, and that ordinary start renames the data folders.
    /// </summary>
    [Fact]
    public async Task LoginSequence_AfterAnUpdateByTheUpdater_TheNextLoginStartsJo3baWhichMovesTheData()
    {
        var install = Directory.CreateDirectory(Path.Combine(_tempDir, "login-install")).FullName;
        var autostart = Directory.CreateDirectory(Path.Combine(_tempDir, "login-autostart")).FullName;
        var jo3ba = Path.Combine(install, "Jo3ba");
        var old = Path.Combine(install, "MakeItOffline.Avalonia");
        File.WriteAllText(jo3ba, "new");
        File.WriteAllText(old, "old");
        var legacyEntry = Path.Combine(autostart, StartupRegistrationService.LegacyLinuxDesktopFileName);
        File.WriteAllText(legacyEntry, StartupRegistrationService.BuildLinuxDesktopEntry(old));

        // Data folders from before the rename
        var local = Directory.CreateDirectory(Path.Combine(_tempDir, "login-data", "Local")).FullName;
        var roaming = Directory.CreateDirectory(Path.Combine(_tempDir, "login-data", "Roaming")).FullName;
        var pairs = DataFolderRename.Pairs(local, roaming);
        Directory.CreateDirectory(Path.Combine(local, "Make-It-Offline"));
        File.WriteAllText(Path.Combine(local, "Make-It-Offline", "makeitoffline.db"), "library");
        Directory.CreateDirectory(Path.Combine(roaming, "Make-It-Offline"));
        File.WriteAllText(Path.Combine(roaming, "Make-It-Offline", "settings.json"), "{}");

        // The start by the updater keeps the data folders (the update can still be rolled back)
        DataFolderRename.Run(pairs, holdsLock: true, () => false, updatePending: true).Layout.Should().Be(DataFolderLayout.Old);

        // The updater still runs for two polls after the window is up, then ends having counted the update as done
        var updaterPolls = 0;
        var committed = false;
        var applied = new List<bool>();
        var done = await StartupRegistrationService.CompleteRenameAsync(
            startWithSystem: true,
            jo3ba,
            (enable, exe) =>
            {
                applied.Add(enable);
                return StartupRegistrationService.ApplyLinuxAutostart(autostart, enable, exe);
            },
            () => !committed,
            async token =>
            {
                File.Exists(old).Should().BeTrue("nothing changes while the update can still be rolled back");
                File.Exists(legacyEntry).Should().BeTrue();
                committed = await UpdateHealthWait(() => updaterPolls++ < 2);
                return committed;
            },
            (_, _) => Task.CompletedTask,
            File.Delete,
            StartupRegistrationService.RetryDelays);

        done.Should().BeTrue();
        applied.Should().Equal(true);
        File.Exists(old).Should().BeFalse("the old program is removed in the same session");
        File.Exists(legacyEntry).Should().BeFalse("the old login entry is removed in the same session");

        // The next login starts what the entry names: Jo3ba, an ordinary start
        var entry = File.ReadAllText(Path.Combine(autostart, StartupRegistrationService.LinuxDesktopFileName));
        var started = entry.Split('\n').Single(line => line.StartsWith("Exec=", StringComparison.Ordinal))["Exec=".Length..].Trim('"').Replace(@"\\", @"\");
        started.Should().Be(jo3ba);
        AppUpdateService.IsLegacyExecutable(started).Should().BeFalse();
        var login = DataFolderRename.Run(pairs, holdsLock: true, () => false, updatePending: false);
        login.Layout.Should().Be(DataFolderLayout.New);
        File.ReadAllText(Path.Combine(local, "Jo3ba", "makeitoffline.db")).Should().Be("library");
        File.ReadAllText(Path.Combine(roaming, "Jo3ba", "settings.json")).Should().Be("{}");
    }

    [Fact]
    public async Task LoginSequence_WhenTheUpdaterDoesNotFinish_ChangesNothingAndLeavesItToALaterStart()
    {
        var install = Directory.CreateDirectory(Path.Combine(_tempDir, "login-stuck")).FullName;
        var jo3ba = Path.Combine(install, "Jo3ba.exe");
        var old = Path.Combine(install, "MakeItOffline.Avalonia.exe");
        File.WriteAllText(jo3ba, "new");
        File.WriteAllText(old, "old");

        var done = await StartupRegistrationService.CompleteRenameAsync(
            true, jo3ba, (_, _) => throw new InvalidOperationException("not called"), () => true,
            _ => Task.FromResult(false), (_, _) => Task.CompletedTask, File.Delete, StartupRegistrationService.RetryDelays);

        done.Should().BeFalse();
        File.Exists(old).Should().BeTrue();
    }

    [Fact]
    public async Task LoginSequence_WhileTheOldProgramIsStillInUse_TriesAgainInTheSameSession()
    {
        // On Windows the old program can be in use for a moment after the update; the entry is written first
        var install = Directory.CreateDirectory(Path.Combine(_tempDir, "login-busy")).FullName;
        var jo3ba = Path.Combine(install, "Jo3ba.exe");
        var old = Path.Combine(install, "MakeItOffline.Avalonia.exe");
        File.WriteAllText(jo3ba, "new");
        File.WriteAllText(old, "old");
        var deletes = 0;
        var waits = new List<TimeSpan>();
        var entries = new List<string>();

        var done = await StartupRegistrationService.CompleteRenameAsync(
            true, jo3ba,
            (_, exe) => { entries.Add(exe); return true; },
            () => false,
            _ => throw new InvalidOperationException("not a start by the updater"),
            (delay, _) => { waits.Add(delay); return Task.CompletedTask; },
            path =>
            {
                if (++deletes < 3)
                    throw new IOException("The process cannot access the file because it is being used by another process.");
                File.Delete(path);
            },
            StartupRegistrationService.RetryDelays);

        done.Should().BeTrue();
        File.Exists(old).Should().BeFalse();
        waits.Should().Equal(StartupRegistrationService.RetryDelays.Take(2));
        entries.Should().OnlyContain(exe => exe == jo3ba);
    }

    [Fact]
    public async Task LoginSequence_WhenTheOldProgramStaysInUse_GivesUpAfterTheLastTryAndKeepsIt()
    {
        var install = Directory.CreateDirectory(Path.Combine(_tempDir, "login-locked")).FullName;
        var jo3ba = Path.Combine(install, "Jo3ba.exe");
        var old = Path.Combine(install, "MakeItOffline.Avalonia.exe");
        File.WriteAllText(jo3ba, "new");
        File.WriteAllText(old, "old");
        var waits = 0;

        var done = await StartupRegistrationService.CompleteRenameAsync(
            true, jo3ba, (_, _) => true, () => false, _ => Task.FromResult(true),
            (_, _) => { waits++; return Task.CompletedTask; },
            _ => throw new UnauthorizedAccessException("in use"),
            StartupRegistrationService.RetryDelays);

        done.Should().BeFalse();
        waits.Should().Be(StartupRegistrationService.RetryDelays.Length);
        File.Exists(old).Should().BeTrue("the next start tries again");
    }

    [Fact]
    public async Task UpdateHealth_WaitUntilCommitted_WaitsForTheUpdaterAndGivesUpAtTheTimeLimit()
    {
        UpdateHealth.ResetForTests();
        var polls = 0;
        (await UpdateHealth.WaitUntilCommittedAsync(() => polls++ < 3, (_, _) => Task.CompletedTask,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10))).Should().BeTrue();
        polls.Should().Be(4);
        UpdateHealth.ResetForTests();

        (await UpdateHealth.WaitUntilCommittedAsync(() => true, (_, _) => Task.CompletedTask,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5))).Should().BeFalse();
        UpdateHealth.IsCommitted.Should().BeFalse();
    }

    private static async Task<bool> UpdateHealthWait(Func<bool> updaterRunning)
    {
        UpdateHealth.ResetForTests();
        try
        {
            return await UpdateHealth.WaitUntilCommittedAsync(updaterRunning, (_, _) => Task.CompletedTask,
                TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), CancellationToken.None);
        }
        finally
        {
            UpdateHealth.ResetForTests();
        }
    }
}
