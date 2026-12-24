using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>One line of the system information: what it is and its value.</summary>
public sealed record SystemInfoItem(string Label, string Value) : ShownRecord;

/// <summary>
/// The system information shown in About and copied for bug reports: Jo3ba's version, the tools it runs with their
/// versions and paths, the OS, and its folders. Nothing else about the computer or the user is collected.
/// </summary>
public static class SystemInfo
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(2);
    private const int MaxTestOutput = 200_000;
    private static readonly Regex VersionPattern = new(@"\d+(\.\d+)+[\w.\-+]*", RegexOptions.Compiled);

    /// <summary>Finds a program from a configured path or the PATH; null when it is not there.</summary>
    public delegate string? Resolver(string? configuredPath, string name);

    /// <summary>Runs a program with arguments and returns what it printed, or null when it could not run.</summary>
    public delegate Task<string?> Runner(string path, string arguments, CancellationToken cancellationToken);

    /// <summary>Collects every line. Each tool is asked for its version at the same time, with a time limit.</summary>
    public static async Task<IReadOnlyList<SystemInfoItem>> CollectAsync(
        AppSettings? settings,
        string appVersion,
        Resolver? resolve = null,
        Runner? run = null,
        Func<string?>? libVlcVersion = null,
        Func<string?>? libVlcFolder = null,
        CancellationToken cancellationToken = default)
    {
        resolve ??= (configured, name) => FfmpegSplitMediaTool.ResolveExecutable(configured, name);
        run ??= RunAsync;
        var logger = LoggerService.ForContext(nameof(SystemInfo));

        var ytDlp = ToolAsync(resolve(settings?.YtDlpPath, "yt-dlp"), "--version", run, cancellationToken);
        var ffmpeg = ToolAsync(resolve(settings?.FFmpegPath, "ffmpeg"), "-version", run, cancellationToken);
        var node = ToolAsync(resolve(null, "node"), "--version", run, cancellationToken);
        var deno = ToolAsync(resolve(null, "deno"), "--version", run, cancellationToken);
        await Task.WhenAll(ytDlp, ffmpeg, node, deno);

        var vlcVersion = (libVlcVersion ?? (() => VideoPlayerService.LoadedLibVlcVersion))();
        var vlcFolder = (libVlcFolder ?? (() => VideoPlayerService.BundledLibVlcDirectory))();
        var items = new List<SystemInfoItem>
        {
            new(Loc.T("SystemInfo.Jo3ba"), appVersion),
            new(Loc.T("SystemInfo.OperatingSystem"), $"{RuntimeInformation.OSDescription.Trim()} ({RuntimeInformation.OSArchitecture})"),
            new(Loc.T("SystemInfo.DotNet"), RuntimeInformation.FrameworkDescription),
            new("yt-dlp", ytDlp.Result),
            new("FFmpeg", ffmpeg.Result),
            new("LibVLC", Describe(vlcVersion ?? Loc.T("SystemInfo.NotLoadedYet"), vlcFolder ?? Loc.T("SystemInfo.SystemVlc"))),
            new("Node.js", node.Result),
            new("Deno", deno.Result),
            new(Loc.T("SystemInfo.DownloadFolder"), settings?.DownloadFolder ?? AppPaths.DefaultDownloadFolder),
            new(Loc.T("SystemInfo.SettingsFolder"), AppPaths.RoamingDataFolder),
            new(Loc.T("SystemInfo.DataFolder"), AppPaths.LocalDataFolder)
        };

        logger.LogInformation("System information collected: {Lines}", string.Join(" | ", items.Select(i => $"{i.Label}={i.Value}")));
        return items;
    }

    /// <summary>Runs a program with separate arguments; returns its exit code and what it printed (output and errors).</summary>
    public delegate Task<(int ExitCode, string Output)> CommandRunner(string path, IReadOnlyList<string> arguments, CancellationToken cancellationToken);

    /// <summary>
    /// Tests a yt-dlp command, as Tartube's Test system command: runs the yt-dlp Jo3ba uses with these arguments and
    /// returns the command, what it printed and its exit code. Nothing else is added to the command.
    /// </summary>
    public static async Task<string> TestYtDlpAsync(
        AppSettings? settings,
        string? arguments,
        Resolver? resolve = null,
        CommandRunner? run = null,
        CancellationToken cancellationToken = default)
    {
        resolve ??= (configured, name) => FfmpegSplitMediaTool.ResolveExecutable(configured, name);
        run ??= RunCommandAsync;
        var logger = LoggerService.ForContext(nameof(SystemInfo));
        var path = resolve(settings?.YtDlpPath, "yt-dlp");
        if (string.IsNullOrEmpty(path))
            return Loc.T("SystemInfo.YtDlpNotFound");

        var tokens = ProfileValidator.Tokenize(arguments ?? string.Empty);
        var command = $"{path} {string.Join(' ', tokens.Select(t => t.Contains(' ') ? $"\"{t}\"" : t))}".TrimEnd();
        logger.LogInformation("Testing a yt-dlp command: {Command}", command);
        try
        {
            var (exitCode, output) = await run(path, tokens, cancellationToken);
            if (output.Length > MaxTestOutput)
                output = output[..MaxTestOutput] + Environment.NewLine + "…";
            logger.LogInformation("yt-dlp test command ended: ExitCode={ExitCode}, OutputLength={Length}", exitCode, output.Length);
            return $"$ {command}{Environment.NewLine}{output.TrimEnd()}{Environment.NewLine}{Loc.F("SystemInfo.ExitCode", exitCode)}";
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("yt-dlp test command timed out: {Command}", command);
            return $"$ {command}{Environment.NewLine}{Loc.T("SystemInfo.TestTimedOut")}";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("yt-dlp test command failed to start: {Error}", ex.Message);
            return $"$ {command}{Environment.NewLine}{Loc.F("SystemInfo.TestFailed", ex.Message)}";
        }
    }

    /// <summary>
    /// Runs yt-dlp with the arguments of a video's download, but with <c>--simulate</c>: it reads the video and picks the
    /// formats, and writes nothing. Returns what it printed and its exit code, with secrets hidden.
    /// </summary>
    public static async Task<string> SimulateAsync(
        AppSettings? settings, VideoDownloadCommand command, Resolver? resolve = null, Runner? run = null, CancellationToken cancellationToken = default)
    {
        resolve ??= (configured, name) => FfmpegSplitMediaTool.ResolveExecutable(configured, name);
        var logger = LoggerService.ForContext(nameof(SystemInfo));
        var path = resolve(settings?.YtDlpPath, "yt-dlp");
        if (string.IsNullOrEmpty(path))
            return Loc.T("SystemInfo.YtDlpNotFound");

        logger.LogInformation("Testing the download command of a video with --simulate: {Command}", command.Shown);
        try
        {
            var output = DownloadService.HideSecrets(run != null
                ? await run(path, command.TestArguments, cancellationToken) ?? string.Empty
                : await RunLineAsync(path, command.TestArguments, cancellationToken));
            return output.Length > MaxTestOutput ? output[..MaxTestOutput] + Environment.NewLine + "…" : output.TrimEnd();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("The test of a video's download command timed out");
            return Loc.T("SystemInfo.TestTimedOut");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("The test of a video's download command failed to start: {Error}", ex.Message);
            return Loc.F("SystemInfo.TestFailed", ex.Message);
        }
    }

    private static async Task<string> RunLineAsync(string path, string arguments, CancellationToken cancellationToken)
    {
        var (exitCode, output) = await RunProcessAsync(new ProcessStartInfo { FileName = path, Arguments = arguments }, cancellationToken);
        return $"{output.TrimEnd()}{Environment.NewLine}{Loc.F("SystemInfo.ExitCode", exitCode)}";
    }

    /// <summary>The lines as plain text, one "Label: value" a line, for the clipboard.</summary>
    public static string ToText(IEnumerable<SystemInfoItem> items)
    {
        var text = new StringBuilder();
        foreach (var item in items)
            text.Append(item.Label).Append(": ").AppendLine(item.Value);
        return text.ToString().TrimEnd();
    }

    /// <summary>The version in what a tool printed for its version: "ffmpeg version 7.1-full_build" is 7.1-full_build.</summary>
    public static string? VersionIn(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return null;

        var first = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        if (first == null)
            return null;

        var match = VersionPattern.Match(first);
        return match.Success ? match.Value : first;
    }

    private static async Task<string> ToolAsync(string? path, string arguments, Runner run, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(path))
            return Loc.T("SystemInfo.NotFound");

        string? version;
        try
        {
            version = VersionIn(await run(path, arguments, cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LoggerService.ForContext(nameof(SystemInfo)).LogWarning("Version check failed for {Path}: {Error}", path, ex.Message);
            version = null;
        }

        return Describe(version ?? Loc.T("SystemInfo.VersionUnknown"), path);
    }

    private static string Describe(string version, string place) => $"{version} — {place}";

    private static Task<(int ExitCode, string Output)> RunCommandAsync(string path, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo { FileName = path };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        return RunProcessAsync(start, cancellationToken);
    }

    private static async Task<(int ExitCode, string Output)> RunProcessAsync(ProcessStartInfo start, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TestTimeout);
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;

        using var process = Process.Start(start) ?? throw new InvalidOperationException(start.FileName);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var text = (await output) + (await errors);
            return (process.ExitCode, text);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
    }

    private static async Task<string?> RunAsync(string path, string arguments, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ToolTimeout);
        var start = new ProcessStartInfo
        {
            FileName = path,
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(start);
        if (process == null)
            return null;

        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            _ = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return await output;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return null;
        }
    }
}
