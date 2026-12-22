using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Automation;
using MakeItOffline.Avalonia.Services;

namespace MakeItOffline.Cli;

/// <summary>
/// Talks to the application that uses the same data folder.
/// </summary>
internal sealed class AppClient
{
    // A busy application can take a while to answer
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ConnectAttempt = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(30);

    private readonly string _channel = AutomationChannel.GetName(AppPaths.LocalRoot);

    /// <summary>
    /// Send a command. Returns null when the application is not running.
    /// </summary>
    public async Task<AutomationResponse?> SendAsync(string[] args)
    {
        if (!AutomationChannel.Exists(_channel))
        {
            return null;
        }

        await using var pipe = new NamedPipeClientStream(
            ".", _channel, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        if (!await ConnectAsync(pipe))
        {
            return null;
        }

        try
        {
            await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true);
            using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);

            await writer.WriteLineAsync(JsonSerializer.Serialize(new AutomationRequest(args, Environment.CurrentDirectory)));
            await writer.FlushAsync();

            var line = await reader.ReadLineAsync();
            return line == null ? null : JsonSerializer.Deserialize<AutomationResponse>(line);
        }
        catch (IOException)
        {
            // The application closed while it was asked
            return null;
        }
    }

    /// <summary>
    /// Wait for an application that is busy, but not for one that is gone.
    /// </summary>
    private async Task<bool> ConnectAsync(NamedPipeClientStream pipe)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < ConnectTimeout)
        {
            try
            {
                await pipe.ConnectAsync((int)ConnectAttempt.TotalMilliseconds);
                return true;
            }
            catch (TimeoutException)
            {
                if (!AutomationChannel.Exists(_channel) || AutomationChannel.IsAbandoned(_channel))
                {
                    return false;
                }
            }
            catch (IOException)
            {
                return false;
            }
        }

        return false;
    }

    public async Task<bool> IsReadyAsync()
    {
        var status = await SendAsync(["status"]);
        return status is { Ok: true } && status.Message.StartsWith("ready", StringComparison.Ordinal);
    }

    /// <summary>
    /// Start the application and wait until it can be controlled.
    /// </summary>
    public async Task<string> StartAsync(bool headless)
    {
        if (await IsReadyAsync())
        {
            return "Already running";
        }

        StartProcess(headless);

        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < StartTimeout)
        {
            if (await IsReadyAsync())
            {
                return $"Started in {watch.Elapsed.TotalSeconds:0.0} s";
            }

            await Task.Delay(200);
        }

        throw new AutomationException($"The application did not start within {StartTimeout.TotalSeconds:0} s. See the logs in {AppPaths.LocalRoot}.");
    }

    public async Task<string> StopAsync()
    {
        if (await SendAsync(["exit"]) == null)
        {
            return "Not running";
        }

        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < StopTimeout)
        {
            if (await SendAsync(["status"]) == null)
            {
                return "Stopped";
            }

            await Task.Delay(100);
        }

        throw new AutomationException("The application is still running");
    }

    private static void StartProcess(bool headless)
    {
        var name = Path.Combine(AppContext.BaseDirectory, "Jo3ba");
        var executable = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var arguments = headless ? "--headless" : string.Empty;

        if (!File.Exists(executable))
        {
            throw new AutomationException($"Cannot find {executable}");
        }

        // The application must not hold on to the streams of this process, or callers would wait for it to end
        var startInfo = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(executable, arguments) { UseShellExecute = true }
            : new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", "nohup \"$0\" \"$@\" >/dev/null 2>&1 &", executable } };
        if (!OperatingSystem.IsWindows() && headless)
            startInfo.ArgumentList.Add(arguments);
        startInfo.WorkingDirectory = AppContext.BaseDirectory;

        Process.Start(startInfo);
    }
}
