using FluentAssertions;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// A video's timestamps (Timestamps… in its menu) and the Video clips view, in the running app. Cutting itself needs
/// a real FFmpeg and is checked in the unit tests.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class ClipTests(AppFixture app) : IAsyncLifetime
{
    private const string List = "#VideoListBox";

    public async Task InitializeAsync()
    {
        await app.RunAsync("home");
        await app.DismissNoticesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<int> SeedAsync(string title, string? description = null, int? clipOf = null)
    {
        await using var context = app.OpenDatabase();
        var video = new Video
        {
            Url = $"https://www.youtube.com/watch?v={Guid.NewGuid():N}",
            Title = title,
            Description = description,
            Duration = TimeSpan.FromMinutes(5),
            Status = DownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow,
            ClipOfVideoId = clipOf
        };
        context.Videos.Add(video);
        await context.SaveChangesAsync();
        return video.Id;
    }

    private async Task ForgetAsync(params int[] ids)
    {
        await using var context = app.OpenDatabase();
        await context.Videos.Where(v => ids.Contains(v.Id)).ExecuteDeleteAsync();
    }

    private async Task<IReadOnlyList<VideoTimestamp>> SavedAsync(int id)
    {
        await using var context = app.OpenDatabase();
        var video = await context.Videos.AsNoTracking().SingleAsync(v => v.Id == id);
        return VideoTimestamps.Deserialize(video.Timestamps);
    }

    private async Task ShowOnlyAsync(string search)
    {
        await app.RunAsync("open", "library");
        await app.RunAsync("vm", "run", "Library.ClearChannelFilter");
        await app.RunAsync("set", "Show", "All Videos");
        await app.RunAsync("click", "Refresh library");
        await app.RunAsync("type", "Search videos...", search);
        await AppFixture.EventuallyAsync(
            async () => (await app.RowsAsync(List)).FirstOrDefault()?.Contains(search) == true,
            $"the video \"{search}\" is shown");
    }

    [Fact]
    public async Task Timestamps_ShouldBeReadFromTheDescription_AndSavedWithTheVideo()
    {
        const string title = "Timestamps tour talk";
        var id = await SeedAsync(title, "Chapters:\n0:00 Opening\n2:30 Closing words");
        try
        {
            await ShowOnlyAsync(title);

            // Saved as they were read: the description's two timestamps
            await app.RunAsync("menu", $"{List} >> row:1", "Timestamps…");
            await app.RunAsync("wait", "button:Save timestamps");
            await app.RunAsync("click", "button:Save timestamps");
            await AppFixture.EventuallyAsync(async () => (await SavedAsync(id)).Select(t => t.Title)
                .SequenceEqual(["Opening", "Closing words"]), "the description's timestamps are saved with the video");

            // Edited and saved again
            await app.RunAsync("menu", $"{List} >> row:1", "Timestamps…");
            await app.RunAsync("wait", "button:Save timestamps");
            await app.RunAsync("type", "textbox:Timestamps", "0:10 Start");
            await app.RunAsync("click", "button:Save timestamps");
            await AppFixture.EventuallyAsync(async () => await SavedAsync(id) is [{ Title: "Start" } stamp] && stamp.Start == TimeSpan.FromSeconds(10),
                "the edited timestamps are saved with the video");
        }
        finally
        {
            await app.TryRunAsync("click", "button:Close timestamps");
            await app.RunAsync("clear", "Search videos...");
            await ForgetAsync(id);
            await app.RunAsync("click", "Refresh library");
        }
    }

    [Fact]
    public async Task VideoClipsView_ShouldShowOnlyClips()
    {
        var source = await SeedAsync("Clip view source");
        var clip = await SeedAsync("Clip view piece", clipOf: source);
        try
        {
            await app.RunAsync("open", "library");
            await app.RunAsync("vm", "run", "Library.ClearChannelFilter");
            await app.RunAsync("clear", "Search videos...");
            await app.RunAsync("click", "Refresh library");
            await app.RunAsync("click", "button:Video clips view");
            await AppFixture.EventuallyAsync(async () =>
            {
                var rows = await app.RowsAsync(List);
                return rows.Length == 1 && rows[0].Contains("Clip view piece");
            }, "the Video clips view shows the clip and not its video");
        }
        finally
        {
            await app.RunAsync("click", "button:All videos view");
            await ForgetAsync(source, clip);
            await app.RunAsync("click", "Refresh library");
        }
    }
}
