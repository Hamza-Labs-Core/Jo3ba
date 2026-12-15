using System;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;

namespace MakeItOffline.Avalonia.Services.Secrets;

/// <summary>
/// Linux: the freedesktop Secret Service (GNOME Keyring, KWallet), reached through libsecret's <c>secret-tool</c>.
/// The database keeps only a random reference (attributes service=Make-It-Offline, account=reference). The
/// password goes to <c>secret-tool</c> on its standard input and comes back on its standard output, so it is never
/// on a command line that other users could see.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxSecretServiceProtector : ISecretProtector
{
    private const string Tool = "secret-tool";
    private const string Service = "Make-It-Offline";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public string Scheme => "secretservice";

    /// <summary>Whether libsecret's tool is installed; without it the key file is used.</summary>
    public static bool IsAvailable() => DownloadService.IsToolAvailable(Tool);

    public string Protect(string secret)
    {
        var reference = Guid.NewGuid().ToString("N");
        var (code, _, error) = Run(secret, "store", "--label=Jo3ba site login", "service", Service, "account", reference);
        if (code != 0)
            throw new InvalidOperationException($"The Secret Service refused to save the password: {error.Trim()}");
        return reference;
    }

    public string Unprotect(string stored)
    {
        var (code, output, _) = Run(null, "lookup", "service", Service, "account", stored);
        if (code != 0)
            throw new SecretUnavailableException("The saved password is not in this computer's keyring.");
        return output.TrimEnd('\n');
    }

    public void Delete(string stored) => Run(null, "clear", "service", Service, "account", stored);

    private static (int Code, string Output, string Error) Run(string? input, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(Tool)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"{Tool} could not be started");
        if (input != null)
            process.StandardInput.Write(input);
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(Timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException($"{Tool} did not answer within {Timeout.TotalSeconds:0} seconds");
        }

        return (process.ExitCode, output.GetAwaiter().GetResult(), error.GetAwaiter().GetResult());
    }
}
