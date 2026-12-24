using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>How serious a problem with a setting is.</summary>
public enum SettingsProblemLevel
{
    /// <summary>Worth knowing, but the setting can be saved.</summary>
    Warning,

    /// <summary>The setting cannot work like this; nothing is saved until it is fixed.</summary>
    Error
}

/// <summary>A problem with one field of Settings, shown under that field.</summary>
public sealed record SettingsProblem(string Field, string Message, SettingsProblemLevel Level)
{
    public bool IsError => Level == SettingsProblemLevel.Error;
}

/// <summary>The fields Settings checks. Each one shows its own problem under it.</summary>
public static class SettingsFields
{
    public const string DownloadFolder = nameof(DownloadFolder);
    public const string YtDlpPath = nameof(YtDlpPath);
    public const string FFmpegPath = nameof(FFmpegPath);
    public const string SponsorBlockApiUrl = nameof(SponsorBlockApiUrl);
    public const string VpnGateways = nameof(VpnGateways);
    public const string VpnCountries = nameof(VpnCountries);
    public const string Proxy = nameof(Proxy);
    public const string ProxyList = nameof(ProxyList);
    public const string NetworkLimits = nameof(NetworkLimits);
    public const string SourceAddress = nameof(SourceAddress);
    public const string GeoBypass = nameof(GeoBypass);
    public const string GeoVerificationProxy = nameof(GeoVerificationProxy);
    public const string UserAgent = nameof(UserAgent);
    public const string Referer = nameof(Referer);
    public const string SkipCertificateChecks = nameof(SkipCertificateChecks);
    public const string DownloadPause = nameof(DownloadPause);
    public const string YtDlpWaits = nameof(YtDlpWaits);
    public const string StalledDownloads = nameof(StalledDownloads);
    public const string FormatListingArguments = nameof(FormatListingArguments);
    public const string SubtitleListingArguments = nameof(SubtitleListingArguments);
    public const string BandwidthSchedule = nameof(BandwidthSchedule);
    public const string Splunk = nameof(Splunk);
    public const string ExternalPlayer = nameof(ExternalPlayer);
    public const string FileNames = nameof(FileNames);
    public const string JavaScriptRuntime = nameof(JavaScriptRuntime);
    public const string OtherLogins = nameof(OtherLogins);
}

/// <summary>
/// Checks the values of Settings as people type them, in plain words.
/// </summary>
public sealed partial class SettingsValidator
{
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, bool> _directoryExists;

    public SettingsValidator(Func<string, bool>? fileExists = null, Func<string, bool>? directoryExists = null)
    {
        _fileExists = fileExists ?? File.Exists;
        _directoryExists = directoryExists ?? Directory.Exists;
    }

    public IReadOnlyList<SettingsProblem> Validate(AppSettings settings)
    {
        var problems = new List<SettingsProblem>();
        CheckDownloadFolder(settings.DownloadFolder, problems);
        CheckTool(SettingsFields.YtDlpPath, settings.YtDlpPath, "yt-dlp", problems);
        if (DownloaderChoice.Note(settings.YtDlpPath, settings) is { } downloader && problems.All(p => p.Field != SettingsFields.YtDlpPath))
            problems.Add(Warning(SettingsFields.YtDlpPath, downloader));
        CheckJavaScriptRuntime(settings, problems);
        CheckOtherLogins(settings.OtherLogins, problems);
        CheckTool(SettingsFields.FFmpegPath, settings.FFmpegPath, "ffmpeg", problems);
        CheckSponsorBlockServer(settings.Download?.SponsorBlockApiUrl, problems);
        CheckGateways(settings.VpnGateways, problems);
        CheckCountries(settings.VpnCountries, problems);
        CheckProxy(settings.Proxy, problems);
        CheckNetworkOptions(settings.Network, problems);
        CheckPacing(settings, problems);
        CheckBandwidthSchedule(settings.Bandwidth, problems);
        CheckSplunk(settings.Splunk, problems);
        CheckExternalPlayer(settings, problems);
        CheckFileNames(settings.Download?.FileNames, problems);
        return problems;
    }

