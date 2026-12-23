using System;
using System.Collections.Generic;
using System.Linq;
using MakeItOffline.Avalonia.Models;
using YoutubeDLSharp.Options;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// yt-dlp options from Settings that Tartube has in its download options: overwriting and the file time (DL48),
/// internet shortcut files (DL50), the JavaScript runtime (DL57), .netrc and yt-dlp's own config file, and the
/// logins that go in a config file of the download (DL51).
/// </summary>
public static class DownloadExtras
{
    /// <summary>
    /// "Don't overwrite files" adds <c>--no-overwrites</c> after YoutubeDLSharp's <c>--force-overwrites</c>, so it
    /// wins; "use the server's file time" off adds <c>--no-mtime</c>.
    /// </summary>
    public static void ApplyFileRules(OptionSet options, DownloadSettings? download)
    {
        if (download == null)
            return;
        if (download.NoOverwrites)
            options.AddCustomOption("--no-overwrites", true);
        if (!download.UseServerFileTime)
            options.AddCustomOption("--no-mtime", true);
    }

    /// <summary>The yt-dlp option that writes <paramref name="shortcut"/>, or null for none.</summary>
    public static string? ShortcutOption(InternetShortcut shortcut) => shortcut switch
    {
        InternetShortcut.ForThisSystem => "--write-link",
        InternetShortcut.Url => "--write-url-link",
        InternetShortcut.Webloc => "--write-webloc-link",
        InternetShortcut.Desktop => "--write-desktop-link",
        _ => null
    };

    /// <summary>Adds the option that writes the internet shortcut chosen in Settings.</summary>
    public static void ApplyShortcut(OptionSet options, DownloadSettings? download)
    {
        if (download != null && ShortcutOption(download.InternetShortcut) is { } option)
            options.AddCustomOption(option, true);
    }

    /// <summary>yt-dlp's name of a runtime.</summary>
    public static string RuntimeName(JavaScriptRuntime runtime) => runtime switch
    {
        JavaScriptRuntime.Deno => "deno",
        JavaScriptRuntime.Bun => "bun",
        JavaScriptRuntime.QuickJs => "quickjs",
        _ => "node"
    };

    /// <summary>
    /// The <c>--js-runtimes</c> value for the chosen runtime and its path ("bun", "deno:C:\Tools\deno.exe"), or null
    /// when yt-dlp is too old for the option. Automatic adds Node.js beside the Deno yt-dlp uses by itself.
    /// </summary>
    public static string? JavaScriptRuntimeValue(JavaScriptRuntime runtime, string? path, bool supported)
    {
        if (!supported)
            return null;
        var name = RuntimeName(runtime);
        return runtime == JavaScriptRuntime.Automatic || string.IsNullOrWhiteSpace(path) ? name : $"{name}:{path.Trim()}";
    }

    /// <summary>
    /// Adds the JavaScript runtime. A runtime other than Deno is chosen with <c>--no-js-runtimes</c> first, as yt-dlp
    /// would otherwise prefer the Deno it enables by itself.
    /// </summary>
    public static void ApplyJavaScriptRuntime(OptionSet options, AppSettings settings, ILoggerService? logger = null)
    {
        foreach (var (option, value) in RuntimeOptions(settings, logger))
        {
            if (value == null)
                options.AddCustomOption(option, true);
            else
                options.AddCustomOption(option, value);
        }
    }

    internal static IEnumerable<(string Option, string? Value)> RuntimeOptions(AppSettings settings, ILoggerService? logger = null)
    {
        var supported = !DownloaderChoice.IsYoutubeDl(settings.YtDlpPath) && YtDlpOutput.SupportsJavaScriptRuntimes(settings.Update?.InstalledYtDlpVersion);
        var value = JavaScriptRuntimeValue(settings.JavaScriptRuntime, settings.JavaScriptRuntimePath, supported);
        if (value == null)
        {
            if (settings.JavaScriptRuntime != JavaScriptRuntime.Automatic)
                logger?.LogWarning("JavaScript runtime {Runtime} not passed: yt-dlp {Version} has no --js-runtimes",
                    settings.JavaScriptRuntime, settings.Update?.InstalledYtDlpVersion ?? "(unknown)");
            yield break;
        }

        if (settings.JavaScriptRuntime is not (JavaScriptRuntime.Automatic or JavaScriptRuntime.Deno))
            yield return ("--no-js-runtimes", null);
        yield return ("--js-runtimes", value);
    }

    /// <summary>
    /// <c>--netrc</c> (with its place) and yt-dlp's own config file, when Settings → Network asks for them. These hold
    /// no secret on the command line: the .netrc and config files are the user's own.
    /// </summary>
    public static void ApplyNetrcAndConfigFile(OptionSet options, OtherLoginSettings? other, ILoggerService? logger = null,
        Func<string, bool>? fileExists = null)
    {
        if (other == null)
            return;

        if (other.UseNetrc)
        {
            options.AddCustomOption("--netrc", true);
            if (!string.IsNullOrWhiteSpace(other.NetrcLocation))
                options.AddCustomOption("--netrc-location", other.NetrcLocation.Trim());
        }

        if (other.UseYtDlpConfigFile)
        {
            var file = YtDlpConfigFile.Resolve(other.YtDlpConfigFilePath, fileExists);
            if (file != null)
                options.AddCustomOption("--config-locations", file);
            else
                logger?.LogWarning("yt-dlp's config file is not used: {Place} was not found",
                    string.IsNullOrWhiteSpace(other.YtDlpConfigFilePath) ? "no config file in yt-dlp's usual places" : other.YtDlpConfigFilePath);
        }
    }

    /// <summary>A line of a login config file: the option, its value and whether the value must be hidden.</summary>
    public sealed record LoginArgument(string Option, string Value, bool IsSecret);

    /// <summary>
    /// The logins of Settings → Network → Other logins that go in the download's config file. <paramref name="unprotect"/>
    /// reads a value the secret store kept (null when it cannot be read); such a value is left out.
    /// </summary>
    public static IReadOnlyList<LoginArgument> LoginArguments(OtherLoginSettings? other, Func<string, string?> unprotect)
    {
        var arguments = new List<LoginArgument>();
        if (other == null)
            return arguments;

        void AddSecret(string option, string? stored)
        {
            if (string.IsNullOrEmpty(stored))
                return;
            var value = unprotect(stored);
            if (!string.IsNullOrEmpty(value))
                arguments.Add(new LoginArgument(option, value, true));
        }

        AddSecret("--video-password", other.ProtectedVideoPassword);
        AddSecret("--twofactor", other.ProtectedTwoFactorCode);
        if (!string.IsNullOrWhiteSpace(other.AdobePassProvider))
        {
            arguments.Add(new LoginArgument("--ap-mso", other.AdobePassProvider.Trim(), false));
            if (!string.IsNullOrWhiteSpace(other.AdobePassUsername))
                arguments.Add(new LoginArgument("--ap-username", other.AdobePassUsername.Trim(), false));
            AddSecret("--ap-password", other.ProtectedAdobePassPassword);
        }

        return arguments;
    }

    /// <summary>The secrets among <paramref name="arguments"/>, one per line, to hide in what yt-dlp prints.</summary>
    public static string? Secrets(IEnumerable<LoginArgument> arguments, string? alsoHide = null)
    {
        var secrets = arguments.Where(a => a.IsSecret).Select(a => a.Value).Prepend(alsoHide)
            .Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
        return secrets.Count == 0 ? null : string.Join('\n', secrets);
    }
}
