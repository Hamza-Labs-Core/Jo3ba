using System.Text.Json;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Cli.Tests;

/// <summary>What a program really gets when text with quotes goes through the yt-dlp library and the system.</summary>
[Collection(AppCollection.Name)]
public sealed class YtDlpArgumentTests(AppFixture app)
{
    [Theory]
    [InlineData("x\" --exec calc \"")]
    [InlineData("x\\\" --exec calc \"")]
    [InlineData("ends with a backslash\\")]
    public async Task TextWithQuotes_ShouldReachYtDlpAsOneArgument(string value)
    {
        var runner = new YoutubeDlRunner(new AppSettings()) { YoutubeDLPath = app.ReadSettings().YtDlpPath, OutputFolder = app.Root };
        var options = new OptionSet { Format = value };
        options.AddCustomOption("--user-agent", value);
        var url = $"https://www.youtube.com/watch?v=arg{Guid.NewGuid():N}"[..43];

        var log = Path.Combine(app.Root, $"words-{Guid.NewGuid():N}.jsonl");
        Environment.SetEnvironmentVariable("FAKE_YTDLP_WORDS", log);
        try
        {
            await runner.RunVideoDataFetchAsync(url, options);
            await runner.RunVideoDownloadAsync(url, overrideOptions: options);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FAKE_YTDLP_WORDS", null);
        }

        var runs = File.ReadAllLines(log).Select(line => JsonSerializer.Deserialize<string[]>(line)!).Where(a => a.Contains(url)).ToList();
        runs.Should().HaveCount(2);
        runs.Should().OnlyContain(a => a.Count(word => word == value) == 2 && !a.Contains("--exec"));
    }
}
