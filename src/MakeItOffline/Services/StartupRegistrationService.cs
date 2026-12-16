using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Serilog;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Registers or removes Jo3ba from the operating system's user login startup entries
/// (Windows HKCU Run, Linux XDG autostart .desktop, macOS LaunchAgents .plist).
/// Skips touching real OS entries when <see cref="SystemShell.IsSuppressed"/> is true.
/// </summary>
public static class StartupRegistrationService
{
    public const string WindowsRunKey = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
    private const string WindowsRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string WindowsValueName = "Jo3ba";
    public const string LinuxDesktopFileName = "jo3ba.desktop";
    public const string LinuxIconFileName = "jo3ba.png";
    public const string MacLabel = "com.jo3ba.app";
    public const string MacPlistFileName = MacLabel + ".plist";

    // The entries of the versions from before the rename. They are removed once the Jo3ba entry is written and
    // checked (or removed), so a login never starts the old program and never loses its entry.
    public const string LegacyWindowsValueName = "MakeItOffline";
    public const string LegacyLinuxDesktopFileName = "make-it-offline.desktop";
    public const string LegacyMacPlistFileName = "com.makeitoffline.app.plist";

    public static bool Apply(bool enable, string? executablePath = null)
    {
        if (SystemShell.IsSuppressed)
        {
            Log.Information("Startup registration skipped (SystemShell suppressed): Enable={Enable}", enable);
            return true;
        }

        var exe = string.IsNullOrWhiteSpace(executablePath) ? Environment.ProcessPath : executablePath;
        if (enable && string.IsNullOrWhiteSpace(exe))
        {
            Log.Warning("Cannot register startup entry: executable path could not be resolved");
            return false;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                return ReplaceEntry(
                    () => ApplyWindows(enable, exe ?? string.Empty),
                    () => enable ? WindowsEntryIs(WindowsCommand(exe ?? string.Empty)) : WindowsEntryIs(null),
                    RemoveLegacyWindowsEntry);
            }

            if (OperatingSystem.IsMacOS())
            {
                var agentsDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library",
                    "LaunchAgents");
                return ApplyMacLaunchAgent(agentsDir, enable, exe ?? string.Empty);
            }

            if (OperatingSystem.IsLinux())
            {
                var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                if (string.IsNullOrWhiteSpace(configHome))
                {
                    configHome = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        ".config");
                }

