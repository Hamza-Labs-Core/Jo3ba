using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// Add Download's choices for one download: a format and subtitles picked from the lists yt-dlp gives (DL29), and the
/// Temporary folder (LI25).
/// </summary>
[Collection(AppCollection.Name)]
public sealed class AddDownloadChoiceTests(AppFixture app)
{
    [Fact]
    public async Task PickedFormatAndSubtitles_ShouldReachYtDlp()
    {
        await app.RunAsync("click", "Add Download");
        await app.RunAsync("fill", "textbox:URL=https://www.youtube.com/watch?v=formats0001");
        await app.RunAsync("click", "button:List available formats");
        await app.RunAsync("wait", "combobox:Format for this download", "--timeout", "30");
        (await app.RunAsync("text")).Should().Contain("Found 3 formats and 2 subtitle languages");

        await app.RunAsync("set", "combobox:Format for this download", "1920x1080");
        await app.RunAsync("check", "checkbox:Subtitles: English");
        await app.RunAsync("check", "checkbox:Subtitles: French");
        await app.RunAsync("click", "button:Download");

        static bool IsDownload(string line) => line.Contains("formats0001") && line.Contains("--sub-langs");
        await AppFixture.EventuallyAsync(async () => (await app.ReadYtDlpLogAsync()).Any(IsDownload),
            "the download starts with the picked choices", seconds: 60);
        var run = (await app.ReadYtDlpLogAsync()).Last(IsDownload);
        run.Should().Contain("137+bestaudio/137").And.Contain("en,fr").And.Contain("--write-auto-subs");
    }

    [Fact]
    public async Task ChangedUrl_ShouldClearTheLists()
    {
        await app.RunAsync("click", "Add Download");
        await app.RunAsync("fill", "textbox:URL=https://www.youtube.com/watch?v=formats0003");
        await app.RunAsync("click", "button:List available formats");
        await app.RunAsync("wait", "combobox:Format for this download", "--timeout", "30");

        await app.RunAsync("fill", "textbox:URL=https://www.youtube.com/watch?v=formats0004");
        await app.RunAsync("wait", "combobox:Format for this download", "--gone");
        await app.RunAsync("click", "button:Cancel");
    }

    [Fact]
    public async Task TemporaryDownload_ShouldGoIntoTheTemporaryFolder()
    {
        await app.RunAsync("click", "Add Download");
        await app.RunAsync("fill", "textbox:URL=https://www.youtube.com/watch?v=temporary01");
        await app.RunAsync("check", "checkbox:Temporary download");
        await app.RunAsync("click", "button:Download");

        await AppFixture.EventuallyAsync(async () =>
        {
            await using var context = app.OpenDatabase();
            return await context.Videos.AnyAsync(v => v.Url.Contains("temporary01") && v.IsTemporary &&
                                                      v.FilePath != null && v.FilePath.Contains("Temporary Videos"));
        }, "the video is downloaded into the Temporary folder and marked temporary", seconds: 60);

        await app.RunAsync("open", "library");
        await app.RunAsync("click", "Refresh library");
        await app.RunAsync("click", "button:Temporary view");
        await app.RunAsync("wait", "#VideoListBox", "--value", "temporary01");
        await app.RunAsync("click", "button:All videos view");
    }
}
