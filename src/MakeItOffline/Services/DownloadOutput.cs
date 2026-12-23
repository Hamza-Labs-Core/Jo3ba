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
/// <param name="settings">What the Terminal tab leaves out; null shows everything.</param>
internal sealed partial class DownloadOutput(TerminalInstance terminal, DownloadAttempt? attempt = null, string? runId = null, AppSettings? settings = null) : IProgress<string>
{
    private readonly object _lock = new();
    // Held through each whole callback, so Close waits for one in flight and nothing of it runs after
    private readonly object _gate = new();
    private readonly List<string> _destinations = [];
    private readonly List<string> _sideFiles = [];
    private readonly string _runId = runId ?? terminal.RunId;
    private bool _closed;

    /// <summary>The run ended: later lines are not its own to show. Waits for a line being handled.</summary>
    public void Close()
    {
        lock (_gate)
            _closed = true;
    }

    public bool IsClosed
    {
        get
        {
            lock (_gate)
                return _closed;
        }
    }

    /// <summary>
    /// Passes lines to <paramref name="inner"/> (which updates the download and ends in this output) only while the
    /// run is open, and as a whole: <see cref="Close"/> waits for a line in flight.
    /// </summary>
    public IProgress<string> Guard(IProgress<string> inner) => new Guarded(this, inner);

    private sealed class Guarded(DownloadOutput owner, IProgress<string> inner) : IProgress<string>
    {
        public void Report(string value)
        {
            lock (owner._gate)
            {
                if (!owner._closed)
                    inner.Report(value);
            }
        }
    }

    /// <summary>A site password in use for this download; yt-dlp echoing it is shown as ***.</summary>
    public string? Secret { get; set; }

    public void Report(string value)
    {
        lock (_gate)
        {
            if (_closed)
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

            if (SideFilePattern().Match(value) is { Success: true } side)
            {
                lock (_lock)
                {
                    _sideFiles.Add(side.Groups["path"].Value.Trim());
                }
            }

            if (settings == null || YtDlpText.ShownInTerminal(value, settings))
                Show(value);
        }
    }

    /// <summary>The command of a run that starts now, when the Terminal tab shows commands.</summary>
    public void ReportCommand(YoutubeDLSharp.Options.OptionSet options, string url)
    {
        if (settings is not { TerminalCommands: false })
            ShowOpen(DownloadService.CommandText(options, url, program: settings?.YtDlpPath));
    }

    /// <summary>An error or warning yt-dlp printed, when the Terminal tab shows those of downloads.</summary>
    public void ReportError(string value)
    {
        if (settings is { TerminalDownloadErrors: true } && !string.IsNullOrWhiteSpace(value))
            ShowOpen(value);
    }

    private void ShowOpen(string value)
    {
        lock (_gate)
        {
            if (!_closed)
                Show(LoginConfigFiles.Redact(value, Secret));
        }
    }

    /// <summary>Shows a line and keeps it with the attempt.</summary>
    private void Show(string value)
    {
        value = YtDlpText.Hide(value);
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

    public IReadOnlyList<string> FindUnfinishedFiles() => UnfinishedCandidates().Where(File.Exists).ToList();

    /// <summary>
    /// The unfinished files this run could have left (its own <c>Destination:</c> lines), without looking at the disk.
    /// </summary>
    public IReadOnlyList<string> UnfinishedCandidates()
    {
        lock (_lock)
        {
            return _destinations
                .Distinct()
                .SelectMany(d => SingleFormatPattern().IsMatch(d) ? new[] { d, d + ".part" } : [d + ".part"])
                .ToList();
        }
    }

    /// <summary>
    /// The files yt-dlp says it saved with the video (description, video details, thumbnail, subtitles), at the names it
    /// gave them last: a thumbnail is written, converted and then moved. Full paths; the disk is not looked at.
    /// </summary>
    public IReadOnlyList<string> SideFiles()
    {
        lock (_lock)
        {
            return _sideFiles.Where(Path.IsPathFullyQualified).Select(Path.GetFullPath).Distinct().ToList();
        }
    }

    [GeneratedRegex(@"^\[info\] Writing .+? to: (?<path>.+)$|^\[MoveFiles\] Moving file "".+"" to ""(?<path>.+)""$")]
    private static partial Regex SideFilePattern();

    [GeneratedRegex(@"^\[download\] Destination: (?<path>.+)$")]
    private static partial Regex DestinationPattern();

    [GeneratedRegex(@"\.f[\w-]+\.\w+$")]
    private static partial Regex SingleFormatPattern();
}
