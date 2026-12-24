using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Cli.Tests;

[Collection(AppCollection.Name)]
public sealed class SavedOptionFileTests(AppFixture app)
{
    private static Task WaitForExportAsync(string path) =>
        AppFixture.EventuallyAsync(() =>
        {
            try
            {
                // A click can return before the asynchronous writer has closed the file.
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
                return Task.FromResult(file.Length > 0);
            }
            catch (IOException)
            {
                return Task.FromResult(false);
            }
        }, $"the export to {Path.GetFileName(path)} finished");

    [Fact]
    public async Task ExportProfile_IncludesOnlyTheChosenRow()
    {
        var path = Path.Combine(app.Root, "one-profile.json");
        await app.RunAsync("home");
        await app.RunAsync("open", "settings", "Quality & formats");
        await app.RunAsync("wait", "#ProfilesList >> row:720p");
        await app.RunAsync("pick", path);
        await app.RunAsync("click", "#ProfilesList >> row:720p >> button:Export this profile");
        await WaitForExportAsync(path);
        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path));
        json.RootElement.GetProperty("profiles").EnumerateArray().Single().GetProperty("name").GetString().Should().Be("720p");
        await app.RunAsync("home");
    }

    [Fact]
    public async Task ConvertDialog_ExportsAndRestoresOneSavedSet()
    {
        var path = Path.Combine(app.Root, "conversion.json");
        await app.RunAsync("home");
        // Another test can have left a filter or sort order that puts the video out of sight
        await app.RunAsync("set", "Show", "All Videos");
        await app.RunAsync("type", "Search videos...", "A seeded video 02");
        await app.RunAsync("wait", "#VideoListBox >> row:A seeded video 02");
        // The search has run once the others are gone; until then it can still rebuild the list
        await app.RunAsync("wait", "#VideoListBox >> row:A seeded video 01", "--gone");
        await app.RunAsync("menu", "#VideoListBox >> row:A seeded video 02", "Convert format…");
        try
        {
            await app.RunAsync("type", "Name for these options", "Portable H264");
            await app.RunAsync("set", "expander:More options", "on");
            await app.RunAsync("set", "checkbox:Rename the thumbnail with the file", "on");
            await app.RunAsync("click", "button:Save options");
            await app.RunAsync("wait", "button:Export saved FFmpeg options");
            await app.RunAsync("pick", path);
            await app.RunAsync("click", "button:Export saved FFmpeg options");
            await WaitForExportAsync(path);
            await app.RunAsync("click", "button:Delete saved options");
            await app.RunAsync("wait", "button:Delete saved options", "--gone");
            await app.RunAsync("pick", path);
            await app.RunAsync("click", "button:Import FFmpeg options");
            await app.RunAsync("wait", "button:Delete saved options");
            app.ReadSettings().FFmpegOptionSets.Should().ContainSingle(s => s.Name == "Portable H264" && s.RenameThumbnail);
            await app.RunAsync("click", "button:Delete saved options");
            await app.RunAsync("wait", "button:Delete saved options", "--gone");
        }
        finally
        {
            await app.RunAsync("click", "button:Close convert dialog");
            await app.RunAsync("type", "Search videos...", "");
        }
    }

    [Fact]
    public async Task Downloads_ImportsWhatTheCustomDownloadNeeds()
    {
        var path = Path.Combine(app.Root, "custom-with-profile.json");
        var profile = new DownloadProfile { Name = "Portable lectures", Format = "mkv", CustomArguments = "--no-mtime --proxy http://example.com" };
        await File.WriteAllTextAsync(path, SavedOptionFiles.Export(
            new CustomDownload { Name = "Portable lessons", ProfileId = 1 }, profile.Name, null, profile));
        await app.RunAsync("home");
        await app.RunAsync("open", "settings", "Downloads");
        await app.RunAsync("pick", path);
        await app.RunAsync("click", "button:Import a custom download");
        await app.RunAsync("wait", "Custom download name");
        var text = await app.RunAsync("text");
        text.Should().Contain("“Portable lectures” was added").And.Contain("--proxy");
        await app.RunAsync("click", "button:Remove this custom download");
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        await app.RunAsync("open", "settings", "Quality & formats");
        await app.RunAsync("wait", "#ProfilesList >> row:Portable lectures");
        await app.RunAsync("click", "#ProfilesList >> row:Portable lectures >> button:Delete Portable lectures");
        await app.RunAsync("wait", "#ProfilesList >> row:Portable lectures", "--gone");
        await app.RunAsync("home");
    }

    [Fact]
    public async Task Downloads_ImportsTheCustomDownloadAsANewSet()
    {
        var path = Path.Combine(app.Root, "custom.json");
        await app.RunAsync("home");
        await app.RunAsync("open", "settings", "Downloads");
        await app.RunAsync("click", "button:Add a custom download");
        await app.RunAsync("set", "Only videos with subtitles", "on");
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        var before = app.ReadSettings().CustomDownloads.Single();
        await app.RunAsync("pick", path);
        await app.RunAsync("click", "button:Export this custom download");
        await WaitForExportAsync(path);
        await app.RunAsync("click", "button:Remove this custom download");
        await app.RunAsync("wait", "Custom download name", "--gone");
        await app.RunAsync("pick", path);
        await app.RunAsync("click", "button:Import a custom download");
        await app.RunAsync("wait", "Custom download name");
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        var after = app.ReadSettings().CustomDownloads.Single();
        after.Id.Should().NotBe(before.Id);
        after.Name.Should().Be(before.Name);
        after.OnlyWithSubtitles.Should().BeTrue();
        await app.RunAsync("click", "button:Remove this custom download");
        await app.RunAsync("vm", "run", "MainWindow.SaveSettings");
        await app.RunAsync("home");
    }
}
