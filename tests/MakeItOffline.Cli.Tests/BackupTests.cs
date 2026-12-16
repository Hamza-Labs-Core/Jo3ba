using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// The Backups part of Settings: the mode, Back up now, the backups folder, and restoring a backup.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class BackupTests(AppFixture app) : IAsyncLifetime
{
    private string BackupsFolder => Path.Combine(app.Root, "Local", "Jo3ba", "backups");

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.RunAsync("open", "settings", "Library");
    }

    public async Task DisposeAsync()
    {
        await app.RunAsync("home");
    }

    [Fact]
    public async Task BackupMode_ShouldSurviveSave()
    {
        await app.RunAsync("set", "Backup mode", "Daily");
        await app.RunAsync("wait", "Backups to keep");
        await app.RunAsync("set", "Backups to keep", "7");

        // Settings save by themselves a moment after a change
        await AppFixture.EventuallyAsync(
            () => Task.FromResult(app.ReadSettings().Backup is { Mode: BackupMode.Daily, KeepCount: 7 }),
            "the daily mode and the number to keep are saved");

        await app.RunAsync("set", "Backup mode", "Keep one");
        await app.RunAsync("wait", "Backups to keep", "--gone");
        await AppFixture.EventuallyAsync(
            () => Task.FromResult(app.ReadSettings().Backup.Mode == BackupMode.KeepOne), "keep one is saved");
    }

    [Fact]
    public async Task BackUpNow_ShouldWriteACheckedCopyAndSayWhere()
    {
        var before = Directory.Exists(BackupsFolder) ? Directory.GetFiles(BackupsFolder, "*-manual*.db").Length : 0;

        await app.RunAsync("click", "button:Back up now");

        await AppFixture.EventuallyAsync(
            () => Task.FromResult(Directory.Exists(BackupsFolder) && Directory.GetFiles(BackupsFolder, "*-manual*.db").Length > before),
            "a backup is written");
        await app.RunAsync("wait", "button:Copy result");
        (await app.RunAsync("text")).Should().Contain("Backed up the library to jo3ba-").And.Contain("Last backup:");
    }

    [Fact]
    public async Task OpenBackupsFolder_ShouldOpenIt()
    {
        await app.RunAsync("click", "button:Open backups folder");

        (await app.RunAsync("opened")).Should().Be(BackupsFolder);
    }

    [Fact]
    public async Task RestoreDialog_ShouldListTheBackupsAndCheckThem()
    {
        await app.RunAsync("click", "button:Back up now");
        await app.RunAsync("wait", "button:Copy result");

        await app.RunAsync("click", "button:Restore from backup…");
        await app.RunAsync("wait", "button:Choose a file…");
        (await app.RowsAsync("#BackupList")).Should().NotBeEmpty();
        (await app.RunAsync("get", "button:Restore…", "enabled")).Should().Be("no", "nothing is checked yet");

        await app.RunAsync("click", "#BackupList >> row:1");
        await app.RunAsync("wait", "button:Restore…", "--enabled");
        (await app.RunAsync("text")).Should().Contain("is sound").And.Contain("channels");

        // A file that is not a database is refused
        var broken = Path.Combine(app.Root, "broken.db");
        await File.WriteAllTextAsync(broken, "not a database");
        await app.RunAsync("pick", broken);
        await app.RunAsync("click", "button:Choose a file…");
        await AppFixture.EventuallyAsync(
            async () => (await app.RunAsync("text")).Contains("broken.db cannot be restored"), "the broken file is refused");
        (await app.RunAsync("get", "button:Restore…", "enabled")).Should().Be("no");

        await app.RunAsync("click", "button:Close");
        await app.RunAsync("wait", "button:Choose a file…", "--gone");
        File.Exists(Path.Combine(BackupsFolder, "pending-restore.db")).Should().BeFalse("nothing was restored");
    }

    [Fact]
    public async Task Restore_ShouldBringBackTheBackupAfterARestartAndKeepTheReplacedLibrary()
    {
        await using var other = await app.StartOtherAsync();
        await other.RunAsync("open", "settings", "Library");
        await other.RunAsync("click", "button:Back up now");
        await other.RunAsync("wait", "button:Copy result");

        // A channel added after the backup
        await using (var context = other.OpenDatabase())
        {
            context.Channels.Add(new Channel
            {
                Url = "https://www.youtube.com/@after-the-backup",
                Name = "After the backup",
                CreatedAt = DateTime.UtcNow,
                LastChecked = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        // The test must not hold the file open, or the restore could not replace it
        SqliteConnection.ClearAllPools();

        await other.RunAsync("click", "button:Restore from backup…");
        await other.RunAsync("wait", "button:Choose a file…");
        await other.RunAsync("click", "#BackupList >> row:1");
        await other.RunAsync("wait", "button:Restore…", "--enabled");
        await other.RunAsync("click", "button:Restore…");
        (await other.RunAsync("text")).Should().Contain("The current library is backed up first").And.Contain("restarts");

        // The app closes to restart; in tests the new instance is not started for it
        await other.TryRunAsync("click", "button:Restore and restart");
        await AppFixture.EventuallyAsync(async () => (await other.TryRunAsync("status")).Code != 0, "the app closes to restart");

        (await other.RunAsync("start", "--headless")).Should().Contain("Started");
        await AppFixture.EventuallyAsync(
            async () => (await other.RunAsync("text")).Contains("Library Restored"), "the restore is reported");

        await using (var context = other.OpenDatabase())
        {
            (await context.Channels.AnyAsync(c => c.Name == "After the backup")).Should().BeFalse("the backup is from before it");
        }

        SqliteConnection.ClearAllPools();

        var backups = Directory.GetFiles(Path.Combine(other.Root, "Local", "Jo3ba", "backups"));
        backups.Should().Contain(f => f.EndsWith("-before-restore.db"), "the replaced library is kept");
        backups.Should().NotContain(f => f.EndsWith("pending-restore.db"));
    }
}
