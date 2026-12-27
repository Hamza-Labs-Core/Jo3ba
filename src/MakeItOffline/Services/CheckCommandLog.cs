using System;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Writes the yt-dlp commands of a check to its output, each before it runs, with passwords hidden, unless the Terminal tab leaves commands out.</summary>
internal sealed partial class CheckCommandLog(Action<string> log, Models.AppSettings settings)
{
    /// <summary>A long list can take an hour: how often the page it is at is shown.</summary>
    internal TimeSpan ProgressEvery { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>YouTube gives this many videos on a page of a channel's list.</summary>
    private const int VideosPerPage = 30;

    [GeneratedRegex(@"^\[youtube:tab\] .* page (\d+): Downloading")]
    private static partial Regex PageLine();

    private readonly Lock _writing = new();
    private long _shown = Stopwatch.GetTimestamp();
    private string? _last;

    public void Show(string url, OptionSet options)
    {
        if (!settings.TerminalCommands)
            return;
        // YoutubeDLSharp adds the first two to read a list
        var line = YtDlpText.Hide(DownloadService.CommandText(options, url, DownloadService.CheckArguments, settings));
        if (line == _last)
            return;
        _last = line;
        log(line);
    }

    /// <summary>What happens to the route while the command runs.</summary>
    public void Note(string line)
    {
        lock (_writing)
        {
            log($"[{DateTime.Now:HH:mm:ss}] {line}");
            // The next page shows that the check goes on
            _shown = 0;
        }
    }

    /// <summary>A line yt-dlp says while it reads a list: shows the page it asks for, now and then.</summary>
    public void Step(string line)
    {
        if (PageLine().Match(line) is not { Success: true } match
            || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var page))
            return;
        lock (_writing)
        {
            if (_shown != 0 && Stopwatch.GetElapsedTime(_shown) < ProgressEvery)
                return;
            _shown = Stopwatch.GetTimestamp();
            log($"[{DateTime.Now:HH:mm:ss}] {Loc.F("Check.ListProgress", page, page * VideosPerPage)}");
        }
    }
}
