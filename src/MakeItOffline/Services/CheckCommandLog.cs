using System;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Writes the yt-dlp commands of a check to its output, each before it runs, with passwords hidden.</summary>
internal sealed class CheckCommandLog(Action<string> log, string? program = null)
{
    private string? _last;

    public void Show(string url, OptionSet options)
    {
        // YoutubeDLSharp adds the first two to read a list
        var line = DownloadService.CommandText(options, url, "--dump-single-json --flat-playlist ", program);
        if (line == _last)
            return;
        _last = line;
        log(line);
    }
}