                return ApplyLinuxAutostart(Path.Combine(configHome, "autostart"), enable, exe ?? string.Empty);
            }

            Log.Warning("Startup registration is not supported on this operating system");
            return false;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to update OS startup registration (Enable={Enable})", enable);
            return false;
        }
    }

    /// <summary>
    /// Run once the window is up. Writes and checks the Jo3ba login entry (with Start with the system on) or removes
    /// it, removes the entry from before the rename, and only then deletes the program from before the rename
    /// (MakeItOffline.Avalonia) from the install folder, so no login and no shortcut starts the old version with
    /// the old folders. The update leaves that program in place for this; when the entry cannot be checked, it stays
    /// and a later try (<see cref="CompleteRenameAsync(bool, CancellationToken)"/>, or the next start) does it. Not while an
    /// update can still be rolled back (<see cref="UpdateHealth.UpdatePending"/>): the rollback starts that program.
    /// </summary>
    public static bool CompleteRename(bool startWithSystem)
    {
        if (SystemShell.IsSuppressed)
        {
            Log.Information("Startup entry and old program check skipped (SystemShell suppressed)");
            return false;
        }

        return CompleteRename(startWithSystem, Environment.ProcessPath, Apply, UpdateHealth.UpdatePending);
    }

    /// <summary>How long a start by the updater waits for the updater to finish before it leaves the rest to a later start.</summary>
    internal static readonly TimeSpan UpdaterFinishWait = TimeSpan.FromMinutes(10);

    /// <summary>
    /// When the program from before the rename cannot be removed yet (on Windows it may still be open for a moment),
    /// this session tries again after each of these waits; after the last one, the next start tries again.
    /// </summary>
    internal static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)
    ];

    /// <summary>
    /// Run once the window is up and the updater was told so (<see cref="UpdateHealth.ReportHealthy"/>). On a start by
    /// the updater, it first waits until the update is done (<see cref="UpdateHealth.WaitUntilCommittedAsync(TimeSpan, CancellationToken)"/>),
    /// so the login entry and the program from before the rename are changed in this same session, not at the next
    /// start: otherwise the next login would start the old program again. Then <see cref="CompleteRename(bool)"/>,
    /// tried again a few times in this session while the old program cannot be removed yet. The data folders are not
    /// renamed here: that waits for the next start (<see cref="DataFolderRename"/>).
    /// </summary>
    public static Task<bool> CompleteRenameAsync(bool startWithSystem, CancellationToken cancellationToken = default)
    {
        if (SystemShell.IsSuppressed)
        {
            Log.Information("Startup entry and old program check skipped (SystemShell suppressed)");
            return Task.FromResult(false);
        }

        return CompleteRenameAsync(
            startWithSystem,
            Environment.ProcessPath,
            Apply,
            () => UpdateHealth.UpdatePending,
            token => UpdateHealth.WaitUntilCommittedAsync(UpdaterFinishWait, token),
            (delay, token) => Task.Delay(delay, token),
            File.Delete,
            RetryDelays,
            cancellationToken);
    }

    internal static async Task<bool> CompleteRenameAsync(
        bool startWithSystem,
        string? executablePath,
        Func<bool, string, bool> apply,
        Func<bool> updatePending,
        Func<CancellationToken, Task<bool>> waitUntilCommitted,
        Func<TimeSpan, CancellationToken, Task> delay,
        Action<string> delete,
        IReadOnlyList<TimeSpan> retryDelays,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (updatePending())
            {
                Log.Information("Waiting for the update to finish before the startup entry and the program from before the rename are changed");
                if (!await waitUntilCommitted(cancellationToken).ConfigureAwait(false))
                    return false;
            }

            for (var attempt = 0; ; attempt++)
            {
                if (CompleteRename(startWithSystem, executablePath, apply, updatePending(), delete))
                    return true;

                // Only a program from before the rename that is still there is worth another try in this session
                if (attempt >= retryDelays.Count || updatePending() || string.IsNullOrWhiteSpace(executablePath) ||
                    AppUpdateService.IsLegacyExecutable(executablePath) || LegacyPrograms(executablePath).Count == 0)
                    return false;

                Log.Information("Trying again in {Seconds}s to retire the program from before the rename", (int)retryDelays[attempt].TotalSeconds);
                await delay(retryDelays[attempt], cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            // Never takes the app down; the next start tries again
            Log.Error(ex, "Could not finish the startup entry and the program from before the rename; the next start tries again");
            return false;
        }
    }

    /// <summary>The programs from before the rename beside <paramref name="executablePath"/>, never that program itself.</summary>
    private static List<string> LegacyPrograms(string executablePath)
    {
        var installFolder = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrEmpty(installFolder))
            return [];

        return new[] { AppUpdateService.LegacyExecutableBaseName + ".exe", AppUpdateService.LegacyExecutableBaseName }
            .Select(name => Path.Combine(installFolder, name))
            .Where(File.Exists)
            .Where(path => !AppPaths.SamePath(path, executablePath))
            .ToList();
    }

    internal static bool CompleteRename(bool startWithSystem, string? executablePath, Func<bool, string, bool> apply, bool updatePending = false, Action<string>? delete = null)
    {
        delete ??= File.Delete;
        if (string.IsNullOrWhiteSpace(executablePath))
            return false;

        // Started under the old name (an install that was not updated to the new name): leave everything as it is.
        // The whole file name counts: on Linux and macOS the old program is MakeItOffline.Avalonia, without .exe.
        if (AppUpdateService.IsLegacyExecutable(executablePath))
        {
            Log.Information("Running as the program from before the rename ({Path}); its startup entry and file stay", executablePath);
            return false;
        }

        // An update that can still be rolled back starts the old program again: it stays until a later start
        if (updatePending)
        {
            Log.Information("An update is being finished; the program from before the rename is removed at a later start");
            return false;
        }

        if (string.IsNullOrEmpty(Path.GetDirectoryName(executablePath)))
            return false;

        // Never the program that runs now, whatever its name
        var legacyPrograms = LegacyPrograms(executablePath);

        // Nothing to retire and no entry to keep up to date
        if (!startWithSystem && legacyPrograms.Count == 0)
            return true;

        if (!apply(startWithSystem, executablePath))
        {
            if (legacyPrograms.Count > 0)
                Log.Warning("The startup entry could not be written and checked, so the program from before the rename stays for now");
            return false;
        }

        var removedAll = true;
        foreach (var legacy in legacyPrograms)
        {
            try
            {
                delete(legacy);
                Log.Information("Removed the program from before the rename: {Path}", legacy);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                removedAll = false;
                Log.Warning("Could not remove the program from before the rename {Path}: {Message}. Jo3ba tries again later.", legacy, ex.Message);
            }
        }

        return removedAll;
    }

    internal static bool ApplyLinuxAutostart(string autostartDirectory, bool enable, string executablePath)
    {
        var path = Path.Combine(autostartDirectory, LinuxDesktopFileName);
        return ReplaceFileEntry(path, Path.Combine(autostartDirectory, LegacyLinuxDesktopFileName), enable,
            BuildLinuxDesktopEntry(executablePath), "Linux autostart entry");
    }

    internal static bool ApplyMacLaunchAgent(string launchAgentsDirectory, bool enable, string executablePath)
    {
        var path = Path.Combine(launchAgentsDirectory, MacPlistFileName);
        return ReplaceFileEntry(path, Path.Combine(launchAgentsDirectory, LegacyMacPlistFileName), enable,
            BuildMacLaunchAgentPlist(executablePath), "macOS LaunchAgent entry");
    }

    /// <summary>
    /// Writes (or removes) the Jo3ba entry, checks it, and only then removes the entry from before the rename. When
    /// the new entry cannot be written, the old one stays, so the app still starts at login.
    /// </summary>
    internal static bool ReplaceEntry(Func<bool> applyNew, Func<bool> verifyNew, Action removeLegacy)
    {
        bool ok;
        try
        {
            ok = applyNew() && verifyNew();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not write the Jo3ba startup entry. The entry from before the rename stays.");
            return false;
        }

        if (!ok)
        {
            Log.Warning("The Jo3ba startup entry could not be written or checked. The entry from before the rename stays.");
            return false;
        }

        try
        {
            removeLegacy();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Could not remove the startup entry from before the rename");
        }

        return true;
    }

    private static bool ReplaceFileEntry(string path, string legacyPath, bool enable, string content, string what)
    {
        return ReplaceEntry(
            () =>
            {
                if (!enable)
                {
                    if (File.Exists(path))
                        File.Delete(path);
                    Log.Information("Removed {What}: {Path}", what, path);
                    return true;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var temp = path + ".tmp";
                File.WriteAllText(temp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(temp, path, overwrite: true);
                Log.Information("Wrote {What}: {Path}", what, path);
                return true;
            },
            () => !enable || (File.Exists(path) && File.ReadAllText(path) == content),
            () => RemoveLegacyFile(legacyPath));
    }

    internal static string BuildLinuxDesktopEntry(string executablePath)
    {
        var escapedExec = executablePath.Replace("\\", "\\\\").Replace("\"", "\\\"");
        // The release ships jo3ba.png next to the executable on Linux
        var folder = executablePath.LastIndexOf('/') is var slash and > 0 ? executablePath[..slash] : ".";
        return string.Join('\n',
            "[Desktop Entry]",
            "Type=Application",
            "Name=Jo3ba",
            "Comment=Offline video library and downloader",
            $"Exec=\"{escapedExec}\"",
            $"Icon={folder}/{LinuxIconFileName}",
            "Terminal=false",
            "X-GNOME-Autostart-enabled=true",
            string.Empty);
    }

    internal static string BuildMacLaunchAgentPlist(string executablePath)
    {
        var escapedExec = SecurityElement.Escape(executablePath) ?? executablePath;
        return string.Join('\n',
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>",
            "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">",
            "<plist version=\"1.0\">",
            "<dict>",
            "  <key>Label</key>",
            $"  <string>{MacLabel}</string>",
            "  <key>ProgramArguments</key>",
            "  <array>",
            $"    <string>{escapedExec}</string>",
            "  </array>",
            "  <key>RunAtLoad</key>",
            "  <true/>",
            "</dict>",
            "</plist>",
            string.Empty);
    }

    private static void RemoveLegacyFile(string path)
    {
        if (!File.Exists(path))
            return;

        File.Delete(path);
        Log.Information("Removed the startup entry from before the rename: {Path}", path);
    }

    private static void RemoveLegacyWindowsEntry()
    {
        var psi = new ProcessStartInfo
        {
            FileName = "reg.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in new[] { "delete", WindowsRunKey, "/v", LegacyWindowsValueName, "/f" })
            psi.ArgumentList.Add(argument);

        using var process = Process.Start(psi);
        if (process == null)
            return;

        process.WaitForExit(5000);
        // reg.exe exits with 1 when there is no such value, which is the usual case
        if (process.ExitCode == 0)
            Log.Information("Removed the Windows startup entry from before the rename: {Value}", LegacyWindowsValueName);
    }

    /// <summary>The command the Windows entry holds for <paramref name="executablePath"/>.</summary>
    internal static string WindowsCommand(string executablePath) => $"\"{executablePath}\"";

    /// <summary>Does the Jo3ba value in the Run key hold exactly <paramref name="expected"/> (null: is it absent)?</summary>
    private static bool WindowsEntryIs(string? expected)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(WindowsRunSubKey);
        var value = key?.GetValue(WindowsValueName) as string;
        var same = expected == null ? value == null : string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
        if (!same)
            Log.Warning("The Windows startup entry {Value} is {Actual}, not {Expected}", WindowsValueName, value ?? "(none)", expected ?? "(none)");
        return same;
    }

    private static bool ApplyWindows(bool enable, string executablePath)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "reg.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        if (enable)
        {
            psi.ArgumentList.Add("add");
            psi.ArgumentList.Add(WindowsRunKey);
            psi.ArgumentList.Add("/v");
            psi.ArgumentList.Add(WindowsValueName);
            psi.ArgumentList.Add("/t");
            psi.ArgumentList.Add("REG_SZ");
            psi.ArgumentList.Add("/d");
            psi.ArgumentList.Add(WindowsCommand(executablePath));
            psi.ArgumentList.Add("/f");
        }
        else
        {
            psi.ArgumentList.Add("delete");
            psi.ArgumentList.Add(WindowsRunKey);
            psi.ArgumentList.Add("/v");
            psi.ArgumentList.Add(WindowsValueName);
            psi.ArgumentList.Add("/f");
        }

        using var process = Process.Start(psi);
        if (process == null)
            return false;

        process.WaitForExit(5000);
        var ok = process.ExitCode == 0 || !enable;
        Log.Information("Updated Windows startup registration: Enable={Enable}, ExitCode={ExitCode}", enable, process.ExitCode);
        return ok;
    }
}
