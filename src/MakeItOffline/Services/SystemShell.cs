using System;
using System.Diagnostics;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Opens files, folders and links in other programs.
/// </summary>
public static class SystemShell
{
    /// <summary>
    /// When set to 1, nothing is opened in other programs. For tests in a visible window.
    /// </summary>
    public const string SuppressVariable = "MAKEITOFFLINE_NO_EXTERNAL";

    /// <summary>
    /// Set when there is no desktop to open things on. The request is then only remembered.
    /// </summary>
    public static bool IsSuppressed { get; set; } = Environment.GetEnvironmentVariable(SuppressVariable) == "1";

    /// <summary>
    /// What was last asked to be opened.
    /// </summary>
    public static string? LastOpened { get; private set; }

    private static readonly System.Collections.Generic.HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".webm", ".mkv", ".mov", ".avi", ".flv", ".f4v", ".m4v", ".wmv", ".asf", ".3gp", ".3g2", ".ogv", ".ts", ".mts",
        ".m2ts", ".mpg", ".mpeg", ".vob", ".rm", ".rmvb", ".divx", ".gif", ".m4a", ".m4b", ".mp3", ".opus", ".ogg", ".oga",
        ".wav", ".aac", ".flac", ".mka", ".weba", ".wma", ".aiff", ".alac", ".ac3", ".amr"
    };

    /// <summary>Whether the file's name is one of a video or audio file, which is safe to open in the system's app.</summary>
    public static bool IsMediaFile(string? path) => MediaExtensions.Contains(System.IO.Path.GetExtension(path) ?? string.Empty);

    /// <summary>A video or audio file with this path but for its extension, other than <paramref name="except"/>, or null.</summary>
    internal static string? MediaFileNamed(string pathWithoutExtension, string except)
    {
        foreach (var extension in MediaExtensions)
        {
            var path = pathWithoutExtension + extension;
            if (!string.Equals(path, except, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(path))
                return path;
        }

        return null;
    }

    /// <summary>Starts a program with these arguments, each one word whatever characters it has.</summary>
    public static void StartWith(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo { FileName = program };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        Start(start);
    }

    public static void Start(string fileName, string arguments = "")
    {
        Start(new ProcessStartInfo { FileName = fileName, Arguments = arguments });
    }

    public static void Start(ProcessStartInfo startInfo)
    {
        var arguments = startInfo.ArgumentList.Count > 0 ? string.Join(' ', startInfo.ArgumentList) : startInfo.Arguments;
        LastOpened = $"{startInfo.FileName} {arguments}".Trim();

        if (IsSuppressed)
        {
            Log.Information("Not opened in another program: {Target}", LastOpened);
            return;
        }

        Process.Start(startInfo);
    }

    /// <summary>
    /// Reveals <paramref name="filePath"/> selected in the OS file manager when it exists on disk,
    /// falling back to opening <paramref name="fallbackFolder"/>.
    /// </summary>
    public static void RevealFile(string? filePath, string? fallbackFolder = null)
    {
        if (!string.IsNullOrWhiteSpace(filePath) && System.IO.File.Exists(filePath))
        {
            if (OperatingSystem.IsWindows())
            {
                Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{filePath}\"",
                    UseShellExecute = true
                });
                return;
            }

            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo { FileName = "open", UseShellExecute = false };
                psi.ArgumentList.Add("-R");
                psi.ArgumentList.Add(filePath);
                Start(psi);
                return;
            }
        }

        var folder = fallbackFolder ?? (string.IsNullOrWhiteSpace(filePath) ? null : System.IO.Path.GetDirectoryName(filePath));
        if (!string.IsNullOrWhiteSpace(folder))
        {
            Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
        }
    }
}
