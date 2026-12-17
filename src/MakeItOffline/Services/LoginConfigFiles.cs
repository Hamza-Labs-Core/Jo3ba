using System;
using System.IO;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// A site login reaches yt-dlp through a config file of its own (<c>--config-locations</c>), never as
/// <c>--password</c> on the command line, where other local users could read it in the process list and the app
/// would show it in the terminal. Each download gets its own folder under
/// &lt;LocalRoot&gt;/Jo3ba/temp/logins, readable by the user only, deleted when the download ends; folders
/// left by a crash are removed at the next start.
/// </summary>
public static class LoginConfigFiles
{
    public const string Mask = "***";

    public static string Folder => Path.Combine(AppPaths.LocalDataFolder, "temp", "logins");

    /// <summary>Writes the file and returns its path.</summary>
    public static string Create(string username, string password)
    {
        var folder = Path.Combine(Folder, Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(folder);
        else
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var file = Path.Combine(folder, "yt-dlp.conf");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var writer = new StreamWriter(new FileStream(file, options), new System.Text.UTF8Encoding(false)))
        {
            writer.WriteLine("# Written by Jo3ba for one download; deleted when it ends");
            writer.WriteLine($"--username {Quote(username)}");
            writer.WriteLine($"--password {Quote(password)}");
        }

        Log.Debug("Login config file written: {Folder}", folder);
        return file;
    }

    /// <summary>Deletes a login file and its folder; never fails.</summary>
    public static void Delete(string? file)
    {
        if (string.IsNullOrEmpty(file))
            return;
        try
        {
            var folder = Path.GetDirectoryName(file);
            if (folder != null && Directory.Exists(folder) &&
                Path.GetFullPath(folder).StartsWith(Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase))
                Directory.Delete(folder, recursive: true);
            else if (File.Exists(file))
                File.Delete(file);
            Log.Debug("Login config file deleted");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Removed at the next start
            Log.Warning("Could not delete a login config file yet: {ErrorType}", ex.GetType().Name);
        }
    }

    /// <summary>Removes the files of downloads that never ended (a crash). Returns how many were removed.</summary>
    public static int RemoveLeftovers() => RemoveLeftovers(Folder);

    internal static int RemoveLeftovers(string loginsFolder)
    {
        if (!Directory.Exists(loginsFolder))
            return 0;
        var removed = 0;
        foreach (var folder in Directory.GetDirectories(loginsFolder))
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warning("Could not remove a leftover login config folder: {ErrorType}", ex.GetType().Name);
            }
        }

        if (removed > 0)
            Log.Information("Removed {Count} leftover login config files", removed);
        return removed;
    }

    /// <summary>
    /// Replaces every appearance of the secret with ***, and the user name and password of any address in the text
    /// (a proxy, like socks5://user:pass@host:1080) too.
    /// </summary>
    public static string Redact(string text, string? secret)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        var redacted = Models.ProxyList.RedactAll(text);
        return string.IsNullOrEmpty(secret) ? redacted : redacted.Replace(secret, Mask, StringComparison.Ordinal);
    }

    /// <summary>yt-dlp reads config files like a POSIX shell: single quotes keep everything as it is.</summary>
    internal static string Quote(string value) => "'" + value.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
}
