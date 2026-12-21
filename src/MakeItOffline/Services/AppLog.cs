using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Which of the app's logs to read.</summary>
public enum LogKind
{
    /// <summary>The app log (app-*.log): addresses, titles, names and paths are hidden, so it can be shared.</summary>
    Shareable,

    /// <summary>The full log (jo3ba-*.log): every detail, including addresses, titles and paths.</summary>
    Full,
    Downloader
}

/// <summary>
/// The app's log and the clipboard, for every place that shows what happened: open the log folder, copy the
/// latest log, or copy a result. "Copy log" copies the shareable log; the full log is only copied when asked for.
/// </summary>
public static class AppLog
{
    /// <summary>How many of the newest log lines "Copy log" copies.</summary>
    public const int CopiedLines = 2000;

    /// <summary>Files of the shareable log, written by <see cref="AppHealthLog"/>.</summary>
    public const string ShareableFilePattern = "app-*.log";

    /// <summary>Files of the full log.</summary>
    public const string FullFilePattern = "jo3ba-*.log";

    /// <summary>The folder the app writes its log files to.</summary>
    public static string Folder => Path.Combine(AppPaths.LocalDataFolder, "logs");

    /// <summary>The newest file of the log, or null when there is none.</summary>
    public static string? LatestFile(LogKind kind = LogKind.Shareable, string? folder = null)
    {
        folder ??= Folder;
        try
        {
            return Directory.Exists(folder)
                ? new DirectoryInfo(folder).GetFiles(kind switch
                {
                    LogKind.Full => FullFilePattern,
                    LogKind.Downloader => "downloader-*.log",
                    _ => ShareableFilePattern
                })
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(f => f.FullName)
                    .FirstOrDefault()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The last lines of the newest file of the log, read while the app keeps writing to it. Null when there is no
    /// log. The shareable log is headed by its file name only, since the folder's path holds the user's name.
    /// </summary>
    public static string? ReadLatest(int lines = CopiedLines, LogKind kind = LogKind.Shareable, string? folder = null)
    {
        var file = LatestFile(kind, folder);
        if (file == null)
            return null;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var kept = new Queue<string>(lines);
            while (reader.ReadLine() is { } line)
            {
                if (kept.Count == lines)
                    kept.Dequeue();
                kept.Enqueue(line);
            }

            var heading = kind switch
            {
                LogKind.Full => $"Full log: {file}",
                LogKind.Downloader => Path.GetFileName(file),
                _ => $"Log: {Path.GetFileName(file)} (addresses, titles, names and paths hidden)"
            };
            return $"{heading}{Environment.NewLine}{string.Join(Environment.NewLine, kept)}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning("Could not read the log {File}: {Error}", file, ex.Message);
            return null;
        }
    }

    /// <summary>Opens the log folder in the file manager. False when it does not exist or cannot be opened.</summary>
    public static bool OpenFolder()
    {
        try
        {
            if (!Directory.Exists(Folder))
            {
                Log.Warning("Log folder not found: {Folder}", Folder);
                return false;
            }

            SystemShell.Start(new System.Diagnostics.ProcessStartInfo { FileName = Folder, UseShellExecute = true });
            Log.Information("Opened log folder: {Folder}", Folder);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Could not open the log folder {Folder}", Folder);
            return false;
        }
    }

    /// <summary>Puts text on the clipboard. False when there is no clipboard to put it on.</summary>
    public static async Task<bool> CopyAsync(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        try
        {
            var window = (global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            var clipboard = window == null ? null : TopLevel.GetTopLevel(window)?.Clipboard;
            if (clipboard == null)
                return false;
            await clipboard.SetTextAsync(text);
            Log.Information("Copied {Length} characters to the clipboard", text.Length);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning("Could not copy to the clipboard: {Error}", ex.Message);
            return false;
        }
    }

    /// <summary>Copies the newest lines of the log. False when there is no log or no clipboard.</summary>
    public static async Task<bool> CopyLatestAsync(LogKind kind = LogKind.Shareable)
    {
        Log.Information("Copying the newest lines of the {LogKind} log", kind);
        return await CopyAsync(ReadLatest(kind: kind));
    }
}
