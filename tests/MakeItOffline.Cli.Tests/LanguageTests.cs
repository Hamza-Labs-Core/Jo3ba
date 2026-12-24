using System.Text.RegularExpressions;
using FluentAssertions;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.EntityFrameworkCore;

namespace MakeItOffline.Cli.Tests;

/// <summary>
/// The interface language changed in the running app: every main page then reads as it does after a restart.
/// </summary>
[Collection(AppCollection.Name)]
public sealed partial class LanguageTests(AppFixture app)
{
    private static readonly string[] Pages =
    [
        "library", "queue", "tab Channels", "tab Playlists", "tab Schedules", "tab Rules", "settings General", "settings Downloads", "settings Quality",
        "settings Subtitles", "settings Subscriptions", "settings Network", "settings Library", "settings Tools", "settings Advanced"
    ];

    [Fact]
    public async Task ChangingTheLanguage_ShouldReadLikeARestart()
    {
        // Without the check at the start, which adds videos while the pages are read
        await using var other = await app.StartOtherAsync(settings => settings.SubscriptionBackgroundChecks = false, copyLibrary: true, changeLibrary: KeepShortListsAsync);
        // Visited once in English, so that every page has been made before the first change
        var english = await ReadPagesAsync(other, "en");
        var from = "en";
        foreach (var to in new[] { "de", "ar", "en" })
        {
            await ChooseLanguageAsync(other, from, to);
            from = to;
            var changed = await ReadPagesAsync(other, to);

            await other.RunAsync("stop");
            await other.StartAsync();
            var restarted = await ReadPagesAsync(other, to);

            var different = Pages.SelectMany(page =>
                changed[page].Except(restarted[page]).Select(line => $"{to}, {page}, before the restart: {line}")
                    .Concat(restarted[page].Except(changed[page]).Select(line => $"{to}, {page}, after the restart: {line}"))).ToList();
            Assert.True(different.Count == 0, string.Join('\n', different));
            changed["settings General"].Except(english["settings General"]).Any().Should().Be(to != "en", $"the page is in {to}");
        }
    }

    /// <summary>
    /// A list that scrolls only makes the rows around what it shows, and how many depends on what it showed before. Other tests
    /// may have added many videos and downloads.
    /// </summary>
    private static async Task KeepShortListsAsync(MakeItOfflineDbContext library)
    {
        // Few enough to be seen without scrolling
        var videos = await library.Videos.OrderBy(v => v.Id).Select(v => v.Id).Skip(AppFixture.SeededDownloads - 1).Take(2).ToListAsync();
        await library.DownloadQueue.Where(d => d.VideoId == null || !videos.Contains(d.VideoId.Value)).ExecuteDeleteAsync();
        await library.DownloadHistories.Where(d => !videos.Contains(d.VideoId)).ExecuteDeleteAsync();
        await library.Videos.Where(v => !videos.Contains(v.Id)).ExecuteDeleteAsync();
        (await library.Videos.CountAsync()).Should().Be(2, "one downloaded and one that is not");
    }

    private static async Task ChooseLanguageAsync(AppFixture.OtherApp other, string from, string to)
    {
        await other.RunAsync("open", "settings", "General");
        var label = LocalizationService.LoadCatalog(from)["General.Language"];
        var choice = to switch { "de" => "Deutsch", "ar" => "العربية", _ => "English" };
        await other.RunAsync("set", $"combobox:{label}", choice);
        await other.RunAsync("vm", "run", "MainWindow.SaveSettings");
    }

    private static async Task<Dictionary<string, List<string>>> ReadPagesAsync(AppFixture.OtherApp other, string language)
    {
        var catalog = LocalizationService.LoadCatalog(language);
        var texts = new Dictionary<string, List<string>>();
        foreach (var page in Pages)
        {
            if (page.Split(' ') is ["tab", var tab])
            {
                await other.RunAsync("open", "subscriptions");
                await other.RunAsync("click", $"tab:{catalog["Subscriptions." + tab]}");
            }
            else
            {
                await other.RunAsync(["open", .. page.Split(' ')]);
            }

            // What the page says, and the names, tooltips and values of its controls
            var controls = Lines(await other.RunAsync("tree"));
            var lines = Lines(await other.RunAsync("text")).Concat(controls).ToList();
            // A drop-down shows one of its choices; the others are read too. Once is enough: it takes the longest.
            foreach (var dropDown in language != "de" ? [] : controls.Select(line => DropDown().Match(line)).Where(match => match.Success))
                lines.AddRange(Lines((await other.TryRunAsync("options", dropDown.Groups[1].Value)).Output));
            // A tab that keeps the width of the old language cuts its new name off
            foreach (var found in controls.Select(line => Tab().Match(line)).Where(match => match.Success))
                lines.Add($"{found.Groups[2].Value} is {Width(await other.RunAsync("get", found.Groups[1].Value, "bounds"))} wide");
            // Which of the two it says depends on what was changed since the start
            lines.RemoveAll(line => line == catalog["Settings.AllChangesSaved"] || line == catalog["Settings.ChangesAreSavedAutomatically"]);
            texts[page] = lines.Select(line => Changing().Replace(line, "0")).ToList();
        }

        return texts;
    }

    [GeneratedRegex(@"^(e\d+)\s+combobox\b")]
    private static partial Regex DropDown();

    [GeneratedRegex(@"^(e\d+)\s+tab\s+(.*)$")]
    private static partial Regex Tab();

    /// <summary>From "left top right bottom", in letters, because the digits of a page are not compared.</summary>
    private static string Width(string bounds)
    {
        var sides = bounds.Trim().Split(' ').Select(int.Parse).ToArray();
        return string.Concat((sides[2] - sides[0]).ToString().Select(digit => (char)('a' + digit - '0')));
    }

    /// <summary>What changes by itself: the references of the controls, and numbers such as times and free space.</summary>
    [GeneratedRegex(@"^e\d+|[\d٠-٩]+([.,:٫][\d٠-٩]+)*")]
    private static partial Regex Changing();

    private static List<string> Lines(string text) =>
        text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
}