    private static void CheckFileNames(FileNameRules? rules, List<SettingsProblem> problems)
    {
        var problem = FileNameTemplate.ValidateRules(rules);
        if (problem != null)
        {
            problems.Add(Error(SettingsFields.FileNames, problem));
        }
    }

    private void CheckDownloadFolder(string? folder, List<SettingsProblem> problems)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            problems.Add(Error(SettingsFields.DownloadFolder, Loc.T("SettingsValidator.ChooseAFolderForDownloads")));
        }
        else if (!Path.IsPathFullyQualified(folder.Trim()))
        {
            problems.Add(Error(SettingsFields.DownloadFolder,
                OperatingSystem.IsWindows()
                    ? "Use a full path, for example C:\\Videos."
                    : Loc.T("SettingsValidator.UseAFullPathFor")));
        }
        else if (!_directoryExists(folder.Trim()))
        {
            problems.Add(Warning(SettingsFields.DownloadFolder,
                Loc.T("SettingsValidator.ThisFolderDoesNotExist")));
        }
    }

    private void CheckTool(string field, string? path, string program, List<SettingsProblem> problems)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            problems.Add(Error(field, Loc.F("SettingsValidator.EnterWhereIsOrJust", program, program)));
        }
        else if (LooksLikePath(path) && !_fileExists(path.Trim()))
        {
            problems.Add(Warning(field, Loc.T("SettingsValidator.ThereIsNoProgramAt")));
        }
    }

    /// <summary>A runtime's path that is not there only warns: yt-dlp then finds the runtime on the PATH, or not at all.</summary>
    private void CheckJavaScriptRuntime(AppSettings settings, List<SettingsProblem> problems)
    {
        var path = settings.JavaScriptRuntimePath?.Trim().Trim('"');
        if (settings.JavaScriptRuntime == JavaScriptRuntime.Automatic || string.IsNullOrEmpty(path))
            return;
        if (LooksLikePath(path) && !_fileExists(path) && !_directoryExists(path))
            problems.Add(Warning(SettingsFields.JavaScriptRuntime, Loc.T("SettingsValidator.ThereIsNoProgramAt")));
    }

    /// <summary>A .netrc or config file that is not there only warns: the download goes on without it.</summary>
    private void CheckOtherLogins(OtherLoginSettings? other, List<SettingsProblem> problems)
    {
        if (other == null)
            return;
        var netrc = other.NetrcLocation?.Trim();
        if (other.UseNetrc && !string.IsNullOrEmpty(netrc) && !_fileExists(netrc) && !_directoryExists(netrc))
            problems.Add(Warning(SettingsFields.OtherLogins, Loc.T("Settings.Network.NetrcNotFound")));
        else if (other.UseYtDlpConfigFile && YtDlpConfigFile.Resolve(other.YtDlpConfigFilePath, _fileExists) == null)
            problems.Add(Warning(SettingsFields.OtherLogins, string.IsNullOrWhiteSpace(other.YtDlpConfigFilePath)
                ? Loc.T("Settings.Network.NoYtDlpConfigFound")
                : Loc.T("Settings.Network.YtDlpConfigNotFound")));
        else if (!string.IsNullOrWhiteSpace(other.ProtectedAdobePassPassword) && string.IsNullOrWhiteSpace(other.AdobePassProvider))
            problems.Add(Warning(SettingsFields.OtherLogins, Loc.T("Settings.Network.AdobePassNeedsProvider")));
    }

    /// <summary>Only warns: Play still tells what is wrong when the video can't be played.</summary>
    private void CheckExternalPlayer(AppSettings settings, List<SettingsProblem> problems)
    {
        if (settings.VideoPlayer != VideoPlayerChoice.External)
        {
            return;
        }

        var program = settings.ExternalPlayerPath?.Trim().Trim('"');
        if (string.IsNullOrEmpty(program))
        {
            problems.Add(Warning(SettingsFields.ExternalPlayer, Loc.T("General.PlayerProgramMissing")));
        }
        else if (LooksLikePath(program) && !_fileExists(program) && !_directoryExists(program))
        {
            problems.Add(Warning(SettingsFields.ExternalPlayer, Loc.T("General.PlayerProgramNotFound")));
        }
        else if (Services.ExternalPlayer.SplitArguments(settings.ExternalPlayerArguments) == null)
        {
            problems.Add(Warning(SettingsFields.ExternalPlayer, Loc.T("General.PlayerArgsQuoteNotClosed")));
        }
    }

    private static bool LooksLikePath(string value) =>
        value.Contains(Path.DirectorySeparatorChar) || value.Contains(Path.AltDirectorySeparatorChar) || value.Contains('\\');

    private static void CheckSponsorBlockServer(string? url, List<SettingsProblem> problems)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            problems.Add(Error(SettingsFields.SponsorBlockApiUrl, "Enter a web address that starts with https://, or leave it empty."));
        }
    }

    private static void CheckGateways(string? configuration, List<SettingsProblem> problems)
    {
        var lines = (configuration ?? string.Empty).Split('\n');
        var messages = new List<string>();
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var problem = VpnRoutes.DescribeLineProblem(line);
            if (problem != null)
            {
                messages.Add(Loc.F("SettingsValidator.Line", index + 1, problem));
            }
        }

        if (messages.Count > 0)
        {
            problems.Add(Error(SettingsFields.VpnGateways, string.Join(Environment.NewLine, messages)));
        }
    }

    private static void CheckCountries(string? countries, List<SettingsProblem> problems)
    {
        var wrong = (countries ?? string.Empty)
            .Split([',', ';', ' ', '\n', '\t'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(code => !CountryCode().IsMatch(code))
            .ToList();
        if (wrong.Count > 0)
        {
            problems.Add(Error(SettingsFields.VpnCountries,
                $"Use two-letter country codes separated by commas, like US, CA, DE. Not a code: {string.Join(", ", wrong)}."));
        }
    }

    private static void CheckProxy(ProxySettings? proxy, List<SettingsProblem> problems)
    {
        if (proxy is not { IsEnabled: true })
        {
            return;
        }

        // In list mode the one proxy's fields are not used, so only the list is checked
        if (proxy.UseList)
        {
            var listProblem = Models.ProxyList.Validate(proxy.ProxyList);
            if (listProblem != null)
                problems.Add(Error(SettingsFields.ProxyList, listProblem));
            return;
        }

        var result = proxy.Validate();
        if (!result.IsValid)
        {
            problems.Add(Error(SettingsFields.Proxy, string.Join(" ", result.Errors.Select(e => e.TrimEnd('.') + "."))));
        }
    }

    /// <summary>The pause between downloads, the waits yt-dlp makes and restarting stalled downloads.</summary>
    private static void CheckPacing(AppSettings settings, List<SettingsProblem> problems)
    {
        if (settings.DelayBetweenDownloadsMaxMs > 0 && settings.DelayBetweenDownloadsMaxMs < settings.DelayBetweenDownloadsMs)
            problems.Add(Error(SettingsFields.DownloadPause, Loc.T("SettingsValidator.LongestPauseBelowShortest")));

        if (PacingArguments.Describe(settings.Pacing) is { } waits)
            problems.Add(Error(SettingsFields.YtDlpWaits, waits));

        if (settings.Pacing?.RestartStalledDownloads == true && PacingArguments.DescribeStall(settings.Pacing) is { } stall)
            problems.Add(Error(SettingsFields.StalledDownloads, stall));

        if (FormatListingService.ValidateArguments(settings.Download?.FormatListingArguments) is { } listing)
            problems.Add(Error(SettingsFields.FormatListingArguments, listing));
        if (FormatListingService.ValidateArguments(settings.Download?.SubtitleListingArguments) is { } subtitleListing)
            problems.Add(Error(SettingsFields.SubtitleListingArguments, subtitleListing));
    }

    private static void CheckNetworkOptions(NetworkOptions? network, List<SettingsProblem> problems)
    {
        if (network == null)
            return;

        if (NetworkArguments.DescribeLimits(network.SocketTimeoutSeconds, network.Retries, network.ExtractorRetries) is { } limits)
            problems.Add(Error(SettingsFields.NetworkLimits, limits));

        var address = NetworkArguments.DescribeSourceAddressProblem(network.SourceAddress);
        if (address != null)
            problems.Add(Error(SettingsFields.SourceAddress, address));
        else if (NetworkArguments.DescribeMismatch(network) is { } mismatch)
            problems.Add(Warning(SettingsFields.SourceAddress, mismatch));

        if (NetworkArguments.DescribeGeoBypassProblem(network) is { } geo)
            problems.Add(Error(SettingsFields.GeoBypass, geo));
        if (NetworkArguments.DescribeVerificationProxyProblem(network.GeoVerificationProxy) is { } verificationProxy)
            problems.Add(Error(SettingsFields.GeoVerificationProxy, verificationProxy));
        if (NetworkArguments.DescribeUserAgentProblem(network.UserAgent) is { } userAgent)
            problems.Add(Error(SettingsFields.UserAgent, userAgent));
        if (NetworkArguments.DescribeRefererProblem(network.Referer) is { } referer)
            problems.Add(Error(SettingsFields.Referer, referer));
        if (network.SkipCertificateChecks)
            problems.Add(Warning(SettingsFields.SkipCertificateChecks, Loc.T("SettingsValidator.CertificateChecksOff")));
    }

    private static void CheckBandwidthSchedule(BandwidthSettings? bandwidth, List<SettingsProblem> problems)
    {
        if (bandwidth is not { TimedLimitsEnabled: true })
            return;

        if (bandwidth.TimedLimitSpeed && bandwidth.TimedLimitKbps is < BandwidthSettings.MinKbps or > BandwidthSettings.MaxKbps)
            problems.Add(Error(SettingsFields.BandwidthSchedule,
                Loc.F("SettingsValidator.TimedSpeedRange", BandwidthSettings.MinKbps, BandwidthSettings.MaxKbps)));
        else if (bandwidth.TimedMaxConcurrentDownloads is int downloads && downloads is < 0 or > BandwidthSettings.MaxDownloadsAtOnce)
            problems.Add(Error(SettingsFields.BandwidthSchedule,
                Loc.F("SettingsValidator.TimedDownloadsRange", BandwidthSettings.MaxDownloadsAtOnce)));
        else if (bandwidth.ScheduleStart == bandwidth.ScheduleEnd)
            problems.Add(Warning(SettingsFields.BandwidthSchedule, Loc.T("SettingsValidator.TimedLimitsWholeDay")));
    }

    private static void CheckSplunk(SplunkSettings? splunk, List<SettingsProblem> problems)
    {
        if (splunk is not { Enabled: true })
        {
            return;
        }

        var errors = splunk.GetValidationErrors();
        if (errors.Length > 0)
        {
            problems.Add(Error(SettingsFields.Splunk, string.Join(" ", errors.Select(e => e.TrimEnd('.') + "."))));
        }
    }

    private static SettingsProblem Error(string field, string message) => new(field, message, SettingsProblemLevel.Error);

    private static SettingsProblem Warning(string field, string message) => new(field, message, SettingsProblemLevel.Warning);

    [GeneratedRegex("^[A-Za-z]{2}$")]
    private static partial Regex CountryCode();
}
