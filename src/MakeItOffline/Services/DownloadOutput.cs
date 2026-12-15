using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Shows what one yt-dlp run prints in a terminal and in its download attempt, and remembers the files it writes
/// before they become the finished video.
/// </summary>
/// <remarks>
/// The lines belong to this run alone. Once it is <see cref="Close">closed</see> (the attempt ended), lines that
/// still arrive (a stopped process emptying its pipes) are dropped: by then the terminal can show another download.
/// The terminal is written only while it still shows <paramref name="runId"/>, not through its shared
/// <see cref="TerminalInstance.Mirror"/>, which belongs to whichever download holds the terminal at that moment.
/// </remarks>
internal sealed partial class DownloadOutput(TerminalInstance terminal, DownloadAttempt? attempt = null, string? runId = null) : IProgress<string>
{
    private readonly object _lock = new();
    private readonly List<string> _destinations = [];
    private readonly string _runId = runId ?? terminal.RunId;
    private bool _closed;

    /// <summary>The run ended: later lines are not its own to show.</summary>
    public void Close()
    {
        lock (_lock)
            _closed = true;
    }

    public bool IsClosed
    {
        get
        {
            lock (_lock)
                return _closed;
        }
    }

    /// <summary>A site password in use for this download; yt-dlp echoing it is shown as ***.</summary>
    public string? Secret { get; set; }

    public void Report(string value)
    {
        if (IsClosed)
            return;
        value = LoginConfigFiles.Redact(value, Secret);
        var match = DestinationPattern().Match(value);
        if (match.Success)
        {
            lock (_lock)
            {
                _destinations.Add(match.Groups["path"].Value.Trim());
            }
        }

        if (attempt != null)
        {
            attempt.Append(value);
            terminal.AppendRunLine(value, _runId);
        }
        else
        {
            terminal.AppendLine(value);
        }
    }

    /// <summary>
    /// The file that a later attempt continues. A video and its sound are separate files until they are merged.
    /// </summary>
    public string? FindPartialFile() => FindUnfinishedFiles().LastOrDefault();

    public IReadOnlyList<string> FindUnfinishedFiles()
    {
        lock (_lock)
        {
            return _destinations
                .Distinct()
                .SelectMany(d => SingleFormatPattern().IsMatch(d) ? new[] { d, d + ".part" } : [d + ".part"])
                .Where(File.Exists)
                .ToList();
        }
    }

    [GeneratedRegex(@"^\[download\] Destination: (?<path>.+)$")]
    private static partial Regex DestinationPattern();

    [GeneratedRegex(@"\.f[\w-]+\.\w+$")]
    private static partial Regex SingleFormatPattern();
}
