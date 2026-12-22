using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.Versioning;
using System.Security;
using System.Text;
using System.Threading.Tasks;
using Serilog;

namespace MakeItOffline.Avalonia.Services.DesktopNotifications;

/// <summary>
/// The notifier for this computer. With external programs suppressed (tests, headless runs) nothing is shown; the
/// gate still records what would have been (<see cref="DesktopNotificationGate.LastNotified"/>).
/// </summary>
public static class DesktopNotifiers
{
    public static IDesktopNotifier? CreateDefault()
    {
        if (SystemShell.IsSuppressed)
            return null;
        if (OperatingSystem.IsWindows())
            return new WindowsToastNotifier();
        if (OperatingSystem.IsMacOS())
            return new MacNotifier();
        if (OperatingSystem.IsLinux())
            return new LinuxNotifier();
        return null;
    }

    /// <summary>
    /// Runs a program with input on its standard input, off the UI thread; returns its output. A program still running
    /// after <paramref name="timeout"/> is ended: the code is -1, the error "timed out", and the output what it wrote
    /// until then.
    /// </summary>
    internal static async Task<(int Code, string Output, string Error)> RunAsync(string program, string? input, TimeSpan timeout, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(program)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (input != null)
            startInfo.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"{program} could not be started");
        if (input != null)
            await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var cancel = new System.Threading.CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // It ended by itself in the meantime
            }

            // Its pipes close once it is gone; what it wrote before tells how far it got
            var partial = await Task.WhenAny(output, Task.Delay(TimeSpan.FromSeconds(2))) == output ? await output : string.Empty;
            return (-1, partial, "timed out");
        }

        return (process.ExitCode, await output, await error);
    }

    internal static void Run(string name, Func<Task> show)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await show();
            }
            catch (Exception ex)
            {
                Log.Warning("The {Notifier} notification could not be shown: {ErrorType}: {Message}", name, ex.GetType().Name, ex.Message);
            }
        });
    }
}

