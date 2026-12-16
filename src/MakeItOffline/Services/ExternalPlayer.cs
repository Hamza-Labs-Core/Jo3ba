using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace MakeItOffline.Avalonia.Services;

/// <summary>A video player program found on this computer, offered in Settings → General → Playback.</summary>
public sealed record DetectedPlayer(string Name, string Path)
{
    public override string ToString() => $"{Name} ({Path})";
}

/// <summary>
/// Starts a video player program that the user chose, such as mpv, VLC, MPC-HC or IINA, and finds the ones
/// installed in the usual places. The program is started directly with an argument list, never through a shell.
/// </summary>
public static class ExternalPlayer
{
    /// <summary>Stands for the video file in the player's arguments.</summary>
    public const string FilePlaceholder = "{file}";

    /// <summary>
    /// Splits the arguments the way a command line does: spaces separate them, and double or single quotes keep
    /// spaces inside one. Returns null when a quote is not closed.
    /// </summary>
    public static IReadOnlyList<string>? SplitArguments(string? arguments)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(arguments))
            return result;

        var current = new StringBuilder();
        var inToken = false;
        char? quote = null;
        foreach (var c in arguments)
        {
            if (quote != null)
            {
                if (c == quote)
                    quote = null;
                else
                    current.Append(c);
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                inToken = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    inToken = false;
                }
            }
            else
            {
                current.Append(c);
                inToken = true;
            }
        }

        if (quote != null)
            return null;
        if (inToken)
            result.Add(current.ToString());
        return result;
    }

    /// <summary>
    /// The arguments for the player. An argument that is just <c>{file}</c> becomes every file, in order; one that
    /// contains it, like <c>--file={file}</c>, gets the first file. Without <c>{file}</c> the files come last.
    /// </summary>
    /// <exception cref="ArgumentException">A quote in <paramref name="arguments"/> is not closed.</exception>
    public static IReadOnlyList<string> BuildArguments(string? arguments, IReadOnlyList<string> files)
    {
        var tokens = SplitArguments(arguments) ?? throw new ArgumentException("A quote in the player arguments is not closed.", nameof(arguments));
        var result = new List<string>();
        var placed = false;
        foreach (var token in tokens)
        {
            if (token == FilePlaceholder)
            {
                result.AddRange(files);
                placed = true;
            }
            else if (token.Contains(FilePlaceholder, StringComparison.Ordinal))
            {
                result.Add(token.Replace(FilePlaceholder, files.Count > 0 ? files[0] : string.Empty, StringComparison.Ordinal));
                placed = true;
            }
            else
            {
                result.Add(token);
            }
        }

        if (!placed)
            result.AddRange(files);
        return result;
    }

    /// <summary>
    /// How to start <paramref name="program"/> for <paramref name="files"/>. A macOS app bundle (a folder ending in
    /// .app) is started with <c>open -a</c>, and the other arguments go to it after <c>--args</c>.
    /// </summary>
    public static ProcessStartInfo BuildStartInfo(string program, string? arguments, IReadOnlyList<string> files, bool isAppBundle = false)
    {
        var start = new ProcessStartInfo { UseShellExecute = false };
        if (isAppBundle)
        {
            var options = BuildArguments(arguments, []).Where(a => a.Length > 0).ToList();
            start.FileName = "open";
            start.ArgumentList.Add("-a");
            start.ArgumentList.Add(program);
            foreach (var file in files)
                start.ArgumentList.Add(file);
            if (options.Count > 0)
            {
                start.ArgumentList.Add("--args");
                foreach (var option in options)
                    start.ArgumentList.Add(option);
            }

            return start;
        }

        start.FileName = program;
        foreach (var argument in BuildArguments(arguments, files))
            start.ArgumentList.Add(argument);
        return start;
    }

    /// <summary>Whether <paramref name="path"/> is a macOS app bundle, such as /Applications/IINA.app.</summary>
    public static bool IsAppBundle(string path) =>
        path.TrimEnd('/').EndsWith(".app", StringComparison.OrdinalIgnoreCase);

    /// <summary>The players installed in the usual places of this system or found on the PATH.</summary>
    public static IReadOnlyList<DetectedPlayer> Detect()
    {
        var os = OperatingSystem.IsWindows() ? PlayerPlatform.Windows
            : OperatingSystem.IsMacOS() ? PlayerPlatform.MacOS
            : PlayerPlatform.Linux;
        var path = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return Detect(os, File.Exists, path, Environment.GetEnvironmentVariable);
    }

    /// <summary>The players found, one per player, the first place that has it.</summary>
    public static IReadOnlyList<DetectedPlayer> Detect(
        PlayerPlatform os, Func<string, bool> fileExists, IEnumerable<string> pathFolders, Func<string, string?> environment)
    {
        var folders = pathFolders.Select(f => f.Trim().Trim('"')).Where(f => f.Length > 0 && Path.IsPathFullyQualified(f)).ToList();
        var found = new List<DetectedPlayer>();
        foreach (var (name, places, programs) in Candidates(os, environment))
        {
            var candidates = places.Concat(folders.SelectMany(folder => programs.Select(program => Path.Combine(folder, program))));
            var match = candidates.FirstOrDefault(c => SafeExists(fileExists, c));
            if (match != null && found.All(f => !string.Equals(f.Path, match, StringComparison.OrdinalIgnoreCase)))
                found.Add(new DetectedPlayer(name, match));
        }

        return found;
    }

    private static bool SafeExists(Func<string, bool> fileExists, string path)
    {
        try
        {
            return fileExists(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static IEnumerable<(string Name, IEnumerable<string> Places, string[] Programs)> Candidates(
        PlayerPlatform os, Func<string, string?> environment)
    {
        switch (os)
        {
            case PlayerPlatform.Windows:
                {
                    var roots = new[] { environment("ProgramFiles"), environment("ProgramW6432"), environment("ProgramFiles(x86)") }
                        .Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var local = environment("LOCALAPPDATA");
                    var home = environment("USERPROFILE");
                    IEnumerable<string> Under(params string[] relative) =>
                        roots.SelectMany(root => relative.Select(r => Path.Combine(root, r)));
                    IEnumerable<string> Optional(string? root, string relative) =>
                        string.IsNullOrWhiteSpace(root) ? Array.Empty<string>() : new[] { Path.Combine(root, relative) };

                    yield return ("mpv", Under(@"mpv\mpv.exe")
                        .Concat(Optional(local, @"Programs\mpv\mpv.exe"))
                        .Concat(Optional(home, @"scoop\apps\mpv\current\mpv.exe")), ["mpv.exe"]);
                    yield return ("VLC", Under(@"VideoLAN\VLC\vlc.exe"), ["vlc.exe"]);
                    yield return ("MPC-HC", Under(@"MPC-HC\mpc-hc64.exe", @"MPC-HC\mpc-hc.exe",
                        @"K-Lite Codec Pack\MPC-HC64\mpc-hc64.exe", @"K-Lite Codec Pack\MPC-HC\mpc-hc.exe"), ["mpc-hc64.exe", "mpc-hc.exe"]);
                    yield return ("MPC-BE", Under(@"MPC-BE x64\mpc-be64.exe", @"MPC-BE\mpc-be.exe"), ["mpc-be64.exe", "mpc-be.exe"]);
                    yield return ("PotPlayer", Under(@"DAUM\PotPlayer\PotPlayerMini64.exe", @"DAUM\PotPlayer\PotPlayerMini.exe"), []);
                    break;
                }
            case PlayerPlatform.MacOS:
                yield return ("IINA", ["/Applications/IINA.app/Contents/MacOS/iina-cli"], ["iina"]);
                yield return ("mpv", ["/Applications/mpv.app/Contents/MacOS/mpv", "/opt/homebrew/bin/mpv", "/usr/local/bin/mpv"], ["mpv"]);
                yield return ("VLC", ["/Applications/VLC.app/Contents/MacOS/VLC"], ["vlc"]);
                break;
            default:
                yield return ("mpv", ["/usr/bin/mpv", "/snap/bin/mpv", "/var/lib/flatpak/exports/bin/io.mpv.Mpv"], ["mpv"]);
                yield return ("VLC", ["/usr/bin/vlc", "/snap/bin/vlc", "/var/lib/flatpak/exports/bin/org.videolan.VLC"], ["vlc"]);
                yield return ("Celluloid", ["/usr/bin/celluloid", "/var/lib/flatpak/exports/bin/io.github.celluloid_player.Celluloid"], ["celluloid"]);
                yield return ("SMPlayer", ["/usr/bin/smplayer"], ["smplayer"]);
                yield return ("Videos (Totem)", ["/usr/bin/totem"], ["totem"]);
                break;
        }
    }
}

/// <summary>The system whose usual install places <see cref="ExternalPlayer.Detect()"/> looks in.</summary>
public enum PlayerPlatform
{
    Windows,
    MacOS,
    Linux
}
