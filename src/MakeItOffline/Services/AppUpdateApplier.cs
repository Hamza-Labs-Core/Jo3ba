using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Options passed to the out-of-process self-updater (--apply-update).
/// </summary>
public sealed class AppUpdateApplyOptions
{
    public int ParentPid { get; init; } = -1;
    public required string SourceDirectory { get; init; }
    public required string TargetDirectory { get; init; }
    public required string ExecutableName { get; init; }
    public required string TargetVersion { get; init; }
    public string FromVersion { get; init; } = "unknown";
    public required string ResultFilePath { get; init; }
    public required string LogFilePath { get; init; }
    public bool NoRelaunch { get; init; }
    public int WaitTimeoutMs { get; init; } = 30_000;
    public int CopyRetryCount { get; init; } = 15;
    public int RetryDelayMs { get; init; } = 200;

    internal Action<string, string>? CopyFileOverride { get; init; }

    /// <summary>Starts the program after the update. Tests replace it so nothing is started.</summary>
    internal Func<ProcessStartInfo, Process?>? StartProcessOverride { get; init; }

    public string[] ToArguments()
    {
        var args = new List<string>
        {
            "--apply-update",
            "--pid", ParentPid.ToString(),
            "--source", SourceDirectory,
            "--target", TargetDirectory,
            "--exe", ExecutableName,
            "--version", TargetVersion,
            "--from-version", FromVersion,
            "--result-file", ResultFilePath,
            "--log", LogFilePath
        };

        if (NoRelaunch)
            args.Add("--no-relaunch");

        return args.ToArray();
    }

    public static bool TryParse(string[] args, out AppUpdateApplyOptions? options)
    {
        options = null;
        if (args.Length == 0 || !string.Equals(args[0], "--apply-update", StringComparison.Ordinal))
            return false;

        int pid = -1;
        string? source = null;
        string? target = null;
        string? exe = null;
        string? version = null;
        string fromVersion = "unknown";
        string? resultFile = null;
        string? logFile = null;
        bool noRelaunch = false;

        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--pid" when i + 1 < args.Length && int.TryParse(args[i + 1], out var parsedPid):
                    pid = parsedPid;
                    i++;
                    break;
                case "--source" when i + 1 < args.Length:
                    source = args[++i];
                    break;
                case "--target" when i + 1 < args.Length:
                    target = args[++i];
                    break;
                case "--exe" when i + 1 < args.Length:
                    exe = args[++i];
                    break;
                case "--version" when i + 1 < args.Length:
                    version = args[++i];
                    break;
                case "--from-version" when i + 1 < args.Length:
                    fromVersion = args[++i];
                    break;
                case "--result-file" when i + 1 < args.Length:
                    resultFile = args[++i];
                    break;
                case "--log" when i + 1 < args.Length:
                    logFile = args[++i];
                    break;
                case "--no-relaunch":
                    noRelaunch = true;
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(source) ||
            string.IsNullOrWhiteSpace(target) ||
            !IsSafeExecutableFileName(exe) ||
            string.IsNullOrWhiteSpace(version) ||
            string.IsNullOrWhiteSpace(resultFile) ||
            string.IsNullOrWhiteSpace(logFile))
        {
            return false;
        }

        options = new AppUpdateApplyOptions
        {
            ParentPid = pid,
            SourceDirectory = source,
            TargetDirectory = target,
            ExecutableName = exe!,
            TargetVersion = version,
            FromVersion = fromVersion,
            ResultFilePath = resultFile,
            LogFilePath = logFile,
            NoRelaunch = noRelaunch
        };
        return true;
    }

    internal static bool IsSafeExecutableFileName(string? executableName)
    {
        if (string.IsNullOrWhiteSpace(executableName))
            return false;

        if (Path.IsPathRooted(executableName))
            return false;

        if (executableName.Contains('/') || executableName.Contains('\\') || executableName.Contains(".."))
            return false;

        return string.Equals(Path.GetFileName(executableName), executableName, StringComparison.Ordinal);
    }
}