/// <summary>
/// Windows: a toast through the Windows Runtime notification API, run by Windows PowerShell (no extra package and no
/// Windows-only build). The script comes on standard input, so the text is never on a command line. A click is seen
/// while the script waits (<see cref="ClickWait"/>); a click later from the Action Center only opens the notification.
/// The script says "shown" once Windows has the toast, so a process that is slow to end after that (a busy computer)
/// is not reported as a failed toast.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsToastNotifier : IDesktopNotifier
{
    /// <summary>How long the script waits for a click on the toast.</summary>
    internal static readonly TimeSpan ClickWait = TimeSpan.FromSeconds(20);

    /// <summary>
    /// How long the script may run in all: Windows PowerShell starting and loading the Windows Runtime types can take
    /// many seconds while downloads keep the computer busy, on top of <see cref="ClickWait"/>.
    /// </summary>
    internal static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(75);

    public string Name => "windows-toast";

    public void Show(DesktopNotification notification, Action onClick) => DesktopNotifiers.Run(Name, async () =>
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (code, output, error) = await DesktopNotifiers.RunAsync("powershell.exe", BuildScript(notification.Title, notification.Body),
            ProcessTimeout, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-Command", "-");
        LogResult(code, output, error, watch.Elapsed, onClick);
    });

    /// <summary>Logs how the toast script ended, and passes on a click.</summary>
    internal static void LogResult(int code, string output, string error, TimeSpan elapsed, Action onClick)
    {
        var shown = output.Contains("shown", StringComparison.Ordinal);
        if (output.Contains("activated", StringComparison.Ordinal))
        {
            onClick();
            return;
        }

        if (code == 0)
            Log.Debug("Windows toast shown; its script ended after {Seconds:0.0} s", elapsed.TotalSeconds);
        else if (shown)
            Log.Information("Windows toast shown, but its script did not end in time ({Seconds:0.0} s; {Error}); ended it",
                elapsed.TotalSeconds, error.Trim());
        else
            Log.Warning("Windows toast failed after {Seconds:0.0} s: {Error}", elapsed.TotalSeconds, error.Trim());
    }

    /// <summary>
    /// The PowerShell that shows the toast. Titles come from websites, so none of their text is in the script: the
    /// toast is passed as Base64. PowerShell also ends a quoted string at typographic quotes (’), so quoting is not
    /// enough, and it reads its input in the console's code page, which garbles other alphabets.
    /// </summary>
    internal static string BuildScript(string title, string body)
    {
        // Characters XML does not allow would make Windows refuse the whole toast
        static string Text(string value) => SecurityElement.Escape(string.Concat(value.EnumerateRunes()
            .Where(r => r.Value is '\t' or '\n' or '\r' or >= 0x20 and not (0xFFFD or 0xFFFE or 0xFFFF)))) ?? string.Empty;
        var xml = $"<toast><visual><binding template=\"ToastGeneric\"><text>{Text(title)}</text><text>{Text(body)}</text></binding></visual></toast>";
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(xml));
        return string.Join("\n",
            "$ErrorActionPreference = 'Stop'",
            "[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null",
            "[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] | Out-Null",
            "$xml = New-Object Windows.Data.Xml.Dom.XmlDocument",
            $"$xml.LoadXml([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{encoded}')))",
            "$toast = New-Object Windows.UI.Notifications.ToastNotification $xml",
            "$appId = '{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe'",
            "$notifier = [Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier($appId)",
            "Register-ObjectEvent -InputObject $toast -EventName Activated -SourceIdentifier MioActivated | Out-Null",
            "$notifier.Show($toast)",
            "'shown'",
            $"if (Wait-Event -SourceIdentifier MioActivated -Timeout {(int)ClickWait.TotalSeconds}) {{ 'activated' }}",
            "Unregister-Event -SourceIdentifier MioActivated -ErrorAction SilentlyContinue",
            "exit 0",
            "");
    }
}

/// <summary>macOS: Notification Center through AppleScript's "display notification", the script on standard input.</summary>
[SupportedOSPlatform("macos")]
public sealed class MacNotifier : IDesktopNotifier
{
    public string Name => "osascript";

    public void Show(DesktopNotification notification, Action onClick) => DesktopNotifiers.Run(Name, async () =>
    {
        var (code, _, error) = await DesktopNotifiers.RunAsync("osascript", BuildScript(notification.Title, notification.Body), TimeSpan.FromSeconds(15), "-");
        if (code != 0)
            Log.Warning("macOS notification failed: {Error}", error.Trim());
    });

    internal static string BuildScript(string title, string body)
    {
        static string Quote(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        return $"display notification {Quote(body)} with title {Quote(title)}\n";
    }
}

/// <summary>
/// Linux: org.freedesktop.Notifications through libnotify's notify-send, with a "Show" action where it is supported
/// (libnotify 0.7.9 and later), which tells the app about a click.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxNotifier : IDesktopNotifier
{
    public string Name => "notify-send";

    public void Show(DesktopNotification notification, Action onClick) => DesktopNotifiers.Run(Name, async () =>
    {
        var (code, output, error) = await DesktopNotifiers.RunAsync("notify-send", null, TimeSpan.FromMinutes(2),
            "--app-name=Jo3ba", "--action=default=Show", "--wait", notification.Title, notification.Body);
        if (code == 0 && output.Contains("default", StringComparison.Ordinal))
        {
            onClick();
            return;
        }

        if (code != 0)
        {
            // An older notify-send without actions
            (code, _, error) = await DesktopNotifiers.RunAsync("notify-send", null, TimeSpan.FromSeconds(15),
                "--app-name=Jo3ba", notification.Title, notification.Body);
            if (code != 0)
                Log.Warning("Linux notification failed: {Error}", error.Trim());
        }
    });
}
