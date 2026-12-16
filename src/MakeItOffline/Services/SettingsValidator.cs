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
    public const string BandwidthSchedule = nameof(BandwidthSchedule);
    public const string Splunk = nameof(Splunk);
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
        CheckTool(SettingsFields.FFmpegPath, settings.FFmpegPath, "ffmpeg", problems);
        CheckSponsorBlockServer(settings.Download?.SponsorBlockApiUrl, problems);
        CheckGateways(settings.VpnGateways, problems);
        CheckCountries(settings.VpnCountries, problems);
        CheckProxy(settings.Proxy, problems);
        CheckNetworkOptions(settings.Network, problems);
        CheckBandwidthSchedule(settings.Bandwidth, problems);
        CheckSplunk(settings.Splunk, problems);
        return problems;
    }

    private void CheckDownloadFolder(string? folder, List<SettingsProblem> problems)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            problems.Add(Error(SettingsFields.DownloadFolder, "Choose a folder for downloads."));
        }
        else if (!Path.IsPathFullyQualified(folder.Trim()))
        {
            problems.Add(Error(SettingsFields.DownloadFolder,
                OperatingSystem.IsWindows()
                    ? "Use a full path, for example C:\\Videos."
                    : "Use a full path, for example /home/you/Videos."));
        }
        else if (!_directoryExists(folder.Trim()))
        {
            problems.Add(Warning(SettingsFields.DownloadFolder,
                "This folder does not exist yet. It is made when the first download starts."));
        }
    }

    private void CheckTool(string field, string? path, string program, List<SettingsProblem> problems)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            problems.Add(Error(field, $"Enter where {program} is, or just \"{program}\" to use the one on the system path."));
        }
        else if (LooksLikePath(path) && !_fileExists(path.Trim()))
        {
            problems.Add(Warning(field, "There is no program at this path."));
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
                messages.Add($"Line {index + 1}: {problem}");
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

    private static void CheckNetworkOptions(NetworkOptions? network, List<SettingsProblem> problems)
    {
        if (network == null)
            return;

        var limits = new List<string>();
        if (network.SocketTimeoutSeconds is int timeout && !NetworkArguments.IsValidSocketTimeout(timeout))
            limits.Add($"The connection timeout must be between {NetworkOptions.MinSocketTimeoutSeconds} and {NetworkOptions.MaxSocketTimeoutSeconds} seconds.");
        if (network.Retries is int retries && !NetworkArguments.IsValidRetries(retries))
            limits.Add($"Retries must be between 0 and {NetworkOptions.MaxRetries}.");
        if (network.ExtractorRetries is int extractorRetries && !NetworkArguments.IsValidRetries(extractorRetries))
            limits.Add($"Page retries must be between 0 and {NetworkOptions.MaxRetries}.");
        if (limits.Count > 0)
            problems.Add(Error(SettingsFields.NetworkLimits, string.Join(" ", limits)));

        var address = NetworkArguments.DescribeSourceAddressProblem(network.SourceAddress);
        if (address != null)
            problems.Add(Error(SettingsFields.SourceAddress, address));
        else if (NetworkArguments.DescribeMismatch(network) is { } mismatch)
            problems.Add(Warning(SettingsFields.SourceAddress, mismatch));
    }

    private static void CheckBandwidthSchedule(BandwidthSettings? bandwidth, List<SettingsProblem> problems)
    {
        if (bandwidth is { LimitEnabled: true, ScheduleEnabled: true } && bandwidth.ScheduleStart == bandwidth.ScheduleEnd)
        {
            problems.Add(Warning(SettingsFields.BandwidthSchedule,
                "Start and end are the same time, so the limit is on for only one minute a day."));
        }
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
