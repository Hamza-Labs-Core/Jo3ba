using System;
using System.IO;
using System.Linq;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Shows in the Queue's terminal "Library changes" what is done to files and to the library: each rename, move, deletion,
/// conversion, scan, repair, import and backup. These lines are also in the full log; whoever writes one of
/// <see cref="Shown"/> there needs to do nothing more for the terminal.
/// </summary>
public sealed class LibraryChangesLog(Action<string> write) : ILogEventSink
{
    /// <summary>How the messages start that tell of a change, as they are in the code.</summary>
    internal static readonly string[] Shown =
    [
        // Names
        "Renamed file {From}", "Renamed channel", "Renamed playlist", "Renamed video:", "Renamed folder {From}", "Could not rename",
        "Could not put {To} back", "Could not put folder", "Renamed the files of {Done}", "Did not rename the files",
        "Gave {Undone}", "Thumbnail renamed",
        "Title of a video without one",
        // Places
        "Moved {From} to {To}", "Moved {Moved}", "Moved {Kind}", "Moved the files of", "Did not move {File}", "Could not move {",
        "Removed empty folder", "Channel {Channel}", "Playlist {Playlist}", "Library folder repair",
        "Deleted the empty folder",
        // Deletions
        "Removed channel from library", "Removed playlist from library", "Removed from the library", "Removing source with files",
        "Deleted the video file", "Deleted {Kind}", "Could not delete", "Error deleting", "Emptying library folder",
        "Deleted library folder", "Auto-delete deleted", "Auto-delete removed", "Auto-delete skipped", "Auto-delete keeps",
        "Auto-delete could not", "Auto-delete started", "Original deleted",
        // Files made from others
        "Conversion started", "Conversion completed", "Conversion failed", "Conversion cancelled", "Conversion exception",
        "Clips of video", "Could not cut", "Part {Part} cut", "Removed {Count} slices",
        // Scans and repairs
        "File scan", "File matched", "Thumbnail matched", "File gone", "File of a clip gone", "Tidy files:", "Repairing split download", "Split download",
        "Deleted {Deleted} split", "Deleted the leftover piece", "Verified merged file", "Cleanup refused",
        // Library in and out
        "Library import completed", "Imported {Imported} videos", "Exported library folder", "Exported {Kind}", "Exported {VideoCount} videos",
        "Backed up the database", "Backup of {Database}", "Restore applied", "Restore failed", "Restore staged", "Removed old backup",
        "Switched to library",
    ];

    private static readonly MessageTemplateTextFormatter Format = new("[{Timestamp:HH:mm:ss}] {Message:lj}");

    public void Emit(LogEvent logEvent)
    {
        if (logEvent.Level < LogEventLevel.Information || !IsShown(logEvent.MessageTemplate.Text))
            return;
        using var line = new StringWriter();
        Format.Format(logEvent, line);
        var text = line.ToString();
        write(logEvent.Exception == null ? text : $"{text}: {logEvent.Exception.Message}");
    }

    internal static bool IsShown(string message) => Shown.Any(start => message.StartsWith(start, StringComparison.Ordinal));
}