/// <summary>
/// Performs transactional file replacement with atomic swap (safe for macOS arm64 code signing and Linux ETXTBSY),
/// backup, automatic rollback on error, file logging, and app relaunch.
/// </summary>
public static class AppUpdateApplier
{
    public static async Task<int> ApplyAsync(AppUpdateApplyOptions options)
    {
        var log = new UpdaterLog(options.LogFilePath);
        log.Write("=== Jo3ba self-updater started ===");
        log.Write($"FromVersion={options.FromVersion}, TargetVersion={options.TargetVersion}, ParentPid={options.ParentPid}");
        log.Write($"Source={options.SourceDirectory}");
        log.Write($"Target={options.TargetDirectory}");

        if (!AppUpdateApplyOptions.IsSafeExecutableFileName(options.ExecutableName))
        {
            var err = $"Invalid executable name '{options.ExecutableName}'.";
            log.Write($"ERROR: {err}");
            WriteResultMarker(options.ResultFilePath, new AppUpdateApplyResult
            {
                Success = false,
                TargetVersion = options.TargetVersion,
                FromVersion = options.FromVersion,
                ErrorMessage = err,
                LogPath = options.LogFilePath,
                TimestampUtc = DateTime.UtcNow
            }, log);
            return 2;
        }

        var normalizedSource = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.SourceDirectory));
        var normalizedTarget = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.TargetDirectory));
        var stagingDirectory = Directory.GetParent(normalizedSource)?.FullName ?? normalizedSource;
        var backupDirectory = Path.Combine(stagingDirectory, "backup");
        var backedUpFiles = new List<(string RelativePath, string BackupPath, string TargetPath)>();
        var createdFiles = new List<string>();
        var parentStillRunning = false;

        try
        {
            if (!Directory.Exists(normalizedSource))
                throw new DirectoryNotFoundException($"Staged source directory not found: {normalizedSource}");

            if (options.ParentPid > 0)
            {
                var exited = await WaitForParentExitAsync(options.ParentPid, options.WaitTimeoutMs, log);
                if (!exited)
                {
                    parentStillRunning = true;
                    throw new TimeoutException($"Timed out waiting for Jo3ba (PID {options.ParentPid}) to exit.");
                }
            }

            Directory.CreateDirectory(normalizedTarget);
            if (Directory.Exists(backupDirectory))
                Directory.Delete(backupDirectory, recursive: true);
            Directory.CreateDirectory(backupDirectory);

            var rename = ProgramRename.Plan(normalizedSource, options.ExecutableName);
            if (rename.LegacyName != null)
                log.Write($"The program is now {rename.LaunchName}. {rename.LegacyName} is not installed again and the old one is removed.");

            var sourceFiles = Directory.GetFiles(normalizedSource, "*", SearchOption.AllDirectories)
                .Where(p => rename.LegacyName == null ||
                            !string.Equals(Path.GetRelativePath(normalizedSource, p), rename.LegacyName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();

            log.Write($"Found {sourceFiles.Count} staged files to apply.");
            var unchanged = 0;

            foreach (var sourceFile in sourceFiles)
            {
                var relativePath = Path.GetRelativePath(normalizedSource, sourceFile);
                var targetFile = Path.Combine(normalizedTarget, relativePath);
                var targetParent = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrEmpty(targetParent))
                    Directory.CreateDirectory(targetParent);

                string? backupFile = null;
                if (File.Exists(targetFile))
                {
                    // Windows can deny replacement of a loaded native library even after parent exit.
                    // Leave identical files alone, including their attributes and open handles.
                    if (FilesMatch(sourceFile, targetFile))
                    {
                        unchanged++;
                        continue;
                    }

                    backupFile = Path.Combine(backupDirectory, relativePath);
                    var backupParent = Path.GetDirectoryName(backupFile);
                    if (!string.IsNullOrEmpty(backupParent))
                        Directory.CreateDirectory(backupParent);

                    File.Copy(targetFile, backupFile, overwrite: true);
                    PreserveUnixMode(targetFile, backupFile);
                }

                // The atomic move leaves the destination intact on failure. Only roll back
                // completed moves, so a locked file is never overwritten during recovery.
                await ReplaceFileAtomicWithRetryAsync(sourceFile, targetFile, options, log);
                if (backupFile != null)
                    backedUpFiles.Add((relativePath, backupFile, targetFile));
                else
                    createdFiles.Add(targetFile);
            }
            log.Write($"Skipped {unchanged} unchanged files. Replaced {backedUpFiles.Count}, added {createdFiles.Count}.");

            if (rename.LegacyName != null)
                RetireLegacyProgram(normalizedTarget, rename.LegacyName, backupDirectory, backedUpFiles, log);

            var targetExecutable = Path.Combine(normalizedTarget, rename.LaunchName);
            UpdateArchiveExtractor.EnsureExecutablePermissions(targetExecutable);

            WriteResultMarker(options.ResultFilePath, new AppUpdateApplyResult
            {
                Success = true,
                TargetVersion = options.TargetVersion,
                FromVersion = options.FromVersion,
                StagingDirectory = stagingDirectory,
                LogPath = options.LogFilePath,
                TimestampUtc = DateTime.UtcNow
            }, log);

            log.Write($"Update to {options.TargetVersion} succeeded.");

            if (!options.NoRelaunch)
            {
                // A program that cannot be started is not a finished update: the catch below puts the previous
                // version back, writes a failed result over this one and starts the previous version
                Launch(targetExecutable, normalizedTarget, options, log);
            }

            return 0;
        }
        catch (Exception ex)
        {
            log.Write($"ERROR applying update: {ex}");

            if (!parentStillRunning && (backedUpFiles.Count > 0 || createdFiles.Count > 0))
            {
                await RollbackAsync(backedUpFiles, createdFiles, options, log);
            }

            WriteResultMarker(options.ResultFilePath, new AppUpdateApplyResult
            {
                Success = false,
                TargetVersion = options.TargetVersion,
                FromVersion = options.FromVersion,
                StagingDirectory = stagingDirectory,
                ErrorMessage = ex.Message,
                LogPath = options.LogFilePath,
                TimestampUtc = DateTime.UtcNow
            }, log);

            // Never relaunch a duplicate instance if the parent process is still running
            if (!parentStillRunning && !options.NoRelaunch)
            {
                var restoredExecutable = Path.Combine(normalizedTarget, options.ExecutableName);
                if (File.Exists(restoredExecutable))
                {
                    UpdateArchiveExtractor.EnsureExecutablePermissions(restoredExecutable);
                    try
                    {
                        Launch(restoredExecutable, normalizedTarget, options, log);
                    }
                    catch (Exception relaunchError)
                    {
                        log.Write($"WARNING: Failed to start the previous version: {relaunchError}");
                    }
                }
            }

            return 1;
        }
    }

    /// <summary>
    /// Takes the program from before the rename (MakeItOffline.Avalonia) out of the install folder once Jo3ba is in
    /// it, so the old name never starts an old version. A copy stays in the backup, so a rollback brings it back.
    /// A program that cannot be removed only leaves a line in the log.
    /// </summary>
    private static void RetireLegacyProgram(string targetDirectory, string legacyName, string backupDirectory,
        List<(string RelativePath, string BackupPath, string TargetPath)> backedUpFiles, UpdaterLog log)
    {
        var legacy = Path.Combine(targetDirectory, legacyName);
        if (!File.Exists(legacy))
            return;

        try
        {
            var backup = Path.Combine(backupDirectory, legacyName);
            File.Copy(legacy, backup, overwrite: true);
            PreserveUnixMode(legacy, backup);
            File.Delete(legacy);
            backedUpFiles.Add((legacyName, backup, legacy));
            log.Write($"Removed {legacyName}; Jo3ba starts from its new name now.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write($"WARNING: Could not remove {legacyName}: {ex.Message}. It stays, but it is not updated again.");
        }
    }

    private static async Task<bool> WaitForParentExitAsync(int pid, int timeoutMs, UpdaterLog log)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (process.HasExited)
                {
                    log.Write($"Parent process {pid} exited after {sw.ElapsedMilliseconds}ms.");
                    return true;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                log.Write($"Parent process {pid} is no longer accessible ({ex.GetType().Name}) after {sw.ElapsedMilliseconds}ms.");
                return true;
            }

            await Task.Delay(150);
        }

        return false;
    }

    private static bool FilesMatch(string sourceFile, string targetFile)
    {
        try
        {
            if (new FileInfo(sourceFile).Length != new FileInfo(targetFile).Length)
                return false;
            if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(sourceFile) != File.GetUnixFileMode(targetFile))
                return false;

            using var source = File.OpenRead(sourceFile);
            using var target = File.OpenRead(targetFile);
            return SHA256.HashData(source).AsSpan().SequenceEqual(SHA256.HashData(target));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Never assume equality when comparison fails. Use the normal backup and retry path.
            return false;
        }
    }

    /// <summary>
    /// Replaces a target file via sibling temporary file + File.Move(overwrite: true) so POSIX rename(2)
    /// creates a fresh inode (preventing macOS arm64 SIGKILL code-signature invalidation and Linux ETXTBSY).
    /// </summary>
    private static async Task ReplaceFileAtomicWithRetryAsync(string sourceFile, string targetFile, AppUpdateApplyOptions options, UpdaterLog log)
    {
        Exception? lastException = null;
        var retries = Math.Max(1, options.CopyRetryCount);

        for (var attempt = 1; attempt <= retries; attempt++)
        {
            var tempFile = $"{targetFile}.mio-tmp-{Guid.NewGuid():N}";
            try
            {
                if (options.CopyFileOverride != null)
                {
                    options.CopyFileOverride(sourceFile, targetFile);
                }
                else
                {
                    File.Copy(sourceFile, tempFile, overwrite: true);
                    PreserveUnixMode(sourceFile, tempFile);
                    CommitReplacement(tempFile, targetFile, options, log);
                }
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                TryDelete(tempFile);
                lastException = ex;
                log.Write($"Replace retry {attempt}/{retries} failed for {Path.GetFileName(targetFile)}: {ex.Message}");
                if (attempt < retries)
                    await Task.Delay(options.RetryDelayMs);
            }
            catch
            {
                TryDelete(tempFile);
                throw;
            }
        }

        throw new IOException($"Could not replace {targetFile} after {retries} attempts. {lastException?.Message}", lastException);
    }

    private static void CommitReplacement(string tempFile, string targetFile, AppUpdateApplyOptions options, UpdaterLog log)
    {
        try
        {
            File.Move(tempFile, targetFile, overwrite: true);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() &&
            string.Equals(Path.GetFileName(targetFile), options.ExecutableName, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(targetFile))
        {
            // Windows can refuse to overwrite a mapped executable but still allow ReplaceFile
            // to rename the old image. Keep that rename on the install volume, even when
            // the staging directory and the transaction's rollback copy are on another drive.
            var previous = $"{tempFile}.old";
            log.Write($"Windows denied overwrite of {options.ExecutableName}. Trying replacement with a backup.");
            try
            {
                File.Replace(tempFile, targetFile, previous);
            }
            catch
            {
                // ReplaceFile can fail after renaming the original. This move is not yet
                // recorded in the transaction, so restore its name before the next retry.
                if (File.Exists(previous) && !File.Exists(targetFile))
                    File.Move(previous, targetFile);
                throw;
            }

            TryDelete(previous);
            if (File.Exists(previous))
                log.Write($"Windows still has the previous executable open at {previous}.");
        }
    }

    private static async Task RollbackAsync(
        List<(string RelativePath, string BackupPath, string TargetPath)> backedUpFiles,
        List<string> createdFiles,
        AppUpdateApplyOptions options,
        UpdaterLog log)
    {
        log.Write($"Rollback started: restoring {backedUpFiles.Count} files and removing {createdFiles.Count} new files.");

        foreach (var created in createdFiles)
        {
            try
            {
                if (File.Exists(created))
                    File.Delete(created);
            }
            catch (Exception ex)
            {
                log.Write($"Rollback warning: failed to remove created file {created}: {ex.Message}");
            }
        }

        foreach (var (_, backupPath, targetPath) in backedUpFiles)
        {
            if (!File.Exists(backupPath))
                continue;

            var restored = false;
            for (var attempt = 1; attempt <= 5 && !restored; attempt++)
            {
                var tempFile = $"{targetPath}.mio-rb-{Guid.NewGuid():N}";
                try
                {
                    File.Copy(backupPath, tempFile, overwrite: true);
                    PreserveUnixMode(backupPath, tempFile);
                    CommitReplacement(tempFile, targetPath, options, log);
                    restored = true;
                }
                catch (Exception ex)
                {
                    TryDelete(tempFile);
                    log.Write($"Rollback attempt {attempt}/5 failed for {targetPath}: {ex.Message}");
                    if (attempt < 5)
                        await Task.Delay(Math.Max(1, options.RetryDelayMs));
                }
            }
        }

        log.Write("Rollback finished.");
    }

    private static void PreserveUnixMode(string sourceFile, string targetFile)
    {
        if (OperatingSystem.IsWindows())
            return;

        try
        {
            var mode = File.GetUnixFileMode(sourceFile) & (UnixFileMode)0x1FF;
            if (mode != UnixFileMode.None)
                File.SetUnixFileMode(targetFile, mode);
        }
        catch
        {
            // Ignore on filesystems without Unix permissions
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch { }
    }

    private static void WriteResultMarker(string resultFilePath, AppUpdateApplyResult result, UpdaterLog log)
    {
        try
        {
            var parent = Path.GetDirectoryName(resultFilePath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(resultFilePath, json);
            log.Write($"Wrote update result marker: {resultFilePath} (Success={result.Success})");
        }
        catch (Exception ex)
        {
            log.Write($"WARNING: Failed to write update result marker: {ex.Message}");
        }
    }

    /// <summary>Starts the program. Throws when it cannot be started.</summary>
    private static void Launch(string executablePath, string workingDirectory, AppUpdateApplyOptions options, UpdaterLog log)
    {
        log.Write($"Relaunching application: {executablePath}");
        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false
        };
        using var process = (options.StartProcessOverride ?? Process.Start)(psi)
            ?? throw new InvalidOperationException($"{Path.GetFileName(executablePath)} could not be started.");
    }

    private sealed class UpdaterLog
    {
        private readonly string _path;

        public UpdaterLog(string path)
        {
            _path = path;
            try
            {
                var parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);
            }
            catch
            {
                // Best effort
            }
        }

        public void Write(string message)
        {
            try
            {
                var line = $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff}Z {message}{Environment.NewLine}";
                File.AppendAllText(_path, line);
            }
            catch
            {
                // Best effort
            }
        }
    }
}

/// <summary>
/// Which program an update starts. A Jo3ba release that the updater of a version from before the rename downloaded
/// holds the program twice: as MakeItOffline.Avalonia, which that updater looks for and starts, and as Jo3ba. Then
/// Jo3ba is installed and started, and the old name is left out.
/// </summary>
internal sealed record ProgramRename(string LaunchName, string? LegacyName)
{
    public const string BaseName = "Jo3ba";

    public static ProgramRename Plan(string sourceDirectory, string executableName)
    {
        var extension = executableName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? ".exe" : string.Empty;
        var current = BaseName + extension;
        var legacy = AppUpdateService.LegacyExecutableBaseName + extension;
        return File.Exists(Path.Combine(sourceDirectory, current))
            ? new ProgramRename(current, legacy)
            : new ProgramRename(executableName, null);
    }
}
