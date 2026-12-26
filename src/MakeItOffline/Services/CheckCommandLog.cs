using System;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Writes the yt-dlp commands of a check to its output, each before it runs, with passwords hidden, unless the Terminal tab leaves commands out.</summary>
internal sealed class CheckCommandLog(Action<string> log, Models.AppSettings settings)
{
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
    public void Note(string line) => log($"[{DateTime.Now:HH:mm:ss}] {line}");
}
