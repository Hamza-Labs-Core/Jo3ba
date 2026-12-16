using System.Text.Json;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Settings → Data Management: Export Data writes one file with channel folders and extra addresses (never site
/// logins), and Import Data brings it back, after a backup.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class DataTransferTests(AppFixture app) : IAsyncLifetime
{
    private string BackupsFolder => Path.Combine(app.Root, "Local", "Jo3ba", "backups");

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.RunAsync("open", "settings", "Library");
    }

    public async Task DisposeAsync()
    {
        await using (var context = app.OpenDatabase())
        {
            await context.SiteCredentials.ExecuteDeleteAsync();
        }

        await app.RunAsync("home");
    }

    [Fact]
    public async Task ExportData_ShouldKeepChannelFoldersAndExtraAddresses_AndNoLogins()
    {
        var folder = Path.Combine(app.Downloads, "Export channel");
        await using (var context = app.OpenDatabase())
        {
            context.Channels.Add(new Channel
            {
                Url = "https://www.youtube.com/@exportchannel",
                Name = "Export channel",
                DownloadFolder = folder,
                ExtraUrls = "https://www.youtube.com/channel/UCexportchannel00000001",
                CreatedAt = DateTime.UtcNow,
                LastChecked = DateTime.UtcNow
            });
            context.SiteCredentials.Add(new SiteCredential
            {
                SiteDomain = "export-secret.example",
                Username = "export-user",
                EncryptedPassword = "aesgcm:not-a-real-value"
            });
            await context.SaveChangesAsync();
        }

        try
        {
            var file = Path.Combine(app.Root, "exports", "library.json");
            await app.RunAsync("pick", file);
            await app.RunAsync("click", "button:Export Data");
            await app.RunAsync("wait", "button:Copy export result");
            (await app.RunAsync("text")).Should().Contain("Exported").And.Contain(file);

            var text = await File.ReadAllTextAsync(file);
            text.Should().NotContain("export-secret.example").And.NotContain("export-user", "site logins are never exported");
            var export = JsonSerializer.Deserialize<LibraryExport>(text)!;
            export.Metadata.Version.Should().Be("2.0");
            var channel = export.Channels.Single(c => c.Name == "Export channel");
            channel.DownloadFolder.Should().Be(folder);
            channel.ExtraUrls.Should().Contain("UCexportchannel00000001");
            export.ScheduledDownloads.Should().Contain(s => s.Name == AppFixture.SeededSchedule);
        }
        finally
        {
            await app.ForgetChannelAsync("Export channel");
        }
    }

    [Fact]
    public async Task ImportData_ShouldBackUpFirst_AndBringBackAChannelWithItsFolder()
    {
        var folder = Path.Combine(app.Downloads, "Imported channel");
        var export = new LibraryExport
        {
            Metadata = new ExportMetadata { Version = "2.0", ExportedAt = DateTime.UtcNow, ApplicationVersion = "test", ChannelCount = 2 },
            Channels =
            [
                new ExportChannel
                {
                    Url = "https://www.youtube.com/@importedchannel", Name = "Imported channel", DownloadFolder = folder,
                    ExtraUrls = "https://www.youtube.com/channel/UCimportedchannel000001", IsSubscribed = true, CreatedAt = DateTime.UtcNow
                },
                // Known by its address: skipped, not added twice
                new ExportChannel { Url = "https://www.youtube.com/@seeded", Name = "Seeded channel again", CreatedAt = DateTime.UtcNow }
            ]
        };
        var file = Path.Combine(app.Root, "imports", "library.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(export));
        var backupsBefore = Directory.Exists(BackupsFolder) ? Directory.GetFiles(BackupsFolder, "*-manual*.db").Length : 0;

        try
        {
            await app.RunAsync("click", "button:Import Data…");
            await app.RunAsync("wait", "button:Choose export file…");
            (await app.RunAsync("get", "button:Import", "enabled")).Should().Be("no", "no file is chosen yet");

            await app.RunAsync("pick", file);
            await app.RunAsync("click", "button:Choose export file…");
            await app.RunAsync("wait", "button:Import", "--enabled");
            (await app.RunAsync("text")).Should().Contain("2 channels").And.Contain("by version test");
            await app.RunAsync("set", "Import strategy", "Skip existing");

            await app.RunAsync("click", "button:Import");
            await app.RunAsync("wait", "button:Copy import result", "--timeout", "60");
            (await app.RunAsync("text")).Should().Contain("Channels: 1 new");
            await app.RunAsync("click", "button:Close");
            await app.RunAsync("wait", "button:Choose export file…", "--gone");

            Directory.GetFiles(BackupsFolder, "*-manual*.db").Length.Should().BeGreaterThan(backupsBefore, "the library is backed up first");
            await using (var context = app.OpenDatabase())
            {
                var channel = await context.Channels.SingleAsync(c => c.Url == "https://www.youtube.com/@importedchannel");
                channel.DownloadFolder.Should().Be(folder);
                (await context.Channels.CountAsync(c => c.Url == "https://www.youtube.com/@seeded")).Should().Be(1);
                (await context.Channels.AnyAsync(c => c.Name == "Seeded channel again")).Should().BeFalse();
            }

            await app.RunAsync("home");
            await app.RunAsync("open", "subscriptions");
            await app.RunAsync("click", "tab:Channels");
            await app.RunAsync("wait", "row:Imported channel", "--timeout", "30");
        }
        finally
        {
            await app.ForgetChannelAsync("Imported channel");
        }
    }
}
