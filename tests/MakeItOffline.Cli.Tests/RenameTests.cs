using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Renaming a channel from Subscriptions and a video (with its file) from the Library, in the running app.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class RenameTests(AppFixture app) : IAsyncLifetime
{
    private const string List = "#VideoListBox";

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.DismissNoticesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task ChannelRename_ShouldShowTheNewNameAndKeepTheNameOnTheSite()
    {
        const string name = "Rename tour channel";
        await using (var context = app.OpenDatabase())
        {
            context.Channels.Add(new Channel
            {
                Url = $"https://www.youtube.com/@{Guid.NewGuid():N}",
                Name = name,
                IsSubscribed = true,
                LastChecked = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        try
        {
            await app.RunAsync("open", "subscriptions");
            await app.RunAsync("click", "tab:Channels");
            await app.RunAsync("set", "Toggle List/Grid view", "off");
            await app.RunAsync("vm", "run", "Subscriptions.Refresh");
            await app.RunAsync("wait", $"row:{name}", "--timeout", "30");

            await app.RunAsync("menu", $"row:{name} >> More actions for {name}", "Rename…");
            await app.RunAsync("type", "New name", "My renamed channel");
            await app.RunAsync("click", "#RenameOverlay >> button:Rename");
            await app.RunAsync("wait", "row:My renamed channel", "--timeout", "30");

            await using (var context = app.OpenDatabase())
            {
                var channel = await context.Channels.AsNoTracking().SingleAsync(c => c.Name == name);
                channel.CustomName.Should().Be("My renamed channel");
            }

            // The Library's sidebar shows the new name too
            await app.RunAsync("open", "library");
            await app.RunAsync("wait", "item:My renamed channel", "--timeout", "30");

            // An empty name gives back the name on the site
            await app.RunAsync("menu", "item:My renamed channel", "Rename…");
            (await app.RunAsync("text", "#RenameOverlay")).Should().Contain($"Name on the site: {name}");
            await app.RunAsync("clear", "New name");
            await app.RunAsync("click", "#RenameOverlay >> button:Rename");
            await app.RunAsync("wait", $"item:{name}", "--timeout", "30");
        }
        finally
        {
            await app.ForgetChannelAsync(name);
            await app.RunAsync("open", "library");
            await app.RunAsync("click", "Refresh library");
        }
    }

    [Fact]
    public async Task VideoRename_ShouldRenameTheFile_AndNeverReplaceAnother()
    {
        const string channel = "Rename file";
        var (file, _) = await app.SeedMisplacedVideoAsync(channel);
        var folder = Path.GetDirectoryName(file)!;
        var taken = Path.Combine(folder, "Taken name.mp4");
        await File.WriteAllTextAsync(taken, "another video");

        try
        {
            await app.RunAsync("open", "library");
            await app.RunAsync("vm", "run", "Library.ClearChannelFilter");
            await app.RunAsync("set", "Show", "All Videos");
            await app.RunAsync("click", "Refresh library");
            await app.RunAsync("type", "Search videos...", $"{channel} talk");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)).FirstOrDefault()?.Contains($"{channel} talk") == true,
                "the seeded video is shown");

            // A name that is taken is refused, and nothing changes
            await app.RunAsync("menu", $"{List} >> row:1", "Rename…");
            await app.RunAsync("type", "New name", "Taken name");
            await app.RunAsync("click", "checkbox:Also rename the file on disk");
            await app.RunAsync("click", "#RenameOverlay >> button:Rename");
            await AppFixture.EventuallyAsync(
                async () => (await app.RunAsync("text", "#RenameOverlay")).Contains("already there"),
                "the dialog says the name is taken");
            File.Exists(file).Should().BeTrue();
            (await File.ReadAllTextAsync(taken)).Should().Be("another video");

            // Another name renames the title and the file
            await app.RunAsync("type", "New name", "Zebra renamed talk");
            await app.RunAsync("click", "#RenameOverlay >> button:Rename");
            var renamed = Path.Combine(folder, "Zebra renamed talk.mp4");
            await AppFixture.EventuallyAsync(async () =>
            {
                await using var context = app.OpenDatabase();
                var video = await context.Videos.AsNoTracking().SingleAsync(v => v.Url.Contains("watch") && v.Channel!.Name == channel);
                return video.Title == "Zebra renamed talk" && video.FilePath == renamed && video.OriginalTitle == $"{channel} talk";
            }, "the video and its file are renamed");
            File.Exists(renamed).Should().BeTrue();
            File.Exists(file).Should().BeFalse();

            // Search finds the new title
            await app.RunAsync("type", "Search videos...", "zebra");
            await AppFixture.EventuallyAsync(
                async () => (await app.RowsAsync(List)).FirstOrDefault()?.Contains("Zebra renamed talk") == true,
                "search finds the new title");
        }
        finally
        {
            await app.RunAsync("clear", "Search videos...");
            await app.ForgetChannelAsync(channel);
            foreach (var path in Directory.GetFiles(folder))
                File.Delete(path);
            await app.RunAsync("click", "Refresh library");
        }
    }
}
