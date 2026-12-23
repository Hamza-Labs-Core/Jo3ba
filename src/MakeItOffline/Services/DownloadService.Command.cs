using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;

namespace MakeItOffline.Avalonia.Services;

/// <summary>The yt-dlp arguments a download of a video uses, for showing and testing them.</summary>
/// <param name="Options">The options as one line, for running.</param>
/// <param name="Address">The video's address, quoted.</param>
/// <param name="ProfileName">The profile they come from; null when the download follows Settings.</param>
/// <param name="TestLeaks">True when a download goes through a VPN route or a proxy list that a test would not use.</param>
/// <param name="Program">The downloader's name: yt-dlp, youtube-dl or yt-dlc.</param>
public sealed record VideoDownloadCommand(string Options, string Address, string? ProfileName, bool TestLeaks, string Program = "yt-dlp")
{
    /// <summary>The whole line with passwords and other secrets hidden, for the screen, the clipboard and the log.</summary>
    public string Shown => DownloadService.HideSecrets($"{Options} -- {Address}");

    /// <summary>The line of a test. Its options come last, so that none of a profile's own can undo them.</summary>
    public string TestArguments =>
        $"{Options} --simulate {(DownloaderChoice.IsYoutubeDl(Program) ? "--download-archive \"\"" : "--no-download-archive")} -- {Address}";
}

public partial class DownloadService
{
    /// <summary>Options whose value is a secret, in the spellings yt-dlp takes.</summary>
    private static readonly string[] SecretOptions =
        ["--password", "-p", "--username", "-u", "--video-password", "--ap-password", "--ap-username", "--twofactor", "-2", "--add-headers", "--add-header",
         "--client-certificate-password"];

    [GeneratedRegex("""(?<=^|\s)(?<option>-{1,2}[\w-]+)(?<between>\s+|=)(?<value>"(?:\\.|[^"\\])*"|'[^']*'|\S+)""")]
    private static partial Regex OptionWithValue();

    /// <summary>The arguments with the value of every secret option, and logins in addresses, replaced by ***.</summary>
    internal static string HideSecrets(string arguments) => ProxyList.RedactAll(OptionWithValue().Replace(arguments, match =>
        IsSecret(match.Groups["option"].Value)
            ? $"{match.Groups["option"].Value}{match.Groups["between"].Value}***"
            : match.Value));

    /// <summary>What YoutubeDLSharp adds to read a video's or a list's details.</summary>
    internal const string CheckArguments = "--dump-single-json --flat-playlist ";

    /// <summary>A yt-dlp command for a terminal, with passwords hidden.</summary>
    internal static string CommandText(YoutubeDLSharp.Options.OptionSet options, string url, string first = "", string? program = null) =>
        $"> {DownloaderChoice.Name(program)} " +
        HideSecrets($"{first}{YoutubeDlOptions.For(program, options).ToString().Trim()} -- \"{YtDlpCommandLine.EscapeValue(url)}\"");

    // yt-dlp also takes the start of a long option's name; hiding one value too many does no harm
    private static bool IsSecret(string option) => SecretOptions.Any(secret => option.Length > 2 && option.StartsWith("--", StringComparison.Ordinal)
        ? secret.StartsWith(option, StringComparison.Ordinal)
        : secret == option);

    /// <summary>
    /// The yt-dlp command a download of the video uses now: from its profile (its own, its channel's, a playlist's or a
    /// library folder's) or Settings. What Jo3ba adds while it downloads (a login, the VPN route) is not in it.
    /// </summary>
    public async Task<VideoDownloadCommand> DescribeCommandAsync(Video video)
    {
        ArgumentNullException.ThrowIfNull(video);
        SyncRunnerSettings();
        var saved = await _videoRepository.GetByUrlAsync(video.Url) ?? video;
        var defaults = await _videoRepository.GetDownloadDefaultsAsync(video.Url);
        var profile = saved.DownloadProfile ?? saved.Channel?.DownloadProfile
            ?? (saved.Id > 0 ? (await _videoRepository.GetPlaylistProfileAsync(saved.Id))?.Profile : null)
            ?? defaults?.FolderProfile;
        var place = saved.Id > 0 ? await _videoRepository.GetPlaylistPlaceAsync(saved.Id) : null;
        var ownNames = saved.Channel?.FileNameRules ?? place?.Rules;
        var options = BuildDownloadOptions(profile, false, ExternalDownloaderDetector.Resolve(_settings, profile, _logger), ownNames, place);

        var output = options.Output ?? Path.Combine(DownloadFolder, "%(title)s.%(ext)s");
        var playlistFolder = saved.Id > 0 && string.IsNullOrWhiteSpace(saved.Channel?.DownloadFolder)
            ? await _videoRepository.GetPlaylistDownloadFolderAsync(saved.Id)
            : null;
        options.Output = OrganizeOutputPath(output, DownloadFolder, saved.Channel?.Name, saved.Channel?.DownloadFolder, playlistFolder);
        var fileNames = FileNameTemplate.Resolve(ownNames, profile?.GetFileNameRules(), _settings.Download?.FileNames).Rules;
        if (profile?.OnlyCustomArguments != true)
            DownloadArchive.ApplyBesideVideos(options, _settings.Download, skipLibrary: false);
        ApplyTypeOutputs(options, profile, fileNames, options.Output);
        UseTemporaryFolder(options, fileNames, _settings.YtDlpPath);

        var address = $"\"{video.Url.Trim().Replace("\"", "%22", StringComparison.Ordinal).TrimEnd('\\')}\"";
        var leaks = VpnRoutes.UsesVpn(defaults?.Route, _settings.VpnGateways) || _settings.Proxy is { RotatesList: true };
        _logger.LogInformation("Showing the yt-dlp command of video {VideoId}: Profile={Profile}, OnRoute={OnRoute}",
            saved.Id, profile?.Name ?? "(Settings)", leaks);
        return new VideoDownloadCommand(YoutubeDlOptions.For(_settings.YtDlpPath, options).ToString().Trim(), address, profile?.Name, leaks,
            DownloaderChoice.Name(_settings.YtDlpPath));
    }
}
